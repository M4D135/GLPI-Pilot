//! In-memory calendar conflicts and resource availability wiring against Demo's real diary.
//! Reuses `Demo::diary` and `Demo::edit_booking` directly; requires no private diary fields.
use super::{BAD, Demo, Local, team};
use chrono::{Duration, NaiveDate};
use glpi_pilot::calendar;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};
use std::time::{Duration as StdDuration, Instant};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "calendar.conflicts.list",
    "calendar.conflicts.get",
    "calendar.conflicts.resolve",
    "calendar.resource.save",
];

const REVIEW_TTL: StdDuration = StdDuration::from_secs(1200);
const ERR_GROUP_MISSING: &str = "Cette modification partagée n’est plus disponible pour examen.";
const ERR_REVIEW_EXPIRED: &str =
    "Cette comparaison a expiré ou le stockage a changé. Ouvrez à nouveau les versions à examiner.";
const ERR_BAD_CHOICE: &str = "Choisissez la version actuelle ou la proposition conservée.";
const ERR_CHANGED: &str =
    "Le planning a changé depuis la comparaison. Rechargez les versions avant de choisir.";
const ERR_GROUP_CHANGED: &str = "Les versions conservées ont changé. Rechargez leur comparaison.";
const ERR_MERGE_GROUPED: &str = "Les modifications groupées restent indissociables.";
const ERR_MERGE_FIELDS: &str = "Arbitrez chaque différence avant de confirmer la fusion.";
const ERR_MERGE_SERIES: &str = "Une série doit être rapprochée dans son intégralité.";
const ERR_RESOURCE_REV: &str = "Les disponibilités de ce technicien ont changé. Rechargez la vue.";
const ERR_RESOURCE_BAD: &str = "Vérifiez le nom, le fuseau et les disponibilités du technicien.";

#[derive(Default)]
pub(super) struct State {
    initialized: bool,
    groups: Vec<ConflictGroup>,
    reviews: BTreeMap<String, ConflictReview>,
    resources: BTreeMap<String, StoredResource>,
}

#[derive(Clone)]
struct ConflictGroup {
    id: String,
    recorded_at: String,
    resolved: bool,
    members: Vec<ConflictMember>,
}

#[derive(Clone)]
struct ConflictMember {
    item_id: String,
    incoming: Value,
    reason: String,
}

struct ConflictReview {
    group_id: String,
    group_hash: String,
    expires: Instant,
    expected: BTreeMap<String, u64>,
}

#[derive(Clone)]
struct StoredResource {
    revision: u64,
    #[allow(dead_code)]
    value: Value,
}

fn opt_text<'a>(a: &'a Value, key: &str, max_utf16: usize) -> Local<&'a str> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= max_utf16 && !s.contains('\0') => {
            Ok(s.trim())
        }
        _ => Err(BAD),
    }
}

fn opt_usize(a: &Value, key: &str, default: usize, min: usize, max: usize) -> Local<usize> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(default),
        Some(v) => {
            let n = usize::try_from(v.as_u64().ok_or(BAD)?).map_err(|_| BAD)?;
            if (min..=max).contains(&n) {
                Ok(n)
            } else {
                Err(BAD)
            }
        }
    }
}

fn group_digest(members: &[ConflictMember]) -> String {
    let payload: Vec<Value> = members
        .iter()
        .map(|m| json!([m.item_id, m.incoming, m.reason]))
        .collect();
    crate::document::hash(json!(payload).to_string())
}

fn conflict_version(item: &Value, author: &str, updated_at: &str) -> Value {
    let interv = &item["intervention"];
    json!({
        "id": interv["id"],
        "kind": "calendar-intervention",
        "title": interv["title"],
        "revision": item["revision"],
        "deleted": item["deleted"] == true,
        "author": author,
        "updatedAt": updated_at,
        "intervention": interv,
        "resource": Value::Null
    })
}

fn suggest_fields(current: &Value, incoming: &Value) -> Value {
    let mut out = serde_json::Map::new();
    let groups: [(&str, &[&str]); 5] = [
        (
            "schedule",
            &[
                "startLocal",
                "endLocal",
                "timeZoneId",
                "startOffsetMinutes",
                "endOffsetMinutes",
                "allDay",
            ],
        ),
        ("place", &["siteId", "location", "address", "remote"]),
        ("participants", &["participantKeys"]),
        ("notes", &["notes"]),
        (
            "details",
            &[
                "title",
                "kind",
                "state",
                "tickets",
                "contact",
                "equipment",
                "requiredSkills",
                "travelBeforeMinutes",
                "travelAfterMinutes",
                "reminderMinutes",
            ],
        ),
    ];
    for (name, keys) in groups {
        let same = keys.iter().all(|k| current[k] == incoming[k]);
        if same {
            out.insert(name.to_owned(), json!("current"));
        }
    }
    Value::Object(out)
}

fn merge_fields(a: &Value, current: &Value, incoming: &Value) -> Local<Value> {
    if !current["recurrence"].is_null() || !incoming["recurrence"].is_null() {
        return Err(ERR_MERGE_SERIES);
    }
    let fields = a
        .get("fields")
        .and_then(Value::as_object)
        .ok_or(ERR_MERGE_FIELDS)?;

    let take = |name: &str| -> Local<bool> {
        match fields.get(name).and_then(Value::as_str) {
            Some("current") => Ok(false),
            Some("incoming") => Ok(true),
            _ => Err(ERR_MERGE_FIELDS),
        }
    };

    let mut merged = current.clone();
    let groups: [(&str, &[&str]); 5] = [
        (
            "schedule",
            &[
                "startLocal",
                "endLocal",
                "timeZoneId",
                "startOffsetMinutes",
                "endOffsetMinutes",
                "allDay",
            ],
        ),
        ("place", &["siteId", "location", "address", "remote"]),
        ("participants", &["participantKeys"]),
        ("notes", &["notes"]),
        (
            "details",
            &[
                "title",
                "kind",
                "state",
                "tickets",
                "contact",
                "equipment",
                "requiredSkills",
                "travelBeforeMinutes",
                "travelAfterMinutes",
                "reminderMinutes",
            ],
        ),
    ];

    for (group_name, props) in groups {
        if take(group_name)? {
            for prop in props {
                merged[*prop] = incoming[*prop].clone();
            }
        }
    }
    Ok(merged)
}

fn validate_resource(raw: &Value) -> Local<(String, String, Value)> {
    let obj = raw.as_object().ok_or(ERR_RESOURCE_BAD)?;
    let key = obj
        .get("key")
        .and_then(Value::as_str)
        .map(str::trim)
        .filter(|s| !s.is_empty() && s.encode_utf16().count() <= 120 && !s.contains('\0'))
        .ok_or(ERR_RESOURCE_BAD)?;
    let label = obj
        .get("label")
        .and_then(Value::as_str)
        .map(str::trim)
        .filter(|s| !s.is_empty() && s.encode_utf16().count() <= 200 && !s.contains('\0'))
        .ok_or(ERR_RESOURCE_BAD)?;
    let tz = obj
        .get("timeZoneId")
        .and_then(Value::as_str)
        .map(str::trim)
        .filter(|s| !s.is_empty() && s.encode_utf16().count() <= 120)
        .ok_or(ERR_RESOURCE_BAD)?;
    if tz.parse::<chrono_tz::Tz>().is_err() {
        return Err(ERR_RESOURCE_BAD);
    }
    let active = obj
        .get("active")
        .map_or(Some(true), Value::as_bool)
        .ok_or(ERR_RESOURCE_BAD)?;

    let mut team_keys = Vec::new();
    if let Some(arr) = obj.get("teamKeys") {
        let list = arr
            .as_array()
            .filter(|a| a.len() <= 100)
            .ok_or(ERR_RESOURCE_BAD)?;
        for item in list {
            let k = item
                .as_str()
                .map(str::trim)
                .filter(|s| !s.is_empty() && s.encode_utf16().count() <= 120)
                .ok_or(ERR_RESOURCE_BAD)?;
            team_keys.push(k.to_owned());
        }
    }

    let mut work_periods = Vec::new();
    if let Some(arr) = obj.get("workPeriods") {
        let list = arr
            .as_array()
            .filter(|a| a.len() <= 70)
            .ok_or(ERR_RESOURCE_BAD)?;
        for item in list {
            let day = item
                .get("day")
                .and_then(Value::as_u64)
                .ok_or(ERR_RESOURCE_BAD)?;
            let start = item
                .get("startMinute")
                .and_then(Value::as_u64)
                .ok_or(ERR_RESOURCE_BAD)?;
            let end = item
                .get("endMinute")
                .and_then(Value::as_u64)
                .ok_or(ERR_RESOURCE_BAD)?;
            if !(1..=7).contains(&day) || start >= end || end > 1440 {
                return Err(ERR_RESOURCE_BAD);
            }
            let cap = match item.get("capacityMinutes") {
                None | Some(Value::Null) => Value::Null,
                Some(v) => {
                    let c = v.as_u64().filter(|&n| n <= 1440).ok_or(ERR_RESOURCE_BAD)?;
                    json!(c)
                }
            };
            work_periods.push(json!({
                "day": day,
                "startMinute": start,
                "endMinute": end,
                "capacityMinutes": cap
            }));
        }
    }

    let mut capacity_days = Vec::new();
    let mut seen_dates = BTreeSet::new();
    if let Some(arr) = obj.get("capacityDays") {
        let list = arr
            .as_array()
            .filter(|a| a.len() <= 366)
            .ok_or(ERR_RESOURCE_BAD)?;
        for item in list {
            let d = item
                .get("date")
                .and_then(Value::as_str)
                .map(str::trim)
                .ok_or(ERR_RESOURCE_BAD)?;
            NaiveDate::parse_from_str(d, "%Y-%m-%d").map_err(|_| ERR_RESOURCE_BAD)?;
            if !seen_dates.insert(d.to_owned()) {
                return Err(ERR_RESOURCE_BAD);
            }
            let read_half = |k: &str| -> Local<Value> {
                match item.get(k) {
                    None | Some(Value::Null) => Ok(Value::Null),
                    Some(v) => {
                        let c = v.as_u64().filter(|&n| n <= 720).ok_or(ERR_RESOURCE_BAD)?;
                        Ok(json!(c))
                    }
                }
            };
            capacity_days.push(json!({
                "date": d,
                "morningMinutes": read_half("morningMinutes")?,
                "afternoonMinutes": read_half("afternoonMinutes")?
            }));
        }
    }

    let clean = json!({
        "key": key,
        "label": label,
        "teamKeys": team_keys,
        "timeZoneId": tz,
        "active": active,
        "workPeriods": work_periods,
        "capacityDays": capacity_days,
        "capacityKnown": !work_periods.is_empty() || !capacity_days.is_empty()
    });
    Ok((key.to_owned(), label.to_owned(), clean))
}

impl State {
    pub(super) fn resource(&self, key: &str) -> Option<&Value> {
        self.resources.get(key).map(|r| &r.value)
    }
}
impl Demo {
    pub(in crate::ui::original) fn conflits(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        match op {
            "calendar.conflicts.list" => self.conflicts_list(a, rev),
            "calendar.conflicts.get" => self.conflicts_get(a, rev),
            "calendar.conflicts.resolve" => self.conflicts_resolve(a, rev),
            "calendar.resource.save" => self.resource_save(a),
            _ => Err(BAD),
        }
    }

    fn ensure_seeded_conflicts(&mut self, rev: u64) -> Local<()> {
        if self.conflits.initialized {
            return Ok(());
        }

        let from = (self.opened.date() - Duration::days(14)).to_string();
        let to = (self.opened.date() + Duration::days(30)).to_string();
        let cal = self.diary(
            "calendar.get",
            &json!({ "from": from, "to": to, "scope": "all" }),
            rev,
            None,
            self.opened,
        )?;
        self.conflits.initialized = true;
        let Some(occ) = cal["occurrences"].as_array().and_then(|arr| {
            arr.iter().find(|v| {
                v["recurrence"].is_null()
                    && v["kind"] == "intervention"
                    && v["state"] != "cancelled"
            })
        }) else {
            return Ok(());
        };
        let Some(id) = occ["interventionId"].as_str() else {
            return Ok(());
        };
        let start_s = occ["startLocal"].as_str().ok_or(BAD)?;
        let end_s = occ["endLocal"].as_str().ok_or(BAD)?;
        let start = calendar::parse_local(start_s)?;
        let end = calendar::parse_local(end_s)?;

        let mut incoming = occ.clone();
        incoming["startLocal"] = json!(calendar::format_local(start + Duration::hours(1)));
        incoming["endLocal"] = json!(calendar::format_local(end + Duration::hours(1)));
        incoming["notes"] = json!(
            "Proposition concurrente d’un autre poste (simulation) : créneau décalé d’une heure."
        );

        let group_id = team::guid()?;
        self.conflits.groups.push(ConflictGroup {
            id: group_id,
            recorded_at: team::stamp(),
            resolved: false,
            members: vec![ConflictMember {
                item_id: id.to_owned(),
                incoming,
                reason: "Modification concurrente détectée sur cette intervention.".to_owned(),
            }],
        });
        Ok(())
    }

    fn conflicts_list(&mut self, a: &Value, rev: u64) -> Local<Value> {
        self.ensure_seeded_conflicts(rev)?;
        let offset = opt_usize(a, "offset", 0, 0, 100_000)?;
        let limit = opt_usize(a, "limit", 20, 1, 50)?;
        let unresolved: Vec<&ConflictGroup> = self
            .conflits
            .groups
            .iter()
            .filter(|g| !g.resolved)
            .collect();
        let total = unresolved.len();
        let page: Vec<Value> = unresolved
            .into_iter()
            .skip(offset)
            .take(limit)
            .map(|g| {
                json!({
                    "id": g.id,
                    "title": format!("Modification de {} élément(s) du planning", g.members.len()),
                    "recordedAt": g.recorded_at,
                    "itemCount": g.members.len(),
                    "reason": "Des modifications simultanées ont été conservées pour examen commun.",
                    "resolved": g.resolved
                })
            })
            .collect();
        let has_more = page.len() == limit && offset + limit < total;
        Ok(json!({
            "groups": page,
            "total": total,
            "offset": offset,
            "limit": limit,
            "hasMore": has_more
        }))
    }

    pub(super) fn export_versions(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let token = opt_text(a, "token", 32)?;
        let review = self
            .conflits
            .reviews
            .get(token)
            .filter(|r| r.expires > Instant::now())
            .ok_or(ERR_REVIEW_EXPIRED)?;
        let group = self
            .conflits
            .groups
            .iter()
            .find(|g| g.id == review.group_id && !g.resolved)
            .ok_or(ERR_GROUP_MISSING)?;
        if group_digest(&group.members) != review.group_hash {
            return Err(ERR_GROUP_CHANGED);
        }
        let request = json!({"id":group.id});
        let mut data = self.conflicts_get(&request, rev)?;
        let temp = data
            .as_object_mut()
            .ok_or(BAD)?
            .remove("token")
            .ok_or(BAD)?;
        let fresh = self
            .conflits
            .reviews
            .remove(temp.as_str().ok_or(BAD)?)
            .ok_or(ERR_REVIEW_EXPIRED)?;
        if self
            .conflits
            .reviews
            .get(token)
            .is_none_or(|review| review.expected != fresh.expected)
        {
            return Err(ERR_CHANGED);
        }
        Ok(data)
    }
    fn conflicts_get(&mut self, a: &Value, rev: u64) -> Local<Value> {
        self.ensure_seeded_conflicts(rev)?;
        let id = opt_text(a, "id", 80)?;
        let group = self
            .conflits
            .groups
            .iter()
            .find(|g| g.id == id && !g.resolved)
            .cloned()
            .ok_or(ERR_GROUP_MISSING)?;

        let mut expected = BTreeMap::new();
        let mut items = Vec::with_capacity(group.members.len());
        for member in &group.members {
            let live = self.diary(
                "calendar.item",
                &json!({ "id": member.item_id }),
                rev,
                None,
                self.opened,
            )?;
            let cur_rev = live["revision"].as_u64().ok_or(BAD)?;
            expected.insert(member.item_id.clone(), cur_rev);
            let incoming_wrap = json!({
                "intervention": member.incoming,
                "revision": cur_rev,
                "deleted": false
            });
            let suggestions = suggest_fields(&live["intervention"], &member.incoming);
            items.push(json!({
                "id": member.item_id,
                "current": conflict_version(&live, "Poste local", &group.recorded_at),
                "incoming": conflict_version(&incoming_wrap, "Autre poste (simulation)", &group.recorded_at),
                "suggestions": suggestions,
                "reason": member.reason
            }));
        }

        let now = Instant::now();
        self.conflits.reviews.retain(|_, r| r.expires > now);
        while self.conflits.reviews.len() >= 10 {
            if let Some(first_key) = self.conflits.reviews.keys().next().cloned() {
                self.conflits.reviews.remove(&first_key);
            }
        }
        let token = team::guid()?;
        self.conflits.reviews.insert(
            token.clone(),
            ConflictReview {
                group_id: group.id.clone(),
                group_hash: group_digest(&group.members),
                expires: now + REVIEW_TTL,
                expected,
            },
        );
        Ok(json!({
            "id": group.id,
            "recordedAt": group.recorded_at,
            "reason": "Examinez l’ensemble de cette modification. Le choix s’applique à tous ses éléments dans une seule transaction.",
            "items": items,
            "token": token
        }))
    }

    fn conflicts_resolve(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let token = opt_text(a, "token", 32)?;
        let choice = opt_text(a, "choice", 20)?;
        if !matches!(choice, "current" | "incoming" | "merge") {
            return Err(ERR_BAD_CHOICE);
        }
        let review = self
            .conflits
            .reviews
            .get(token)
            .filter(|r| r.expires > Instant::now())
            .ok_or(ERR_REVIEW_EXPIRED)?;
        let group_id = review.group_id.clone();
        let expected_hash = review.group_hash.clone();
        let expected_revs = review.expected.clone();

        let group = self
            .conflits
            .groups
            .iter()
            .find(|g| g.id == group_id && !g.resolved)
            .cloned()
            .ok_or(ERR_GROUP_MISSING)?;
        if group_digest(&group.members) != expected_hash {
            return Err(ERR_GROUP_CHANGED);
        }
        if choice == "merge" && group.members.len() != 1 {
            return Err(ERR_MERGE_GROUPED);
        }

        let mut planned: Vec<(Value, u64)> = Vec::new();
        for member in &group.members {
            let live = self.diary(
                "calendar.item",
                &json!({ "id": member.item_id }),
                rev,
                None,
                self.opened,
            )?;
            let live_rev = live["revision"].as_u64().ok_or(BAD)?;
            let exp_rev = expected_revs
                .get(&member.item_id)
                .copied()
                .ok_or(ERR_CHANGED)?;
            if live_rev != exp_rev {
                return Err(ERR_CHANGED);
            }
            if choice == "merge" {
                let merged = merge_fields(a, &live["intervention"], &member.incoming)?;
                planned.push((merged, exp_rev));
            } else if choice == "incoming" {
                planned.push((member.incoming.clone(), exp_rev));
            }
        }

        let allow_conflicts = a
            .get("allowConflicts")
            .and_then(Value::as_bool)
            .unwrap_or(false);
        let fingerprint = opt_text(a, "conflictFingerprint", 128)?;

        for (target, exp_rev) in planned {
            let save_res = self.edit_booking(
                "calendar.save",
                &json!({
                    "intervention": target,
                    "expectedRevision": exp_rev,
                    "allowConflicts": allow_conflicts,
                    "conflictFingerprint": fingerprint
                }),
            )?;
            if save_res["saved"] != true {
                return Ok(json!({
                    "resolved": false,
                    "requiresConfirmation": save_res["requiresConfirmation"] == true,
                    "issues": save_res["issues"],
                    "conflictFingerprint": save_res["conflictFingerprint"],
                    "token": token
                }));
            }
        }

        if let Some(g) = self.conflits.groups.iter_mut().find(|g| g.id == group_id) {
            g.resolved = true;
        }
        self.conflits.reviews.remove(token);
        Ok(json!({
            "resolved": true,
            "pending": true,
            "message": "Le choix est enregistré pour l’ensemble de la modification dans la simulation locale."
        }))
    }

    fn resource_save(&mut self, a: &Value) -> Local<Value> {
        let raw = a.get("resource").ok_or(ERR_RESOURCE_BAD)?;
        let expected = a
            .get("expectedRevision")
            .and_then(Value::as_u64)
            .ok_or(ERR_RESOURCE_REV)?;
        let (key, label, mut clean) = validate_resource(raw)?;
        let current_rev = self.conflits.resources.get(&key).map_or(0, |r| r.revision);
        if expected != current_rev {
            return Err(ERR_RESOURCE_REV);
        }
        let next_rev = current_rev + 1;
        clean["revision"] = json!(next_rev);
        if current_rev == 0 && self.conflits.resources.len() >= 256 {
            return Err(ERR_RESOURCE_BAD);
        }
        if !self.seed_people.contains_key(&key) {
            self.people.created.insert(key.clone(), label);
        }
        self.conflits.resources.insert(
            key.clone(),
            StoredResource {
                revision: next_rev,
                value: clean.clone(),
            },
        );
        Ok(json!({
            "saved": true,
            "revision": next_rev,
            "resource": clean
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::super::time;
    use super::*;

    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    #[test]
    fn conflicts_list_get_and_resolve_incoming_updates_real_diary() {
        let mut d = demo();
        let list = d
            .conflits("calendar.conflicts.list", &json!({}), 1)
            .unwrap();
        assert_eq!(list["total"], 1);
        let group_id = list["groups"][0]["id"].as_str().unwrap().to_owned();

        let detail = d
            .conflits("calendar.conflicts.get", &json!({ "id": group_id }), 1)
            .unwrap();
        let token = detail["token"].as_str().unwrap().to_owned();
        let item_id = detail["items"][0]["id"].as_str().unwrap().to_owned();
        let incoming_start = detail["items"][0]["incoming"]["intervention"]["startLocal"]
            .as_str()
            .unwrap()
            .to_owned();

        // Reject unknown choice.
        assert_eq!(
            d.conflits(
                "calendar.conflicts.resolve",
                &json!({ "token": token, "choice": "autre" }),
                1
            )
            .unwrap_err(),
            ERR_BAD_CHOICE
        );

        // Apply incoming proposal (with confirmation if calendar overlap exists).
        let first = d
            .conflits(
                "calendar.conflicts.resolve",
                &json!({ "token": token, "choice": "incoming" }),
                1,
            )
            .unwrap();
        let resolved = if first["resolved"] == true {
            first
        } else {
            d.conflits(
                "calendar.conflicts.resolve",
                &json!({
                    "token": token,
                    "choice": "incoming",
                    "allowConflicts": true,
                    "conflictFingerprint": first["conflictFingerprint"]
                }),
                1,
            )
            .unwrap()
        };
        assert_eq!(resolved["resolved"], true);

        // Real diary reflects the applied incoming startLocal and bumped revision.
        let live = d
            .diary(
                "calendar.item",
                &json!({ "id": item_id }),
                1,
                None,
                d.opened,
            )
            .unwrap();
        assert_eq!(live["intervention"]["startLocal"], incoming_start);
        assert_eq!(live["revision"], 2);

        // Resolved group disappears from unresolved list.
        let after = d
            .conflits("calendar.conflicts.list", &json!({}), 1)
            .unwrap();
        assert_eq!(after["total"], 0);
    }

    #[test]
    fn conflicts_resolve_rejects_stale_revision_after_concurrent_diary_edit() {
        let mut d = demo();
        let list = d
            .conflits("calendar.conflicts.list", &json!({}), 1)
            .unwrap();
        let group_id = list["groups"][0]["id"].as_str().unwrap().to_owned();
        let detail = d
            .conflits("calendar.conflicts.get", &json!({ "id": group_id }), 1)
            .unwrap();
        let token = detail["token"].as_str().unwrap().to_owned();
        let mut edited = detail["items"][0]["current"]["intervention"].clone();
        edited["notes"] = json!("Modifié entre-temps");
        let mut input = json!({"intervention":edited,"expectedRevision":1});
        let mut saved = d.edit_booking("calendar.save", &input).unwrap();
        if saved["requiresConfirmation"] == true {
            input["allowConflicts"] = json!(true);
            input["conflictFingerprint"] = saved["conflictFingerprint"].clone();
            saved = d.edit_booking("calendar.save", &input).unwrap();
        }
        assert_eq!(saved["saved"], true);

        assert_eq!(
            d.conflits(
                "calendar.conflicts.resolve",
                &json!({ "token": token, "choice": "current" }),
                1
            )
            .unwrap_err(),
            ERR_CHANGED
        );
    }

    #[test]
    fn resource_save_validates_fields_and_checks_expected_revision() {
        let mut d = demo();
        let bad = json!({
            "expectedRevision": 0,
            "resource": {
                "key": "manual:1",
                "label": "Alex",
                "timeZoneId": "Europe/Paris",
                "workPeriods": [{ "day": 1, "startMinute": 720, "endMinute": 540 }]
            }
        });
        assert_eq!(
            d.conflits("calendar.resource.save", &bad, 1).unwrap_err(),
            ERR_RESOURCE_BAD
        );

        let good = json!({
            "expectedRevision": 0,
            "resource": {
                "key": "manual:1",
                "label": "Alex Exemple",
                "timeZoneId": "Europe/Paris",
                "active": true,
                "teamKeys": [],
                "workPeriods": [{ "day": 1, "startMinute": 540, "endMinute": 720, "capacityMinutes": 180 }],
                "capacityDays": [{ "date": "2024-03-04", "morningMinutes": 180, "afternoonMinutes": 0 }]
            }
        });
        let saved = d.conflits("calendar.resource.save", &good, 1).unwrap();
        assert_eq!(saved["saved"], true);
        assert_eq!(saved["revision"], 1);
        assert_eq!(
            d.people.created.get("manual:1").map(String::as_str),
            Some("Alex Exemple")
        );

        // Stale revision rejected.
        assert_eq!(
            d.conflits("calendar.resource.save", &good, 1).unwrap_err(),
            ERR_RESOURCE_REV
        );
    }
}
