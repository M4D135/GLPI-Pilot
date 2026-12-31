//! Calendar reads share the same per-installation store as calendar.item.
//! Window boundaries are wall times; ordering, clipping and durations use UTC.
use super::super::{ERR_DATE, ERR_RANGE_93, ERR_RANGE_732, parse_date};
use super::*;
use crate::harvest::tours::Book;
use crate::ui::original::records_cache::LocalFileState;
use chrono::{NaiveDate, SecondsFormat, Utc};
use chrono_tz::Tz;
pub(in crate::ui::original) mod changes;
pub(in crate::ui::original) mod exports;
mod field;
pub(in crate::ui::original) use field::{VisitIndex, preparation_window};
mod forward;
mod issues;
pub(in crate::ui::original) mod proposal;
pub(in crate::ui::original) mod reminders;
mod resources;
pub(in crate::ui::original) mod slots;
mod view;

type Instant = DateTime<Utc>;
const ZONE: &str = "Ce fuseau horaire n’est pas disponible sur ce poste.";
const LIMIT: &str = "Plus de 25 000 occurrences : réduisez la période du calendrier.";
const SCOPE: &str = "Périmètre du calendrier inconnu.";
const NO_KEY: &str = "Référence du ticket absente.";
const RESERVED: &str = "Des interventions en conflit empêchent de confirmer les disponibilités.";
const SEARCH: &str = "Filtres du calendrier invalides.";

pub(in crate::ui::original) fn zone(name: &str) -> Local<Tz> {
    match name {
        "Romance Standard Time" => Ok(chrono_tz::Europe::Paris),
        "W. Europe Standard Time" => Ok(chrono_tz::Europe::Berlin),
        "GMT Standard Time" => Ok(chrono_tz::Europe::London),
        "Central Europe Standard Time" => Ok(chrono_tz::Europe::Budapest),
        "Eastern Standard Time" => Ok(chrono_tz::America::New_York),
        "Central Standard Time" => Ok(chrono_tz::America::Chicago),
        "Pacific Standard Time" => Ok(chrono_tz::America::Los_Angeles),
        "Mountain Standard Time" => Ok(chrono_tz::America::Denver),
        "SA Western Standard Time" => Ok(chrono_tz::America::La_Paz),
        "SA Eastern Standard Time" => Ok(chrono_tz::America::Cayenne),
        "Mauritius Standard Time" => Ok(chrono_tz::Indian::Mauritius),
        "Tokyo Standard Time" => Ok(chrono_tz::Asia::Tokyo),
        _ => name.parse().map_err(|_| ZONE),
    }
}
fn param<'a>(a: &'a Value, k: &str, n: usize, default: &'a str) -> Local<&'a str> {
    match a.get(k) {
        None | Some(Value::Null) => Ok(default),
        Some(Value::String(s)) if s.encode_utf16().count() <= n => Ok(s.trim()),
        _ => Err(SEARCH),
    }
}
fn choices(a: &Value, k: &str, n: usize, max: usize) -> Local<BTreeSet<String>> {
    let Some(values) = a.get(k) else {
        return Ok(BTreeSet::new());
    };
    values
        .as_array()
        .filter(|v| v.len() <= n)
        .ok_or(SEARCH)?
        .iter()
        .map(|v| {
            v.as_str()
                .filter(|s| s.encode_utf16().count() <= max && !s.trim().is_empty())
                .map(str::to_owned)
                .ok_or(SEARCH)
        })
        .collect()
}
struct Range {
    from: NaiveDate,
    to: NaiveDate,
    start: Instant,
    end: Instant,
    tz: Tz,
    name: String,
}
impl Range {
    fn new(from: NaiveDate, to: NaiveDate, tz: Tz) -> Local<Self> {
        let midnight =
            |d: NaiveDate| calendar::resolve_local(d.and_time(NaiveTime::MIN), &tz, None);
        Ok(Self {
            from,
            to,
            start: midnight(from)?,
            end: midnight(to)?,
            tz,
            name: tz.name().to_owned(),
        })
    }
    fn parse(a: &Value, now: Instant, linked: bool, default: &str) -> Local<Self> {
        let name = if linked {
            default
        } else {
            param(a, "timeZoneId", 150, default)?
        };
        let tz = zone(name)?;
        let today = now.with_timezone(&tz).date_naive();
        let from = match a.get("from") {
            Some(v) => parse_date(v)?,
            None if linked => today - TimeDelta::days(365),
            None => today,
        };
        let to = match a.get("to") {
            Some(v) => parse_date(v)?,
            None if linked => today + TimeDelta::days(366),
            None => from + TimeDelta::days(7),
        };
        if !(1..=if linked { 732 } else { 93 }).contains(&(to - from).num_days()) {
            return Err(if linked { ERR_RANGE_732 } else { ERR_RANGE_93 });
        }
        let mut range = Self::new(from, to, tz)?;
        range.name = if name.parse::<Tz>().is_ok() {
            name.to_owned()
        } else {
            tz.name().to_owned()
        };
        Ok(range)
    }
    fn future(&self, now: Instant) -> Local<Self> {
        let date = now.date_naive() - TimeDelta::days(1);
        Self::new(date, date + TimeDelta::days(367), self.tz)
    }
}
fn stamp(t: Instant) -> String {
    t.to_rfc3339_opts(SecondsFormat::Secs, false)
}
struct Event {
    key: String,
    start: Instant,
    end: Instant,
    record: Value,
}
impl Event {
    fn contains(&self, k: &str, needle: &str) -> bool {
        self.record[k].as_array().is_some_and(|values| {
            values
                .iter()
                .any(|v| v == needle || v.get("key").is_some_and(|s| s == needle))
        })
    }
    fn open(&self) -> bool {
        !matches!(self.record["state"].as_str(), Some("done" | "cancelled"))
    }
}
struct TourScope {
    book: Book,
    scheduled: crate::ui::original::records_cache::terrain_book::Scheduled,
    home: String,
    places: BTreeMap<String, String>,
}
struct Plan {
    timing: Option<Value>,
    directory: crate::harvest::dispatch::calendar::Directory,
    visits: Vec<Intervention>,
    resources: Vec<Value>,
    pending: usize,
    conflicts: usize,
    mode: &'static str,
}
impl Plan {
    fn collect(cache: &Cache, mode: &'static str) -> Local<Self> {
        Self::read(cache, mode, false)
    }
    fn read(cache: &Cache, mode: &'static str, reminders_only: bool) -> Local<Self> {
        let mut visits = Vec::new();
        let mut resources = Vec::new();
        for row in cache
            .items
            .values()
            .filter(|i| !cache.pending.contains_key(&i.id))
            .chain(cache.pending.values().map(|p| &p.item))
        {
            if row.deleted {
                continue;
            }
            match row.kind.as_str() {
                "calendar-intervention" => {
                    if visits.len() >= 10000 {
                        return Err("Le calendrier est limité à 10 000 séries par calcul.");
                    }
                    let doc = lookup(cache, &row.id)?;
                    visits.push(
                        serde_json::from_value(doc["intervention"].clone()).map_err(|_| INVALID)?,
                    );
                }
                "calendar-resource" if !reminders_only => {
                    row.validate()?;
                    let raw = serde_json::to_value(row).map_err(|_| INVALID)?;
                    let doc = &raw["payload"];
                    let key = doc["key"].as_str().ok_or(INVALID)?;
                    if !label(key, 500) || view::resource_id(key) != row.id {
                        return Err(INVALID);
                    }
                    let mut r = resources::project(doc)?;
                    r["revision"] =
                        json!(row.agenda_revision(cache.pending.contains_key(&row.id))?);
                    resources.push(r);
                }
                _ => (),
            }
        }
        let pending = cache
            .pending
            .values()
            .filter(|v| v.item.kind.starts_with("calendar-"))
            .count();
        let conflicts = cache.calendar_group_count();
        Ok(Self {
            timing: None,
            directory: Default::default(),
            visits,
            resources,
            pending,
            conflicts,
            mode,
        })
    }
    fn expand(&self, w: &Range) -> Local<Vec<Event>> {
        self.expand_visits(w, self.visits.iter())
    }
    fn expand_visits<'a>(
        &self,
        w: &Range,
        visits: impl Iterator<Item = &'a Intervention>,
    ) -> Local<Vec<Event>> {
        self.expand_checked(w, visits, &mut Vec::new())
    }

    fn expand_checked<'a>(
        &self,
        w: &Range,
        visits: impl Iterator<Item = &'a Intervention>,
        invalid: &mut Vec<(&'a Intervention, Value)>,
    ) -> Local<Vec<Event>> {
        let mut result = Vec::new();
        let mut unique = BTreeSet::new();
        let mut size = 0usize;
        for v in visits {
            let start = calendar::parse_local(&v.start_local)?;
            let span = calendar::parse_local(&v.end_local)? - start;
            let mut through =
                w.end.with_timezone(&zone(&v.time_zone_id)?).naive_local() + TimeDelta::days(1);
            let mut changes = BTreeMap::new();
            for exception in &v.exceptions {
                let date = calendar::parse_local(&exception.original_start_local)?;
                through = through.max(date);
                changes.insert(date, exception);
            }
            for (index, anchor) in
                calendar::starts(&v.start_local, v.recurrence.as_ref(), through)?.enumerate()
            {
                let change = changes.get(&anchor);
                let replacement = change.and_then(|e| e.replacement.as_deref());
                let (item, from, to) = match replacement {
                    Some(m) => (
                        m,
                        calendar::parse_local(&m.start_local)?,
                        calendar::parse_local(&m.end_local)?,
                    ),
                    None => (v, anchor, anchor.checked_add_signed(span).ok_or(ERR_DATE)?),
                };
                if from >= w.end.naive_utc() + TimeDelta::days(2)
                    || to <= w.start.naive_utc() - TimeDelta::days(2)
                {
                    continue;
                }
                let tz = zone(&item.time_zone_id)?;
                let mut reject = |message: String| -> Local<()> {
                    if invalid.len() >= 25_000 {
                        return Err(LIMIT);
                    }
                    let key = format!("{}:{}", v.id, calendar::format_local(anchor));
                    invalid.push((
                        v,
                        json!({"kind":"invalid-occurrence","severity":"danger","message":message,
                        "participantKey":"","occurrenceKeys":[key],"startUtc":null,"endUtc":null}),
                    ));
                    Ok(())
                };
                use crate::harvest::tours::resolve_wall;
                let times = resolve_wall(from, tz, item.start_offset_minutes, &item.time_zone_id)
                    .and_then(|start| {
                        resolve_wall(to, tz, item.end_offset_minutes, &item.time_zone_id)
                            .map(|end| (start, end))
                    });
                let (start, end) = match times {
                    Ok((start, end)) if start < end => (start, end),
                    Ok(_) => {
                        reject(format!(
                            "L’heure réelle de fin doit suivre le début : {}",
                            calendar::format_local(from)
                        ))?;
                        continue;
                    }
                    Err(message) => {
                        reject(message)?;
                        continue;
                    }
                };
                if start >= w.end || end <= w.start {
                    continue;
                }
                if result.len() >= 25000 {
                    return Err(LIMIT);
                }
                let series = if v.series_id.is_empty() {
                    &v.id
                } else {
                    &v.series_id
                };
                let key = format!("{series}:{}", v.occurrence_offset as usize + index);
                if !unique.insert(key.clone()) {
                    reject("Deux fragments de série réservent la même occurrence ; réconciliez leurs versions avant de planifier.".to_owned())?;
                    continue;
                }
                let state = if change.is_some_and(|e| e.cancelled) {
                    "cancelled"
                } else {
                    item.state.as_str()
                };
                let record = json!({
                    "key":key,"interventionId":v.id,"revision":v.revision,"originalStartLocal":calendar::format_local(anchor),
                    "startLocal":calendar::format_local(from),"endLocal":calendar::format_local(to),
                    "startUtc":stamp(start),"endUtc":stamp(end),"timeZoneId":item.time_zone_id,
                    "title":item.title,"kind":item.kind,"state":state,"allDay":item.all_day,
                    "participantKeys":item.participant_keys,"tickets":item.tickets,"siteId":item.site_id,
                    "location":item.location,"address":item.address,"remote":item.remote,"notes":item.notes,
                    "contact":item.contact,"equipment":item.equipment,"requiredSkills":item.required_skills,
                    "travelBeforeMinutes":item.travel_before_minutes,"travelAfterMinutes":item.travel_after_minutes,
                    "reminderMinutes":item.reminder_minutes,"source":"calendar","cityId":"","tourId":"","stopId":"",
                    "readOnly":false,"recurring":v.recurrence.is_some(),"exception":change.is_some(),"warnings":[],
                    "durationMinutes":(end-start).num_minutes()
                });
                size = size.saturating_add(record.to_string().len());
                if size > 16 * 1024 * 1024 {
                    return Err(LIMIT);
                }
                result.push(Event {
                    key,
                    start,
                    end,
                    record,
                });
            }
        }
        result.sort_by(|a, b| (a.start, &a.key).cmp(&(b.start, &b.key)));
        Ok(result)
    }
}

// The backlog also excludes future appointments outside the current page.
// A tour number is meaningful only in the installation that created the tour.
fn booked(
    plan: &Plan,
    range: &Range,
    all: &[Event],
    tours: Option<&TourScope>,
    catalog: &[Value],
    now: Instant,
) -> Local<BTreeSet<String>> {
    if plan.conflicts > 0 {
        return Err(RESERVED);
    }
    let ahead = range.future(now)?;
    // A dense year of meetings unrelated to any ticket must not
    // exhaust the expansion budget for the unplanned-ticket query.
    let next = plan.expand_visits(
        &ahead,
        plan.visits.iter().filter(|v| {
            !v.tickets.is_empty()
                || v.exceptions.iter().any(|e| {
                    e.replacement
                        .as_ref()
                        .is_some_and(|r| !r.tickets.is_empty())
                })
        }),
    )?;
    let mut keys = all
        .iter()
        .chain(&next)
        .filter(|v| v.open())
        .flat_map(|v| v.record["tickets"].as_array().into_iter().flatten())
        .filter_map(|t| t["key"].as_str().map(str::to_owned))
        .collect::<BTreeSet<_>>();
    if let Some(tours) = tours {
        let ids = tours.book.calendar_ids(
            &range.from.to_string(),
            &range.to.to_string(),
            &ahead.from.to_string(),
        );
        let reserved = tours.scheduled.reserved(&ahead.from.to_string());
        for t in catalog {
            // The same ticket number on a second portal is unrelated.
            if t["installation"]
                .as_str()
                .is_none_or(|site| site.trim_end_matches('/') != tours.home.trim_end_matches('/'))
            {
                continue;
            }
            if t["id"].as_str().is_some_and(|id| reserved.contains(id))
                || t["id"]
                    .as_str()
                    .and_then(|s| s.parse::<u64>().ok())
                    .is_some_and(|id| ids.contains(&id))
            {
                keys.insert(t["key"].as_str().ok_or(INVALID)?.to_owned());
            }
        }
    }
    Ok(keys)
}

impl Host {
    fn with_agenda<T>(
        &self,
        web: &Original,
        read: impl FnOnce(view::Context<'_>) -> Local<T>,
    ) -> Local<T> {
        self.agenda_transaction(web, |ctx, _| read(ctx))
    }
    fn agenda_transaction<T>(
        &self,
        web: &Original,
        read: impl FnOnce(view::Context<'_>, Option<(&crate::workspace::Store, &Cache)>) -> Local<T>,
    ) -> Local<T> {
        self.agenda_source(web, false, read)
    }
    fn agenda_source<T>(
        &self,
        web: &Original,
        reminders_only: bool,
        read: impl FnOnce(view::Context<'_>, Option<(&crate::workspace::Store, &Cache)>) -> Local<T>,
    ) -> Local<T> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        let valid = || {
            if role == Role::User
                || self.demo.is_some()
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
        // A reminder pass needs the private identity and appointments only.
        // Do not load ticket titles, preferences, site data or tour records.
        let source = self.records_cache.file.as_ref();
        let file = source.filter(|_| !reminders_only);
        let settings = &self.settings.value;
        let catalog = file
            .map(|f| f.calendar_catalog(settings))
            .transpose()?
            .unwrap_or_default();
        let teams=match file{
            _ if reminders_only=>Vec::new(),
            Some(file)=>file.calendar_teams(settings)?,
            None=>settings["dashboard"]["business"]["weatherRules"].as_array().into_iter().flatten().filter(|r|r["kind"]=="team").map(|r|json!({"key":format!("team:{}",r["id"].as_str().unwrap_or_default()),"label":r["label"],"groups":r["values"]})).collect(),
        };
        let personal = source.map_or_else(
            || {
                settings["dashboard"]["personalTechnician"]
                    .as_str()
                    .unwrap_or_default()
            },
            |f| f.calendar_person(settings),
        );
        let due = file
            .map(|f| issues::deadlines(f, &catalog))
            .transpose()?
            .unwrap_or_default();
        let (_guard, store, book);
        let (plan, tours, local) = if self.records_cache.testing() {
            let mut plan = Plan::collect(&Cache::default(), "local")?;
            if !reminders_only {
                resources::attach(&mut plan, &file.ok_or(CHANGED)?.simulated_roster)?;
            }
            (plan, None, None)
        } else {
            let base = work::local(self.check)?;
            _guard = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            if archives::read(&base)? != self.archives.source {
                return Err(CHANGED);
            }
            store = active_store(settings, self.check, role)?;
            let mode;
            (book, mode) = store.agenda_snapshot(role)?;
            let tours = file
                .and_then(LocalFileState::calendar_scope)
                .map(|key| -> Local<TourScope> {
                    let home = archives::site(settings)?;
                    let mut scheduled =
                        crate::ui::original::records_cache::terrain_book::Scheduled::read(
                            &base,
                            role,
                            file.ok_or(CHANGED)?,
                            settings,
                            &home,
                            valid,
                        )?;
                    scheduled.refresh(&store)?;
                    Ok(TourScope {
                        book: store.tours(role, key)?,
                        scheduled,
                        home,
                        places: store
                            .atlas()
                            .places
                            .iter()
                            .map(|p| (p.id.clone(), p.name.clone()))
                            .collect(),
                    })
                })
                .transpose()?;
            let mut plan = if reminders_only {
                Plan::read(&book, mode, true)?
            } else {
                Plan::collect(&book, mode)?
            };
            if !reminders_only {
                if mode != "local" && settings["portalUrl"] != "" {
                    let site = archives::site(settings)?;
                    plan.timing = Some(self.calendar_timing(&base, &site, &store, role)?);
                }
                plan.directory = store.calendar_directory(role, file)?;
                resources::attach(&mut plan, &store.identity_roster(role)?)?;
            }
            (plan, tours, Some((&store, book.as_ref())))
        };
        valid()?;
        let result = read(
            view::Context {
                plan: &plan,
                tours: tours.as_ref(),
                settings,
                catalog: &catalog,
                teams: &teams,
                due: &due,
                personal,
                loaded: file.is_some(),
                revision: self.revision,
                now: Instant::from(std::time::SystemTime::now()),
                zone: &crate::library::local_zone_id(),
                simulated: self.records_cache.testing(),
            },
            local,
        );
        valid()?;
        result
    }

    pub(in crate::ui::original) fn read_agenda(
        &mut self,
        web: &Original,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let search = if op == "calendar.forTicket" {
            None
        } else {
            self.calendar_search_rows(a)?
        };
        self.with_agenda(web, |context| context.render(op, a, search.as_ref()))
    }

    pub(in crate::ui::original) fn calendar_booked(
        &self,
        web: &Original,
        a: &Value,
    ) -> Local<BTreeSet<String>> {
        self.with_agenda(web, |c| c.booked_for(a))
    }
}
impl view::Context<'_> {
    fn booked_for(&self, a: &Value) -> Local<BTreeSet<String>> {
        let range = Range::parse(a, self.now, false, self.zone)?;
        let scope = &a["scope"];
        if !scope.is_null() && !matches!(scope.as_str(), Some("mine" | "all")) {
            return Err(SCOPE);
        }
        if (scope != "mine" || !self.personal.is_empty())
            && !a["siteId"].is_null()
            && a["siteId"]
                .as_str()
                .is_none_or(|s| s.encode_utf16().count() > 80)
        {
            return Err("Champ texte invalide : siteId");
        }
        // The visible page and its technician filters may never hide a booking.
        // A stop can begin on the previous local day or have its own date.
        // Match CalendarBookedAsync: use all overlapping occurrences before
        // applying the separate forward-looking reservation rule.
        let mut all = self.plan.expand(&range)?;
        self.append_tours(&range, &mut all)?;
        booked(self.plan, &range, &all, self.tours, self.catalog, self.now)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn fixture() -> Value {
        serde_json::from_str(
            include_str!("../../../../../../../parity/agenda-session.json")
                .trim_start_matches('\u{feff}'),
        )
        .unwrap()
    }
    pub(super) fn plan(f: &Value, count: usize) -> Plan {
        let visits = f["documents"]
            .as_array()
            .unwrap()
            .iter()
            .take(count)
            .map(|d| {
                let visit: Intervention = serde_json::from_value(d.clone()).unwrap();
                assert!(visit.valid(false));
                visit
            })
            .collect::<Vec<_>>();
        assert_eq!(visits.len(), count);
        Plan {
            timing: None,
            directory: Default::default(),
            visits,
            resources: vec![],
            pending: count,
            conflicts: 0,
            mode: "local",
        }
    }
    fn now() -> Instant {
        "2030-01-01T10:00:00Z".parse().unwrap()
    }
    fn ticket() -> Value {
        // The offline C# fixture uses HTTP. Build the v6.4 reference key
        // from the form path without admitting that URL into a live Site.
        let installation = "http://session-glpi.test/glpi";
        json!({"key":crate::hash(format!("{installation}/front/ticket.form.php\n42")),"installation":installation,"id":"42",
            "url":format!("{installation}/front/ticket.form.php?id=42"),"title":"Observation A","rowIndex":0,"status":"Nouveau","type":"",
            "active":true,"siteId":"","location":"","address":"","participantKeys":[],"teamKeys":[],"due":""})
    }
    pub(super) fn compare(path: &str, actual: &Value, expected: &Value) {
        if actual == expected {
            return;
        }
        if let (Some(a), Some(b)) = (actual.as_object(), expected.as_object()) {
            assert_eq!(
                a.len(),
                b.len(),
                "{path}: keys {:?} vs {:?}",
                a.keys(),
                b.keys()
            );
            for (key, value) in b {
                compare(&format!("{path}/{key}"), &a[key], value)
            }
        } else if let (Some(a), Some(b)) = (actual.as_array(), expected.as_array()) {
            assert_eq!(a.len(), b.len(), "{path}");
            for (i, (x, y)) in a.iter().zip(b).enumerate() {
                compare(&format!("{path}/{i}"), x, y)
            }
        } else {
            assert_eq!(actual, expected, "{path}")
        }
    }
    #[test]
    fn calendarclock_640_visible_last_success_and_next_on_reopen_and_other_destination() {
        let cases: Value = serde_json::from_str(include_str!(
            "../../../../../../../parity/calendarclock-session.json"
        ))
        .unwrap();
        let data = fixture();
        let visits = cases["visits"].as_array().unwrap();
        assert_eq!(visits.len(), 14);
        for c in visits {
            let phase = c["phase"].as_str().unwrap();
            let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
            let mut p = plan(&data, 0);
            let shared = phase != "local";
            let last = matches!(phase, "reopen" | "scheduled" | "manual")
                .then(|| "2026-01-02T10:00:00+00:00".to_owned());
            let next = (phase == "scheduled").then(|| "2040-01-03T11:00:00+00:00".to_owned());
            if shared {
                p.mode = "folder";
                p.timing = Some(crate::library::sharing::exchange_clock(
                    shared, false, last, next,
                ));
            }
            let context = view::Context {
                plan: &p,
                tours: None,
                settings: &Value::Null,
                catalog: &[],
                teams: &[],
                due: &[],
                personal: "",
                loaded: false,
                revision: 0,
                now: now(),
                zone: "Romance Standard Time",
                simulated: false,
            };
            let args = json!({"from":"2040-01-03","to":"2040-01-10","timeZoneId":"Europe/Paris"});
            match slots::access(role)
                .and_then(|_| context.render(c["op"].as_str().unwrap(), &args, None))
            {
                Err(e) => assert_eq!(e, c["error"].as_str().unwrap()),
                Ok(v) => {
                    assert_eq!(c["error"], "");
                    assert_eq!(v["sync"], c["sync"], "{phase}");
                }
            }
        }
    }

    #[test]
    fn calendarfaults_640_labels_after_success_unavailable_and_damaged_share() {
        use crate::library::sharing::{Outcome, exchange_clock};
        let cases: Value = serde_json::from_str(include_str!(
            "../../../../../../../parity/calendarfaults-session.json"
        ))
        .unwrap();
        let data = fixture();
        let visits = cases["visits"].as_array().unwrap();
        assert_eq!(visits.len(), 19);
        let mut outcome: Option<Outcome> = None;
        let mut seen = 0;
        for c in visits {
            let phase = c["phase"].as_str().unwrap();
            if c["op"] == "library.sync" {
                // A request cancelled before its admission exchanged nothing
                // and keeps the previous outcome on screen.
                if c["cancelled"] == true {
                    continue;
                }
                outcome = Some(if c["failed"] == true {
                    Outcome::of(Err(if phase == "unavailable" {
                        crate::team::IO
                    } else {
                        crate::team::INVALID
                    }))
                } else {
                    // The reference counts its own entries when it reads
                    // the register back: one, then the two queued documents.
                    let n = if phase == "sent" { 2 } else { 1 };
                    let done = json!({"exchanged":{"sent":n,"received":n},"pendingTickets":0,"pendingTeam":0});
                    let shown = Outcome::of(Ok(&done));
                    let mut view = json!({});
                    shown.show(false, &mut view);
                    assert_eq!(view["label"], c["message"], "{phase}");
                    shown
                });
                continue;
            }
            let mut p = plan(&data, 0);
            p.mode = "folder";
            // The two queues are read from the local register in the window.
            p.pending = c["sync"]["pending"].as_u64().unwrap() as usize;
            let last = outcome
                .is_some()
                .then(|| "2026-01-02T10:00:00+00:00".to_owned());
            let mut timing = exchange_clock(true, false, last, None);
            if let Some(shown) = &outcome {
                shown.show(false, &mut timing);
            }
            p.timing = Some(timing);
            let context = view::Context {
                plan: &p,
                tours: None,
                settings: &Value::Null,
                catalog: &[],
                teams: &[],
                due: &[],
                personal: "",
                loaded: false,
                revision: 0,
                now: now(),
                zone: "Romance Standard Time",
                simulated: false,
            };
            let args = json!({"from":"2040-01-03","to":"2040-01-10","timeZoneId":"Europe/Paris"});
            let v = context
                .render(c["op"].as_str().unwrap(), &args, None)
                .unwrap();
            assert_eq!(v["sync"], c["sync"], "{phase}");
            seen += 1;
        }
        assert_eq!(seen, 14);
    }

    #[test]
    fn agenda_640_replays_twenty_one_sqlite_calls() {
        let f = fixture();
        let calls = f["calls"].as_array().unwrap();
        assert_eq!(calls.len(), 21);
        for (i, c) in calls.iter().enumerate() {
            let loaded = c["loaded"] == true;
            let plan = plan(&f, c["count"].as_u64().unwrap() as usize);
            let catalog = if loaded { vec![ticket()] } else { vec![] };
            let context = view::Context {
                plan: &plan,
                tours: None,
                settings: &Value::Null,
                catalog: &catalog,
                teams: &[],
                due: &[],
                personal: "",
                loaded,
                revision: u64::from(loaded),
                now: now(),
                zone: "Romance Standard Time",
                simulated: false,
            };
            let result = context.render(
                &format!("calendar.{}", c["op"].as_str().unwrap()),
                &c["args"],
                None,
            );
            match result {
                Ok(answer) => {
                    assert_eq!(c["error"], "", "case {i}");
                    compare(&format!("case {i}"), &answer, &c["answer"])
                }
                Err(ZONE) => {
                    let expected = c["error"].as_str().unwrap();
                    assert!(
                        expected.starts_with("Le fuseau horaire « ")
                            && expected.ends_with(" » n’est pas disponible sur ce poste.")
                    )
                }
                Err(reason) => assert_eq!(reason, c["error"], "case {i}"),
            }
            assert_eq!(c["delta"], 0);
        }
    }
    #[test]
    fn agenda_640_spring_gap_and_fall_overlap_keep_other_occurrences_visible() {
        let f: Value = serde_json::from_str(
            include_str!("../../../../../../../parity/agendatime-session.json")
                .trim_start_matches('\u{feff}'),
        )
        .unwrap();
        let plan = plan(&f, 2);
        let ctx = view::Context {
            plan: &plan,
            tours: None,
            settings: &Value::Null,
            catalog: &[],
            due: &[],
            teams: &[],
            personal: "",
            loaded: false,
            revision: 0,
            now: now(),
            zone: "Europe/Paris",
            simulated: false,
        };
        for (i, c) in f["calls"].as_array().unwrap().iter().enumerate() {
            let mut answer = ctx.render("calendar.get", &c["args"], None).unwrap();
            answer.as_object_mut().unwrap().remove("dueReminders");
            compare(&format!("zone {i}"), &answer, &c["answer"]);
        }
    }
    #[test]
    fn agenda_open_appointments_are_excluded_beyond_the_visible_window() {
        let mut p = plan(&fixture(), 1);
        let at = "2039-12-01T18:00:00Z".parse().unwrap();
        let range = Range::parse(
            &json!({"from":"2039-12-01","to":"2039-12-08"}),
            at,
            false,
            "Europe/Paris",
        )
        .unwrap();
        let events = p.expand(&range).unwrap();
        assert!(events.is_empty());
        assert_eq!(
            booked(&p, &range, &events, None, &[], at).unwrap(),
            BTreeSet::from(["fictif:écran".to_owned()])
        );
        p.visits[0].exceptions.clear();
        p.visits[0].state = "done".into();
        assert!(
            booked(&p, &range, &events, None, &[], at)
                .unwrap()
                .is_empty()
        );
        p.conflicts = 1;
        assert_eq!(booked(&p, &range, &events, None, &[], at), Err(RESERVED))
    }
    #[test]
    fn agenda_filters_preserve_unlinked_visits_and_do_not_erase_ticket_references() {
        let mut p = plan(&fixture(), 1);
        p.visits[0].exceptions.clear();
        p.visits[0].recurrence = None;
        let mut free: Intervention =
            serde_json::from_value(serde_json::to_value(&p.visits[0]).unwrap()).unwrap();
        free.tickets.clear();
        free.id = "66666666666666666666666666666666".into();
        p.visits.push(free);
        let mut row = ticket();
        row["key"] = json!("fictif:écran");
        let ctx = view::Context {
            plan: &p,
            tours: None,
            settings: &Value::Null,
            catalog: &[row],
            teams: &[],
            due: &[],
            personal: "A TEST",
            loaded: true,
            revision: 7,
            now: now(),
            zone: "Europe/Paris",
            simulated: false,
        };
        let args = json!({"from":"2040-01-01","scope":"mine"});
        let view = ctx
            .render("calendar.get", &args, Some(&BTreeSet::new()))
            .unwrap();
        assert_eq!(view["outsideSearch"], 1);
        assert_eq!(view["occurrences"].as_array().unwrap().len(), 1);
        assert_eq!(view["occurrences"][0]["tickets"], json!([]));
        assert_eq!(view["backlogTotal"], 0);
        let all = ctx.render("calendar.get", &args, None).unwrap();
        assert_eq!(all["occurrences"].as_array().unwrap().len(), 2);
        assert_eq!(all["occurrences"][0]["warnings"], json!([]));
        assert_eq!(all["backlogTotal"], 0);
        assert!(all["issues"].as_array().unwrap().iter().any(|issue| {
            issue["occurrenceKeys"]
                .as_array()
                .is_some_and(|ks| ks.len() == 2)
        }));
    }
}
