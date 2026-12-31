//! Targeted reads use the ticket controller one at a time. The queue is
//! committed together with private changes, never with the source grid.
use super::*;
use adapters::reference;
use serde::{Deserialize, Serialize};
use std::collections::VecDeque;
mod batch;
#[cfg(test)]
mod tests;

const MISSING_ROW: &str = "Référence absente de la file.";
const INVALID: &str = "La file d’enrichissement est invalide.";
const BAD_SELECTION: &str = "La sélection de lignes est invalide.";
const WRONG_SCOPE: &str =
    "Les références appartiennent à une autre recherche ou à un contexte non vérifié.";
const BAD_LIMIT: &str = "Valeur numérique hors limites : limit";
const UNAVAILABLE: &str =
    "Cette action exige un relevé GLPI actuel dont la recherche et le contexte sont confirmés.";
const NO_SOURCE: &str = "Chargez un relevé ou la démonstration pour ouvrir cet espace.";
pub(super) const CHANGED: &str = "workplace.enrichment.changed";
pub(super) const PROGRESS: &str = "workplace.enrichment.progress";

#[derive(Serialize, Deserialize, Clone, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Reference {
    id: String,
    url: String,
}
impl Reference {
    fn parse(settings: &Value, raw: &Value) -> Local<Self> {
        let site = reference::installation(raw, settings)?;
        let id =
            glpi_pilot::ticket::normalize_id(raw["id"].as_str().ok_or(INVALID)?).ok_or(INVALID)?;
        let url = format!("{site}front/ticket.form.php?id={id}");
        // No extra query or selector from the local UI becomes a read target.
        let original = url::Url::parse(raw["url"].as_str().ok_or(INVALID)?).map_err(|_| INVALID)?;
        if original.query_pairs().count() != 1 {
            return Err(WRONG_SCOPE);
        }
        Ok(Self { id, url })
    }
    fn key(&self) -> Local<String> {
        let base = self
            .url
            .strip_suffix(&format!("?id={}", self.id))
            .filter(|base| base.ends_with("/front/ticket.form.php"))
            .ok_or(INVALID)?;
        if self.id.parse::<u64>().ok().is_none_or(|n| n == 0) {
            return Err(INVALID);
        }
        Ok(crate::hash(format!("{base}\n{}", self.id)))
    }
    fn record(&self) -> Local<Value> {
        Ok(
            json!({"key":self.key()?,"id":self.id,"url":self.url,"title":format!("Ticket {}",self.id)}),
        )
    }
}
#[derive(Serialize, Deserialize, Clone)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Outcome {
    ticket: Reference,
    state: String,
    read_at: Option<String>,
    observed_status: String,
    sections: usize,
    message: String,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct ReadingQueue {
    label: String,
    limit: usize,
    tickets: Vec<Reference>,
    results: Vec<Outcome>,
}
impl Default for ReadingQueue {
    fn default() -> Self {
        Self {
            label: String::new(),
            limit: 20,
            tickets: vec![],
            results: vec![],
        }
    }
}
fn size(a: &Value, default: usize) -> Local<usize> {
    a.get("limit").map_or(Ok(default), |v| {
        v.as_u64()
            .filter(|n| (1..=100).contains(n))
            .map(|n| n as usize)
            .ok_or(BAD_LIMIT)
    })
}
fn label(a: &Value, default: &str) -> Local<String> {
    Ok(if a["label"].is_null() {
        default
    } else {
        field(a, "label", 1000, "Champ texte invalide : label")?
    }
    .to_owned())
}
pub(in crate::ui::original::records_cache) fn source_key(session: &Value) -> Option<String> {
    let proof = &session["provenance"];
    if proof["searchVerified"] != true {
        return None;
    }
    let key = reference::source_key(&proof["requestedUrl"])?.to_ascii_uppercase();
    Some(
        crate::hash(format!(
            "{key}|{}",
            proof["scopeFingerprint"].as_str().unwrap_or_default()
        ))
        .to_ascii_uppercase(),
    )
}
fn flag(a: &Value, k: &str, err: &'static str) -> Local<bool> {
    a.get(k).map_or(Ok(false), |v| v.as_bool().ok_or(err))
}
pub(super) struct Batch {
    remaining: VecDeque<Reference>,
    attempted: usize,
}
pub(super) enum Action {
    Result(Value),
    Save(Value, Option<Value>),
    Run(Batch),
}
impl ReadingQueue {
    pub(super) fn load(registry: &Value, settings: &Value) -> Local<Self> {
        let Some(raw) = registry.get("enrichment") else {
            return Ok(Self::default());
        };
        if serde_json::to_vec(raw).map_err(|_| INVALID)?.len() > 4 * 1024 * 1024 {
            return Err("La file conservée dépasse 4 Mo.");
        }
        let q: Self = serde_json::from_value(raw.clone()).map_err(|_| INVALID)?;
        if q.tickets.len() > 1000
            || q.results.len() > 1000
            || q.label.encode_utf16().count() > 1000
            || !(1..=100).contains(&q.limit)
        {
            return Err(INVALID);
        }
        let mut keys = BTreeSet::new();
        for row in &q.tickets {
            if !keys.insert(row.key()?) || Self::checked(settings, row)? != *row {
                return Err(INVALID);
            }
        }
        let mut seen = BTreeSet::new();
        for r in &q.results {
            if !matches!(r.state.as_str(), "Lu" | "Échec" | "Non lu")
                || r.message.encode_utf16().count() > 10000
                || r.observed_status.encode_utf16().count() > 1000
                || r.read_at
                    .as_ref()
                    .is_some_and(|s| DateTime::parse_from_rfc3339(s).is_err())
                || !seen.insert(r.ticket.key()?)
                || !q.tickets.contains(&r.ticket)
            {
                return Err("Un résultat de la file est invalide.");
            }
        }
        Ok(q)
    }
    fn checked(settings: &Value, t: &Reference) -> Local<Reference> {
        Reference::parse(settings, &json!(t))
    }
    pub(super) fn save(&self, registry: &mut Value, settings: &Value) -> Local<()> {
        registry["enrichment"] = json!(self);
        Self::load(registry, settings).map(drop)
    }
    pub(super) fn view(&self, revision: u64) -> Local<Value> {
        let mut rows = Vec::new();
        for (i, t) in self.tickets.iter().enumerate() {
            let outcome = self.results.iter().rev().find(|r| &r.ticket == t);
            rows.push(
                json!({"order":i+1,"ticketKey":t.key()?,"id":t.id,"url":t.url,"outcome":outcome}),
            );
        }
        Ok(
            json!({"label":self.label,"limit":self.limit,"total":rows.len(),"revision":revision,"rows":rows}),
        )
    }
    fn prepare(&mut self, work: &Work<'_>, session: &Value, a: &Value) -> Local<Action> {
        if a["revision"] != work.revision {
            return Err("Le relevé a changé. Actualisez cet écran avant de poursuivre.");
        }
        let file = work.file.ok_or(NO_SOURCE)?;
        if !reference::can_write(work, session) {
            return Err(UNAVAILABLE);
        }
        let mut warnings = Vec::new();
        let mut excluded = 0;
        let mut tickets = Vec::new();
        let mut seen = BTreeSet::new();
        let mut push = |r: Reference| -> Local<()> {
            if seen.insert(r.key()?) {
                tickets.push(r)
            }
            Ok(())
        };
        if let Some(refs) = a.get("references") {
            let source = field(a, "sourceKey", 128, "Champ texte invalide : sourceKey")?;
            if source.is_empty() || source_key(session).as_deref() != Some(source) {
                return Err(WRONG_SCOPE);
            }
            let rows = refs.as_array().ok_or(INVALID)?;
            if rows.len() > 1000 {
                return Err("La file accepte au maximum 1 000 références.");
            }
            for v in rows {
                push(Reference::parse(work.settings, v)?)?;
            }
        } else {
            let indices = a["rows"].as_array().ok_or(BAD_SELECTION)?;
            if indices.len() > 1_000_000
                || indices.iter().any(|v| {
                    v.as_u64()
                        .is_none_or(|i| i >= file.table.rows().len() as u64)
                })
            {
                return Err(BAD_SELECTION);
            }
            let mut used = BTreeSet::new();
            for index in indices
                .iter()
                .filter_map(Value::as_u64)
                .filter(|n| used.insert(*n))
                .take(1000)
            {
                match queue::resolve(file, work.settings, index as usize)
                    .and_then(|v| Reference::parse(work.settings, &v))
                {
                    Ok(t) => push(t)?,
                    Err(e) => {
                        excluded += 1;
                        if warnings.len() < 5 {
                            warnings.push(e)
                        }
                    }
                }
            }
            if indices.len() > 1000 {
                warnings.push("Préparation limitée aux 1 000 premières lignes sélectionnées.")
            }
        }
        *self = Self {
            label: label(a, "Lecture ciblée de tickets")?,
            limit: size(a, 20)?,
            tickets,
            results: Vec::new(),
        };
        Ok(Action::Save(
            json!({"queue":self.view(work.revision)?,"excluded":excluded,"warnings":warnings}),
            Some(json!({"total":self.tickets.len()})),
        ))
    }
    fn update(&mut self, a: &Value, rev: u64) -> Local<Action> {
        let label = label(a, &self.label)?;
        let limit = size(a, self.limit)?;
        let priority = field(a, "priorityKey", 64, "Champ texte invalide : priorityKey")?;
        let remove = field(a, "removeKey", 64, "Champ texte invalide : removeKey")?;
        let reset = flag(a, "reset", "Choix invalide : reset")?;
        if reset && !flag(a, "confirmed", "Choix invalide : confirmed")? {
            return Err("Confirmez la réinitialisation des résultats de la file.");
        }
        self.label = label;
        self.limit = limit;
        if !priority.is_empty()
            && let Some(i) = self
                .tickets
                .iter()
                .position(|t| t.key().as_deref() == Ok(priority))
        {
            self.tickets[..=i].rotate_right(1);
        }
        if !remove.is_empty() {
            self.tickets.retain(|t| t.key().as_deref() != Ok(remove));
            self.results
                .retain(|r| r.ticket.key().as_deref() != Ok(remove));
        }
        if reset {
            self.results.clear()
        }
        Ok(Action::Save(self.view(rev)?, None))
    }
    pub(super) fn request(
        &mut self,
        work: &Work<'_>,
        session: &Value,
        op: &str,
        a: &Value,
        doc: &mut Value,
    ) -> Local<Action> {
        if work.role == Role::User {
            return Err(DENIED);
        }
        if let Some(file) = work.file {
            if file.cached {
                return Err(OFFLINE);
            }
            if file.test_mode || file.browser.is_none() {
                return Err(FILE_DETAIL);
            }
        }
        match op {
            "workplace.enrichment.get" => Ok(Action::Result(self.view(work.revision)?)),
            "workplace.enrichment.prepare" => self.prepare(work, session, a),
            "workplace.enrichment.update" => self.update(a, work.revision),
            "workplace.enrichment.open" => {
                let key = field(a, "ticketKey", 64, "Champ texte invalide : ticketKey")?;
                let row = self
                    .tickets
                    .iter()
                    .find(|r| r.key().as_deref() == Ok(key))
                    .ok_or(MISSING_ROW)?
                    .record()?;
                opening::verified(work.settings, &row)?;
                transfers::remember_closed(doc, &row)?;
                Ok(Action::Save(json!({"ticketKey":key}), None))
            }
            "workplace.enrichment.run" => {
                work.file.ok_or(NO_SOURCE)?;
                if !reference::can_write(work, session) {
                    return Err(UNAVAILABLE);
                }
                let pending = self.plan(work.settings)?;
                if pending.remaining.is_empty() {
                    Ok(Action::Result(pending.finish(
                        self,
                        work.revision,
                        false,
                    )?))
                } else {
                    Ok(Action::Run(pending))
                }
            }
            _ => Err(BAD),
        }
    }
}
