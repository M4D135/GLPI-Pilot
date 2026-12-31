//! Bounded projection of the site's native guide catalogue. Never expose
//! source paths or redirect a document request to a different installation.
use super::*;
pub(crate) mod queue;
use serde_json::{Value, json};
pub(in crate::guides) mod preparation;
pub(in crate::guides) mod rank;
pub(in crate::guides) mod usage;

const CHANGED: &str =
    "Le document a été retiré ou a changé pendant sa préparation. Relisez la bibliothèque.";
const INVALID: &str = "Identifiant de document invalide.";
pub(crate) const EXPIRED: &str = "Sélection expirée. Choisissez à nouveau les fichiers.";
pub(crate) const EXPIRED_SCAN: &str =
    "La sélection a changé ou expiré. Choisissez de nouveau le PDF.";

fn field<'a>(a: &'a Value, k: &str, n: usize) -> Result<&'a str> {
    match &a[k] {
        Value::Null => Ok(""),
        Value::String(s) if s.encode_utf16().count() <= n => Ok(s),
        _ => Err(match k {
            "authority" => "Champ texte invalide : authority",
            "previous" => "Champ texte invalide : previous",
            "reviewed" => "Champ texte invalide : reviewed",
            "owner" => "Champ texte invalide : owner",
            "edition" => "Champ texte invalide : edition",
            "selection" => "Champ texte invalide : selection",
            _ => "Champ texte invalide : id",
        }),
    }
}
fn checked(id: &str) -> Result<&str> {
    team::identifier(id).then_some(id).ok_or(INVALID)
}
fn flag(a: &Value, k: &str) -> Result<bool> {
    match a.get(k) {
        None => Ok(false),
        Some(Value::Bool(v)) => Ok(*v),
        _ if k == "enabled" => Err("Choix invalide : enabled"),
        _ => Err("Choix invalide : confirmed"),
    }
}

pub(crate) fn document_id(a: &Value) -> Result<&str> {
    checked(field(a, "id", 32)?)
}
pub(crate) fn process_ids(a: &Value) -> Result<Vec<String>> {
    let id = field(a, "id", 32)?;
    if id.is_empty() {
        Ok(vec![])
    } else {
        Ok(vec![checked(id)?.to_string()])
    }
}
pub(crate) fn idle(op: &str, a: &Value, scan: bool) -> Result<Option<Value>> {
    match op {
        "relais.documents.cancel" => Ok(Some(json!({"cancelled":true}))),
        "relais.documents.priority" => {
            field(a, "id", 32)?;
            Err("Ce guide n’est plus dans la file.")
        }
        "relais.documents.ocr.preview" | "relais.documents.ocr.import" if !scan => {
            Err(EXPIRED_SCAN)
        }
        _ => Ok(None),
    }
}
pub(crate) fn cancelled(scan: bool) -> Value {
    if scan {
        json!({"cancelled":true})
    } else {
        json!({"started":false,"cancelled":true})
    }
}
pub(crate) type Owner = (u64, i64, Role);

#[derive(Default)]
pub(crate) struct Slot(Option<(Owner, Selection)>);
impl Slot {
    pub(crate) fn preview(
        &mut self,
        hub: &Hub,
        owner: Owner,
        paths: &str,
        role: impl Fn() -> Role,
    ) -> Result<Value> {
        check_scope(role(), hub.role)?;
        check_scope(owner.2, hub.role)?;
        let mut batch = Selection::preview(hub, paths)?;
        batch.code = team::guid()?;
        check_scope(role(), hub.role)?;
        let answer = batch.original_preview();
        self.0 = Some((owner, batch));
        Ok(answer)
    }
    pub(crate) fn take(&mut self, hub: &Hub, owner: Owner, a: &Value) -> Result<Option<Selection>> {
        let (bound, sel) = self.0.as_ref().ok_or(EXPIRED)?;
        if *bound != owner
            || sel.bind != hub.bound()
            || sel.created.elapsed() > Duration::from_secs(300)
            || sel.code != field(a, "selection", 32)?
        {
            return Err(EXPIRED);
        }
        let (_, batch) = self.0.take().ok_or(EXPIRED)?;
        Ok(flag(a, "confirmed")?.then_some(batch))
    }
    #[cfg(test)]
    pub(crate) fn is_none(&self) -> bool {
        self.0.is_none()
    }
}

pub(in crate::guides) fn card(g: &Guide) -> Value {
    let warnings = if !g.warnings.is_empty() {
        g.warnings.iter().map(String::as_str).collect()
    } else if g.legacy {
        vec!["Document en ancien encodage."]
    } else if g.images {
        vec!["Les images du document n’ont pas été reconnues."]
    } else {
        vec![]
    };
    let mut result = json!({"id":g.id,"name":g.name,"format":g.format,"enabled":g.enabled,"bytes":g.size,
    "importedAt":g.imported,"passages":g.count,"authority":g.authority,"owner":g.owner,
    "edition":g.edition,"reviewed":g.reviewed,"supersededBy":g.successor,
    "state":"partial","detail":"Passages originaux disponibles. L’analyse du modèle et la recherche BGE ont chacune leur état.",
    "indexState":"unavailable","indexed":0,"analysisState":"unavailable","analyzed":0,"lexicalReady":g.index.is_some(),
    "indexDetail":"La recherche par le sens est indisponible pour les documents. La recherche par les mots reste disponible.",
    "analysisDetail":"L’analyse des documents par le modèle est indisponible. Le texte reste recherchable.",
    "warnings":warnings,"summary":"","modelId":"","pages":g.pages});
    if let Some(data) = &g.preparation {
        data.view(g, &mut result);
    }
    result
}
pub(crate) fn inactive(message: &str) -> Value {
    json!({"formats":["pdf","docx","md","txt","xlsx"],"documents":[],"job":{"state":"idle","message":message},
 "meaningAvailable":false,"modelAvailable":false,"available":false,"message":message})
}
impl Selection {
    pub(crate) fn original_preview(&self) -> Value {
        let (slots, bytes, passages) = self.usage;
        let batches:Vec<_>=self.files.chunks(40).enumerate().map(|(i,b)|json!({
            "number":i+1,"bytes":b.iter().map(|f|f.guide.size).sum::<usize>(),
            "passages":b.iter().map(|f|f.guide.count).sum::<usize>(),
            "files":b.iter().map(|f|json!({"name":f.guide.name,"bytes":f.guide.size,"passages":f.guide.count})).collect::<Vec<_>>()
        })).collect();
        json!({"started":false,"cancelled":false,"selection":self.code,"eligible":self.count(),
            "remaining":(1024_usize*1024*1024).saturating_sub(bytes),"slots":400usize.saturating_sub(slots),
            "passages":32768usize.saturating_sub(passages),"rejected":self.rejected,
            "refused":self.rejected.len(),"batches":batches})
    }
}
const POSITION: &str = "Position de lecture invalide.";
const PASSAGE: &str = "Ce passage ne fait plus partie du document.";
fn passage_id(id: &str, ordinal: usize) -> String {
    format!("{id}:{ordinal:05}")
}

// The original GUI selects a citation by comparing the entire id, including
// the padding. Keep the short id only when reopening an earlier Rust citation.
fn cited_index(id: &str, token: &str, count: usize) -> Result<usize> {
    let n = token
        .strip_prefix(id)
        .and_then(|s| s.strip_prefix(':'))
        .and_then(|s| s.parse::<usize>().ok())
        .filter(|n| (1..=count).contains(n))
        .ok_or(PASSAGE)?;
    if token != passage_id(id, n) && token != format!("{id}:{n}") {
        return Err(PASSAGE);
    }
    Ok(n - 1)
}

impl Hub {
    pub(crate) fn original(
        &mut self,
        op: &str,
        args: &Value,
        role: impl Fn() -> Role,
    ) -> Result<Value> {
        check_scope(role(), self.role)?;
        if op == "relais.documents.status" {
            let (analysis, meaning) = self.model_status();
            let mut state = json!({"formats":["pdf","docx","md","txt","xlsx"],"job":{
          "waiting":[],"priority":"","state":"idle","phase":"","documentId":"","completed":0,"total":0,"message":"","issues":[]},
          "usage":self.usage_view(),"meaningAvailable":meaning,"modelAvailable":analysis});
            state["documents"] = json!(
                self.catalog
                    .items
                    .iter()
                    .rev()
                    .map(card)
                    .collect::<Vec<_>>()
            );
            check_scope(role(), self.role)?;
            return Ok(state);
        }
        if op == "relais.documents.read" {
            return self.read_document(args, role);
        }
        if op == "relais.documents.enable" {
            let id = field(args, "id", 32)?;
            let enabled = flag(args, "enabled")?;
            let guide = self.guide(checked(id)?).map_err(|_| CHANGED)?;
            if guide.enabled != enabled || enabled && !guide.successor.is_empty() {
                self.change(Change::Enable(id, enabled), &role)?;
            }
            check_scope(role(), self.role)?;
            return Ok(json!({"document":card(self.guide(id)?)}));
        }
        Err(BAD)
    }

    fn read_document(&self, args: &Value, role: impl Fn() -> Role) -> Result<Value> {
        let id = match &args["id"] {
            Value::String(s) if s.encode_utf16().count() <= 32 => s.as_str(),
            Value::Null => "",
            _ => return Err("Champ texte invalide : id"),
        };
        if !team::identifier(id) {
            return Err("Identifiant de document invalide.");
        }
        let guide = self
            .guide(id)
            .map_err(|_| "Ce document a été retiré de la bibliothèque.")?;
        let token = match &args["passageId"] {
            Value::Null => "",
            Value::String(s) if s.encode_utf16().count() <= 80 => s.as_str(),
            _ => return Err("Champ texte invalide : passageId"),
        };
        let offset = args.get("offset").map_or(Ok(0usize), |v| {
            v.as_u64()
                .filter(|n| *n <= 10000)
                .map(|n| n as usize)
                .ok_or(POSITION)
        })?;
        let parts = self.parts(id)?;
        let (start, limit) = if token.is_empty() {
            (offset, 40)
        } else {
            (cited_index(id, token, parts.len())?, 1)
        };
        let passages: Vec<_> = parts
            .iter()
            .enumerate()
            .skip(start)
            .take(limit)
            .map(|(i, p)| {
                let key = if token.is_empty() {
                    passage_id(id, i + 1)
                } else {
                    token.into()
                };
                json!({"id":key,"text":p.text,"location":p.source})
            })
            .collect();
        check_scope(role(), self.role)?;
        let more = token.is_empty() && offset + passages.len() < parts.len();
        let summary = self.summary(guide)?;
        check_scope(role(), self.role)?;
        Ok(
            json!({"document":card(guide),"summary":summary,"passages":passages,
            "total":parts.len(),"offset":offset,"more":more}),
        )
    }

    pub(crate) fn original_ext(
        &mut self,
        op: &str,
        args: &Value,
        role: impl Fn() -> Role,
    ) -> Result<Value> {
        check_scope(role(), self.role)?;
        match op {
            "relais.documents.describe" => {
                let authority = field(args, "authority", 40)?;
                if !matches!(
                    authority,
                    "" | "Procédure officielle" | "Pratique locale" | "Brouillon"
                ) {
                    return Err("Origine inconnue.");
                }
                let reviewed = field(args, "reviewed", 10)?;
                if !reviewed.is_empty()
                    && (reviewed.len() != 10
                        || reviewed.starts_with("0000")
                        || chrono::NaiveDate::parse_from_str(reviewed, "%Y-%m-%d")
                            .map_or(true, |d| d.to_string() != reviewed))
                {
                    return Err("Date de révision invalide.");
                }
                let id = field(args, "id", 32)?;
                let owner = field(args, "owner", 80)?;
                let edition = field(args, "edition", 40)?;
                self.guide(checked(id)?).map_err(|_| CHANGED)?;
                self.change(
                    Change::Describe(id, [authority, owner, edition, reviewed]),
                    role,
                )?;
                Ok(card(self.guide(id)?))
            }
            "relais.documents.versions" => {
                let previous = field(args, "previous", 32)?;
                let id = field(args, "id", 32)?;
                if flag(args, "confirmed")? {
                    if previous == id {
                        return Err("Choisissez deux éditions différentes.");
                    }
                    let old = self.guide(checked(previous)?).map_err(|_| CHANGED)?;
                    let new = self.guide(checked(id)?).map_err(|_| CHANGED)?;
                    if !old.enabled || new.count == 0 {
                        return Err("Le guide précédent a changé ou la nouvelle édition est vide.");
                    }
                    self.change(Change::Replace(previous, id), role)?;
                    return Ok(json!({"replaced":true}));
                }
                let read = |id: &str| -> Result<Vec<Part>> {
                    if self.guide(checked(id)?).is_err() {
                        Ok(vec![])
                    } else {
                        self.parts(id)
                    }
                };
                let before = read(previous)?;
                let after = read(id)?;
                check_scope(role(), self.role)?;
                let mut before_hashes: BTreeSet<_> = before.iter().map(|p| &p.hash).collect();
                let after_hashes: BTreeSet<_> = after.iter().map(|p| &p.hash).collect();
                let removed = before_hashes.difference(&after_hashes).count();
                let added: Vec<_> = after
                    .iter()
                    .filter(|p| before_hashes.insert(&p.hash))
                    .collect();
                let preview: Vec<String> = added
                    .iter()
                    .take(3)
                    .map(|p| {
                        format!("{} · {}", p.source, {
                            let mut units = 0;
                            p.text
                                .chars()
                                .take_while(|c| {
                                    units += c.len_utf16();
                                    units <= 240
                                })
                                .collect::<String>()
                        })
                    })
                    .collect();
                Ok(json!({
                    "added": added.len(),
                    "removed": removed,
                    "preview": preview
                }))
            }
            "relais.documents.remove" => {
                check_scope(role(), self.role)?;
                let id = document_id(args)?;
                if self.guide(id).is_err() {
                    return Ok(json!({"removed":false}));
                }
                self.change(Change::Remove(id), role)?;
                Ok(json!({ "removed": true }))
            }
            "relais.documents.query" => {
                let question = match &args["question"] {
                    Value::Null => "",
                    Value::String(s) if s.encode_utf16().count() <= 2000 => s.trim(),
                    _ => return Err("Champ texte invalide : question"),
                };
                if question.is_empty() {
                    return Err("Saisissez quelques mots.");
                }
                let hits = self.search(question, &role)?;
                self.record_usage(question, &hits, &role)?;
                check_scope(role(), self.role)?;
                let sources: Vec<Value> = hits
                    .into_iter()
                    .map(|h| {
                        let key = passage_id(&h.document, h.ordinal);
                        json!({
                            "documentId": h.document,
                            "passageId": key,
                            "key":format!("document:{key}"),
                            "name": h.title,
                            "excerpt": h.text,
                            "documentHash": h.document_hash,
                            "contentHash":hash(h.text.as_bytes()),
                            "location": h.location,
                            "provenance": h.provenance
                        })
                    })
                    .collect();
                Ok(json!({ "sources": sources }))
            }
            _ => Err(BAD),
        }
    }
}
