//! InterventionCalendarConstraints and CalendarExtraIssues.
//! Compute on the whole window. The caller filters by visible keys afterwards.
use super::*;
use chrono::{Datelike, TimeZone};
pub(super) mod coverage;

const INTERVAL: &str = "Une réservation contient un intervalle invalide.";
const RESOURCE: &str = "Ressource de planning invalide.";
const PERIOD: &str = "Une plage de présence ou sa capacité est invalide.";
const PERIOD_OVERLAP: &str = "Deux plages de présence de cette ressource se chevauchent.";
const EXCEPTION: &str = "Une exception de capacité est invalide ou dupliquée.";
const RANGE: &str = "Période de capacité trop étendue.";
const TOO_MANY: &str = "Trop de conflits à détailler ; réduisez le périmètre du calendrier.";

// Parse with the same mapping and extraction offset as the active source.
// No wall-clock date is guessed from the timezone of the current technician.
pub(super) fn deadlines(file: &LocalFileState, catalog: &[Value]) -> Local<Vec<Value>> {
    let offset = *DateTime::parse_from_rfc3339(&file.loaded_at)
        .map_err(|_| ERR_DATE)?
        .offset();
    Ok(catalog
        .iter()
        .filter_map(|row| {
            let due = row["due"].as_str().filter(|s| !s.trim().is_empty())?;
            let local = file.mapping.date_at(due, offset)?;
            let instant = offset.from_local_datetime(&local).single()?.to_utc();
            Some(json!({"key":row["key"],"dueUtc":instant.to_rfc3339()}))
        })
        .collect())
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Period {
    day: u32,
    start_minute: i64,
    end_minute: i64,
    capacity_minutes: Option<i64>,
}
#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Day {
    morning_minutes: Option<i64>,
    afternoon_minutes: Option<i64>,
}
struct Resource<'a> {
    name: &'a str,
    active: bool,
    tz: Tz,
    periods: Vec<Period>,
    days: BTreeMap<NaiveDate, Day>,
    skills: BTreeSet<String>,
}

impl<'a> Resource<'a> {
    fn parse(r: &'a Value) -> Local<Self> {
        let name = r["label"]
            .as_str()
            .filter(|s| label(s, 300))
            .ok_or(RESOURCE)?;
        let people = r["teamKeys"].as_array().ok_or(RESOURCE)?;
        let periods = r["workPeriods"].as_array().ok_or(RESOURCE)?;
        let days = r["capacityDays"].as_array().ok_or(RESOURCE)?;
        if people.len() > 100
            || people
                .iter()
                .any(|k| k.as_str().is_none_or(|s| !text(s, 500, false)))
            || periods.len() > 28
            || days.len() > 732
        {
            return Err(RESOURCE);
        }
        let tz = zone(r["timeZoneId"].as_str().ok_or(ZONE)?)?;
        let mut work: Vec<Period> = Vec::new();
        for p in periods {
            let item: Period = serde_json::from_value(p.clone()).map_err(|_| PERIOD)?;
            if !(1..=7).contains(&item.day)
                || item.start_minute < 0
                || item.end_minute > 1440
                || item.end_minute <= item.start_minute
                || item
                    .capacity_minutes
                    .is_some_and(|c| c < 0 || c > item.end_minute - item.start_minute)
            {
                return Err(PERIOD);
            }
            if work.iter().any(|prev| {
                prev.day == item.day
                    && prev.start_minute < item.end_minute
                    && item.start_minute < prev.end_minute
            }) {
                return Err(PERIOD_OVERLAP);
            }
            work.push(item);
        }
        let mut exceptions = BTreeMap::new();
        for d in days {
            let date = parse_date(&d["date"]).map_err(|_| EXCEPTION)?;
            let limits: Day = serde_json::from_value(d.clone()).map_err(|_| EXCEPTION)?;
            let parts = [limits.morning_minutes, limits.afternoon_minutes];
            if parts == [None, None]
                || parts.into_iter().flatten().any(|m| !(0..=720).contains(&m))
                || exceptions.insert(date, limits).is_some()
            {
                return Err(EXCEPTION);
            }
        }
        let skills = r["skills"]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(Value::as_str)
            .map(str::to_uppercase)
            .collect();
        Ok(Self {
            name,
            active: r["active"].as_bool().ok_or(RESOURCE)?,
            tz,
            periods: work,
            days: exceptions,
            skills,
        })
    }

    fn hours(&self, day: NaiveDate) -> impl Iterator<Item = &Period> {
        self.periods
            .iter()
            .filter(move |h| h.day == day.weekday().number_from_monday())
    }
}

#[derive(Clone, Copy)]
struct Slot<'a> {
    event: &'a Event,
    from: Instant,
    until: Instant,
}
impl<'a> Slot<'a> {
    fn new(event: &'a Event) -> Local<Self> {
        let travel = |k: &str| {
            event.record[k]
                .as_i64()
                .filter(|m| (0..=1440).contains(m))
                .map(TimeDelta::minutes)
                .ok_or(INTERVAL)
        };
        if event.end <= event.start {
            return Err(INTERVAL);
        }
        Ok(Self {
            event,
            from: event
                .start
                .checked_sub_signed(travel("travelBeforeMinutes")?)
                .ok_or(INTERVAL)?,
            until: event
                .end
                .checked_add_signed(travel("travelAfterMinutes")?)
                .ok_or(INTERVAL)?,
        })
    }
    fn absence(self) -> bool {
        self.event.record["kind"] == "unavailability"
    }
}

#[derive(Default)]
struct Report {
    rows: Vec<Value>,
    bytes: usize,
}
impl Report {
    fn add(
        &mut self,
        kind: &str,
        severity: &str,
        message: String,
        person: &str,
        keys: &[&str],
        span: Option<(Instant, Instant)>,
    ) -> Local<()> {
        self.bytes = self.bytes.saturating_add(
            message.len() + person.len() + 192 + keys.iter().map(|k| k.len() + 3).sum::<usize>(),
        );
        if self.rows.len() >= 50000 || self.bytes > 32 * 1024 * 1024 {
            return Err(TOO_MANY);
        }
        self.rows.push(json!({"kind":kind,"severity":severity,"message":message,"participantKey":person,
            "occurrenceKeys":keys,"startUtc":span.map(|s|stamp(s.0)),"endUtc":span.map(|s|stamp(s.1))}));
        Ok(())
    }

    fn pairs(&mut self, person: &str, name: &str, slots: &[Slot<'_>]) -> Local<()> {
        for (i, a) in slots.iter().enumerate() {
            let cutoff = a
                .until
                .checked_add_signed(TimeDelta::days(1))
                .ok_or(INTERVAL)?;
            for b in &slots[i + 1..] {
                if b.event.start >= cutoff {
                    break;
                }
                let keys = [a.event.key.as_str(), b.event.key.as_str()];
                if b.event.start < a.event.end {
                    let (kind, message) = if a.absence() || b.absence() {
                        (
                            "unavailable",
                            format!("{name} est indisponible pendant cette intervention."),
                        )
                    } else {
                        (
                            "overlap",
                            format!("{name} a deux interventions qui se chevauchent."),
                        )
                    };
                    self.add(
                        kind,
                        "danger",
                        message,
                        person,
                        &keys,
                        Some((b.event.start, a.event.end.min(b.event.end))),
                    )?;
                } else if a.until > b.from {
                    self.add("travel","warning",format!("Le temps de déplacement déclaré entre ces interventions est insuffisant pour {name}."),person,&keys,Some((a.event.end,b.event.start)))?;
                }
            }
        }
        Ok(())
    }
}

// Local segments are counted once per participant and occurrence, independent
// of the number of tickets. A midnight endpoint reserves no time on the next day.
struct Segment<'a> {
    key: &'a str,
    low: i64,
    high: i64,
}
impl Segment<'_> {
    fn minutes(&self, lo: i64, hi: i64) -> i64 {
        (self.high.min(hi) - self.low.max(lo)).max(0)
    }
}

impl Report {
    fn availability(
        &mut self,
        person: &str,
        resource: Option<&Resource<'_>>,
        slots: &[Slot<'_>],
    ) -> Local<()> {
        let work = || slots.iter().copied().filter(|s| !s.absence());
        let Some(r) = resource else {
            for s in work() {
                self.add(
                    "unknownAvailability",
                    "info",
                    format!("Disponibilité non renseignée pour {person}."),
                    person,
                    &[&s.event.key],
                    None,
                )?;
            }
            return Ok(());
        };
        let name = r.name;
        if !r.active {
            for s in work() {
                self.add(
                    "inactiveResource",
                    "warning",
                    format!("{name} est une ressource désactivée."),
                    person,
                    &[&s.event.key],
                    None,
                )?;
            }
        }
        let mut segments: BTreeMap<NaiveDate, Vec<Segment<'_>>> = BTreeMap::new();
        for s in work() {
            let from = s.from.with_timezone(&r.tz).naive_local();
            let until = s.until.with_timezone(&r.tz).naive_local();
            let mut outside = false;
            let mut unknown = false;
            let mut date = from.date();
            if (until.date() - date).num_days() > 801 {
                return Err(RANGE);
            }
            while date.and_time(NaiveTime::MIN) < until {
                let midnight = date.and_time(NaiveTime::MIN);
                let low = (from - midnight).num_minutes().max(0);
                let high = (until - midnight).num_minutes().min(1440);
                if high > low {
                    if let Some(first) = segments.first_key_value().map(|(d, _)| *d)
                        && (date - first).num_days().abs() > 800
                    {
                        return Err(RANGE);
                    }
                    let part = Segment {
                        key: &s.event.key,
                        low,
                        high,
                    };
                    let am = r.days.get(&date).and_then(|d| d.morning_minutes);
                    let pm = r.days.get(&date).and_then(|d| d.afternoon_minutes);
                    if r.periods.is_empty() {
                        unknown |= low < 720 && am.is_none() || high > 720 && pm.is_none();
                    } else {
                        let covered = r
                            .hours(date)
                            .map(|p| part.minutes(p.start_minute, p.end_minute))
                            .sum::<i64>();
                        outside |= covered < high - low;
                    }
                    outside |= low < 720 && am == Some(0) || high > 720 && pm == Some(0);
                    segments.entry(date).or_default().push(part);
                }
                date = date.succ_opt().ok_or(RANGE)?;
            }
            if outside {
                self.add("outsideHours","warning",format!("L’intervention dépasse les plages de présence ou empiète sur une indisponibilité déclarée de {name}."),person,&[&s.event.key],None)?;
            } else if unknown {
                self.add(
                    "unknownAvailability",
                    "info",
                    format!(
                        "Les plages de présence de {name} ne sont pas entièrement renseignées."
                    ),
                    person,
                    &[&s.event.key],
                    None,
                )?;
            }
        }
        for (day, parts) in segments {
            let mut window = |low, high, cap, description: &str| -> Local<()> {
                let mut keys = vec![];
                let mut total = 0;
                for part in &parts {
                    let reserved = part.minutes(low, high);
                    if reserved > 0 {
                        total += reserved;
                        keys.push(part.key);
                    }
                }
                if total > cap {
                    self.add("capacity","warning",format!("{name} : {total} min réservées pour {cap} min de capacité déclarée le {} ({description}).",day.format("%d/%m/%Y")),person,&keys,None)?;
                }
                Ok(())
            };
            let am = r.days.get(&day).and_then(|d| d.morning_minutes);
            let pm = r.days.get(&day).and_then(|d| d.afternoon_minutes);
            if let Some(n) = am {
                window(0, 720, n, "matin")?;
            }
            if let Some(n) = pm {
                window(720, 1440, n, "après-midi")?;
            }
            for period in r.hours(day) {
                let Some(cap) = period.capacity_minutes else {
                    continue;
                };
                let (lo, hi) = (period.start_minute, period.end_minute);
                // A half-day override replaces any overlapping capacity, even
                // for a single work period straddling noon. Never prorate it.
                if lo < 720 && am.is_some() || hi > 720 && pm.is_some() {
                    continue;
                }
                window(
                    lo,
                    hi,
                    cap,
                    &format!(
                        "{:02}:{:02}–{:02}:{:02}",
                        lo / 60,
                        lo % 60,
                        hi / 60,
                        hi % 60
                    ),
                )?;
            }
        }
        Ok(())
    }

    fn extras(
        &mut self,
        active: &[&Event],
        resources: &BTreeMap<&str, Resource<'_>>,
        catalog: &[Value],
        context: Option<&view::Context<'_>>,
    ) -> Local<()> {
        let due = catalog
            .iter()
            .filter_map(|row| {
                let key = row["key"].as_str()?;
                let value = row["dueUtc"].as_str().or_else(|| row["due"].as_str())?;
                Some((key, DateTime::parse_from_rfc3339(value).ok()?.to_utc()))
            })
            .collect::<BTreeMap<_, _>>();
        for event in active
            .iter()
            .filter(|e| e.record["kind"] != "unavailability")
        {
            let data = &event.record;
            let late = data["tickets"]
                .as_array()
                .into_iter()
                .flatten()
                .filter_map(|t| {
                    let deadline = due.get(t["key"].as_str()?)?;
                    t["id"].as_str().filter(|_| event.end > *deadline)
                })
                .take(10)
                .collect::<Vec<_>>();
            if !late.is_empty() {
                self.add("ticket-due","warning",format!("La fin prévue dépasse l’échéance lisible du relevé pour le(s) ticket(s) {}.",late.join(", ")),"",&[&event.key],None)?;
            }
            self.skills(event, resources, context)?;
            if let Some(ctx) = context {
                self.absences(event, resources, ctx)?;
            }
        }
        if let Some(ctx) = context {
            self.daily(active, resources, ctx)?;
            self.sites(active, ctx)?;
        }
        Ok(())
    }
    fn skills(
        &mut self,
        event: &Event,
        resources: &BTreeMap<&str, Resource<'_>>,
        context: Option<&view::Context<'_>>,
    ) -> Local<()> {
        let data = &event.record;
        {
            let Some(required) = data["requiredSkills"].as_array().filter(|v| !v.is_empty()) else {
                return Ok(());
            };
            let Some(people) = data["participantKeys"].as_array().filter(|v| !v.is_empty()) else {
                return Ok(());
            };
            let mut known = BTreeSet::new();
            let mut unknown = false;
            for k in people {
                let key = k.as_str().ok_or(INTERVAL)?;
                let saved = context.map_or(&[][..], |c| c.plan.directory.skills(key));
                if !saved.is_empty() {
                    known.extend(saved.iter().map(String::as_str));
                    continue;
                }
                match resources.get(key) {
                    Some(r) if !r.skills.is_empty() => {
                        known.extend(r.skills.iter().map(String::as_str))
                    }
                    _ => unknown = true,
                }
            }
            let missing = required
                .iter()
                .filter_map(Value::as_str)
                .filter(|s| !known.contains(s.to_uppercase().as_str()))
                .collect::<Vec<_>>();
            if !missing.is_empty() {
                self.add(
                    "skills",
                    if unknown { "info" } else { "warning" },
                    format!(
                        "Compétences requises non confirmées pour les participants : {}.",
                        missing.join(", ")
                    ),
                    "",
                    &[&event.key],
                    None,
                )?;
            }
        }
        Ok(())
    }
}

pub(super) fn validate_resource(resource: &Value) -> Local<()> {
    Resource::parse(resource).map(|_| ())
}

pub(super) fn contextual(
    ctx: &view::Context<'_>,
    all: &[Event],
    resources: &[Value],
) -> Local<Vec<Value>> {
    calculate(all.iter().collect(), resources, ctx.due, Some(ctx))
}

#[cfg(test)]
pub(super) fn issues(all: &[Event], resources: &[Value], catalog: &[Value]) -> Local<Vec<Value>> {
    check(all.iter().collect(), resources, catalog)
}

pub(super) fn candidate(
    ctx: &view::Context<'_>,
    nearby: Vec<&Event>,
    people: &[Value],
) -> Local<Vec<Value>> {
    calculate(nearby, people, ctx.due, Some(ctx))
}

#[cfg(test)]
fn check(all: Vec<&Event>, resources: &[Value], catalog: &[Value]) -> Local<Vec<Value>> {
    calculate(all, resources, catalog, None)
}
fn calculate(
    all: Vec<&Event>,
    resources: &[Value],
    catalog: &[Value],
    context: Option<&view::Context<'_>>,
) -> Local<Vec<Value>> {
    if all.len() > 25000 {
        return Err("Trop d’occurrences à contrôler ; réduisez la période.");
    }
    let mut roster = BTreeMap::new();
    for r in resources {
        let key = r["key"]
            .as_str()
            .filter(|s| label(s, 500))
            .ok_or(RESOURCE)?;
        if let std::collections::btree_map::Entry::Vacant(slot) = roster.entry(key) {
            slot.insert(Resource::parse(r)?);
        }
    }
    let mut keys = BTreeSet::new();
    let mut active = Vec::new();
    let mut by_person: BTreeMap<&str, Vec<Slot<'_>>> = BTreeMap::new();
    let mut order = Vec::new();
    for e in all {
        if e.record["state"] == "cancelled" || !keys.insert(&e.key) {
            continue;
        }
        let slot = Slot::new(e)?;
        active.push(e);
        let mut seen = BTreeSet::new();
        let participants = e.record["participantKeys"]
            .as_array()
            .filter(|v| v.len() <= 100)
            .ok_or(INTERVAL)?;
        for p in participants {
            let k = p.as_str().filter(|s| label(s, 500)).ok_or(INTERVAL)?;
            if seen.insert(k) {
                by_person
                    .entry(k)
                    .or_insert_with(|| {
                        order.push(k);
                        Vec::new()
                    })
                    .push(slot);
            }
        }
    }
    let mut report = Report::default();
    for k in order {
        let mut slots = by_person.remove(k).ok_or(INTERVAL)?;
        slots.sort_by(|a, b| {
            a.event
                .start
                .cmp(&b.event.start)
                .then_with(|| a.event.key.encode_utf16().cmp(b.event.key.encode_utf16()))
        });
        let resource = roster.get(k);
        report.pairs(k, resource.map_or(k, |r| r.name), &slots)?;
        report.availability(k, resource, &slots)?;
    }
    report.extras(&active, &roster, catalog, context)?;
    Ok(report.rows)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn event(row: &Value) -> Event {
        let mut record = row.clone();
        let data = record.as_object_mut().unwrap();
        data.entry("travelAfterMinutes").or_insert(json!(0));
        data.entry("travelBeforeMinutes").or_insert(json!(0));
        data.entry("participantKeys")
            .or_insert(json!(["NORA EXEMPLE"]));
        Event {
            key: row["key"].as_str().unwrap().to_owned(),
            start: row["startUtc"].as_str().unwrap().parse().unwrap(),
            end: row["endUtc"].as_str().unwrap().parse().unwrap(),
            record,
        }
    }
    fn resource() -> Value {
        json!({"key":"NORA EXEMPLE","label":"Nora Exemple","teamKeys":[],"active":true,
            "timeZoneId":"Europe/Paris","capacityDays":[],
            "workPeriods":[{"day":1,"startMinute":540,"endMinute":720,"capacityMinutes":180},
                {"day":1,"startMinute":780,"endMinute":1020,"capacityMinutes":240}]})
    }
    fn visit(key: &str, start: &str, end: &str) -> Event {
        event(
            &json!({"key":key,"kind":"intervention","state":"planned","startUtc":start,"endUtc":end}),
        )
    }
    fn kinds(values: &[Value]) -> Vec<&str> {
        values.iter().map(|x| x["kind"].as_str().unwrap()).collect()
    }
    #[test]
    fn calendar_issues_live_agenda_640_reference_preserves_exact_messages_and_order() {
        let fixture: Value = serde_json::from_str(include_str!(
            "../../../../../../../../parity/agenda-session.json"
        ))
        .unwrap();
        let mut compared = 0;
        for call in fixture["calls"].as_array().unwrap() {
            if call["op"] != "get" {
                continue;
            }
            let answer = &call["answer"];
            let Some(rows) = answer["occurrences"].as_array().filter(|v| !v.is_empty()) else {
                continue;
            };
            let events = rows.iter().map(event).collect::<Vec<_>>();
            let report = issues(&events, answer["resources"].as_array().unwrap(), &[]).unwrap();
            assert_eq!(json!(report), answer["issues"]);
            compared += 1;
        }
        assert!(compared >= 2);
    }
    #[test]
    fn calendar_issues_live_reference_for_overlaps_travel_and_capacity() {
        let fixture: Value =
            serde_json::from_str(include_str!("../../../../../../../../parity/book.json")).unwrap();
        for case in fixture["cases"].as_array().unwrap() {
            let events = case["visits"]
                .as_array()
                .unwrap()
                .iter()
                .map(event)
                .collect::<Vec<_>>();
            let mut rows = issues(&events, &[resource()], &[]).unwrap();
            // The older preview fixture projects only the selected booking.
            rows.retain(|v| {
                v["occurrenceKeys"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .any(|k| k == "b")
            });
            for r in &mut rows {
                let obj = r.as_object_mut().unwrap();
                obj.remove("startUtc");
                obj.remove("endUtc");
            }
            assert_eq!(json!(rows), case["issues"], "{case}");
        }
    }
    #[test]
    fn calendar_issues_live_midnight_half_days_and_travel_use_resource_zone() {
        let mut r = resource();
        r["workPeriods"] =
            json!([{"day":1,"startMinute":480,"endMinute":960,"capacityMinutes":30}]);
        r["capacityDays"] = json!([{"date":"2024-03-04","morningMinutes":60}]);
        let mut a = visit("a", "2024-03-04T10:00:00Z", "2024-03-04T13:00:00Z");
        a.record["participantKeys"] = json!(["NORA EXEMPLE", "NORA EXEMPLE"]);
        a.record["tickets"] = json!([{"key":"T","id":"41"},{"key":"U","id":"42"}]);
        assert!(issues(&[a], &[r.clone()], &[]).unwrap().is_empty());
        r["workPeriods"] = json!([]);
        r["capacityDays"] = json!([{"date":"2024-03-04","afternoonMinutes":60}]);
        let mut b = visit("b", "2024-03-04T22:00:00Z", "2024-03-04T23:00:00Z");
        assert!(
            issues(std::slice::from_ref(&b), &[r.clone()], &[])
                .unwrap()
                .is_empty()
        );
        b.record["travelAfterMinutes"] = json!(15);
        r["capacityDays"][0]["afternoonMinutes"] = json!(0);
        let rows = issues(&[b], &[r], &[]).unwrap();
        assert_eq!(kinds(&rows), ["outsideHours", "capacity"]);
        assert_eq!(
            rows[1]["message"],
            "Nora Exemple : 60 min réservées pour 0 min de capacité déclarée le 04/03/2024 (après-midi)."
        );
    }
    #[test]
    fn calendar_issues_live_distinguishes_overlap_from_travel_and_does_not_read_titles() {
        let mut r = resource();
        r["active"] = json!(false);
        let mut a = visit("a", "2024-03-04T08:00:00Z", "2024-03-04T08:30:00Z");
        a.record["travelAfterMinutes"] = json!(15);
        a.record["state"] = json!("done");
        let b = visit("b", "2024-03-04T08:44:00Z", "2024-03-04T09:00:00Z");
        let mut c = visit("c", "2024-03-04T08:55:00Z", "2024-03-04T09:12:00Z");
        c.record["kind"] = json!("unavailability");
        c.record["title"] = json!("PRIVATE");
        let rows = issues(&[c, b, a], &[r], &[]).unwrap();
        assert_eq!(
            kinds(&rows),
            [
                "travel",
                "unavailable",
                "inactiveResource",
                "inactiveResource"
            ]
        );
        assert_eq!(rows[0]["occurrenceKeys"], json!(["a", "b"]));
        assert_eq!(rows[0]["startUtc"], "2024-03-04T08:30:00+00:00");
        assert_eq!(rows[0]["endUtc"], "2024-03-04T08:44:00+00:00");
        assert_eq!(rows[1]["severity"], "danger");
        assert_eq!(rows[1]["startUtc"], "2024-03-04T08:55:00+00:00");
        assert_eq!(rows[1]["endUtc"], "2024-03-04T09:00:00+00:00");
        assert!(!json!(rows).to_string().contains("PRIVATE"));
    }
    #[test]
    fn calendar_issues_live_ticket_deadlines_are_strict_and_bound_to_the_source_key() {
        let mut a = visit("a", "2024-03-04T08:00:00Z", "2024-03-04T08:30:00Z");
        a.record["tickets"] =
            json!([{"key":"A","id":"2"},{"key":"B","id":"3"},{"key":"C","id":"4"}]);
        a.record["requiredSkills"] = json!(["Réseau", "Électricité"]);
        let catalog = json!([{"key":"A","due":"2024-03-04T09:30:00+01:00"},
            {"key":"B","dueUtc":"2024-03-04T08:29:59Z"},{"key":"C","due":"inconnue"},
            {"key":"D","id":"2","due":"2024-03-04T08:00:00Z"}]);
        let mut r = resource();
        r["skills"] = json!(["réseau"]);
        let rows = issues(&[a], &[r], catalog.as_array().unwrap()).unwrap();
        assert_eq!(kinds(&rows), ["ticket-due", "skills"]);
        assert_eq!(
            rows[0]["message"],
            "La fin prévue dépasse l’échéance lisible du relevé pour le(s) ticket(s) 3."
        );
        assert_eq!(rows[1]["severity"], "warning");
        assert_eq!(
            rows[1]["message"],
            "Compétences requises non confirmées pour les participants : Électricité."
        );
    }
    #[test]
    fn calendar_issues_live_invalid_intervals_and_resource_hours_fail_as_a_whole() {
        let mut r = resource();
        r["workPeriods"][1]["startMinute"] = json!(700);
        assert_eq!(issues(&[], &[r], &[]), Err(PERIOD_OVERLAP));
        let mut r = resource();
        r["capacityDays"] = json!([{"date":"2024-03-04","morningMinutes":1},{"date":"2024-03-04","afternoonMinutes":1}]);
        assert_eq!(issues(&[], &[r], &[]), Err(EXCEPTION));
        let mut a = visit("a", "2024-03-04T08:00:00Z", "2024-03-04T08:30:00Z");
        a.record["travelAfterMinutes"] = json!(1441);
        assert_eq!(issues(&[a], &[], &[]), Err(INTERVAL));
    }
}
