//! Explicit archive receipts for the original UI and the private ticket view.
//! The caller supplies a revision and a selection, never a path for storage.
use super::*;
use glpi_pilot::ticket::normalize_id;
use std::collections::HashMap;
pub(super) mod comparison;
mod reopen;
mod storage;
pub(super) use storage::{Book, Payload};
#[cfg(test)]
mod tests;

type Stamp = DateTime<FixedOffset>;
const BROKEN: &str = "Le contenu du relevé conservé est invalide.";
const TOO_LARGE: &str = "Le relevé est trop volumineux pour l’historique chiffré.";
const SCOPE: &str =
    "Cette action exige un relevé GLPI actuel dont la recherche et le contexte sont confirmés.";
fn size(args: &Value, k: &str, default: u64, min: u64, max: u64) -> Local<u64> {
    args.get(k).map_or(Ok(default), |v| {
        v.as_u64()
            .filter(|n| (min..=max).contains(n))
            .ok_or(if k == "offset" {
                "Valeur numérique hors limites : offset"
            } else {
                "Valeur numérique hors limites : limit"
            })
    })
}
fn retention(settings: &Value) -> Value {
    let mut defaults = json!({"enabled":true,"restoreLastOnStartup":false,"retentionDays":180,"maximumSnapshots":500,"storageBudgetMb":1024});
    if let Some(fields) = defaults.as_object_mut() {
        for (k, v) in fields.iter_mut() {
            if let Some(choice) = settings["history"].get(k) {
                *v = choice.clone()
            }
        }
    }
    defaults
}
fn ids(rows: &[Vec<String>], cols: &BTreeMap<&str, usize>) -> Option<HashMap<String, usize>> {
    let col = *cols.get("id")?;
    let mut index = HashMap::new();
    for (i, row) in rows.iter().enumerate() {
        if index.insert(normalize_id(row.get(col)?)?, i).is_some() {
            return None;
        }
    }
    Some(index)
}
fn schema(headers: &[String]) -> String {
    use std::fmt::Write;
    let mut json = String::from("[");
    for (i, value) in headers.iter().enumerate() {
        if i > 0 {
            json.push(',')
        }
        json.push('"');
        for unit in value.encode_utf16() {
            match unit {
                8 => json.push_str("\\b"),
                9 => json.push_str("\\t"),
                10 => json.push_str("\\n"),
                12 => json.push_str("\\f"),
                13 => json.push_str("\\r"),
                92 => json.push_str("\\\\"),
                34 | 38 | 39 | 43 | 60 | 62 | 96 | 0..=7 | 11 | 14..=31 | 127..=65535 => {
                    let _ = write!(json, "\\u{unit:04X}");
                }
                _ => json.push(unit as u8 as char),
            }
        }
        json.push('"');
    }
    json.push(']');
    crate::hash(json).to_ascii_uppercase()
}
fn snapshot(work: &Work<'_>, session: &Value, home: &str) -> Local<Value> {
    let file = work
        .file
        .ok_or("Chargez un relevé ou la démonstration pour ouvrir cet espace.")?;
    if !adapters::reference::can_write(work, session)
        || file.browser.as_deref().map(|s| s.trim_end_matches('/'))
            != Some(home.trim_end_matches('/'))
    {
        return Err(SCOPE);
    }
    let key = enrichment::source_key(session).ok_or(SCOPE)?;
    let proof = &session["provenance"];
    let at = file.workload_date();
    DateTime::parse_from_rfc3339(at).map_err(|_| BROKEN)?;
    let rows = file.table.rows();
    let headers = &file.table.headers;
    let cols = file.mapping.indices(headers);
    let reliable = ids(rows, &cols).is_some();
    let total = &session["expectedTotal"];
    let complete = session["complete"] == true && (total.is_null() || *total == rows.len());
    let run = proof["runId"]
        .as_str()
        .filter(|s| !s.is_empty() && s.len() <= 128)
        .map(String::from)
        .unwrap_or_else(|| crate::hash(format!("{key}|{at}"))[..32].to_owned());
    let mapping = file.mapping.interpretation();
    let rules = crate::hash(json!([mapping, file.settings(work.settings)["cities"]]).to_string())
        .to_ascii_uppercase();
    let label = proof["requestedUrl"]
        .as_str()
        .unwrap_or(home)
        .split(['?', '#'])
        .next()
        .ok_or(SCOPE)?;
    if !label
        .strip_prefix(home)
        .is_some_and(|tail| tail.is_empty() || tail.starts_with('/'))
    {
        return Err(SCOPE);
    }
    Ok(
        json!({"runId":run,"capturedAt":at,"sourceLabel":label,"sourceKey":key,"rows":rows.len(),"columns":headers.len(),
        "expectedTotal":total,"complete":complete,"searchVerified":true,"scopeVerified":true,"identityReliable":reliable,"protected":false,
        "state":if reliable&&complete{"Comparable"}else{"À vérifier"},"method":proof["method"].as_str().unwrap_or("unknown"),
        "applicationVersion":env!("CARGO_PKG_VERSION"),"schemaFingerprint":schema(headers),"rulesFingerprint":rules}),
    )
}
impl Book<'_> {
    fn page(&self, settings: &Value, session: &Value, a: &Value) -> Local<Value> {
        let key = field(a, "sourceKey", 200, "Champ texte invalide : sourceKey")?;
        let offset = size(a, "offset", 0, 0, i32::MAX as u64)? as usize;
        let limit = size(a, "limit", 100, 1, 200)? as usize;
        let mut sources = vec![];
        let mut counts = HashMap::new();
        let mut rows = vec![];
        let mut total = 0;
        for meta in self.list() {
            let source = meta["sourceKey"].as_str().ok_or(BROKEN)?;
            let n = counts.entry(source).or_insert(0);
            if *n == 0 && sources.len() < 500 {
                sources.push((source, meta["sourceLabel"].as_str().ok_or(BROKEN)?))
            }
            *n += 1;
            if !key.is_empty() && key != source {
                continue;
            }
            if total >= offset && rows.len() < limit {
                rows.push(meta)
            }
            total += 1;
        }
        let sources:Vec<_>=sources.into_iter().map(|(key,label)|json!({"key":key,"label":format!("{label} · {} relevés",counts[key])})).collect();
        Ok(
            json!({"rows":rows,"sources":sources,"total":total,"limit":limit,"offset":offset,
            "currentSourceKey":session["archive"].as_str().map(String::from).or_else(||enrichment::source_key(session)).unwrap_or_default(),"retention":retention(settings)}),
        )
    }
    fn ticket_observations(&self, a: &Value) -> Local<Value> {
        let source = field(a, "sourceKey", 200, "Champ texte invalide : sourceKey")?;
        let raw = field(a, "ticketId", 64, "Champ texte invalide : ticketId")?;
        let limit = size(a, "limit", 500, 1, 500)? as usize;
        if source.trim().is_empty() {
            return Err("Choisissez une source GLPI dont le contexte a été confirmé.");
        }
        let id = adapters::reference::id(raw)?;
        let mut seen = vec![];
        for meta in self.list().filter(|m| m["sourceKey"] == source).take(limit) {
            if meta["identityReliable"] != true {
                continue;
            }
            let saved = self.read(meta)?;
            let map = demo::correspondance::State::restored(&saved.mapping)?;
            let cols = map.indices(&saved.headers);
            let Some(row) = ids(&saved.rows, &cols)
                .and_then(|index| index.get(&id).copied())
                .and_then(|i| saved.rows.get(i))
            else {
                continue;
            };
            let cell = |k: &str| {
                cols.get(k)
                    .and_then(|&i| row.get(i))
                    .map_or("", String::as_str)
            };
            seen.push(json!({"snapshotId":meta["id"],"capturedAt":meta["capturedAt"],"ticketId":id,"status":cell("status"),
                "assignee":cell("assignee"),"comparable":meta["state"]=="Comparable"}));
        }
        seen.sort_by_key(|row| instant(&row["capturedAt"]));
        Ok(Value::Array(seen))
    }
    pub(super) fn request(
        &mut self,
        work: &Work<'_>,
        session: &Value,
        op: &str,
        a: &Value,
        generate: impl FnOnce() -> Local<String>,
    ) -> Local<Value> {
        if work.role == Role::User {
            return Err(DENIED);
        }
        match op {
            "history.list" => self.page(work.settings, session, a),
            "history.ticket" => self.ticket_observations(a),
            "history.protect" => {
                let id = field(a, "id", 96, "Champ texte invalide : id")?;
                let value = a
                    .get("protect")
                    .map_or(Ok(false), |v| v.as_bool().ok_or("Choix invalide : protect"))?;
                self.protect(id, value)?;
                Ok(json!({"saved":true}))
            }
            "history.archive" => {
                if a["revision"] != work.revision {
                    return Err("Le relevé a changé. Rechargez la vue avant de poursuivre.");
                }
                let meta = snapshot(work, session, &archives::site(work.settings)?)?;
                self.save(
                    meta,
                    work.file.ok_or(BROKEN)?,
                    &retention(work.settings),
                    work.now,
                    generate,
                )
            }
            _ => Err(BAD),
        }
    }
}
