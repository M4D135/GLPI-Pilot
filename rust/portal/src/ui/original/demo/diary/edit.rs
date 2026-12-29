//! Edits belong only to the current exercise. Tombstones retain revisions after
//! removal and undo, so that a stale editor cannot recreate a deleted booking.
use super::super::team;
use super::{BAD, Demo, Local, Paris, TimeDelta, Value, Visit, calendar, json, resolve_local};
use chrono::{Datelike, Timelike};
use std::collections::{BTreeMap, VecDeque};
use std::time::{Duration, Instant};

const SCOPE: &str = "La démonstration permet de modifier les interventions simples. Les séries restent en lecture seule.";
const CHANGED: &str = "L’intervention a changé. Rechargez sa version actuelle avant d’enregistrer ; saisie conservée.";
const REMOVED: &str = "Cette intervention a été retirée du planning. Rechargez la vue.";
const EXPIRED: &str = "L’annulation n’est plus disponible pour cette modification.";
const STALE_UNDO: &str = "Cette intervention a été modifiée depuis. L’annulation n’écrasera pas une version plus récente.";
const ONE: &str = "Sélectionnez un seul participant fictif pour cet essai.";
const LIMIT: &str = "Limite de la démonstration atteinte. Rouvrez l’exercice.";
const TTL: Duration = Duration::from_secs(3600);
mod batches;
struct Undo {
    token: String,
    id: String,
    rev: u64,
    at: Instant,
    old: Option<Visit>,
}
#[derive(Default)]
pub(in super::super) struct Book {
    versions: BTreeMap<String, (u64, Option<Visit>)>,
    undo: VecDeque<Undo>,
    batches: batches::Batches,
    generation: u64,
}
impl Book {
    pub(super) fn overlay(&self, v: &mut Vec<Visit>) {
        v.retain(|x| !self.versions.contains_key(&x.id));
        v.extend(self.versions.values().filter_map(|(_, item)| item.clone()));
    }
    fn save(
        &mut self,
        id: String,
        rev: u64,
        old: Option<Visit>,
        next: Option<Visit>,
    ) -> Local<String> {
        if self.generation >= 200 {
            return Err(LIMIT);
        }
        let token = team::guid()?;
        self.undo.retain(|x| x.at.elapsed() < TTL);
        if self.undo.len() >= 20 {
            self.undo.pop_front();
        }
        self.undo.push_back(Undo {
            token: token.clone(),
            id: id.clone(),
            rev,
            at: Instant::now(),
            old,
        });
        self.versions.insert(id, (rev, next));
        self.generation += 1;
        Ok(token)
    }
    fn restore(&mut self, a: &Value) -> Local<Value> {
        if let Some(result) = self.restore_batch(a)? {
            return Ok(result);
        }
        let pos = self
            .undo
            .iter()
            .position(|u| a["token"] == u.token && u.at.elapsed() < TTL)
            .ok_or(EXPIRED)?;
        let u = &self.undo[pos];
        if self
            .versions
            .get(&u.id)
            .is_none_or(|(rev, _)| *rev != u.rev)
        {
            return Err(STALE_UNDO);
        }
        let u = self.undo.remove(pos).ok_or(EXPIRED)?;
        let rev = u.rev + 1;
        let old = u.old.map(|mut v| {
            v.rev = rev;
            v
        });
        self.versions.insert(u.id, (rev, old));
        self.generation += 1;
        Ok(json!({"saved":true,"undone":true}))
    }
}
fn text(v: &Value, max: usize) -> Local<&str> {
    v.as_str()
        .filter(|s| {
            s.encode_utf16().count() <= max
                && !s
                    .chars()
                    .any(|c| c.is_control() && !matches!(c, '\n' | '\r' | '\t'))
        })
        .map(str::trim)
        .ok_or(BAD)
}
fn choice(value: &Value, values: &[&'static str]) -> Local<&'static str> {
    values.iter().copied().find(|s| value == s).ok_or(BAD)
}
fn offset(v: &Value) -> Local<Option<i32>> {
    if v.is_null() {
        return Ok(None);
    }
    v.as_i64()
        .filter(|x| (-840..=840).contains(x))
        .map(|x| Some(x as i32))
        .ok_or(BAD)
}
fn check_revision(version: u64, expected: u64, deleted: bool) -> Local<()> {
    if expected != version {
        return Err(CHANGED);
    }
    if deleted {
        return Err(REMOVED);
    }
    Ok(())
}
impl Demo {
    fn booking(&self, id: &str, rev: u64, v: &Value) -> Local<Visit> {
        if !v["recurrence"].is_null() || v["exceptions"].as_array().is_none_or(|a| !a.is_empty()) {
            return Err(SCOPE);
        }
        if v["timeZoneId"] != "Europe/Paris"
            || v["siteId"] != ""
            || !v["remote"].is_boolean()
            || !v["allDay"].is_boolean()
        {
            return Err("Vérifiez le lieu et le fuseau du rendez-vous de démonstration.");
        }
        let title = text(&v["title"], 300)?;
        if title.is_empty() {
            return Err("Nommez l’intervention.");
        }
        let start = calendar::parse_local(text(&v["startLocal"], 16)?)?;
        let end = calendar::parse_local(text(&v["endLocal"], 16)?)?;
        let start_utc = resolve_local(start, &Paris, offset(&v["startOffsetMinutes"])?)?;
        let end_utc = resolve_local(end, &Paris, offset(&v["endOffsetMinutes"])?)?;
        if end <= start
            || end_utc <= start_utc
            || end - start > TimeDelta::days(7)
            || v["allDay"] == true
                && [start, end]
                    .iter()
                    .any(|d| d.num_seconds_from_midnight() != 0)
        {
            return Err(
                "Vérifiez les dates et la durée du rendez-vous (7 jours au maximum en démonstration).",
            );
        }
        let people = v["participantKeys"]
            .as_array()
            .filter(|a| a.len() == 1)
            .ok_or(ONE)?;
        let person = people[0]
            .as_str()
            .filter(|s| self.resource_label(s).is_some())
            .ok_or(ONE)?;
        let links = v["tickets"]
            .as_array()
            .filter(|a| a.len() <= 1)
            .ok_or("Liez au plus un ticket fictif à ce rendez-vous.")?;
        let row = links
            .first()
            .map(|t| {
                (0..self.table.rows().len())
                    .find(|&i| {
                        if t["key"] != self.key(i) {
                            return false;
                        }
                        let valid = self.calendar_ticket(i);
                        ["url", "id", "installation"]
                            .iter()
                            .all(|k| t[*k] == valid[*k])
                    })
                    .ok_or("Ce ticket n’appartient pas à la démonstration.")
            })
            .transpose()?;
        let mut extra = json!({});
        for (field, max) in [
            ("notes", 8000),
            ("contact", 2000),
            ("equipment", 2000),
            ("location", 500),
            ("address", 1000),
        ] {
            extra[field] = json!(text(&v[field], max)?);
        }
        let skills = v["requiredSkills"]
            .as_array()
            .filter(|a| a.len() <= 100)
            .ok_or(BAD)?;
        extra["requiredSkills"] = json!(
            skills
                .iter()
                .map(|s| text(s, 200))
                .collect::<Local<Vec<_>>>()?
        );
        for (field, limit) in [
            ("travelBeforeMinutes", 1440),
            ("travelAfterMinutes", 1440),
            ("reminderMinutes", 10080),
        ] {
            if !(field == "reminderMinutes" && v[field].is_null())
                && v[field].as_u64().is_none_or(|x| x > limit)
            {
                return Err(BAD);
            }
            extra[field] = v[field].clone();
        }
        for k in ["remote", "allDay", "startOffsetMinutes", "endOffsetMinutes"] {
            extra[k] = v[k].clone();
        }
        Ok(Visit {
            id: id.to_owned(),
            key: format!("{id}:{}", calendar::format_local(start)),
            rev,
            extra,
            series: false,
            title: title.into(),
            start,
            end,
            start_utc,
            end_utc,
            person: [person.into()],
            row,
            tickets: row.map(|i| self.key(i)).into_iter().collect(),
            kind: choice(
                &v["kind"],
                &["intervention", "maintenance", "meeting", "unavailability"],
            )?,
            state: choice(
                &v["state"],
                &["planned", "confirmed", "inProgress", "done", "cancelled"],
            )?,
        })
    }
    pub(in super::super) fn edit_booking(&mut self, op: &str, a: &Value) -> Local<Value> {
        if op == "calendar.undo" {
            return self.book.restore(a);
        }
        let deleting = op == "calendar.remove";
        let v = if deleting { a } else { &a["intervention"] };
        let id = v["id"]
            .as_str()
            .filter(|s| s.len() == 32 && s.bytes().all(|c| c.is_ascii_hexdigit()))
            .ok_or(BAD)?
            .to_ascii_lowercase();
        let expected = a["expectedRevision"].as_u64().ok_or(CHANGED)?;
        let visits = self.visits()?;
        let old = visits.iter().find(|x| x.id == id);
        let version = self
            .book
            .versions
            .get(&id)
            .map_or_else(|| old.map_or(0, |x| x.rev), |t| t.0);
        check_revision(
            version,
            expected,
            old.is_none() && (version != 0 || deleting),
        )?;
        if old.is_some_and(|x| x.series) || a.get("scope").is_some_and(|s| s != "series") {
            return Err(SCOPE);
        }
        let rev = version + 1;
        if deleting {
            let token = self.book.save(id, rev, old.cloned(), None)?;
            return Ok(json!({"saved":true,"removed":true,"undoToken":token}));
        }
        if !matches!(op, "calendar.preview" | "calendar.save") {
            return Err(BAD);
        }
        let next = self.booking(&id, rev, v)?;
        let issues = self.constraints(&next, &visits);
        let proposal = next.value(self);
        let digest = crate::document::hash(
            json!([self.instance, self.book.generation, proposal, issues]).to_string(),
        );
        let preview = op == "calendar.preview";
        let confirmation = !issues.is_empty();
        if preview
            || confirmation && (a["allowConflicts"] != true || a["conflictFingerprint"] != digest)
        {
            return Ok(
                json!({"saved":false,"preview":preview,"requiresCorrection":false,"requiresConfirmation":confirmation,"conflictFingerprint":digest,"issues":issues,"exceptions":[],"occurrences":[proposal],"checkedFrom":next.start.date().to_string(),"checkedTo":next.end.date().to_string()}),
            );
        }
        let item = json!({"intervention":proposal,"revision":rev,"pending":false,"conflicts":0,"deleted":false,"history":[]});
        let token = self.book.save(id, rev, old.cloned(), Some(next))?;
        Ok(json!({"saved":true,"undoToken":token,"issues":issues,"item":item,"items":[item]}))
    }
    pub(super) fn constraints(&self, v: &Visit, all: &[Visit]) -> Vec<Value> {
        if v.state == "cancelled" {
            return vec![];
        }
        let mut issues = vec![];
        let name = self.resource_label(&v.person[0]).unwrap_or(&v.person[0]);
        let mut issue = |kind: &str, severity: &str, message: String, keys: Vec<&str>| {
            issues.push(json!({"kind":kind,"severity":severity,"message":message,"participantKey":v.person[0],"occurrenceKeys":keys}));
        };
        for other in all
            .iter()
            .filter(|o| o.person == v.person && o.id != v.id && o.state != "cancelled")
        {
            let (a, b) = if (v.start_utc, &v.key) < (other.start_utc, &other.key) {
                (v, other)
            } else {
                (other, v)
            };
            let keys = vec![a.key.as_str(), b.key.as_str()];
            if a.end_utc > b.start_utc {
                if [a.kind, b.kind].contains(&"unavailability") {
                    issue(
                        "unavailable",
                        "danger",
                        format!("{name} est indisponible pendant cette intervention."),
                        keys,
                    )
                } else {
                    issue(
                        "overlap",
                        "danger",
                        format!("{name} a deux interventions qui se chevauchent."),
                        keys,
                    )
                }
            } else if a.until() > b.since() {
                issue(
                    "travel",
                    "warning",
                    format!(
                        "Le temps de déplacement déclaré entre ces interventions est insuffisant pour {name}."
                    ),
                    keys,
                )
            }
        }
        let start = v.since().with_timezone(&Paris);
        let end = v.until().with_timezone(&Paris);
        let low = start.hour() * 60 + start.minute();
        let high = end.hour() * 60 + end.minute();
        if v.kind != "unavailability"
            && (start.date_naive() != end.date_naive()
                || start.weekday().number_from_monday() > 5
                || !((low >= 540 && high <= 720) || (low >= 780 && high <= 1020)))
        {
            issue(
                "outsideHours",
                "warning",
                format!(
                    "L’intervention dépasse les plages de présence ou empiète sur une indisponibilité déclarée de {name}."
                ),
                vec![&v.key],
            );
        }
        issues.extend(capacity(v, all, name));
        issues
    }
}
impl Visit {
    fn since(&self) -> chrono::DateTime<chrono::Utc> {
        self.start_utc
            - TimeDelta::minutes(
                self.extra["travelBeforeMinutes"]
                    .as_i64()
                    .unwrap_or(if self.row.is_some() { 15 } else { 0 }),
            )
    }
    fn until(&self) -> chrono::DateTime<chrono::Utc> {
        self.end_utc + TimeDelta::minutes(self.extra["travelAfterMinutes"].as_i64().unwrap_or(0))
    }
}
// Work periods and capacities match the exercise roster. Count local minutes
// clipped to the working period, including travel and excluding the old version.
fn capacity(v: &Visit, all: &[Visit], name: &str) -> Vec<Value> {
    if v.kind == "unavailability" || v.state == "cancelled" {
        return vec![];
    }
    let mut work = all
        .iter()
        .filter(|o| {
            o.person == v.person
                && o.id != v.id
                && o.state != "cancelled"
                && o.kind != "unavailability"
        })
        .chain([v])
        .collect::<Vec<_>>();
    work.sort_by_key(|x| (x.start_utc, &x.key));
    let local = |x: chrono::DateTime<chrono::Utc>| x.with_timezone(&Paris).naive_local();
    let mut day = local(v.since()).date();
    let mut result = vec![];
    while day <= local(v.until()).date() {
        if day.weekday().number_from_monday() <= 5 {
            for (lo, hi) in [(9, 12), (13, 17)] {
                let Some(start) = day.and_hms_opt(lo, 0, 0) else {
                    continue;
                };
                let Some(end) = day.and_hms_opt(hi, 0, 0) else {
                    continue;
                };
                if local(v.since()) >= end || local(v.until()) <= start {
                    continue;
                }
                let mut keys = vec![];
                let mut reserved = 0;
                for o in &work {
                    let minutes =
                        (local(o.until()).min(end) - local(o.since()).max(start)).num_minutes();
                    if minutes > 0 {
                        reserved += minutes;
                        keys.push(&o.key)
                    }
                }
                let cap = (end - start).num_minutes();
                if reserved > cap {
                    let msg = format!(
                        "{name} : {reserved} min réservées pour {cap} min de capacité déclarée le {} ({lo:02}:00–{hi:02}:00).",
                        day.format("%d/%m/%Y")
                    );
                    result.push(json!({"kind":"capacity","severity":"warning","message":msg,"participantKey":v.person[0],"occurrenceKeys":keys}));
                }
            }
        }
        let Some(next) = day.succ_opt() else { break };
        day = next;
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    fn demo() -> Demo {
        Demo::at(
            Value::Null,
            calendar::parse_local("2024-03-01T08:00").unwrap(),
        )
        .unwrap()
    }
    fn draft(d: &Demo) -> Value {
        let item = d
            .visits()
            .unwrap()
            .into_iter()
            .find(|i| i.row == Some(3))
            .unwrap();
        json!({"expectedRevision":item.rev,"intervention":item.value(d),"scope":"series"})
    }
    fn saved(d: &mut Demo, a: &mut Value) -> Value {
        let p = d.edit_booking("calendar.preview", a).unwrap();
        assert_eq!(p["saved"], false);
        a["conflictFingerprint"] = p["conflictFingerprint"].clone();
        a["allowConflicts"] = json!(true);
        let r = d.edit_booking("calendar.save", a).unwrap();
        assert_eq!(r["saved"], true);
        r
    }
    #[test]
    fn original_conflict_flags_messages_and_revisions_match_631() {
        let source: Value =
            serde_json::from_str(include_str!("../../../../../../parity/book.json")).unwrap();
        let mut d = demo();
        d.seed_people
            .insert("NORA EXEMPLE".into(), "Nora Exemple".into());
        let row = d.visits().unwrap()[0].clone();
        for case in source["cases"].as_array().unwrap() {
            let mut input = vec![];
            for x in case["visits"].as_array().unwrap() {
                let mut v = row.clone();
                v.id = x["key"].as_str().unwrap().into();
                v.key = v.id.clone();
                v.kind = choice(&x["kind"], &["intervention", "unavailability"]).unwrap();
                v.state = choice(&x["state"], &["planned", "cancelled"]).unwrap();
                v.start_utc = x["startUtc"].as_str().unwrap().parse().unwrap();
                v.end_utc = x["endUtc"].as_str().unwrap().parse().unwrap();
                v.start = v.start_utc.with_timezone(&Paris).naive_local();
                v.end = v.end_utc.with_timezone(&Paris).naive_local();
                v.person = ["NORA EXEMPLE".into()];
                v.extra = json!({"travelBeforeMinutes":x["travelBeforeMinutes"]});
                input.push(v);
            }
            let next = input.pop().unwrap();
            assert_eq!(
                json!(d.constraints(&next, &input)),
                case["issues"],
                "{case}"
            );
        }
        for case in source["revisions"].as_array().unwrap() {
            let result = check_revision(
                case["previous"].as_u64().unwrap_or(0),
                case["expected"].as_u64().unwrap(),
                case["deleted"] == true,
            );
            assert_eq!(result.err().unwrap_or(""), case["error"]);
        }
    }
    #[test]
    fn original_booking_preview_and_undo_protect_the_latest_revision() {
        let mut d = demo();
        let mut a = draft(&d);
        let title = a["intervention"]["title"].clone();
        a["intervention"]["title"] = json!("Bureau de formation");
        let r = d.edit_booking("calendar.save", &a).unwrap();
        assert_eq!(r["requiresConfirmation"], true);
        assert_eq!(r["saved"], false);
        assert_eq!(draft(&d)["intervention"]["title"], title);
        a["allowConflicts"] = json!(true);
        a["conflictFingerprint"] = r["conflictFingerprint"].clone();
        a["intervention"]["notes"] = json!("Journal fictif");
        assert_eq!(d.edit_booking("calendar.save", &a).unwrap()["saved"], false);
        let r = saved(&mut d, &mut a);
        let after = draft(&d);
        assert_eq!(after["expectedRevision"], 2);
        assert_eq!(after["intervention"]["notes"], "Journal fictif");
        assert_eq!(after["intervention"]["title"], "Bureau de formation");
        assert_eq!(d.edit_booking("calendar.save", &a).unwrap_err(), CHANGED);
        let undo = json!({"token":r["undoToken"]});
        assert_eq!(
            d.edit_booking("calendar.undo", &undo).unwrap()["undone"],
            true
        );
        assert_eq!(d.edit_booking("calendar.undo", &undo).unwrap_err(), EXPIRED);
        let restored = draft(&d);
        assert_eq!(restored["expectedRevision"], 3);
        assert_eq!(restored["intervention"]["title"], title);
        assert_eq!(
            d.edit_booking("calendar.save", &after).unwrap_err(),
            CHANGED
        );
    }
    #[test]
    fn original_booking_delete_restores_backlog_and_cannot_replay_undo() {
        let mut d = demo();
        let mut a = draft(&d);
        let id = a["intervention"]["id"].clone();
        let first = saved(&mut d, &mut a);
        assert!(d.planned_rows().unwrap().contains(&3));
        let del = json!({"id":id,"expectedRevision":2});
        let removed = d.edit_booking("calendar.remove", &del).unwrap();
        assert!(!d.planned_rows().unwrap().contains(&3));
        let backlog = d
            .calendar_tickets(&json!({"unplanned":true,"rowIndex":3}), None, 7)
            .unwrap();
        // A resolved ticket stays out of the list even without an appointment.
        assert_eq!(backlog["total"], 0);
        let active = d
            .visits()
            .unwrap()
            .into_iter()
            .find(|i| i.row == Some(2))
            .unwrap();
        let q = json!({"unplanned":true,"rowIndex":2});
        assert_eq!(d.calendar_tickets(&q, None, 7).unwrap()["total"], 0);
        let drop = d
            .edit_booking(
                "calendar.remove",
                &json!({"id":active.id,"expectedRevision":1}),
            )
            .unwrap();
        assert_eq!(d.calendar_tickets(&q, None, 7).unwrap()["total"], 1);
        d.edit_booking("calendar.undo", &json!({"token":drop["undoToken"]}))
            .unwrap();
        assert_eq!(d.calendar_tickets(&q, None, 7).unwrap()["total"], 0);
        assert_eq!(
            d.edit_booking("calendar.undo", &json!({"token":first["undoToken"]}))
                .unwrap_err(),
            STALE_UNDO
        );
        assert_eq!(
            d.edit_booking("calendar.remove", &del).unwrap_err(),
            CHANGED
        );
        d.edit_booking("calendar.undo", &json!({"token":removed["undoToken"]}))
            .unwrap();
        assert_eq!(draft(&d)["expectedRevision"], 4);
        assert!(d.planned_rows().unwrap().contains(&3));
        let mut now = draft(&d);
        let r = saved(&mut d, &mut now);
        d.book.undo.back_mut().unwrap().at -= TTL;
        assert_eq!(
            d.edit_booking("calendar.undo", &json!({"token":r["undoToken"]}))
                .unwrap_err(),
            EXPIRED
        );
    }
    #[test]
    fn original_booking_create_no_link_then_move_checks_dates_person_and_scope() {
        let mut d = demo();
        let mut a = draft(&d);
        for (field, val) in [
            ("participantKeys", json!(["UNKNOWN"])),
            ("title", json!("  ")),
            ("tickets", json!([{"key":"invalid"}])),
            ("recurrence", json!({"count":5})),
            ("timeZoneId", json!("UTC")),
            ("startLocal", json!("2024-03-31T02:05")),
        ] {
            let mut bad = a.clone();
            bad["intervention"][field] = val;
            assert!(d.edit_booking("calendar.save", &bad).is_err());
        }
        assert!(d.book.versions.is_empty());
        let series = d.visits().unwrap().into_iter().find(|v| v.series).unwrap();
        let remove = json!({"id":series.id,"expectedRevision":1});
        assert_eq!(
            d.edit_booking("calendar.remove", &remove).unwrap_err(),
            SCOPE
        );
        a["expectedRevision"] = json!(0);
        let value = &mut a["intervention"];
        value["id"] = json!(team::guid().unwrap());
        value["tickets"] = json!([]);
        value["startLocal"] = json!("2024-03-04T15:00");
        value["endLocal"] = json!("2024-03-04T16:00");
        let before = d.visits().unwrap().len();
        let r = d.edit_booking("calendar.save", &a).unwrap();
        assert_eq!(r["saved"], true);
        assert_eq!(d.visits().unwrap().len(), before + 1);
        a["expectedRevision"] = json!(1);
        a["intervention"]["startLocal"] = json!("2024-03-04T14:00");
        let moved = d.edit_booking("calendar.save", &a).unwrap();
        assert_eq!(
            moved["item"]["intervention"]["startLocal"],
            "2024-03-04T14:00"
        );
        assert_eq!(d.visits().unwrap().len(), before + 1);
    }
    #[test]
    fn original_capacity_substitutes_previous_slot_and_ignores_cancelled_and_other_staff() {
        let d = demo();
        let base = d.visits().unwrap()[0].clone();
        let slot = |key: &str, start: &str, end: &str| {
            let mut item = base.clone();
            item.id = key.to_owned();
            item.key = key.to_owned();
            item.state = "confirmed";
            item.start_utc = start.parse().unwrap();
            item.end_utc = end.parse().unwrap();
            item.start = item.start_utc.with_timezone(&Paris).naive_local();
            item.end = item.end_utc.with_timezone(&Paris).naive_local();
            item.extra = json!({"travelBeforeMinutes":0});
            item
        };
        let next = slot("b", "2026-03-02T09:00:00Z", "2026-03-02T11:00:00Z");
        let morning = slot("a", "2026-03-02T08:00:00Z", "2026-03-02T10:00:00Z");
        let mut cancelled = morning.clone();
        cancelled.state = "cancelled";
        cancelled.id = "c".into();
        let mut other = morning.clone();
        other.person = ["Camille".into()];
        other.id = "d".into();
        let old = slot("b", "2026-03-02T08:00:00Z", "2026-03-02T09:00:00Z");
        let errors = capacity(&next, &[old, morning, cancelled, other], "Personne fictive");
        assert_eq!(errors.len(), 1);
        assert_eq!(errors[0]["occurrenceKeys"], json!(["a", "b"]));
        assert_eq!(
            errors[0]["message"],
            "Personne fictive : 240 min réservées pour 180 min de capacité déclarée le 02/03/2026 (09:00–12:00)."
        );
        assert!(capacity(&next, std::slice::from_ref(&next), "Essai").is_empty());
    }
}
