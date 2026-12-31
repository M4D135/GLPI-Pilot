//! One selection per window. Refusals leave the last valid preview available;
//! an accepted import consumes the receipt even for a duplicate document.
use super::*;
use original::EXPIRED_SCAN;
use serde_json::{Value, json};
const REVIEW: &str = "Relisez cette page avant de l’importer.";
const UNREAD: &str = "Seule une page sans texte peut être reconnue.";
const LOCAL: &str = "Choisissez un PDF sur un disque local Windows.";
pub(crate) const DENIED: &str = "Cette opération nécessite le profil Technicien ou Administrateur.";

pub(crate) struct Review {
    revision: u64,
    selection: String,
    pages: Vec<u32>,
    receipt: String,
    scan: Scan,
}

fn field<'a>(a: &'a Value, k: &str, n: usize) -> Result<&'a str> {
    match &a[k] {
        Value::Null => Ok(""),
        Value::String(s) if s.encode_utf16().count() <= n => Ok(s),
        _ => Err(match k {
            "selection" => "Champ texte invalide : selection",
            "review" => "Champ texte invalide : review",
            _ => "Champ texte invalide : text",
        }),
    }
}
fn flag(a: &Value, k: &str) -> Result<bool> {
    match a.get(k) {
        None => Ok(false),
        Some(Value::Bool(v)) => Ok(*v),
        _ if k == "confirmed" => Err("Choix invalide : confirmed"),
        _ => Err("Choix invalide : numbersVerified"),
    }
}

impl Review {
    pub(crate) fn allowed(role: Role) -> Result<()> {
        if role == Role::User {
            Err(DENIED)
        } else {
            Ok(())
        }
    }
    pub(crate) fn select(
        current: &mut Option<Self>,
        hub: &Hub,
        revision: u64,
        path: Option<PathBuf>,
        role: impl Fn() -> Role,
    ) -> Result<Value> {
        Self::allowed(role())?;
        check_scope(role(), hub.role)?;
        let Some(path) = path else {
            return Ok(original::cancelled(true));
        };
        if path
            .extension()
            .and_then(|v| v.to_str())
            .is_none_or(|v| !v.eq_ignore_ascii_case("pdf"))
        {
            return Err(LOCAL);
        }
        let name = path
            .file_name()
            .and_then(|v| v.to_str())
            .ok_or(LOCAL)?
            .to_owned();
        if name.encode_utf16().count() > 240 {
            return Err("Le nom du document n’est pas utilisable.");
        }
        let bytes = local_read(&path, MAX_FILE)?;
        let (count, pages) = text::pdf::scanned(&bytes)?;
        let scan = Scan {
            path,
            digest: hash(&bytes),
            created: Instant::now(),
            bind: hub.bound(),
            pages: count as u32,
            page: 0,
        };
        check_scope(role(), hub.role)?;
        let selection = team::guid()?;
        let result = json!({"name":name,"pages":pages,"selection":selection});
        *current = (!pages.is_empty()).then_some(Self {
            revision,
            selection,
            pages,
            receipt: String::new(),
            scan,
        });
        Ok(result)
    }
    pub(crate) fn request(
        current: &mut Option<Self>,
        hub: &mut Hub,
        revision: u64,
        op: &str,
        a: &Value,
        role: impl Fn() -> Role,
    ) -> Result<Value> {
        Self::allowed(role())?;
        check_scope(role(), hub.role)?;
        let view = current.as_mut().ok_or(EXPIRED_SCAN)?;
        if view.selection != field(a, "selection", 32)?
            || view.revision != revision
            || view.scan.check(hub).is_err()
        {
            return Err(EXPIRED_SCAN);
        }
        match op {
            "preview" => {
                let page = match a.get("page") {
                    None => 0,
                    Some(p) => p
                        .as_u64()
                        .filter(|n| (1..=1000).contains(n))
                        .ok_or("Valeur numérique hors limites : page")?
                        as u32,
                };
                if !view.pages.contains(&page) {
                    return Err(UNREAD);
                }
                let bytes = view.scan.bytes()?;
                let (count, text, preview) = process(&bytes, page)?;
                if count != view.scan.pages || preview.is_empty() {
                    return Err(OCR);
                }
                check_scope(role(), hub.role)?;
                view.scan.check(hub)?;
                view.receipt = team::guid()?;
                view.scan.page = page;
                Ok(json!({"page":page,"review":view.receipt,"text":text,"preview":preview}))
            }
            "import" => {
                if !flag(a, "confirmed")?
                    || view.scan.page() == 0
                    || view.receipt.is_empty()
                    || field(a, "review", 32)? != view.receipt
                {
                    return Err(REVIEW);
                }
                let body = field(a, "text", 60000)?.trim();
                if body.is_empty() || body.contains('\0') {
                    return Err("Texte de la page manquant ou illisible.");
                }
                let verified = flag(a, "numbersVerified")?;
                let (next, item, known) =
                    view.scan.clone().save_review(hub, body, verified, &role)?;
                view.scan = next;
                view.receipt.clear();
                check_scope(role(), hub.role)?;
                let mut document = original::card(&item);
                if let Some(object) = document.as_object_mut() {
                    object.remove("lexicalReady");
                }
                if item.preparation.is_none() && item.index.is_none() {
                    document["state"] = json!("imported");
                    document["detail"] =
                        json!("Texte original importé ; préparation de l’assistant à lancer.");
                    for k in ["analysisState", "indexState"] {
                        document[k] = json!("pending");
                    }
                    for k in ["analysisDetail", "indexDetail"] {
                        document[k] = json!("");
                    }
                }
                Ok(json!({"document":document,"known":known}))
            }
            _ => Err(BAD),
        }
    }
}
