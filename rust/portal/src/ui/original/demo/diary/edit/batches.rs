//! Same store for simple edits and batch moves. A single undo restores
//! the whole batch. Never notify the desktop for simulation reminders.
use super::super::{DateTime, Utc, format_local, parse_date};
use super::*;
use std::collections::BTreeSet;
struct Pending {
    at: Instant,
    token: String,
    generation: u64,
    moves: Vec<(Visit, Visit)>,
    digest: String,
    issues: Vec<Value>,
}
struct Revert {
    at: Instant,
    token: String,
    moves: Vec<Visit>,
}
#[derive(Default)]
pub(super) struct Batches {
    pending: VecDeque<Pending>,
    undo: VecDeque<Revert>,
}
impl Book {
    pub(super) fn restore_batch(&mut self, a: &Value) -> Local<Option<Value>> {
        let Some(idx) = self.batches.undo.iter().position(|v| v.token == a["token"]) else {
            return Ok(None);
        };
        let stored = &self.batches.undo[idx];
        if stored.at.elapsed() >= TTL {
            return Err(EXPIRED);
        }
        if stored.moves.iter().any(|v| {
            self.versions
                .get(&v.id)
                .is_none_or(|(rev, _)| *rev != v.rev + 1)
        }) {
            return Err(STALE_UNDO);
        }
        let set = self.batches.undo.remove(idx).ok_or(EXPIRED)?;
        for mut old in set.moves {
            old.rev += 2;
            self.versions.insert(old.id.clone(), (old.rev, Some(old)));
        }
        self.generation += 1;
        Ok(Some(json!({"saved":true,"undone":true})))
    }
    fn apply_shift(&mut self, a: &Value) -> Local<Value> {
        let idx = self
            .batches
            .pending
            .iter()
            .position(|s| a["token"] == s.token && s.at.elapsed() < Duration::from_secs(1200))
            .ok_or(EXPIRED)?;
        let p = &self.batches.pending[idx];
        if p.generation != self.generation {
            return Err(CHANGED);
        }
        if !p.issues.is_empty()
            && (a["allowConflicts"] != true || a["conflictFingerprint"] != p.digest)
        {
            return Ok(
                json!({"saved":false,"requiresConfirmation":true,"issues":p.issues,"conflictFingerprint":p.digest}),
            );
        }
        if self.generation >= 200 {
            return Err(LIMIT);
        }
        let token = team::guid()?;
        let change = self.batches.pending.remove(idx).ok_or(EXPIRED)?;
        let mut moves = vec![];
        for (old, new) in change.moves {
            moves.push(old);
            self.versions.insert(new.id.clone(), (new.rev, Some(new)));
        }
        if self.batches.undo.len() >= 20 {
            self.batches.undo.pop_front();
        }
        self.batches.undo.push_back(Revert {
            at: Instant::now(),
            token: token.clone(),
            moves,
        });
        self.generation += 1;
        Ok(json!({"saved":true,"undoToken":token,"issues":change.issues}))
    }
}
impl Demo {
    pub(in crate::ui::original::demo) fn shift(&mut self, a: &Value) -> Local<Value> {
        if a.get("token").is_some() {
            return self.book.apply_shift(a);
        }
        if a["preview"] != true {
            return Err("Calculez l’aperçu du déplacement.");
        }
        let items = a["items"]
            .as_array()
            .filter(|v| (1..=50).contains(&v.len()))
            .ok_or(BAD)?;
        let delta = TimeDelta::minutes(
            a["minutes"]
                .as_i64()
                .filter(|n| *n != 0 && (-525600..=525600).contains(n))
                .ok_or(BAD)?,
        );
        let mut all = self.visits()?;
        let mut selected = BTreeSet::new();
        let mut moves = vec![];
        for item in items {
            let old = all.iter_mut().find(|v| item["id"] == v.id).ok_or(REMOVED)?;
            if old.series {
                return Err(SCOPE);
            }
            if !selected.insert(old.id.clone())
                || item["expectedRevision"] != old.rev
                || item["occurrenceKey"] != old.key
                || item["originalStartLocal"] != format_local(old.start)
            {
                return Err(CHANGED);
            }
            let mut input = old.value(self);
            input["startLocal"] = json!(format_local(old.start + delta));
            input["endLocal"] = json!(format_local(old.end + delta));
            input["startOffsetMinutes"] = Value::Null;
            input["endOffsetMinutes"] = Value::Null;
            let next = self.booking(&old.id, old.rev + 1, &input)?;
            let before = std::mem::replace(old, next.clone());
            moves.push((before, next))
        }
        let mut issues = vec![];
        for (_, v) in &moves {
            for issue in self.constraints(v, &all) {
                if !issues.contains(&issue) {
                    issues.push(issue)
                }
            }
        }
        let token = team::guid()?;
        let occurrences = moves.iter().map(|(_, v)| v.value(self)).collect::<Vec<_>>();
        let digest = crate::document::hash(
            json!([self.instance, self.book.generation, occurrences, issues]).to_string(),
        );
        let result = json!({"preview":true,"saved":false,"token":token,"requiresCorrection":false,"requiresConfirmation":!issues.is_empty(),"issues":issues,"occurrences":occurrences,"conflictFingerprint":digest});
        let q = &mut self.book.batches.pending;
        if q.len() >= 5 {
            q.pop_front();
        }
        q.push_back(Pending {
            token,
            at: Instant::now(),
            generation: self.book.generation,
            moves,
            issues,
            digest,
        });
        Ok(result)
    }
    pub(in crate::ui::original::demo) fn reminders(
        &self,
        a: &Value,
        at: DateTime<Utc>,
    ) -> Local<Value> {
        let all = match a.get("scope").map_or(Some("mine"), Value::as_str) {
            Some("all") => true,
            Some("mine") => false,
            _ => return Err(BAD),
        };
        let mut items = vec![];
        for v in self.visits()? {
            if matches!(v.state, "cancelled" | "done")
                || !all && v.person[0] != self.people.identity
                || at >= v.end_utc
            {
                continue;
            }
            let value = v.value(self);
            if value["reminderMinutes"]
                .as_i64()
                .is_some_and(|minutes| at >= v.start_utc - TimeDelta::minutes(minutes))
            {
                items.push(value)
            }
        }
        Ok(json!({"count":items.len(),"items":items,"due":!items.is_empty()}))
    }
    pub(in crate::ui::original::demo) fn suggest_booking(&self, a: &Value) -> Local<Value> {
        if a["exclusiveRoom"] == true || a.get("scope").is_some_and(|s| s != "series") {
            return Err(SCOPE);
        }
        let from = parse_date(&a["from"])?;
        let to = parse_date(&a["to"])?;
        if !(1..=31).contains(&(to - from).num_days()) {
            return Err(BAD);
        }
        let mut input = a["intervention"].clone();
        let id = text(&input["id"], 40)?.to_owned();
        if !crate::analytics::guid(&id) {
            return Err(BAD);
        }
        let limit = a
            .get("limit")
            .map_or(Some(8), Value::as_u64)
            .filter(|n| (1..=30).contains(n))
            .ok_or(BAD)? as usize;
        let mut all = self.visits()?;
        if all
            .iter()
            .any(|v| v.id == id && (v.series || a["expectedRevision"] != v.rev))
        {
            return Err(CHANGED);
        }
        all.retain(|v| v.id != id);
        let proposed = self.booking(&id, 1, &input)?;
        let duration = proposed.end - proposed.start;
        let mut cursors = vec![];
        let mut cursor = from.and_time(chrono::NaiveTime::MIN);
        let end = to.and_time(chrono::NaiveTime::MIN);
        if proposed.start >= cursor && proposed.end <= end {
            cursors.push(proposed.start)
        }
        while cursor + duration <= end {
            let finish = cursor + duration;
            let valid = if input["allDay"] == true {
                cursor.time() == chrono::NaiveTime::MIN
            } else {
                cursor.hour() >= 7
                    && finish.date() == cursor.date()
                    && finish.time() <= chrono::NaiveTime::from_hms_opt(20, 0, 0).ok_or(BAD)?
            };
            if cursor != proposed.start && valid {
                cursors.push(cursor)
            }
            cursor += TimeDelta::minutes(15);
        }
        cursors.sort_by_key(|dt| {
            (
                dt.weekday().number_from_monday() > 5,
                (*dt - proposed.start).num_minutes().unsigned_abs(),
            )
        });
        let mut suggestions = vec![];
        let mut rejected = vec![];
        let mut starts = Vec::<chrono::NaiveDateTime>::new();
        for dt in cursors {
            if starts
                .iter()
                .any(|&v| (dt - v).num_minutes().unsigned_abs() < 30)
            {
                continue;
            }
            let start = format_local(dt);
            let finish = format_local(dt + duration);
            input["startLocal"] = json!(start);
            input["endLocal"] = json!(finish);
            input["startOffsetMinutes"] = Value::Null;
            input["endOffsetMinutes"] = Value::Null;
            let Ok(v) = self.booking(&id, 1, &input) else {
                continue;
            };
            let issues = self.constraints(&v, &all);
            let messages = issues
                .iter()
                .map(|i| i["message"].clone())
                .collect::<Vec<_>>();
            if issues
                .iter()
                .any(|v| v["severity"] == "warning" || v["severity"] == "danger")
            {
                if rejected.len() < 200 {
                    rejected.push(json!({"startLocal":start,"endLocal":finish,"reasons":messages,"alternative":null}))
                }
                continue;
            }
            suggestions.push(json!({"startLocal":start,"endLocal":finish,"startUtc":v.start_utc.to_rfc3339(),"endUtc":v.end_utc.to_rfc3339(),"reasons":["Créneau disponible dans le calendrier de simulation."],"warnings":messages,"alternative":null}));
            starts.push(dt);
            if starts.len() >= limit {
                break;
            }
        }
        Ok(
            json!({"suggestions":suggestions,"rejected":rejected,"scope":"occurrence","from":a["from"],"to":a["to"],"note":"Une proposition porte sur un seul créneau."}),
        )
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn demo() -> Demo {
        Demo::at(
            Value::Null,
            crate::ui::original::demo::time("01/03/2024 16:00").unwrap(),
        )
        .unwrap()
    }
    #[test]
    fn shift_is_atomic_and_undo_restores_all_but_not_old_versions() {
        let mut d = demo();
        let rows = d
            .visits()
            .unwrap()
            .into_iter()
            .filter(|v| !v.series)
            .take(2)
            .collect::<Vec<_>>();
        let items=rows.iter().map(|r|json!({"id":r.id,"occurrenceKey":r.key,"originalStartLocal":format_local(r.start),"expectedRevision":r.rev})).collect::<Vec<_>>();
        let a = json!({"items":items,"minutes":15,"preview":true});
        let mut stale = a.clone();
        stale["items"][1]["expectedRevision"] = json!(400);
        assert!(d.shift(&stale).is_err());
        assert!(d.book.versions.is_empty());
        let p = d.shift(&a).unwrap();
        assert!(d.book.versions.is_empty());
        let req = json!({"token":p["token"],"allowConflicts":true,"conflictFingerprint":p["conflictFingerprint"]});
        let m = d.shift(&req).unwrap();
        assert_eq!(m["saved"], true);
        assert!(d.shift(&req).is_err());
        for old in &rows {
            let new = d.book.versions[&old.id].1.as_ref().unwrap();
            assert_eq!(new.start, old.start + TimeDelta::minutes(15));
        }
        let undo = json!({"token":m["undoToken"]});
        d.edit_booking("calendar.undo", &undo).unwrap();
        assert!(d.edit_booking("calendar.undo", &undo).is_err());
        for old in &rows {
            let new = d.book.versions[&old.id].1.as_ref().unwrap();
            assert_eq!(new.start, old.start);
            assert_eq!(new.rev, old.rev + 2);
        }
    }
    #[test]
    fn reminders_half_open_and_suggestions_are_read_only() {
        let d = demo();
        let v = d
            .visits()
            .unwrap()
            .into_iter()
            .find(|v| !v.series && !matches!(v.state, "done" | "cancelled") && v.row.is_some())
            .unwrap();
        let a = json!({"scope":"all"});
        let due = |at| {
            d.reminders(&a, at).unwrap()["items"]
                .as_array()
                .unwrap()
                .iter()
                .any(|item| item["id"] == v.id)
        };
        assert!(!due(v.start_utc - TimeDelta::minutes(31)));
        assert!(due(v.start_utc - TimeDelta::minutes(30)));
        assert!(!due(v.end_utc));
        assert_eq!(d.reminders(&json!({}), v.start_utc).unwrap()["count"], 0);
        let sug=d.suggest_booking(&json!({"from":v.start.date().to_string(),"to":(v.start.date()+TimeDelta::days(4)).to_string(),"intervention":v.value(&d),"expectedRevision":v.rev,"limit":2})).unwrap();
        assert_eq!(sug["suggestions"].as_array().unwrap().len(), 2);
        assert!(d.book.versions.is_empty());
    }
}
