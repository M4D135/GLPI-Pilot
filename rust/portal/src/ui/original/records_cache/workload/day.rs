//! Personal rows from the active release's verified catalog and a private,
//! host-owned workplace. This module never opens an external ticket or file.
use super::*;
use chrono::{DateTime, FixedOffset, TimeZone, Timelike};
use glpi_pilot::copies::lists::mapping;
use std::cmp::Reverse;

mod briefing;
mod get;
mod handover;
#[cfg(test)]
mod session;

const INVALID: &str = "La structure ou les limites de l’espace personnel ne sont pas reconnues.";
const MISSING: &str = "Ticket absent de la relève.";
const LIMIT: &str = "L’espace personnel contient déjà 500 tickets conservés. Retirez un dossier avant d’en ajouter un.";
const WAIT: &str = "Attente inconnue.";
type Instant = DateTime<FixedOffset>;

/// The host supplies only verified, same-installation snapshots. The previous
/// session remains frozen even after the first briefing of this session.
pub(in crate::ui::original) struct Input<'a> {
    pub now: Instant,
    pub previous: &'a Value,
    pub scope: &'a str,
    pub tours: &'a [Value],
    pub actions: &'a Value,
}

fn text<'a>(v: &'a Value, k: &str) -> &'a str {
    v[k].as_str().unwrap_or_default()
}
fn list<'a>(v: &'a Value, k: &str) -> &'a [Value] {
    v[k].as_array().map_or(&[], Vec::as_slice)
}
fn timestamp(raw: &str) -> Option<Instant> {
    DateTime::parse_from_rfc3339(raw).ok()
}
fn ticks(t: Instant) -> i64 {
    t.timestamp() * 10_000_000 + i64::from(t.timestamp_subsec_nanos() / 100)
}

// WorkDay carries raw due dates as .NET round-trip strings. The handover
// serializes a timestamp instead and suppresses trailing fractional zeros.
fn wall_stamp(t: NaiveDateTime, full: bool) -> String {
    let fraction = format!(".{:07}", t.nanosecond() / 100);
    let decimal = if full {
        fraction.as_str()
    } else {
        fraction.trim_end_matches('0').trim_end_matches('.')
    };
    format!("{}{}", t.format("%Y-%m-%dT%H:%M:%S"), decimal)
}

fn stamp(t: Instant, full: bool) -> String {
    format!("{}{}", wall_stamp(t.naive_local(), full), t.format("%:z"))
}

fn priority(raw: &str) -> Option<i32> {
    Some(match mapping::norm(raw).as_str() {
        "1" | "tres basse" | "very low" => 1,
        "2" | "basse" | "low" => 2,
        "3" | "moyenne" | "medium" => 3,
        "4" | "haute" | "high" => 4,
        "5" | "tres haute" | "very high" => 5,
        "6" | "majeure" | "major" => 6,
        _ => return None,
    })
}

#[derive(Default)]
struct Row {
    key: String,
    id: String,
    url: String,
    title: String,
    index: Option<usize>,
    stored: Option<usize>,
    status: String,
    city: String,
    due: String,
    active: Option<bool>,
    mine: bool,
    priority: Option<i32>,
}

impl Row {
    fn saved<'a>(&self, doc: &'a Value) -> &'a Value {
        self.stored.map_or(&Value::Null, |i| &doc["tickets"][i])
    }
}

struct Projection {
    rows: Vec<Row>,
    identity: String,
    name: String,
    extracted: Option<Instant>,
    complete: bool,
}
impl Projection {
    fn build(ctx: &Context<'_>, doc: &Value) -> Local<Self> {
        let tickets = list(doc, "tickets");
        if tickets.len() > 500 {
            return Err(INVALID);
        }
        let mut saved = BTreeMap::new();
        for (i, p) in tickets.iter().enumerate() {
            if saved.insert(text(p, "key"), i).is_some() {
                return Err(INVALID);
            }
        }
        let identity = key(ctx.identity);
        let mut name = String::new();
        let mut rows = Vec::new();
        let mut extracted = None;
        let mut counts = BTreeMap::new();
        if let Some(data) = ctx.data {
            let at = timestamp(ctx.extracted_at).ok_or(ERR_BAD_FILE)?;
            extracted = Some(at);
            let activity = Activity::read(data);
            let personal = activity.people.get(&identity);
            if let Some(person) = personal {
                name.clone_from(&person.name)
            }
            // Local IDs cannot resurrect a binding lost through a profile
            // change, an import, or a duplicate in the verified catalog.
            if !data.cached && !data.test && data.demo.is_none() {
                for entry in ctx.catalog.iter().filter(|v| !text(v, "url").is_empty()) {
                    let k = text(entry, "key");
                    let i = entry["rowIndex"]
                        .as_u64()
                        .and_then(|n| usize::try_from(n).ok())
                        .filter(|&n| n < data.table.rows().len())
                        .ok_or(REV)?;
                    let mine = personal.is_some_and(|p| p.rows[0].binary_search(&i).is_ok());
                    let stored = saved.remove(k);
                    if !mine && stored.is_none() {
                        continue;
                    }
                    let title = stored.map_or_else(
                        || {
                            let clean = data
                                .cell(i, 1)
                                .chars()
                                .map(|c| if c.is_control() { ' ' } else { c })
                                .collect::<String>();
                            String::from_utf16_lossy(
                                &clean.encode_utf16().take(2000).collect::<Vec<_>>(),
                            )
                            .trim()
                            .to_owned()
                        },
                        |pos| text(&tickets[pos], "title").to_owned(),
                    );
                    let status = data.cell(i, 2).trim();
                    let code = crate::signals::status(status);
                    let raw = data.cell(i, 21).trim();
                    let due = data
                        .mapping
                        .and_then(|m| m.date_at(m.normalize("due", raw), *at.offset()))
                        .and_then(|v| at.offset().from_local_datetime(&v).single())
                        .map_or_else(|| raw.to_owned(), |v| stamp(v, true));
                    rows.push(Row {
                        key: k.to_owned(),
                        id: text(entry, "id").to_owned(),
                        url: text(entry, "url").to_owned(),
                        title,
                        index: Some(i),
                        stored,
                        status: status.to_owned(),
                        city: text(entry, "location").to_owned(),
                        due,
                        active: (code != 0).then_some((1..=4).contains(&code)),
                        mine,
                        priority: priority(data.cell(i, 5)),
                    });
                }
                if !saved.is_empty() && ctx.catalog.iter().any(|v| !text(v, "url").is_empty()) {
                    for i in 0..data.table.rows().len() {
                        if let Some(id) = glpi_pilot::ticket::normalize_id(data.cell(i, 0)) {
                            *counts.entry(id).or_insert(0usize) += 1;
                        }
                    }
                }
            }
        }
        for (i, p) in tickets.iter().enumerate() {
            let k = text(p, "key");
            if !saved.contains_key(k) {
                continue;
            }
            let status = if counts.get(text(p, "id")).is_some_and(|&n| n > 1) {
                "Identité ambiguë dans le relevé"
            } else {
                "État non vérifié"
            };
            rows.push(Row {
                key: k.to_owned(),
                id: text(p, "id").to_owned(),
                title: text(p, "title").to_owned(),
                status: status.to_owned(),
                stored: Some(i),
                ..Row::default()
            });
        }
        Ok(Self {
            rows,
            identity,
            name,
            extracted,
            complete: ctx.data.is_some_and(|d| d.complete),
        })
    }
}

// Correction may remember an active, previously unsaved ticket. At capacity
// only an unopened disposable dossier can be replaced, as in WorkplaceStore.
fn correct(doc: &mut Value, row: &Row, value: &str, now: Instant) -> Local<Value> {
    let victim = if row.stored.is_none() && list(doc, "tickets").len() == 500 {
        let open = list(doc, "openTicketKeys");
        Some(
            list(doc, "tickets")
                .iter()
                .enumerate()
                .filter(|(_, t)| {
                    t["pinned"] != true
                        && t["offline"] != true
                        && t["queueOrder"].is_null()
                        && text(t, "notes").is_empty()
                        && list(t, "checklist").is_empty()
                        && text(t, "waitingFor").is_empty()
                        && text(t, "followupDraft").is_empty()
                        && t["reminderAt"].is_null()
                        && !open.contains(&t["key"])
                })
                .min_by_key(|(_, t)| timestamp(text(t, "lastOpenedAt")))
                .map(|(i, _)| i)
                .ok_or(LIMIT)?,
        )
    } else {
        None
    };
    let tickets = doc["tickets"].as_array_mut().ok_or(INVALID)?;
    let ticket = if let Some(i) = row.stored {
        tickets.get_mut(i).ok_or(INVALID)?
    } else {
        let new_ticket = super::super::personal::ticket(
            &json!({"key":row.key,"id":row.id,"url":row.url,"title":row.title}),
        );
        if let Some(i) = victim {
            tickets.remove(i);
        }
        tickets.push(new_ticket);
        tickets.last_mut().ok_or(INVALID)?
    };
    ticket["waitingFor"] = json!(value);
    ticket["waitingCorrectedAt"] = if value.is_empty() {
        Value::Null
    } else {
        json!(stamp(now, false))
    };
    Ok(json!({"saved":true}))
}

/// Return the same active, unambiguous rows used by the handover below.
/// The library worker never receives personal notes or unbound tickets.
pub(in crate::ui::original) fn candidates(ctx: &Context<'_>, doc: &Value) -> Local<Vec<Value>> {
    if ctx.historical
        || ctx
            .data
            .is_none_or(|d| d.cached || d.test || d.demo.is_some())
    {
        return Ok(vec![]);
    }
    Ok(Projection::build(ctx, doc)?
        .rows
        .into_iter()
        .filter(|r| r.index.is_some() && r.active == Some(true) && !r.url.is_empty())
        .map(|r| json!({"key":r.key,"id":r.id,"url":r.url}))
        .collect())
}
pub(in crate::ui::original) fn request(
    ctx: &Context<'_>,
    role: Role,
    op: &str,
    a: &Value,
    doc: &mut Value,
    input: &Input<'_>,
) -> Local<Value> {
    demo::tableaux::check_access(role, op)?;
    match op {
        "workplace.day.get" => {
            let view = Projection::build(ctx, doc)?;
            get::view(ctx, a, doc, input, &view)
        }
        "workplace.day.handover" => {
            if a["revision"] != ctx.revision {
                return Err(REV);
            }
            let data = ctx.data.ok_or(NONE)?;
            let hours = match a.get("hours") {
                None => 12,
                Some(v) => v
                    .as_i64()
                    .filter(|h| (1..=72).contains(h))
                    .ok_or("Valeur numérique hors limites : hours")?,
            };
            let mut view = Projection::build(ctx, doc)?;
            view.rows
                .retain(|row| row.index.is_some() && row.active == Some(true));
            if a.get("waitingFor").is_some() {
                let who = field(a, "waitingFor", 20, "Champ texte invalide : waitingFor")?;
                if !matches!(who, "" | "unknown" | "requester" | "supplier" | "team") {
                    return Err(WAIT);
                }
                let key = field(a, "ticketKey", 2048, "Champ texte invalide : ticketKey")?;
                let row = view.rows.iter().find(|r| r.key == key).ok_or(MISSING)?;
                return correct(doc, row, who, input.now);
            }
            handover::read(ctx, data, &view, doc, input, hours)
        }
        _ => Err(NONE),
    }
}
