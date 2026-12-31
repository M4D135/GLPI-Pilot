// The page passes IDs and expected revisions only. Observations, source,
// destination and the time of generation are supplied by the native host.
use super::*;
use crate::ui::original::demo::diary::live::schedule;
use chrono::{DateTime, FixedOffset};
use std::path::{Path, PathBuf};
mod briefing;
mod html;
#[cfg(test)]
mod tests;

const GONE: &str = "Cette préparation n’existe plus. Actualisez la liste.";
const EXPIRED: &str = "Cet aperçu n’est plus le dernier affiché.";
const SELECT: &str = "Sélectionnez de 1 à 200 préparations à imprimer.";
const STALE_PRINT: &str = "Une fiche a changé ou possède des versions en conflit. Actualisez la sélection avant d’imprimer.";
const TOO_BIG: &str = "Les fiches sont trop volumineuses. Imprimez-les en plusieurs lots.";
const ARCHIVE: &str = "Une source n’est plus vérifiable. Choisissez explicitement l’impression d’archives datées, ou actualisez les données avant le départ.";
const EXTENSION: &str = "Choisissez un fichier HTML pour les fiches.";

pub(in crate::ui::original) struct Desk<'a> {
    pub base: &'a Path,
    pub site: &'a str,
    pub role: Role,
    pub epoch: i64,
    pub source: &'a Value,
    pub last_sync: &'a Value,
    pub zone: &'a str,
    pub now: DateTime<FixedOffset>,
    pub catalogue: &'a Value,
    pub plans: &'a [Value],
}
#[derive(Clone, Default)]
pub(in crate::ui::original) struct Prints {
    pending: Option<briefing::Marker>,
}
struct Selection {
    docs: Vec<Value>,
    excluded: BTreeSet<String>,
}
fn argument_text<'a>(a: &'a Value, k: &str, n: usize, default: &'a str) -> Local<&'a str> {
    match a.get(k) {
        None | Some(Value::Null) => Ok(default),
        Some(value) => value
            .as_str()
            .filter(|s| s.encode_utf16().count() <= n)
            .ok_or(match k {
                "token" => "Champ texte invalide : token",
                "id" => "Champ texte invalide : id",
                "title" => "Champ texte invalide : title",
                "timeZoneId" => "Champ texte invalide : timeZoneId",
                _ => "Champ texte invalide : tourId",
            }),
    }
}
fn archive_note(message: &str, old: &str) -> String {
    let note = format!("ARCHIVE NON VÉRIFIÉE : état actuel inconnu. {message}\n{old}");
    if note.encode_utf16().count() <= 4000 {
        return note;
    }
    let mut buffer = String::new();
    let mut units = 0;
    for c in note.chars() {
        units += c.len_utf16();
        if units > 3999 {
            break;
        }
        buffer.push(c)
    }
    buffer.push('…');
    buffer
}
impl Selection {
    fn read(desk: &Desk<'_>, args: &Value) -> Local<Self> {
        if !argument_text(args, "tourId", 100, "")?.is_empty() {
            // There is no tour provider here. Never infer a partial tour from
            // the selected IDs, even if a page supplies both request forms.
            return Err("La tournée sélectionnée n’existe plus.");
        }
        let selected = list(args, "selections");
        if !(1..=200).contains(&selected.len()) {
            return Err(SELECT);
        }
        let mut docs = Vec::new();
        let mut seen = BTreeSet::new();
        let mut excluded = BTreeSet::new();
        let mut bytes = 0usize;
        for entry in selected {
            let id = argument_text(entry, "id", 32, "")?;
            if !seen.insert(id) {
                return Err("Une fiche est sélectionnée plusieurs fois.");
            }
            let row = desk
                .plans
                .iter()
                .find(|r| s(r, "id") == id && r["deleted"] != true)
                .ok_or(GONE)?;
            if row["revision"] != store::expected(entry)? || row["conflicts"] != 0 {
                return Err(STALE_PRINT);
            }
            let doc = &row["document"];
            if !team::identifier(id) || doc["plan"]["id"] != id {
                return Err(GONE);
            }
            bytes = bytes
                .checked_add(team::wire(doc, false)?.len())
                .ok_or(TOO_BIG)?;
            if bytes > 12 * 1024 * 1024 {
                return Err(TOO_BIG);
            }
            let mut projected = doc.clone();
            if row["verified"] != true {
                match args.get("archive") {
                    Some(Value::Bool(true)) => {}
                    None | Some(Value::Bool(false)) => return Err(ARCHIVE),
                    _ => return Err("Choix invalide : archive"),
                }
                excluded.insert(id.to_owned());
                let note =
                    archive_note(s(row, "message"), s(&projected["plan"], "preparationNote"));
                projected["plan"]["preparationNote"] = json!(note);
            }
            docs.push(projected);
        }
        Ok(Self { docs, excluded })
    }
}
impl Prints {
    pub(in crate::ui::original) fn request(
        &mut self,
        desk: &Desk<'_>,
        op: &str,
        args: &Value,
        choose: impl FnOnce() -> Local<Option<PathBuf>>,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        if desk.role == Role::User {
            self.pending = None;
            return Err(personal::DENIED);
        }
        guard()?;
        if desk.site.trim().is_empty() {
            return Err(EXPIRED);
        }
        if self.pending.as_ref().is_some_and(|p| !p.belongs(desk)) {
            self.pending = None;
        }
        if op == "field.printed" {
            let token = argument_text(args, "token", 32, "")?;
            let marker = self
                .pending
                .as_ref()
                .filter(|m| m.token == token)
                .ok_or(EXPIRED)?;
            let saved = marker.save(desk, "Impression demandée", &guard)?;
            return Ok(json!({"saved":saved}));
        }
        if !matches!(op, "field.report" | "field.export") {
            return Err(INVALID);
        }
        let sheets = Selection::read(desk, args)?;
        let output = html::render(desk, &sheets, args)?;
        let marker = briefing::Marker::new(desk, &sheets.docs)?;
        guard()?;
        if op == "field.report" {
            let (changes, previous) = marker.changes()?;
            guard()?;
            let result = json!({"html":output,"token":marker.token,"changes":changes,"previous":previous,"source":desk.source,"lastSync":desk.last_sync});
            self.pending = Some(marker);
            return Ok(result);
        }
        let Some(path) = choose()? else {
            return Ok(json!({"cancelled":true}));
        };
        guard()?;
        if !path
            .extension()
            .is_some_and(|s| s.eq_ignore_ascii_case("html"))
        {
            return Err(EXTENSION);
        }
        crate::ui::metrics::file_path(path.to_str().ok_or(EXTENSION)?, "html")?;
        if path.try_exists().map_err(|_| team::IO)? {
            return Err("Choisissez un nouveau fichier HTML pour conserver le fichier existant.");
        }
        // A profile change after the picker must invalidate the temporary file
        // as well. Never replace an existing target, even on a name race.
        team::write_checked(&path, output.as_bytes(), false, &guard)?;
        let saved = marker.save(desk, "Fiches exportées", &guard)?;
        Ok(json!({"cancelled":false,"path":path,"baselineSaved":saved}))
    }
}
