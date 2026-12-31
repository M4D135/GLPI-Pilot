//! Windows-user inventory of dated site denominators. An active result limits
//! the default view and supplies the only admissible source for an edit. A
//! portable file may legitimately span several installations or retired sites.
use super::*;
use crate::analytics::Population;
use std::path::Path;

mod document;
mod host;
mod storage;
#[cfg(test)]
mod tests;

pub(in crate::ui::original) const OPS: &[&str] = &[
    "populations.list",
    "populations.upsert",
    "populations.delete",
    "populations.import.preview",
    "populations.import.commit",
    "populations.export",
];
const STALE: &str = "Cette référence a changé. Rechargez l’inventaire.";
const PREVIEW: &str = "L’inventaire a changé. Prévisualisez à nouveau l’import.";
const UNKNOWN: &str = "L’effectif doit utiliser ce contexte et un site du référentiel actuel.";
const OVERLAP: &str = "Périodes d’effectifs qui se chevauchent.";
const BAD: &str = "Chaque effectif demande une source confirmée, un site, une unité, un nombre positif et deux dates ISO de validité dans l’ordre.";
const LARGE: &str = "Le référentiel d’effectifs dépasse 4 Mio.";
const MAX: usize = 4 * 1024 * 1024;
const ABSENT: &str = "Données absentes ou illisibles.";

struct Context<'a> {
    role: Role,
    generation: i64,
    revision: u64,
    source: Option<&'a Value>,
    sites: &'a [Value],
    exercise: Option<&'a str>,
}
impl Context<'_> {
    fn verified(&self) -> bool {
        self.source.is_some_and(|s| {
            s["provenance"]["searchVerified"] == true && s["provenance"]["scopeVerified"] == true
        })
    }
    fn source_key(&self) -> String {
        let Some(s) = self.source else {
            return String::new();
        };
        if s["historical"] == true {
            // The archive key, even when empty, wins over live provenance.
            return s["archive"].as_str().unwrap_or_default().to_owned();
        }
        personal::enrichment::source_key(s).unwrap_or_default()
    }
    fn list(&self, rows: &[Population], a: &Value) -> Local<Value> {
        let key = self.source_key();
        let wanted = if a["sourceKey"].is_null() {
            &key
        } else {
            a["sourceKey"]
                .as_str()
                .filter(|s| s.encode_utf16().count() <= 200)
                .ok_or("Champ texte invalide : sourceKey")?
        };
        let offset = a
            .get("offset")
            .map_or(Some(0), Value::as_u64)
            .filter(|n| *n <= 1_000_000)
            .ok_or("Valeur numérique hors limites : offset")? as usize;
        let limit = a
            .get("limit")
            .map_or(Some(100), Value::as_u64)
            .filter(|n| (1..=200).contains(n))
            .ok_or("Valeur numérique hors limites : limit")? as usize;
        let filtered = rows
            .iter()
            .filter(|r| wanted.is_empty() || r.source_key == wanted);
        let total = filtered.clone().count();
        let page: Vec<_> = filtered
            .skip(offset)
            .take(limit)
            .map(document::view)
            .collect();
        let sites: Vec<_> = self
            .sites
            .iter()
            .take(10_000)
            .map(|s| {
                json!({
                    "id":s["id"],"name":s["name"],"cityId":s["cityId"].as_str().unwrap_or_default()
                })
            })
            .collect();
        let can_edit = !key.is_empty() && self.verified();
        let reason = if can_edit {
            ""
        } else if self.source.is_none() {
            "Chargez un relevé ou ouvrez une simulation avant d’associer des effectifs aux sites."
        } else {
            "Le contexte de ce relevé GLPI n’est pas confirmé. Utilisez une collecte vérifiée ou une simulation pour associer des effectifs."
        };
        // DateTimeOffset.ToString on the captured value does not convert it to UTC.
        let date = self
            .source
            .and_then(|s| s["date"].as_str()?.get(..10))
            .filter(|d| crate::analytics::date(d));
        Ok(
            json!({"revision":self.revision,"sourceKey":key,"total":total,"offset":offset,"limit":limit,
            "rows":page,"sites":sites,"canEdit":can_edit,"blockedReason":reason,"simulation":false,
            "sourceDate":date,"historical":self.source.is_some_and(|s|s["historical"]==true),
            "note":"Références locales datées. Les archives déjà enregistrées conservent leurs propres effectifs."}),
        )
    }
    fn upsert(&self, rows: &mut Vec<Population>, a: &Value) -> Local<Value> {
        if a["revision"].as_u64() != Some(self.revision) {
            return Err("Le relevé a changé. Rechargez la vue avant de poursuivre.");
        }
        if self.source.is_none() {
            return Err("Chargez un relevé ou la démonstration pour ouvrir cet espace.");
        }
        if !self.verified() {
            return Err("Un contexte de source confirmé est nécessaire pour lier un effectif.");
        }
        let row = argument(a)?;
        let key = self.source_key();
        if key.is_empty()
            || key != row.source_key
            || !self
                .sites
                .iter()
                .any(|s| s["id"].as_str() == Some(row.site_id.as_str()))
        {
            return Err(UNKNOWN);
        }
        if !a["previous"].is_null() {
            remove(rows, &document::entry(&a["previous"])?)?
        }
        rows.push(row);
        Ok(json!({"sourceKey":key}))
    }
}
fn argument(a: &Value) -> Local<Population> {
    document::entry(a.get("entry").ok_or("Argument requis : entry")?)
}
fn remove(rows: &mut Vec<Population>, item: &Population) -> Local<()> {
    let index = rows.iter().position(|v| v == item).ok_or(STALE)?;
    rows.remove(index);
    Ok(())
}

trait LocalIo {
    fn guard(&self) -> Local<()>;
    fn select(&mut self) -> Local<Option<Vec<u8>>>;
    fn export(&mut self, bytes: &[u8], count: usize) -> Local<Value>;
    fn token(&mut self) -> Local<String> {
        team::guid()
    }
}
struct Preview {
    id: String,
    role: Role,
    generation: i64,
    exercise: Option<String>,
    before: String,
    rows: Vec<Population>,
}
struct Answer {
    value: Value,
    event: Option<Value>,
}

#[derive(Default)]
pub(in crate::ui::original) struct Book {
    preview: Option<Preview>,
    exercise: Option<(String, Vec<Population>)>,
    overlap: Option<String>,
}
fn stamp(rows: &[Population]) -> Local<String> {
    serde_json::to_vec(rows).map(crate::hash).map_err(|_| BAD)
}
impl Book {
    // Do not leak a label to the static log, another request or another profile.
    pub(in crate::ui::original) fn message(&mut self, error: &str) -> Option<String> {
        self.overlap.take().filter(|_| error == OVERLAP)
    }
    fn preview(
        &mut self,
        c: &Context<'_>,
        rows: &[Population],
        bytes: &[u8],
        io: &mut impl LocalIo,
    ) -> Local<Value> {
        let imported = document::parse(bytes, &mut self.overlap)?;
        let (merged, identical, replaced) = document::merge(rows, &imported, &mut self.overlap)?;
        let id = io.token()?;
        io.guard()?;
        let visible: Vec<_> = imported.iter().take(200).map(document::view).collect();
        let answer = json!({"previewId":id,"added":merged.len()-rows.len(),"replaced":replaced,"identical":identical,
            "total":merged.len(),"rows":visible,"previewRows":imported.len()});
        self.preview = Some(Preview {
            id,
            role: c.role,
            generation: c.generation,
            exercise: c.exercise.map(str::to_owned),
            before: stamp(rows)?,
            rows: merged,
        });
        Ok(answer)
    }
    fn commit(&self, c: &Context<'_>, a: &Value, rows: &[Population]) -> Local<Vec<Population>> {
        let preview = self.preview.as_ref().ok_or(PREVIEW)?;
        let id = if a["previewId"].is_null() {
            ""
        } else {
            a["previewId"]
                .as_str()
                .filter(|s| s.encode_utf16().count() <= 96)
                .ok_or("Champ texte invalide : previewId")?
        };
        if preview.role != c.role
            || preview.generation != c.generation
            || preview.exercise.as_deref() != c.exercise
            || preview.id != id
            || preview.before != stamp(rows)?
        {
            return Err(PREVIEW);
        }
        Ok(preview.rows.clone())
    }
    fn request(
        &mut self,
        c: &Context<'_>,
        base: Option<&Path>,
        op: &str,
        a: &Value,
        io: &mut impl LocalIo,
    ) -> Local<Answer> {
        self.overlap = None;
        if c.role == Role::User {
            return Err(personal::DENIED);
        }
        if !OPS.contains(&op) || base.is_some() == c.exercise.is_some() {
            return Err(PROFILE);
        }
        io.guard()?;
        if self.preview.as_ref().is_some_and(|p| {
            p.role != c.role || p.generation != c.generation || p.exercise.as_deref() != c.exercise
        }) {
            self.preview = None;
        }
        let selected = if op == "populations.import.preview" {
            let Some(bytes) = io.select()? else {
                return Ok(Answer {
                    value: json!({"cancelled":true}),
                    event: None,
                });
            };
            io.guard()?;
            Some(bytes)
        } else {
            None
        };
        let disk = base.map(storage::Snapshot::open).transpose()?;
        let mut rows = if let Some(disk) = &disk {
            self.exercise = None;
            disk.read()?
        } else {
            self.exercise
                .as_ref()
                .filter(|(id, _)| Some(id.as_str()) == c.exercise)
                .map(|(_, r)| r.clone())
                .unwrap_or_default()
        };
        let mut event = None;
        let value = match op {
            "populations.list" => c.list(&rows, a)?,
            "populations.upsert" => {
                event = Some(c.upsert(&mut rows, a)?);
                json!({"saved":true})
            }
            "populations.delete" => {
                let row = argument(a)?;
                remove(&mut rows, &row)?;
                event = Some(json!({"sourceKey":row.source_key}));
                json!({"deleted":true})
            }
            "populations.export" => io.export(&document::write(&rows)?, rows.len())?,
            "populations.import.preview" => self.preview(c, &rows, &selected.ok_or(BAD)?, io)?,
            "populations.import.commit" => {
                rows = self.commit(c, a, &rows)?;
                event = Some(Value::Null);
                json!({"saved":true,"count":rows.len()})
            }
            _ => return Err(UNAVAILABLE),
        };
        io.guard()?;
        if event.is_some() {
            document::validate(&rows, &mut self.overlap)?;
            document::write(&rows)?;
            if let Some(disk) = disk {
                disk.persist(&rows, || io.guard())?
            } else {
                self.exercise = Some((c.exercise.ok_or(PROFILE)?.to_owned(), rows))
            }
            if op == "populations.import.commit" {
                self.preview = None
            }
        }
        Ok(Answer { value, event })
    }
}
