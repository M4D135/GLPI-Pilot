//! Windows PDF rasterization and OCR stay in memory. A preview is never a commit.
use super::*;
mod desk;
mod render;
pub(crate) use desk::Review;
use render::process;
const OCR: &str =
    "Windows n’a pas pu lire cette page. Vérifiez le PDF et les langues OCR disponibles.";
#[derive(Clone)]
pub struct Scan {
    path: PathBuf,
    digest: String,
    created: Instant,
    bind: (String, u64, Role),
    pages: u32,
    page: u32,
}
impl Scan {
    pub fn select(bind: (String, u64, Role), path: PathBuf) -> Result<(Self, String)> {
        if path
            .extension()
            .and_then(|v| v.to_str())
            .is_none_or(|s| !s.eq_ignore_ascii_case("pdf"))
        {
            return Err(OCR);
        }
        let bytes = local_read(&path, MAX_FILE)?;
        let (pages, _, _) = process(&bytes, 0)?;
        if !(1..=1000).contains(&pages) {
            return Err("Choisissez un PDF de 1 à 1 000 pages.");
        }
        let name = path.file_name().and_then(|n| n.to_str()).ok_or(BAD)?;
        let info = format!(
            "{name} • {pages} page(s). Choisissez uniquement une page scannée sans texte natif."
        );
        Ok((
            Self {
                path,
                digest: hash(&bytes),
                created: Instant::now(),
                bind,
                pages,
                page: 0,
            },
            info,
        ))
    }
    pub fn check(&self, hub: &Hub) -> Result<()> {
        if self.bind != hub.bound() || self.created.elapsed() > Duration::from_secs(1200) {
            return Err(STALE);
        }
        Ok(())
    }
    fn bytes(&self) -> Result<Vec<u8>> {
        let bytes = local_read(&self.path, MAX_FILE)?;
        if self.created.elapsed() > Duration::from_secs(1200) {
            return Err(original::EXPIRED_SCAN);
        }
        if hash(&bytes) != self.digest {
            return Err("Le PDF a changé. Choisissez-le à nouveau.");
        }
        Ok(bytes)
    }
    pub fn preview(mut self, page: u32) -> Result<(Self, String)> {
        if page == 0 || page > self.pages {
            return Err("Page hors du PDF.");
        }
        let (_, mut text, _) = process(&self.bytes()?, page)?;
        if text.trim().is_empty() || text.contains('\0') || text.encode_utf16().count() > 60000 {
            return Err(OCR);
        }
        text = text.trim().to_owned();
        self.page = page;
        Ok((self, text))
    }
    pub fn page(&self) -> u32 {
        self.page
    }
    pub fn import(
        self,
        hub: &mut Hub,
        body: &str,
        verified: bool,
        role: impl Fn() -> Role,
    ) -> Result<(Self, String)> {
        let (next, guide, known) = self.save_review(hub, body, verified, role)?;
        let state = if known {
            "déjà connue"
        } else {
            "relue enregistrée"
        };
        Ok((next, format!("Transcription {state} • {}", guide.label())))
    }
    fn save_review(
        mut self,
        hub: &mut Hub,
        body: &str,
        verified: bool,
        role: impl Fn() -> Role,
    ) -> Result<(Self, Guide, bool)> {
        self.check(hub)?;
        check_scope(role(), hub.role)?;
        self.bytes()?;
        if self.page == 0
            || body.trim().is_empty()
            || body.contains('\0')
            || body.encode_utf16().count() > 60000
        {
            return Err(OCR);
        }
        let name = self.path.file_stem().and_then(|n| n.to_str()).ok_or(BAD)?;
        let mut size = 0;
        let name: String = name
            .chars()
            .take_while(|c| {
                size += c.len_utf16();
                size <= 180
            })
            .collect();
        let data = transcript(&name, self.page, body.trim(), verified);
        let guide = inspect(
            &format!("{name} · OCR page {}.txt", self.page),
            data.as_bytes(),
        )?;
        let mut next = hub.catalog.clone();
        let (saved, known) = if let Some(previous) = next
            .items
            .iter()
            .find(|g| g.hash == guide.hash && g.format == guide.format)
        {
            (previous.clone(), true)
        } else {
            next.fits(&guide)?;
            next.items.push(guide.clone());
            hub.save(
                next,
                &[Blob {
                    id: &guide.id,
                    kind: "src",
                    data: data.as_bytes(),
                }],
                &[],
                role,
            )?;
            (guide, false)
        };
        self.page = 0;
        self.bind = hub.bound();
        Ok((self, saved, known))
    }
}
pub(crate) fn mask_numbers(body: &str) -> String {
    static NUM: std::sync::LazyLock<regex::Regex> =
        std::sync::LazyLock::new(|| regex::Regex::new(r"\p{Nd}+(?:[.,:/-]\p{Nd}+)*").unwrap());
    NUM.replace_all(body, "[nombre incertain]").into_owned()
}
fn transcript(name: &str, page: u32, body: &str, verified: bool) -> String {
    let (label, text) = if verified {
        ("nombres vérifiés manuellement", body.to_owned())
    } else {
        ("nombres incertains retirés", mask_numbers(body))
    };
    format!("Transcription OCR relue · {name} · page {page} · {label}\n{text}")
}
