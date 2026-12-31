//! Technical evidence from a complete, authorized GLPI timeline. A confirmation
//! in a second event stays separate from the intervention and its citation.

use crate::permissions::Role;
use chrono::{NaiveDate, NaiveDateTime};
use serde::{Deserialize, Serialize};
use unicode_normalization::UnicodeNormalization;

macro_rules! patterns {
    ($($name:ident = $pattern:literal;)+) => {
        $(static $name: std::sync::LazyLock<regex::Regex> = std::sync::LazyLock::new(||
            regex::Regex::new($pattern).expect(stringify!($name)) );)+
    };
}

mod closure;
/// Keep administrative closing messages out of technical solution evidence.
pub fn administrative_closure(body: &str) -> bool {
    closure::only(body)
}
mod proof;
mod quote;

const EVIDENCE_CHARACTERS: usize = 800;
const ATTACHMENTS: &str = "Les pièces jointes sont référencées ; leur contenu binaire n’est pas téléchargé automatiquement.";

patterns! {
    MARKS = r"\p{Mn}";
    SIGNS = r"[^\p{L}\p{Nd}]+";
}

fn normalize(text: &str) -> String {
    let decomposed: String = text.nfd().collect();
    MARKS.replace_all(&decomposed, "").trim().to_lowercase()
}

fn dashboard(text: &str) -> String {
    SIGNS.replace_all(&normalize(text), " ").trim().to_owned()
}

/// The subset of TicketLibraryDocument consumed by the follow-up fallback.
/// Only pass an intact timeline from the current authorized source. A saved
/// document must first pass the caller's archive hash and freshness checks.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Ticket {
    seed: Seed,
    detail_complete: bool,
    conflicts: u32,
    detail: Option<Detail>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Seed {
    status_code: Option<u8>,
}

#[derive(Deserialize)]
struct Detail {
    tabs: Vec<Tab>,
    warnings: Vec<String>,
    sections: Vec<Section>,
}

#[derive(Deserialize)]
struct Tab {
    loaded: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Section {
    name: String,
    tab_key: String,
    kind: String,
    data: Table,
}

#[derive(Deserialize)]
struct Table {
    headers: Vec<String>,
    rows: Vec<Vec<String>>,
    complete: bool,
    warnings: Vec<String>,
}

#[derive(Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Passage {
    pub event: String,
    pub date: String,
    pub text: String,
    pub section: String,
    pub section_key: String,
    pub row: usize,
}

#[derive(Debug, PartialEq, Eq, Serialize)]
pub struct Intervention {
    pub action: Passage,
    /// False means the action is only a lead. Never index it as a solution.
    pub confirmed: bool,
    /// None for a result stated in the same event, or for an unconfirmed lead.
    pub confirmation: Option<Passage>,
}

pub fn parse_date(raw: &str) -> Option<NaiveDateTime> {
    let raw = raw.trim();
    for format in [
        "%Y-%m-%d %H:%M:%S%.f",
        "%Y-%m-%dT%H:%M:%S%.f",
        "%Y-%m-%d %H:%M",
        "%Y-%m-%dT%H:%M",
        "%d/%m/%Y %H:%M:%S",
        "%d/%m/%Y %H:%M",
        "%d-%m-%Y %H:%M:%S",
        "%d-%m-%Y %H:%M",
        "%d.%m.%Y %H:%M:%S",
        "%d.%m.%Y %H:%M",
    ] {
        if let Ok(date) = NaiveDateTime::parse_from_str(raw, format) {
            return Some(date);
        }
    }
    ["%Y-%m-%d", "%d/%m/%Y", "%d-%m-%Y", "%d.%m.%Y"]
        .iter()
        .find_map(|f| NaiveDate::parse_from_str(raw, f).ok())?
        .and_hms_opt(0, 0, 0)
}

fn native(headers: &[String]) -> bool {
    headers.len() >= 6
        && headers[0] == "Type"
        && headers[3] == "Contenu"
        && headers[4] == "Informations"
        && headers[5] == "Visibilité"
        && !headers[6..]
            .iter()
            .any(|s| s.to_lowercase() == "visibilité")
}

fn shared(row: &[String], info: &str) -> bool {
    matches!(row[0].as_str(), "Suivi" | "Tâche")
        && row
            .get(5)
            .is_some_and(|s| matches!(s.as_str(), "" | "Publique"))
        && !info.split(['\n', '\r']).any(|s| {
            matches!(
                dashboard(s).as_str(),
                "prive" | "privee" | "private" | "internal"
            )
        })
        && !row[3].is_empty()
        && row[3].encode_utf16().take(EVIDENCE_CHARACTERS + 1).count() <= EVIDENCE_CHARACTERS
}

struct Event<'a> {
    section: &'a Section,
    row: usize,
    date: Option<NaiveDateTime>,
    disputed: bool,
    chronological: bool,
    body: Option<&'a str>,
}

impl Event<'_> {
    fn passage(&self) -> Option<Passage> {
        let row = &self.section.data.rows[self.row];
        Some(Passage {
            event: row[0].clone(),
            date: row[1].clone(),
            text: quote::calm(self.body?)?,
            section: self.section.name.clone(),
            section_key: self.section.tab_key.clone(),
            row: self.row,
        })
    }
}

fn events(ticket: &Ticket) -> Option<Vec<Event<'_>>> {
    if !matches!(ticket.seed.status_code, Some(5 | 6))
        || !ticket.detail_complete
        || ticket.conflicts != 0
    {
        return None;
    }
    let detail = ticket.detail.as_ref()?;
    if detail.tabs.iter().any(|t| !t.loaded) || detail.warnings.iter().any(|w| w != ATTACHMENTS) {
        return None;
    }
    let mut keys = std::collections::HashSet::new();
    let mut events = Vec::new();
    for section in detail.sections.iter().filter(|s| s.kind == "timeline") {
        let table = &section.data;
        if !table.complete
            || !table.warnings.is_empty()
            || !keys.insert((&section.name, &section.tab_key))
        {
            return None;
        }
        let native = native(&table.headers);
        for (index, row) in table.rows.iter().enumerate() {
            if row.len() < 4 {
                return None;
            }
            let kind = row[0].as_str();
            let info = row.get(4).map_or("", String::as_str);
            let disputed = proof::disputed(kind, &row[3], info);
            let administrative = kind == "Solution" && closure::only(&row[3]);
            let chronological = !administrative
                && matches!(
                    kind,
                    "Tâche" | "Suivi" | "Solution" | "Validation" | "Événement"
                );
            // Even a private event can interrupt a pair or dispute a result.
            // Its body is never a candidate for either passage.
            let body = (native && shared(row, info) && !disputed && !closure::only(&row[3]))
                .then_some(row[3].as_str());
            events.push(Event {
                section,
                row: index,
                date: parse_date(&row[1]),
                disputed,
                chronological,
                body,
            });
        }
    }
    Some(events)
}

fn pairs(events: &[Event<'_>]) -> Vec<Option<usize>> {
    let mut linked = vec![None; events.len()];
    let mut ordered = Vec::new();
    for (i, e) in events.iter().enumerate().filter(|(_, e)| e.chronological) {
        let Some(date) = e.date else { return linked };
        ordered.push((date, i));
    }
    ordered.sort_unstable();
    for (i, pair) in ordered.windows(2).enumerate() {
        let (before, left) = pair[0];
        let (after, right) = pair[1];
        if before == after
            || i > 0 && ordered[i - 1].0 == before
            || ordered.get(i + 2).is_some_and(|v| v.0 == after)
        {
            continue;
        }
        if let (Some(action), Some(outcome)) = (events[left].body, events[right].body)
            && proof::confirms(action, outcome)
        {
            linked[left] = Some(right);
        }
    }
    linked
}

/// Locations only. The caller must still check the immutable revision, full
/// citation body and audience. No footer, author or private message leaves here.
pub fn confirmed_locations(ticket: &Ticket, role: Role) -> Vec<(String, String, usize)> {
    if role == Role::User {
        return vec![];
    }
    let Some(events) = events(ticket) else {
        return vec![];
    };
    let mut limit = None;
    for event in events.iter().filter(|e| e.disputed) {
        let Some(at) = event.date else { return vec![] };
        limit = limit.max(Some(at));
    }
    let linked = pairs(&events);
    events
        .iter()
        .enumerate()
        .filter_map(|(i, e)| {
            if limit.is_some() && e.date <= limit {
                return None;
            }
            (linked[i].is_some() || proof::confirmed(e.body?))
                .then(|| (e.section.name.clone(), e.section.tab_key.clone(), e.row))
        })
        .collect()
}

/// Follow-up or task for a technician after the host has looked for a documented
/// GLPI Solution. Resolve the audience from host state, never from the ticket.
/// Nothing here grants access to the source, browser, or archive.
pub fn intervention(ticket: &Ticket, role: Role, mode: &str) -> Option<Intervention> {
    if role.published_only(mode) {
        return None;
    }
    let events = events(ticket)?;
    let mut disputed = None;
    for event in events.iter().filter(|e| e.disputed) {
        disputed = disputed.max(Some(event.date?));
    }
    let linked = pairs(&events);
    let mut best = None;
    for (i, event) in events.iter().enumerate() {
        let Some(body) = event.body else { continue };
        if disputed.is_some() && event.date <= disputed {
            continue;
        }
        let same_row = proof::confirmed(body);
        let next = if same_row { None } else { linked[i] };
        let confirmed = same_row || next.is_some();
        if !confirmed && (disputed.is_some() || !proof::completed(body)) {
            continue;
        }
        let rank = (confirmed, next.map_or(event.date, |id| events[id].date));
        if best.is_none_or(|(current, _, _)| rank > current) {
            best = Some((rank, i, next));
        }
    }
    let ((confirmed, _), index, next) = best?;
    let confirmation = match next {
        Some(i) => Some(events[i].passage()?),
        None => None,
    };
    Some(Intervention {
        action: events[index].passage()?,
        confirmed,
        confirmation,
    })
}

#[cfg(test)]
mod tests;
