//! Rank one proposed slot. The UI can hide reservations but cannot remove
//! them from the overlap, travel, deadline or capacity checks.
use super::*;
use chrono::{NaiveDateTime, Timelike};

pub(super) const RANGE: &str =
    "La vue accepte une période de 1 à 31 jours, avec une fin exclusive.";
const DURATION: &str = "Les propositions automatiques concernent les interventions d’une journée maximum avec un intervalle local positif.";
const ROOM: &str = "Choisissez une salle du référentiel et les participants sur place.";
const NO_DATA: &str = "Données de calendrier absentes ou trop volumineuses.";
// The reference raises a platform-localized JsonException at the root.
pub(super) const ROOMS_TYPE: &str = "La liste des salles compatibles est invalide.";
const KEY: &str = "@temporary-slot";

pub(super) fn intervention(a: &Value, default_zone: &str) -> Local<Intervention> {
    let value = input(a, default_zone)?;
    if !value.valid(false) {
        return Err(INVALID);
    }
    Ok(value)
}
pub(super) fn input(a: &Value, default_zone: &str) -> Local<Intervention> {
    let raw = &a["intervention"];
    let input = raw.as_object().ok_or(NO_DATA)?;
    if raw.to_string().encode_utf16().count() > 2 * 1024 * 1024 {
        return Err(NO_DATA);
    }
    // Defaults mirror CalendarIntervention. Original editor requests omit
    // seriesId and occurrenceOffset for newly-created appointments.
    let mut fields = json!({"revision":0,"seriesId":"","occurrenceOffset":0,"title":"Nouvelle intervention",
        "kind":"intervention","state":"planned","timeZoneId":default_zone,"allDay":false,"remote":false,
        "participantKeys":[],"tickets":[],"siteId":"","location":"","address":"","notes":"","contact":"",
        "equipment":"","requiredSkills":[],"travelBeforeMinutes":0,"travelAfterMinutes":0,"exceptions":[],"history":[]});
    let object = fields.as_object_mut().ok_or(INVALID)?;
    object.extend(input.clone());
    if !input.contains_key("id") {
        object.insert("id".into(), json!(team::guid()?));
    }
    let mut value: Intervention = serde_json::from_value(fields).map_err(|_| INVALID)?;
    value.time_zone_id = zone(&value.time_zone_id)?.name().to_owned();
    Ok(value)
}

pub(super) struct Inputs<'a> {
    pub window: &'a Range,
    pub resources: &'a [Value],
    pub sites: &'a [Value],
    pub context: &'a view::Context<'a>,
    pub tours: &'a [Value],
}

struct Candidate {
    local: NaiveDateTime,
    start: Instant,
    end: Instant,
    messages: Vec<(String, String)>,
}

fn intersection(a: Instant, b: Instant, event: &Event) -> bool {
    a < event.end && b > event.start
}

fn problem(issue: &Value) -> Local<(&str, &str)> {
    Ok((
        issue["kind"].as_str().ok_or(INVALID)?,
        issue["message"].as_str().ok_or(INVALID)?,
    ))
}

fn reject(
    start: NaiveDateTime,
    end: NaiveDateTime,
    blockers: &[(&str, &str)],
    alt: Option<&Value>,
) -> Value {
    let mut kinds: Vec<(&str, usize)> = vec![];
    let mut reasons = vec![];
    for &(k, message) in blockers {
        if let Some((_, n)) = kinds.iter_mut().find(|(kind, _)| *kind == k) {
            *n += 1
        } else {
            kinds.push((k, 1))
        }
        if !reasons.contains(&message) {
            reasons.push(message)
        }
    }
    let constraints = kinds
        .into_iter()
        .map(|(kind, count)| json!({"kind":kind,"count":count}))
        .collect::<Vec<_>>();
    json!({"startLocal":calendar::format_local(start),"endLocal":calendar::format_local(end),"constraints":constraints,
        "reasons":reasons,"alternative":alt.map(|site|&site["id"]),"room":alt.map(|site|&site["name"])})
}

impl Inputs<'_> {
    pub(super) fn suggest(&self, a: &Value, v: Intervention, all: &[Event]) -> Local<Value> {
        if a.get("originalStartLocal").is_some_and(|s| {
            !s.is_null() && s.as_str().is_none_or(|v| v.encode_utf16().count() > 16)
        }) {
            return Err("Champ texte invalide : originalStartLocal");
        }
        let exclusive = match a.get("exclusiveRoom") {
            None => false,
            Some(Value::Bool(b)) => *b,
            _ => return Err("Choix invalide : exclusiveRoom"),
        };
        let room = |id: &str| self.sites.iter().find(|site| site["id"] == id);
        let mut alternatives = vec![];
        if exclusive {
            if v.remote || v.participant_keys.is_empty() || room(&v.site_id).is_none() {
                return Err(ROOM);
            }
            let rooms = a
                .get("compatibleRooms")
                .ok_or("Champ requis : compatibleRooms")?;
            if rooms.is_null() {
                return Err("Données absentes ou illisibles.");
            }
            let mut seen = BTreeSet::new();
            for id in rooms.as_array().ok_or(ROOMS_TYPE)? {
                if id.is_null() {
                    continue;
                }
                let id = id.as_str().ok_or(ROOMS_TYPE)?;
                if !id.is_empty()
                    && seen.insert(id)
                    && id != v.site_id
                    && let Some(site) = room(id)
                {
                    alternatives.push(site)
                }
            }
        }
        let max = match a.get("limit") {
            None => 8,
            Some(n) => n
                .as_u64()
                .filter(|n| (1..=30).contains(n))
                .ok_or("Valeur numérique hors limites : limit")? as usize,
        };
        let requested = calendar::parse_local(&v.start_local)?;
        let duration = calendar::parse_local(&v.end_local)? - requested;
        if duration <= TimeDelta::zero() || duration > TimeDelta::days(1) {
            return Err(DURATION);
        }
        let tz = zone(&v.time_zone_id)?;
        let lower = self.window.start.with_timezone(&tz).naive_local();
        let upper = self.window.end.with_timezone(&tz).naive_local();
        let first = lower + TimeDelta::minutes(i64::from((15 - lower.minute() % 15) % 15));
        let requested_slot =
            (requested >= lower && requested + duration <= upper).then_some(requested);
        let rest = (0..3100)
            .map(|i| first + TimeDelta::minutes(i * 15))
            .take_while(|t| *t + duration <= upper)
            .filter(|t| *t != requested);
        let mut accepted = vec![];
        let mut rejected = vec![];
        let confirmed = exclusive || v.participant_keys.len() > 1 || !v.required_skills.is_empty();
        let participants = v
            .participant_keys
            .iter()
            .map(String::as_str)
            .collect::<Vec<_>>();
        let people = self
            .resources
            .iter()
            .filter(|r| participants.iter().any(|k| r["key"] == *k))
            .cloned()
            .collect::<Vec<_>>();
        let existing = all
            .iter()
            .filter(|e| e.record["interventionId"] != v.id && e.record["state"] != "cancelled")
            .collect::<Vec<_>>();
        let relevant = existing
            .iter()
            .copied()
            .filter(|e| {
                participants
                    .iter()
                    .any(|k| e.contains("participantKeys", k))
            })
            .collect::<Vec<_>>();
        let mut event = Event {
            key: KEY.into(),
            start: self.window.start,
            end: self.window.end,
            record: json!({"state":v.state,"kind":v.kind,"participantKeys":v.participant_keys,"tickets":v.tickets,
                "siteId":v.site_id,"remote":v.remote,"timeZoneId":v.time_zone_id,
                "requiredSkills":v.required_skills,"travelBeforeMinutes":v.travel_before_minutes,"travelAfterMinutes":v.travel_after_minutes}),
        };
        for local in requested_slot.into_iter().chain(rest).take(3100) {
            let finish = local + duration;
            if local != requested
                && if v.all_day {
                    local.time() != NaiveTime::MIN
                } else {
                    local.hour() < 7
                        || local.date() != finish.date()
                        || finish.time().num_seconds_from_midnight() > 20 * 3600
                }
            {
                continue;
            }
            let (Ok(begin), Ok(end)) = (
                calendar::resolve_local(local, &tz, v.start_offset_minutes),
                calendar::resolve_local(finish, &tz, v.end_offset_minutes),
            ) else {
                continue;
            };
            if begin >= end || begin >= self.window.end || end <= self.window.start {
                continue;
            }
            event.start = begin;
            event.end = end;
            event.record["startLocal"] = json!(calendar::format_local(local));
            event.record["endLocal"] = json!(calendar::format_local(finish));
            let nearby = relevant
                .iter()
                .copied()
                .filter(|row| {
                    intersection(begin - TimeDelta::days(2), end + TimeDelta::days(2), row)
                })
                .chain([&event])
                .collect();
            let issues = issues::candidate(self.context, nearby, &people)?;
            let mut messages = vec![];
            let mut blockers = vec![];
            for issue in &issues {
                if !issue["occurrenceKeys"]
                    .as_array()
                    .is_some_and(|ids| ids.iter().any(|id| id == KEY))
                {
                    continue;
                }
                let (kind, msg) = problem(issue)?;
                if matches!(issue["severity"].as_str(), Some("danger" | "warning"))
                    || confirmed && matches!(kind, "skills" | "unknownAvailability")
                {
                    blockers.push((kind, msg))
                } else if issue["severity"] == "info" {
                    messages.push((kind.to_owned(), msg.to_owned()))
                }
            }
            for issue in self.tours {
                if participants.iter().any(|p| issue["participantKey"] == *p) {
                    let time = |k: &str| {
                        issue[k]
                            .as_str()
                            .and_then(|s| s.parse::<Instant>().ok())
                            .ok_or(INVALID)
                    };
                    if begin < time("endUtc")? && end > time("startUtc")? {
                        blockers.push(problem(issue)?)
                    }
                }
            }
            let occupied = |site: &str| {
                existing.iter().any(|row| {
                    row.record["remote"] != true
                        && row.record["siteId"] == site
                        && intersection(begin, end, row)
                })
            };
            if exclusive && occupied(&v.site_id) {
                blockers.push(("room", "La salle est occupée."))
            }
            if blockers.is_empty() {
                accepted.push(Candidate {
                    local,
                    start: begin,
                    end,
                    messages,
                });
            } else {
                let mut alt = None;
                // All non-site constraints were checked for this exact interval
                // and participant set. A different room only changes these two.
                if exclusive
                    && blockers
                        .iter()
                        .all(|(k, _)| matches!(*k, "room" | "site-closed"))
                {
                    for &site in &alternatives {
                        if !occupied(site["id"].as_str().ok_or(ROOM)?)
                            && issues::coverage::opens(site, local, finish)?
                        {
                            alt = Some(site);
                            break;
                        }
                    }
                }
                rejected.push(reject(local, finish, &blockers, alt))
            }
        }
        // Only same-person, same-site intervals can influence the ranking.
        let base = calendar::Occurrence {
            key: KEY,
            kind: &v.kind,
            state: &v.state,
            site_id: &v.site_id,
            participants: &participants,
            tickets: &[],
            start_utc: self.window.start,
            end_utc: self.window.end,
        };
        let visits = relevant
            .iter()
            .filter(|e| !v.site_id.is_empty() && e.record["siteId"] == v.site_id)
            .map(|e| calendar::Occurrence {
                key: &e.key,
                state: "planned",
                start_utc: e.start,
                end_utc: e.end,
                ..base
            })
            .collect::<Vec<_>>();
        let infos = accepted
            .iter()
            .map(|slot| {
                slot.messages
                    .iter()
                    .map(|(k, v)| (k.as_str(), v.as_str()))
                    .collect::<Vec<_>>()
            })
            .collect::<Vec<_>>();
        let eligible = accepted
            .iter()
            .zip(&infos)
            .map(|(item, info)| calendar::EligibleSlot {
                start_local: item.local,
                occurrence: calendar::Occurrence {
                    start_utc: item.start,
                    end_utc: item.end,
                    ..base
                },
                information: info,
            })
            .collect::<Vec<_>>();
        let suggestions=calendar::rank_slots(requested,&eligible,&visits,max)?.into_iter().map(|rank|{
            let item=&accepted[rank.index];
            json!({"startLocal":calendar::format_local(item.local),"endLocal":calendar::format_local(item.local+duration),
                "startUtc":stamp(item.start),"endUtc":stamp(item.end),"score":rank.score,"reasons":rank.reasons,"warnings":rank.warnings})
        }).collect::<Vec<_>>();
        Ok(
            json!({"suggestions":suggestions,"rejected":rejected,"from":self.window.from.to_string(),"to":self.window.to.to_string(),
            "scope":"occurrence","note":"Chaque proposition porte sur ce créneau. Une série complète est contrôlée lors de son enregistrement."}),
        )
    }
}

pub(in crate::ui::original) fn access(role: Role) -> Local<()> {
    if role == Role::User {
        return Err("Cette opération nécessite le profil Technicien ou Administrateur.");
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::super::tests::{compare, plan};
    use super::*;
    fn fixture() -> Value {
        serde_json::from_str(
            include_str!("../../../../../../../../parity/agendaslots-session.json")
                .trim_start_matches('\u{feff}'),
        )
        .unwrap()
    }
    fn context(plan: &Plan) -> view::Context<'_> {
        view::Context {
            plan,
            tours: None,
            settings: &Value::Null,
            catalog: &[],
            due: &[],
            teams: &[],
            personal: "",
            loaded: false,
            revision: 0,
            now: "2040-01-03T11:00:00Z".parse().unwrap(),
            zone: "Europe/Paris",
            simulated: false,
        }
    }
    #[test]
    fn slots_640_compare_all_candidates_and_rejections_with_and_without_existing_bookings() {
        let f = fixture();
        let calls = f["calls"].as_array().unwrap();
        assert_eq!(calls.len(), 18);
        for (i, c) in calls.iter().enumerate() {
            let plan = plan(&f, c["count"].as_u64().unwrap() as usize);
            let ctx = context(&plan);
            let role = if c["role"] == "user" {
                Role::User
            } else {
                Role::Tech
            };
            let result =
                access(role).and_then(|_| ctx.render("calendar.suggest", &c["input"], None));
            assert_eq!(c["delta"], 0);
            match result {
                Ok(answer) => {
                    assert_eq!(c["error"], "", "{i}");
                    compare(&format!("suggestion {i}"), &answer, &c["answer"]);
                }
                Err(e) => assert_eq!(e, c["error"], "suggestion {i}"),
            }
        }
    }

    #[test]
    fn editor_omits_series_fields_and_cannot_supply_a_fake_booking_or_unchecked_room() {
        let f = fixture();
        let plan = plan(&f, 1);
        let mut a = f["calls"][12]["input"].clone();
        let item = a["intervention"].as_object_mut().unwrap();
        item.remove("seriesId");
        item.remove("occurrenceOffset");
        a["existing"] = json!([]);
        let answer = context(&plan).render("calendar.suggest", &a, None).unwrap();
        assert_eq!(answer, f["calls"][12]["answer"]);
        a["exclusiveRoom"] = json!(true);
        a["intervention"]["siteId"] = json!("foreign");
        a["sites"] = json!([{"id":"foreign"}]);
        assert_eq!(
            context(&plan).render("calendar.suggest", &a, None),
            Err(ROOM)
        );
    }
}
