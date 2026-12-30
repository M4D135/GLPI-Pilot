//! Bounded projection of the site's native guide catalogue. Never expose
//! source paths or redirect a document request to a different installation.
use super::*;
pub(crate) mod queue;
use serde_json::{Value, json};
fn card(g: &Guide) -> Value {
    json!({"id":g.id,"name":g.name,"format":g.format,"enabled":g.enabled,"bytes":g.size,
 "importedAt":g.imported,"passages":g.count,"authority":g.authority,"owner":g.owner,
 "edition":g.edition,"reviewed":g.reviewed,"reviewedAt":g.reviewed,"supersededBy":g.successor,"state":if g.index.is_some(){"done"}else{"idle"},
 "indexState":"disabled","indexed":0,"analysisState":"disabled","analyzed":0,"lexicalReady":g.index.is_some(),
 "indexDetail":if g.index.is_some(){"Index lexical prêt sur ce poste."}else{"Recherche lexicale disponible sans index préparé."},
 "warnings":if g.legacy{vec!["Document en ancien encodage."]}else{vec![]}})
}
pub(crate) fn inactive(message: &str) -> Value {
    json!({"formats":["md","txt","docx"],"documents":[],"job":{"state":"idle","message":message},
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
            "refused":self.rejected.len(),"batches":batches,"report":self.report})
    }
    pub(crate) fn selected_ids(&self) -> Vec<String> {
        self.files.iter().map(|f| f.guide.id.clone()).collect()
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
            let mut state = inactive("Guides privés de ce site. Recherche lexicale sur ce poste.");
            state["documents"] = json!(
                self.catalog
                    .items
                    .iter()
                    .rev()
                    .map(card)
                    .collect::<Vec<_>>()
            );
            state["available"] = json!(true);
            return Ok(state);
        }
        if op == "relais.documents.read" {
            return self.read_document(args, role);
        }
        let id = args["id"].as_str().ok_or(BAD)?;
        let guide = self.guide(id)?;
        if op == "relais.documents.enable" {
            let enabled = args["enabled"].as_bool().ok_or(BAD)?;
            if guide.enabled != enabled {
                self.change(Change::Enable(id, enabled), role)?
            }
            return Ok(json!({"enabled":enabled,"document":card(self.guide(id)?)}));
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
        Ok(
            json!({"document":card(guide),"summary":"","passages":passages,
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
                let id = args["id"].as_str().ok_or(BAD)?;
                let authority = args["authority"].as_str().unwrap_or("");
                let owner = args["owner"].as_str().unwrap_or("");
                let edition = args["edition"].as_str().unwrap_or("");
                let reviewed = args["reviewed"].as_str().unwrap_or("");
                self.change(
                    Change::Describe(id, [authority, owner, edition, reviewed]),
                    role,
                )?;
                Ok(card(self.guide(id)?))
            }
            "relais.documents.versions" => {
                let previous = args["previous"].as_str().ok_or(BAD)?;
                let id = args["id"].as_str().ok_or(BAD)?;
                if args["confirmed"] == true {
                    self.change(Change::Replace(previous, id), role)?;
                    return Ok(json!({ "replaced": true }));
                }
                let before = self.parts(previous)?;
                let after = self.parts(id)?;
                let before_hashes: BTreeSet<&str> =
                    before.iter().map(|p| p.hash.as_str()).collect();
                let after_hashes: BTreeSet<&str> = after.iter().map(|p| p.hash.as_str()).collect();
                let added: Vec<&Part> = after
                    .iter()
                    .filter(|p| !before_hashes.contains(p.hash.as_str()))
                    .collect();
                let removed = before
                    .iter()
                    .filter(|p| !after_hashes.contains(p.hash.as_str()))
                    .count();
                let preview: Vec<String> = added
                    .iter()
                    .take(3)
                    .map(|p| {
                        format!(
                            "{} · {}",
                            p.source,
                            p.text.chars().take(240).collect::<String>()
                        )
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
                let id = args["id"].as_str().ok_or(BAD)?;
                if !team::identifier(id) {
                    return Err("Identifiant de document invalide.");
                }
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
                let hits = self.search(question, role)?;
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
                            "title": h.title,
                            "location": h.location,
                            "text": h.text,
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
