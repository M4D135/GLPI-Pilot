//! Windows PDF rasterization and OCR stay in memory. A preview is never a commit.
use super::*;
use windows::{
    Data::Pdf::{PdfDocument, PdfPageRenderOptions},
    Graphics::Imaging::BitmapDecoder,
    Media::Ocr::OcrEngine,
    Storage::Streams::{DataWriter, InMemoryRandomAccessStream},
    Win32::System::WinRT::{RO_INIT_MULTITHREADED, RoInitialize, RoUninitialize},
};
const OCR: &str = "Reconnaissance impossible. Vérifiez le PDF et les langues de Windows.";
fn render(bytes: &[u8], page: u32) -> windows::core::Result<(u32, String)> {
    let stream = InMemoryRandomAccessStream::new()?;
    let writer = DataWriter::CreateDataWriter(&stream.GetOutputStreamAt(0)?)?;
    writer.WriteBytes(bytes)?;
    writer.StoreAsync()?.join()?;
    writer.DetachStream()?;
    stream.Seek(0)?;
    let pdf = PdfDocument::LoadFromStreamAsync(&stream)?.join()?;
    let count = pdf.PageCount()?;
    if page == 0 || page > count || count > 1000 {
        return Ok((count, String::new()));
    }
    let sheet = pdf.GetPage(page - 1)?;
    let size = sheet.Size()?;
    if !size.Width.is_finite() || !size.Height.is_finite() || size.Width < 1. || size.Height < 1. {
        return Ok((0, String::new()));
    }
    let longest = OcrEngine::MaxImageDimension()?.min(2600) as f32;
    let scale = (longest / size.Width.max(size.Height)).min(3.);
    let opts = PdfPageRenderOptions::new()?;
    opts.SetDestinationWidth((size.Width * scale).max(1.) as u32)?;
    opts.SetDestinationHeight((size.Height * scale).max(1.) as u32)?;
    let image = InMemoryRandomAccessStream::new()?;
    sheet
        .RenderWithOptionsToStreamAsync(&image, &opts)?
        .join()?;
    image.Seek(0)?;
    let bitmap = BitmapDecoder::CreateAsync(&image)?
        .join()?
        .GetSoftwareBitmapAsync()?
        .join()?;
    let engine = OcrEngine::TryCreateFromUserProfileLanguages()?;
    let text = engine.RecognizeAsync(&bitmap)?.join()?.Text()?.to_string();
    Ok((count, text))
}
#[derive(Clone)]
pub struct Scan {
    path: PathBuf,
    digest: String,
    created: Instant,
    bind: (String, u64, Role),
    pages: u32,
    page: u32,
}
fn process(b: &[u8], page: u32) -> Result<(u32, String)> {
    unsafe { RoInitialize(RO_INIT_MULTITHREADED) }.map_err(|_| OCR)?;
    let result = render(b, page).map_err(|_| OCR);
    unsafe { RoUninitialize() }
    result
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
        let (pages, _) = process(&bytes, 0)?;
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
        if self.created.elapsed() > Duration::from_secs(1200) || hash(&bytes) != self.digest {
            return Err(STALE);
        }
        Ok(bytes)
    }
    pub fn preview(mut self, page: u32) -> Result<(Self, String)> {
        if page == 0 || page > self.pages {
            return Err("Page hors du PDF.");
        }
        let (_, mut text) = process(&self.bytes()?, page)?;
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
        mut self,
        hub: &mut Hub,
        body: &str,
        verified: bool,
        role: impl Fn() -> Role,
    ) -> Result<(Self, String)> {
        self.check(hub)?;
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
        let info = if let Some(previous) = next
            .items
            .iter()
            .find(|g| g.hash == guide.hash && g.format == guide.format)
        {
            format!("Transcription déjà connue • {}", previous.label())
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
            format!("Transcription relue enregistrée • {}", guide.label())
        };
        self.page = 0;
        self.bind = hub.bound();
        Ok((self, info))
    }
}
fn transcript(name: &str, page: u32, body: &str, verified: bool) -> String {
    static NUM: std::sync::LazyLock<regex::Regex> =
        std::sync::LazyLock::new(|| regex::Regex::new(r"\p{Nd}+(?:[.,:/-]\p{Nd}+)*").unwrap());
    let (label, text) = if verified {
        ("nombres vérifiés manuellement", body.to_owned())
    } else {
        (
            "nombres incertains retirés",
            NUM.replace_all(body, "[nombre incertain]").into_owned(),
        )
    };
    format!("Transcription OCR relue · {name} · page {page} · {label}\n{text}")
}
