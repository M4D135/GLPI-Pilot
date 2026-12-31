//! Live calendar.item for the original interface. The argument selects an ID,
//! never a directory, installation, payload, revision, or conflicting proposal.
//! Only known 6.4 fields may leave the local registry for the WebView.
use crate::{
    browser::Original,
    policy,
    team::{self, Cache},
    ui::{
        PROFILE,
        original::{Host, Local, archives, records_cache::people::active_store},
        work,
    },
};
use chrono::{DateTime, NaiveTime, TimeDelta};
use glpi_pilot::{
    calendar::{self, Recurrence},
    permissions::Role,
};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(in crate::ui::original) mod schedule;
const MISSING: &str = "Cette intervention n’existe plus dans le planning. Actualisez la vue.";
const INVALID: &str = "Intervention illisible.";
const CHANGED: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const FIELD: &str = "Champ texte invalide : id";

impl Host {
    pub(in crate::ui::original) fn calendar_item(
        &self,
        web: &Original,
        args: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        let valid = || {
            if role == Role::User
                || policy::generation() != epoch
                || policy::blocked()
                || policy::profile() != profile
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        valid()?;
        let id = requested_id(role, args)?;
        // An imported exercise must never see real appointments, even by exact ID.
        if self.demo.is_some() || self.records_cache.testing() {
            return Err(MISSING);
        }
        let base = work::local(self.check)?;
        let _guard = team::exclusive(&base.join("source-bibliotheque.lock"))?;
        if archives::read(&base)? != self.archives.source {
            return Err(CHANGED);
        }
        let store = active_store(&self.settings.value, self.check, role)?;
        let (cache, _) = store.agenda_snapshot(role)?;
        let reply = lookup(&cache, id);
        valid()?;
        reply
    }
}

fn requested_id(role: Role, args: &Value) -> Local<&str> {
    if role == Role::User {
        return Err(PROFILE);
    }
    let id = match &args["id"] {
        Value::Null => "",
        Value::String(s) if s.encode_utf16().count() <= 32 => s,
        _ => return Err(FIELD),
    };
    if !team::identifier(id) {
        return Err(MISSING);
    }
    Ok(id)
}

fn lookup(cache: &Cache, id: &str) -> Local<Value> {
    let pending = cache.pending.get(id);
    // In particular a pending deletion hides its still-published predecessor.
    let item = pending
        .map(|p| &p.item)
        .or_else(|| cache.items.get(id))
        .filter(|item| item.id == id && item.kind == "calendar-intervention" && !item.deleted)
        .ok_or(MISSING)?;
    item.validate()?;
    // Item keeps its private envelope fields behind its wire format. Do not
    // return this envelope (body, assignee, internal keys, mutation metadata).
    let mut envelope = serde_json::to_value(item).map_err(|_| INVALID)?;
    let revision = item.agenda_revision(pending.is_some())?;
    let mut visit: Intervention =
        serde_json::from_value(envelope["payload"].take()).map_err(|_| INVALID)?;
    visit.revision = revision;
    if visit.id != id || !visit.valid(false) {
        return Err(INVALID);
    }
    Ok(json!({
        "intervention":visit, "revision":revision, "pending":pending.is_some(),
        "conflicts":cache.calendar_item_conflicts(id), "deleted":false,
        "author":item.author, "updatedAt":envelope["updatedAt"], "history":visit.history
    }))
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
struct Intervention {
    id: String,
    revision: u64,
    series_id: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    merge_base: Option<MergeBase>,
    occurrence_offset: u32,
    title: String,
    kind: String,
    start_local: String,
    end_local: String,
    time_zone_id: String,
    start_offset_minutes: Option<i32>,
    end_offset_minutes: Option<i32>,
    all_day: bool,
    participant_keys: Vec<String>,
    tickets: Vec<Ticket>,
    site_id: String,
    location: String,
    address: String,
    remote: bool,
    state: String,
    notes: String,
    contact: String,
    equipment: String,
    required_skills: Vec<String>,
    travel_before_minutes: u32,
    travel_after_minutes: u32,
    reminder_minutes: Option<u32>,
    recurrence: Option<Recurrence>,
    exceptions: Vec<Exception>,
    history: Vec<Change>,
}

#[derive(Clone, Deserialize, Serialize)]
struct MergeBase {
    revision: u64,
    fields: BTreeMap<String, String>,
}

#[derive(Clone, Deserialize, Serialize)]
struct Ticket {
    key: String,
    installation: String,
    id: String,
    url: String,
    title: String,
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
struct Change {
    at_utc: String,
    actor: String,
    action: String,
    detail: String,
}

#[derive(Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
struct Exception {
    original_start_local: String,
    cancelled: bool,
    replacement: Option<Box<Intervention>>,
}

fn text(s: &str, max: usize, multiline: bool) -> bool {
    s.encode_utf16().count() <= max
        && !s
            .chars()
            .any(|c| c.is_control() && !(multiline && matches!(c, '\r' | '\n' | '\t')))
}

fn label(s: &str, max: usize) -> bool {
    !s.trim().is_empty() && text(s, max, false)
}

fn guid(s: &str) -> bool {
    team::identifier(s) && s.bytes().any(|b| b != b'0')
}

impl Ticket {
    fn valid(&self) -> bool {
        label(&self.key, 2000)
            && label(&self.installation, 1000)
            && label(&self.id, 400)
            && text(&self.title, 2000, true)
            && text(&self.url, 3000, false)
            && (self.url.is_empty()
                || url::Url::parse(&self.url).is_ok_and(|u| {
                    matches!(u.scheme(), "http" | "https")
                        && u.username().is_empty()
                        && u.password().is_none()
                }))
    }
}

impl Intervention {
    fn valid(&self, replacement: bool) -> bool {
        self.validate_edit(replacement).is_ok()
    }
    // Preserve 6.4's specific edit diagnostics without relaxing validation of
    // stored items, local links or generated synchronization metadata.
    fn validate_edit(&self, replacement: bool) -> Local<()> {
        let mut participants = BTreeSet::new();
        let fields = guid(&self.id)
            && self.revision <= i64::MAX as u64
            && (self.series_id.is_empty() || guid(&self.series_id))
            && self.occurrence_offset <= 1_000_000
            && label(&self.title, 300)
            && matches!(
                self.kind.as_str(),
                "intervention" | "unavailability" | "meeting" | "maintenance"
            )
            && matches!(
                self.state.as_str(),
                "planned" | "confirmed" | "inProgress" | "done" | "cancelled"
            )
            && text(&self.site_id, 120, false)
            && text(&self.location, 500, false)
            && text(&self.address, 2000, true)
            && text(&self.notes, 8000, true)
            && text(&self.contact, 2000, true)
            && text(&self.equipment, 2000, true)
            && self.travel_before_minutes <= 1440
            && self.travel_after_minutes <= 1440
            && self.reminder_minutes.is_none_or(|m| m <= 43200)
            && self.participant_keys.len() <= 100
            && self
                .participant_keys
                .iter()
                .all(|k| label(k, 500) && participants.insert(k))
            && self.required_skills.len() <= 50
            && self.required_skills.iter().all(|s| label(s, 300))
            && self.tickets.len() <= 2000
            && self.history.len() <= 500
            && self.exceptions.len() <= 1000
            && [self.start_offset_minutes, self.end_offset_minutes]
                .into_iter()
                .flatten()
                .all(|v| (-840..=840).contains(&v));
        if !fields {
            return Err(
                "Intervention invalide : vérifiez son identité, son titre, ses participants, ses champs et ses limites.",
            );
        }
        let zone: chrono_tz::Tz = match self.time_zone_id.as_str() {
            "Romance Standard Time" => chrono_tz::Europe::Paris,
            name => name.parse().map_err(|_| INVALID)?,
        };
        let start = calendar::parse_local(&self.start_local)?;
        let end = calendar::parse_local(&self.end_local)?;
        let begin = calendar::resolve_local(start, &zone, self.start_offset_minutes)?;
        let elapsed = calendar::resolve_local(end, &zone, self.end_offset_minutes)? - begin;
        if elapsed <= TimeDelta::zero() || elapsed > TimeDelta::days(31) {
            return Err("La fin doit suivre le début ; une intervention est limitée à 31 jours.");
        }
        if self.all_day && (start.time() != NaiveTime::MIN || end.time() != NaiveTime::MIN) {
            return Err(
                "Une intervention sur la journée entière commence à minuit et se termine au minuit exclusif du jour suivant.",
            );
        }
        let mut links = BTreeSet::new();
        if self
            .tickets
            .iter()
            .any(|t| !t.valid() || !links.insert(&t.key))
        {
            return Err(
                "Chaque ticket lié doit avoir une référence unique, son installation et son identifiant ; une URL éventuelle doit être HTTP ou HTTPS.",
            );
        }
        if !self.history.iter().all(|h| {
            DateTime::parse_from_rfc3339(&h.at_utc).is_ok()
                && text(&h.actor, 500, false)
                && text(&h.action, 100, false)
                && text(&h.detail, 2000, true)
        }) {
            return Err("Une entrée de l’historique est invalide.");
        }
        if let Some(base) = &self.merge_base
            && !(base.revision > 0
                && base.revision <= i64::MAX as u64
                && base.fields.len() == 5
                && ["schedule", "place", "participants", "notes", "details"]
                    .iter()
                    .all(|name| {
                        base.fields.get(*name).is_some_and(|s| {
                            s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit())
                        })
                    }))
        {
            return Err(INVALID);
        }
        if replacement && (self.recurrence.is_some() || !self.exceptions.is_empty()) {
            return Err("Une exception ne peut pas contenir une autre série.");
        }
        if self.recurrence.is_none() && !self.exceptions.is_empty() {
            return Err(
                "Une intervention sans récurrence ne peut pas porter d’exceptions de série.",
            );
        }
        // Verify all original occurrence identities in one pass, even if a
        // replacement moved across the date window or a daylight saving change.
        let mut originals = BTreeSet::new();
        for change in &self.exceptions {
            if change.cancelled == change.replacement.is_some()
                || !originals.insert(calendar::parse_local(&change.original_start_local)?)
            {
                return Err(
                    "Une exception doit annuler ou remplacer exactement une occurrence, sans doublon.",
                );
            }
            if let Some(replacement) = &change.replacement {
                replacement.validate_edit(true)?;
            }
        }
        let through = originals.last().copied().unwrap_or(start);
        for at in calendar::starts(&self.start_local, self.recurrence.as_ref(), through)? {
            originals.remove(&at);
        }
        if !originals.is_empty() {
            return Err("L’exception ne correspond pas à une occurrence de cette série.");
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const ID: &str = "77777777777777777777777777777777";

    fn reference() -> Vec<Value> {
        serde_json::from_str(include_str!(
            "../../../../../../parity/calendar-session.json"
        ))
        .unwrap()
    }

    fn item(doc: &Value) -> team::Item {
        serde_json::from_str(&doc.to_string()).unwrap()
    }

    fn read(cache: &Cache, role: Role, args: &Value) -> Local<Value> {
        lookup(cache, requested_id(role, args)?)
    }

    fn staged(doc: &Value) -> Cache {
        let mut cache = Cache::default();
        let change = team::Change {
            mutation_id: "88888888888888888888888888888888".into(),
            base_revision: doc["centralRevision"].as_u64().unwrap(),
            item: item(doc),
        };
        cache.pending.insert(change.item.id.clone(), change);
        cache
    }

    #[test]
    fn calendarpairs_640_counts_each_conflict_only_for_its_item() {
        let cases: Vec<Value> = serde_json::from_str(include_str!(
            "../../../../../../parity/calendarpairs-session.json"
        ))
        .unwrap();
        let mut doc = reference()
            .into_iter()
            .map(|mut c| c["document"].take())
            .find(|d| d["id"] == ID && d["deleted"] == false)
            .unwrap();
        let mut cache = Cache::default();
        for digit in ['1', '2'] {
            let id = digit.to_string().repeat(32);
            doc["id"] = json!(id);
            doc["payload"]["id"] = json!(id);
            cache.pending.extend(staged(&doc).pending);
        }
        assert_eq!(cases.len(), 7);
        for (i, c) in cases.iter().enumerate() {
            if i == 2 || i == 4 {
                let current = cache.pending[c["id"].as_str().unwrap()].item.clone();
                let mut other = json!(current);
                other["payload"]["notes"] = json!(format!("Concurrent {i}"));
                cache
                    .calendar_test_conflict(format!("{i:032}"), current, item(&other))
                    .unwrap();
            }
            let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
            let before = json!(cache);
            match schedule::slots::access(role)
                .and_then(|_| read(&cache, role, &json!({"id":c["id"]})))
            {
                Ok(v) => {
                    assert_eq!(c["error"], "");
                    assert_eq!(
                        json!({"conflicts":v["conflicts"],"pending":v["pending"],"deleted":v["deleted"]}),
                        c["record"]
                    );
                    assert!(!v.to_string().contains("Concurrent"));
                }
                Err(e) => assert_eq!(e, c["error"].as_str().unwrap()),
            }
            assert_eq!(before, json!(cache));
        }
    }

    #[test]
    fn calendar_item_live_matches_640_sqlite_with_and_without_a_ticket_source() {
        let cases = reference();
        assert_eq!(cases.len(), 10);
        let mut successful = 0;
        for case in &cases {
            let doc = &case["document"];
            let cache = if doc.is_null() {
                Cache::default()
            } else {
                assert_eq!(doc["pending"], true);
                staged(doc)
            };
            let before = serde_json::to_string(&cache).unwrap();
            let args = &case["input"];
            assert_eq!(read(&cache, Role::User, args), Err(PROFILE));
            let got = read(&cache, Role::Tech, args);
            assert_eq!(read(&cache, Role::Admin, args), got);
            match got {
                Ok(value) => {
                    assert!(case["error"].is_null());
                    assert_eq!(value, case["response"]);
                    successful += 1;
                }
                Err(message) => {
                    assert_eq!(case["error"], message);
                    assert!(case["response"].is_null());
                }
            }
            assert_eq!(case["events"], json!([]));
            assert_eq!(case["delta"], 0);
            assert_eq!(before, serde_json::to_string(&cache).unwrap());
        }
        assert_eq!(successful, 2);
    }

    #[test]
    fn calendar_item_live_overlays_native_changes_and_does_not_expose_the_conflict() {
        let fixture = reference();
        let mut published = fixture[6]["document"].clone();
        published["revision"] = json!(0);
        published["pending"] = json!(false);
        published["centralRevision"] = json!(24);
        let mut change = fixture[7]["document"].clone();
        change["revision"] = json!(0);
        change["centralRevision"] = json!(24);
        change["body"] = json!("PRIVATE_ENVELOPE");
        change["payload"]["futureField"] = json!("PRIVATE_EXTENSION");
        change["payload"]["tickets"][0]["extra"] = json!("PRIVATE_EXTENSION");
        change["payload"]["history"][0]["extra"] = json!("PRIVATE_EXTENSION");
        let mut conflict = published.clone();
        conflict["payload"]["notes"] = json!("PRIVATE_CONFLICT");
        let mut cache = staged(&change);
        cache.items.insert(ID.to_owned(), item(&published));
        cache.conflicts.insert(ID.to_owned(), item(&conflict));
        let result = lookup(&cache, ID).unwrap();
        assert_eq!(result["revision"], 25);
        assert_eq!(result["intervention"]["revision"], 25);
        assert_eq!(result["pending"], true);
        assert_eq!(result["conflicts"], 1);
        assert_eq!(result["history"], result["intervention"]["history"]);
        assert_eq!(result["intervention"]["title"], "Visite reportée");
        assert!(!result.to_string().contains("PRIVATE_"));
        cache.pending.get_mut(ID).unwrap().item.deleted = true;
        assert_eq!(lookup(&cache, ID), Err(MISSING));
        cache.pending.clear();
        let result = lookup(&cache, ID).unwrap();
        assert_eq!(result["revision"], 24);
        assert_eq!(result["pending"], false);
        assert_eq!(result["author"], "Alice");
    }

    #[test]
    fn calendar_item_live_refuses_corrupt_or_unsafe_shared_fields() {
        let valid = reference()[7]["document"].clone();
        for (path, field) in [
            ("/id", json!("99999999999999999999999999999999")),
            ("/title", json!("📅".repeat(151))),
            ("/participantKeys", json!(["A", "A"])),
            ("/tickets/0/url", json!("file:///fake")),
            ("/history/0/actor", json!("X\nY")),
            (
                "/exceptions/0/originalStartLocal",
                json!("2026-10-27T10:00"),
            ),
            ("/exceptions/0/cancelled", json!(false)),
            ("/recurrence/count", json!(0)),
            ("/startLocal", json!("2026-03-29T02:30")),
        ] {
            let mut candidate = valid.clone();
            *candidate["payload"].pointer_mut(path).unwrap() = field;
            assert_eq!(lookup(&staged(&candidate), ID), Err(INVALID), "{path}");
        }
    }

    #[test]
    fn calendar_item_live_reads_a_real_native_pending_appointment() {
        let mut cache = Cache::default();
        cache.meeting(16, "Inventaire fictif\n2026-10-26T08:00;2026-10-26T09:00;UTC;Alice\nAucune donnée réelle").unwrap();
        let id = cache.pending.keys().next().unwrap();
        let a = read(&cache, Role::Tech, &json!({"id":id})).unwrap();
        assert_eq!(a["intervention"]["title"], "Inventaire fictif");
        assert_eq!(a["intervention"]["participantKeys"], json!(["Alice"]));
        assert_eq!(a["intervention"]["notes"], "Aucune donnée réelle");
        assert_eq!(a["intervention"]["revision"], 1);
        assert_eq!(a["pending"], true);
        assert_eq!(a["history"], json!([]));
    }
}
