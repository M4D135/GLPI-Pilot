//! Calcul local des tournées : étapes, heures, dépassements, alertes et trajets.
//! Aucun réseau, stockage, horloge externe ni écriture.
use super::*;
use chrono::{
    DateTime, Datelike, NaiveDate, NaiveDateTime, NaiveTime, TimeDelta, Timelike, Weekday,
};
use chrono_tz::Tz;
use std::collections::HashMap;

const ERR_DATE: &str = "Date invalide.";
const ERR_TIME: &str = "Horaire invalide.";
const ERR_TZ: &str = "Le fuseau horaire de cette tournée n’est pas disponible sur ce poste.";
const ERR_UNAVAIL: &str = "Opération indisponible.";
const ERR_DELAY: &str = "Choisissez une étape de cette tournée et un retard de 1 à 1 440 minutes.";
fn iso(t: NaiveDateTime) -> String {
    t.format("%Y-%m-%dT%H:%M:%S").to_string()
}
fn get_s(v: &Value, k: &str) -> String {
    v.get(k).and_then(|x| x.as_str()).unwrap_or("").to_string()
}
fn get_i(v: &Value, k: &str) -> i64 {
    v.get(k).and_then(|x| x.as_i64()).unwrap_or(0)
}
fn get_f(v: &Value, k: &str) -> Option<f64> {
    v.get(k).and_then(|x| x.as_f64())
}
fn get_b(v: &Value, k: &str) -> bool {
    v.get(k).and_then(|x| x.as_bool()).unwrap_or(false)
}
fn arr<'a>(v: &'a Value, k: &str) -> &'a [Value] {
    match v.get(k) {
        Some(Value::Array(a)) => a.as_slice(),
        _ => &[],
    }
}
fn parse_date_s(s: &str) -> Local<NaiveDate> {
    NaiveDate::parse_from_str(s, "%Y-%m-%d").map_err(|_| ERR_DATE)
}
fn parse_time_s(s: &str) -> Local<NaiveTime> {
    NaiveTime::parse_from_str(s, "%H:%M")
        .or_else(|_| NaiveTime::parse_from_str(s, "%H:%M:%S"))
        .map_err(|_| ERR_TIME)
}
fn minutes_of(t: NaiveTime) -> i64 {
    t.hour() as i64 * 60 + t.minute() as i64
}
fn ceil_minutes(diff: TimeDelta) -> i64 {
    let sec = diff.num_seconds();
    if sec >= 0 { (sec + 59) / 60 } else { sec / 60 }
}
pub(super) fn tz_for(name: &str) -> Local<Tz> {
    demo::diary::live::schedule::zone(name).map_err(|_| ERR_TZ)
}
pub(super) fn parse_due_at(v: &Value, tz: &Tz) -> Option<NaiveDateTime> {
    let s = v.get("dueAt").and_then(|x| x.as_str())?.trim();
    if s.is_empty() {
        return None;
    }
    if let Ok(dt) = DateTime::parse_from_rfc3339(s) {
        return Some(dt.with_timezone(tz).naive_local());
    }
    NaiveDateTime::parse_from_str(s, "%Y-%m-%dT%H:%M:%S")
        .ok()
        .or_else(|| NaiveDateTime::parse_from_str(s, "%Y-%m-%dT%H:%M").ok())
        .or_else(|| NaiveDateTime::parse_from_str(s, "%Y-%m-%d %H:%M:%S").ok())
}
pub(super) fn token_key(s: &str) -> String {
    s.split(|c: char| !c.is_alphanumeric())
        .filter(|t| !t.is_empty())
        .map(|t| t.to_lowercase())
        .collect::<Vec<_>>()
        .join(" ")
}

#[derive(Clone, Default)]
pub(super) struct Pt {
    label: String,
    pub(super) lat: Option<f64>,
    pub(super) lon: Option<f64>,
}
#[derive(Clone)]
pub(super) struct SiteInfo {
    closed_dates: Vec<String>,
    openings: Vec<Opening>,
}
#[derive(Clone)]
enum DaySpec {
    Num(i64),
    Name(String),
}
#[derive(Clone)]
struct Opening {
    day: DaySpec,
    from: NaiveTime,
    until: NaiveTime,
}
fn parse_day_spec(v: &Value) -> Option<DaySpec> {
    if let Some(n) = v.as_i64() {
        Some(DaySpec::Num(n))
    } else {
        let s = v.as_str()?;
        if let Ok(n) = s.trim().parse::<i64>() {
            Some(DaySpec::Num(n))
        } else {
            Some(DaySpec::Name(s.to_string()))
        }
    }
}
fn day_matches(spec: &DaySpec, date: NaiveDate) -> bool {
    match spec {
        DaySpec::Num(n) => date.weekday().num_days_from_sunday() as i64 == *n,
        DaySpec::Name(s) => {
            let wd = match s.trim().to_lowercase().as_str() {
                "sunday" | "dimanche" | "sun" | "dim" => Weekday::Sun,
                "monday" | "lundi" | "mon" | "lun" => Weekday::Mon,
                "tuesday" | "mardi" | "tue" | "mar" => Weekday::Tue,
                "wednesday" | "mercredi" | "wed" | "mer" => Weekday::Wed,
                "thursday" | "jeudi" | "thu" | "jeu" => Weekday::Thu,
                "friday" | "vendredi" | "fri" | "ven" => Weekday::Fri,
                "saturday" | "samedi" | "sat" | "sam" => Weekday::Sat,
                _ => return false,
            };
            wd == date.weekday()
        }
    }
}
fn parse_site_info(site: &Value) -> SiteInfo {
    let mut openings: Vec<Opening> = arr(site, "openings")
        .iter()
        .filter_map(|o| {
            let day = parse_day_spec(o.get("day")?)?;
            let from = parse_time_s(&get_s(o, "from")).ok()?;
            let until = parse_time_s(&get_s(o, "until")).ok()?;
            Some(Opening { day, from, until })
        })
        .collect();
    openings.sort_by_key(|o| o.from);
    SiteInfo {
        closed_dates: arr(site, "closedDates")
            .iter()
            .filter_map(|x| x.as_str().map(|s| s.to_string()))
            .collect(),
        openings,
    }
}
fn fit_site_opening(
    site: Option<&SiteInfo>,
    date: NaiveDate,
    requested: NaiveDateTime,
    minutes: i64,
) -> (Option<NaiveDateTime>, bool) {
    let Some(site) = site else {
        return (Some(requested), false);
    };
    if site.closed_dates.iter().any(|d| *d == date.to_string()) {
        return (None, true);
    }
    if site.openings.is_empty() {
        return (Some(requested), false);
    }
    for opening in site.openings.iter().filter(|o| day_matches(&o.day, date)) {
        let from = date.and_time(opening.from);
        let until = date.and_time(opening.until);
        let candidate = if requested > from { requested } else { from };
        if candidate + TimeDelta::minutes(minutes) <= until {
            return (Some(candidate), false);
        }
    }
    (None, true)
}
fn distance_km(a: &Pt, b: &Pt) -> Option<f64> {
    let (la1, lo1, la2, lo2) = (a.lat?, a.lon?, b.lat?, b.lon?);
    const R: f64 = std::f64::consts::PI / 180.0;
    let dlat = (la2 - la1) * R;
    let dlon = (lo2 - lo1) * R;
    let h = (dlat / 2.0).sin().powi(2)
        + la1.to_radians().cos() * la2.to_radians().cos() * (dlon / 2.0).sin().powi(2);
    let h = h.clamp(0.0, 1.0);
    Some(6371.0 * 2.0 * h.sqrt().atan2((1.0 - h).sqrt()))
}
// Match the invariant round-trip representation used in the original
// numeric JSON array and URIs. An integer coordinate has no decimal suffix.
pub(super) fn coordinate(v: f64) -> String {
    if v != 0.0 && v.abs() < 0.0001 {
        let repr = format!("{v:E}");
        if let Some((mantissa, exponent)) = repr.split_once('E')
            && let Ok(n) = exponent.parse::<i32>()
        {
            return format!("{mantissa}E{n:+03}");
        }
    }
    v.to_string()
}
pub(super) fn coord_fp(from: &Pt, to: &Pt) -> String {
    let values = [from.lat, from.lon, to.lat, to.lon]
        .map(|n| n.map_or_else(|| "null".to_owned(), coordinate));
    crate::hash(format!("[{}]", values.join(","))).to_ascii_uppercase()
}
pub(super) fn pt_value(v: &Value) -> Pt {
    if v.is_object() {
        Pt {
            label: get_s(v, "label"),
            lat: get_f(v, "latitude"),
            lon: get_f(v, "longitude"),
        }
    } else {
        Pt::default()
    }
}
pub(super) fn build_maps(effective: &Value) -> (HashMap<String, &Value>, HashMap<String, &Value>) {
    let mut cities = HashMap::new();
    let mut sites = HashMap::new();
    if let Some(a) = effective
        .get("cities")
        .and_then(|x| x.as_array())
        .or_else(|| effective.get("Cities").and_then(|x| x.as_array()))
    {
        for v in a {
            let id = get_s(v, "id");
            if !id.is_empty() {
                cities.insert(id, v);
            }
        }
    }
    if let Some(a) = effective
        .get("sites")
        .and_then(|x| x.as_array())
        .or_else(|| effective.get("Sites").and_then(|x| x.as_array()))
    {
        for v in a {
            let id = get_s(v, "id");
            if !id.is_empty() {
                sites.insert(id, v);
            }
        }
    }
    (cities, sites)
}
pub(super) fn place_name(
    city: &str,
    site: &str,
    cities: &HashMap<String, &Value>,
    sites: &HashMap<String, &Value>,
) -> String {
    location(city, site, cities, sites).0
}
pub(super) fn location<'a>(
    city_id: &str,
    site_id: &str,
    cities: &HashMap<String, &'a Value>,
    sites: &HashMap<String, &'a Value>,
) -> (String, String, Pt, bool, Option<SiteInfo>) {
    if city_id.is_empty() {
        match sites.get(site_id) {
            Some(site) if get_s(site, "cityId").is_empty() => (
                format!("{} · commune non renseignée", get_s(site, "name")),
                get_s(site, "address"),
                Pt {
                    label: get_s(site, "name"),
                    lat: get_f(site, "latitude"),
                    lon: get_f(site, "longitude"),
                },
                false,
                Some(parse_site_info(site)),
            ),
            _ => (
                "Site retiré ou rattachement modifié".to_string(),
                String::new(),
                Pt::default(),
                true,
                None,
            ),
        }
    } else {
        match cities.get(city_id) {
            None => (
                "Ville retirée".to_string(),
                String::new(),
                Pt::default(),
                true,
                None,
            ),
            Some(city) => {
                if site_id.is_empty() {
                    (
                        get_s(city, "name"),
                        get_s(city, "postalCode"),
                        Pt {
                            label: get_s(city, "name"),
                            lat: get_f(city, "latitude"),
                            lon: get_f(city, "longitude"),
                        },
                        false,
                        None,
                    )
                } else {
                    match sites.get(site_id) {
                        Some(site) if get_s(site, "cityId") == *city_id => (
                            format!("{} · {}", get_s(site, "name"), get_s(city, "name")),
                            get_s(site, "address"),
                            Pt {
                                label: get_s(site, "name"),
                                lat: get_f(site, "latitude"),
                                lon: get_f(site, "longitude"),
                            },
                            false,
                            Some(parse_site_info(site)),
                        ),
                        _ => (
                            format!("Site retiré · {}", get_s(city, "name")),
                            String::new(),
                            Pt::default(),
                            true,
                            None,
                        ),
                    }
                }
            }
        }
    }
}
pub(super) fn point_for<'a>(
    place_key: &str,
    cities: &HashMap<String, &'a Value>,
    sites: &HashMap<String, &'a Value>,
) -> Pt {
    let entry = place_key
        .strip_prefix("site:")
        .and_then(|id| sites.get(id))
        .or_else(|| {
            place_key
                .strip_prefix("city:")
                .and_then(|id| cities.get(id))
        });
    if let Some(place) = entry {
        return Pt {
            label: get_s(place, "name"),
            lat: get_f(place, "latitude"),
            lon: get_f(place, "longitude"),
        };
    }
    Pt::default()
}
pub(super) fn place_key_of_stop(stop: &Value) -> String {
    let site_id = get_s(stop, "siteId");
    if !site_id.is_empty() {
        format!("site:{site_id}")
    } else {
        format!("city:{}", get_s(stop, "cityId"))
    }
}
pub(super) fn weather_for_stop<'a>(
    tour: &Value,
    stop_id: &str,
    day: &str,
    cities: &HashMap<String, &'a Value>,
    sites: &HashMap<String, &'a Value>,
) -> Option<Value> {
    let stop = arr(tour, "stops")
        .iter()
        .find(|s| get_s(s, "id") == stop_id)?;
    let point = point_for(&place_key_of_stop(stop), cities, sites);
    point.lat?;
    let fp = coord_fp(&point, &point);
    arr(tour, "weather")
        .iter()
        .find(|w| {
            get_s(w, "stopId") == stop_id
                && get_s(w, "day") == day
                && get_s(w, "coordinateFingerprint") == fp
        })
        .cloned()
}

pub(super) struct Tech {
    key: String,
    name: String,
}
pub(super) fn build_techs(source_info: &Value) -> Vec<Tech> {
    arr(source_info, "technicians")
        .iter()
        .filter_map(|t| {
            let key = get_s(t, "key");
            if key.is_empty() {
                None
            } else {
                let name = get_s(t, "name");
                Some(Tech {
                    name: if name.is_empty() { key.clone() } else { name },
                    key,
                })
            }
        })
        .collect()
}
pub(super) fn tech_name(key: &str, techs: &[Tech]) -> String {
    if key.is_empty() {
        "À attribuer".to_string()
    } else {
        techs
            .iter()
            .find(|t| t.key == key)
            .map(|t| t.name.clone())
            .unwrap_or_else(|| key.to_string())
    }
}
pub(super) fn id_map(rows: &[Value]) -> HashMap<String, Vec<usize>> {
    let mut map: HashMap<String, Vec<usize>> = HashMap::new();
    for (pos, row) in rows.iter().enumerate() {
        map.entry(get_s(row, "id").trim().to_string())
            .or_default()
            .push(pos);
    }
    map
}
fn row_index(rows: &[Value], pos: usize) -> i64 {
    rows[pos]
        .get("index")
        .and_then(|x| x.as_i64())
        .unwrap_or(pos as i64)
}
fn row_place(row: &Value) -> String {
    let p = get_s(row, "placeKey");
    if !p.is_empty() {
        return p;
    }
    let site = get_s(row, "siteId");
    if !site.is_empty() {
        return format!("site:{site}");
    }
    let city = get_s(row, "cityId");
    if !city.is_empty() {
        format!("city:{city}")
    } else {
        String::new()
    }
}

#[derive(Clone)]
pub(super) struct Recon {
    pub(super) ticket_id: String,
    pub(super) source_index: Option<i64>,
    pub(super) state: String,
    pub(super) detail: String,
    pub(super) current_place_key: String,
    completed: bool,
    changed: bool,
}
fn recon_json(r: &Recon) -> Value {
    json!({"ticketId":r.ticket_id,"sourceIndex":r.source_index,"state":r.state,
    "detail":r.detail,"currentPlaceKey":r.current_place_key,"completed":r.completed,"changed":r.changed})
}
pub(super) fn reconcile(tour: &Value, rows: &[Value], source_info: &Value) -> Vec<Recon> {
    let complete = source_info
        .get("complete")
        .and_then(|x| x.as_bool())
        .unwrap_or(true);
    let same_source = tour["sourceKey"] == source_info["sourceKey"];
    let ids = id_map(rows);
    let mut out = Vec::new();
    for ticket in arr(tour, "tickets") {
        let tid = get_s(ticket, "ticketId");
        let baseline_place = get_s(ticket, "placeKey");
        let baseline_status = get_i(ticket, "baselineStatus");
        if !same_source {
            out.push(Recon {
                ticket_id: tid,
                source_index: None,
                state: "Source différente".into(),
                detail: "Le relevé appartient à une autre installation GLPI.".into(),
                current_place_key: String::new(),
                completed: false,
                changed: false,
            });
            continue;
        }
        let Some(positions) = ids.get(&tid) else {
            out.push(Recon {
                ticket_id: tid,
                source_index: None,
                state: "Absent du relevé".into(),
                detail: if complete {
                    "Absent du périmètre exporté actuel ; cela ne prouve pas sa suppression dans GLPI."
                        .into()
                } else {
                    "Source partielle : présence inconnue.".into()
                },
                current_place_key: String::new(),
                completed: false,
                changed: false,
            });
            continue;
        };
        if positions.len() != 1 {
            out.push(Recon {
                ticket_id: tid,
                source_index: None,
                state: "ID ambigu".into(),
                detail: "Plusieurs lignes ont cet identifiant ; aucun rapprochement arbitraire."
                    .into(),
                current_place_key: String::new(),
                completed: false,
                changed: false,
            });
            continue;
        }
        let pos = positions[0];
        let row = &rows[pos];
        let place = row_place(row);
        let completed = matches!(get_i(row, "code"), 5 | 6);
        let changed = get_s(row, "fingerprint") != get_s(ticket, "baselineFingerprint");
        let state = if place != baseline_place {
            "Lieu modifié"
        } else if completed && !matches!(baseline_status, 5 | 6) {
            "Terminé depuis"
        } else if changed {
            "Ticket modifié"
        } else {
            "Inchangé"
        }
        .to_string();
        let detail = if place != baseline_place {
            "La localisation actuelle diffère de l’étape mémorisée. Actualisez les étapes après vérification."
                .to_string()
        } else if completed {
            "Statut résolu ou clos dans le relevé courant.".to_string()
        } else if changed {
            "Le titre, statut, priorité, échéance, affectation ou lieu a changé depuis la préparation."
                .to_string()
        } else {
            "Référence identique au relevé de préparation.".to_string()
        };
        out.push(Recon {
            ticket_id: tid,
            source_index: Some(row_index(rows, pos)),
            state,
            detail,
            current_place_key: place,
            completed,
            changed,
        });
    }
    out
}

struct RoadInfo {
    distance: f64,
    duration: f64,
    provider: String,
}
fn find_road(
    tour: &Value,
    day: &str,
    tech: &str,
    from_id: &str,
    to_id: &str,
    from: &Pt,
    to: &Pt,
) -> Option<RoadInfo> {
    if from.lat.is_none() || to.lat.is_none() {
        return None;
    }
    let fp = coord_fp(from, to);
    arr(tour, "roadLegs")
        .iter()
        .find(|leg| {
            get_s(leg, "day") == day
                && get_s(leg, "technicianKey") == tech
                && get_s(leg, "fromStop") == from_id
                && get_s(leg, "toStop") == to_id
                && get_s(leg, "coordinateFingerprint") == fp
        })
        .map(|leg| RoadInfo {
            distance: get_f(leg, "distanceKm").unwrap_or(0.0),
            duration: get_f(leg, "durationMinutes").unwrap_or(0.0),
            provider: get_s(leg, "provider"),
        })
}

#[derive(Clone)]
pub(super) struct Visit {
    pub(super) number: i64,
    pub(super) stop_id: String,
    pub(super) place: String,
    pub(super) address: String,
    pub(super) technician: String,
    arrival: NaiveDateTime,
    pub(super) start: NaiveDateTime,
    pub(super) finish: NaiveDateTime,
    wait: i64,
    pub(super) late: bool,
    straight: Option<f64>,
    road_km: Option<f64>,
    pub(super) travel_used: i64,
    pub(super) site_closed: bool,
    pub(super) tech_unavailable: bool,
    due_exceeded: bool,
    warning: String,
    locked: bool,
}
fn visit_json(v: &Visit) -> Value {
    json!({"number":v.number,"stopId":v.stop_id,"place":v.place,"address":v.address,
    "technician":v.technician,"arrival":iso(v.arrival),"start":iso(v.start),"finish":iso(v.finish),
    "waitMinutes":v.wait,"late":v.late,"straightLineKm":v.straight,"roadKm":v.road_km,
    "travelMinutesUsed":v.travel_used,"siteClosed":v.site_closed,
    "technicianUnavailable":v.tech_unavailable,"dueExceeded":v.due_exceeded,"warning":v.warning})
}
pub(super) struct ScheduleData {
    pub(super) visits: Vec<Visit>,
    pub(super) technicians: Vec<Value>,
    pub(super) warnings: Vec<String>,
    pub(super) can_export: bool,
    work: i64,
    travel: i64,
    waiting: i64,
    late: usize,
    closed: usize,
    unavailable: usize,
    due_exceeded: usize,
}

struct Window {
    from: i64,
    until: i64,
    capacity: Option<i64>,
}
struct Planner<'a> {
    avail: &'a Value,
    midnight: NaiveDateTime,
    start_min: i64,
    end_min: i64,
    date: NaiveDate,
    windows: Vec<Window>,
    window_use: Vec<i64>,
    used: i64,
    morning: i64,
    afternoon: i64,
}
impl<'a> Planner<'a> {
    fn new(avail: &'a Value, date: NaiveDate, start: NaiveTime, end: NaiveTime) -> Self {
        let start_min = minutes_of(start);
        let end_min = minutes_of(end);
        let windows = match avail.get("workWindows") {
            None | Some(Value::Null) => vec![Window {
                from: start_min,
                until: end_min,
                capacity: None,
            }],
            Some(Value::Array(a)) => {
                let mut ws: Vec<Window> = a
                    .iter()
                    .map(|w| Window {
                        from: get_i(w, "fromMinute"),
                        until: get_i(w, "untilMinute"),
                        capacity: w.get("capacityMinutes").and_then(|x| x.as_i64()),
                    })
                    .collect();
                ws.sort_by_key(|w| w.from);
                ws
            }
            _ => vec![Window {
                from: start_min,
                until: end_min,
                capacity: None,
            }],
        };
        Self {
            avail,
            midnight: date.and_time(NaiveTime::MIN),
            start_min,
            end_min,
            date,
            window_use: vec![0; windows.len()],
            windows,
            used: 0,
            morning: 0,
            afternoon: 0,
        }
    }
    fn try_fit(
        &mut self,
        cursor: NaiveDateTime,
        travel: i64,
        duration: i64,
        earliest: &str,
        site: Option<&SiteInfo>,
        skills: Option<&[String]>,
    ) -> Option<(NaiveDateTime, NaiveDateTime, NaiveDateTime, i64)> {
        if get_b(self.avail, "unavailable") {
            return None;
        }
        if let Some(req) = skills {
            let known: Vec<String> = arr(self.avail, "skills")
                .iter()
                .filter_map(|x| x.as_str().map(|s| s.to_string()))
                .collect();
            if req
                .iter()
                .any(|skill| !known.iter().any(|k| token_key(k) == token_key(skill)))
            {
                return None;
            }
        }
        let first = std::cmp::max(self.start_min, ceil_minutes(cursor - self.midnight));
        let earliest_min = if earliest.is_empty() {
            0
        } else {
            parse_time_s(earliest).map(minutes_of).unwrap_or(0)
        };
        for (idx, window) in self.windows.iter().enumerate() {
            let from = std::cmp::max(first, window.from);
            let until = std::cmp::min(self.end_min, window.until);
            let mut departures = vec![from, std::cmp::max(from, 720)];
            departures.sort_unstable();
            departures.dedup();
            for departure in departures {
                if departure >= until && travel + duration > 0 {
                    continue;
                }
                let proposed_arrival = self.midnight + TimeDelta::minutes(departure + travel);
                let requested = self.midnight
                    + TimeDelta::minutes(std::cmp::max(departure + travel, earliest_min));
                let (opening_start, opening_closed) =
                    fit_site_opening(site, self.date, requested, duration);
                if opening_closed {
                    continue;
                }
                let Some(proposed_start) = opening_start else {
                    continue;
                };
                let end_minute =
                    ceil_minutes(proposed_start + TimeDelta::minutes(duration) - self.midnight);
                if end_minute > until || end_minute < departure {
                    continue;
                }
                let minutes = end_minute - departure;
                let morning_part = std::cmp::max(
                    0,
                    std::cmp::min(end_minute, 720) - std::cmp::min(departure, 720),
                );
                let afternoon_part = minutes - morning_part;
                let exceeds =
                    |k: &str, used: i64| self.avail[k].as_i64().is_some_and(|cap| used > cap);
                if exceeds("capacityMinutes", self.used + minutes)
                    || exceeds("morningCapacityMinutes", self.morning + morning_part)
                    || exceeds("afternoonCapacityMinutes", self.afternoon + afternoon_part)
                    || window
                        .capacity
                        .is_some_and(|cap| self.window_use[idx] + minutes > cap)
                {
                    continue;
                }
                self.used += minutes;
                self.morning += morning_part;
                self.afternoon += afternoon_part;
                self.window_use[idx] += minutes;
                return Some((
                    proposed_arrival,
                    proposed_start,
                    proposed_start + TimeDelta::minutes(duration),
                    (proposed_start - proposed_arrival).num_minutes(),
                ));
            }
        }
        None
    }
}

pub(super) fn calculate<'a>(
    tour: &Value,
    rows: &[Value],
    cities: &HashMap<String, &'a Value>,
    sites: &HashMap<String, &'a Value>,
    techs: &[Tech],
    source_info: &Value,
    (target, delay): (&str, i64),
) -> Local<ScheduleData> {
    let tz = tz_for(&get_s(tour, "timeZoneId"))?;
    let start_time = parse_time_s(&get_s(tour, "startTime"))?;
    let end_time = parse_time_s(&get_s(tour, "endTime"))?;
    let stops = arr(tour, "stops");
    if !(0..=1440).contains(&delay)
        || (delay > 0 && !stops.iter().any(|s| get_s(s, "id") == target))
    {
        return Err(ERR_DELAY);
    }
    let reconciliation = reconcile(tour, rows, source_info);
    let mut warnings: Vec<String> = Vec::new();
    if !source_info
        .get("complete")
        .and_then(|x| x.as_bool())
        .unwrap_or(true)
    {
        warnings.push(
            "Le relevé actuel est partiel ou son périmètre complet n’est pas confirmé.".into(),
        );
    }
    let unplaced = arr(tour, "tickets").len() as i64
        - stops
            .iter()
            .map(|s| arr(s, "ticketIds").len() as i64)
            .sum::<i64>();
    if unplaced > 0 {
        warnings.push(format!(
            "{unplaced} ticket(s) du panier n’ont pas d’étape localisée."
        ));
    }
    if reconciliation.iter().any(|r| r.state != "Inchangé") {
        warnings.push(
            "Le rapprochement avec le relevé courant comporte des changements ou absences ; consultez-le avant le départ.".into(),
        );
    }
    let absent: Vec<String> = reconciliation
        .iter()
        .filter(|r| r.state == "Absent du relevé")
        .map(|r| r.ticket_id.clone())
        .collect();
    if !absent.is_empty() {
        let head = if absent.len() == 1 {
            "Un ticket n’est plus".to_string()
        } else {
            format!("{} tickets ne sont plus", absent.len())
        };
        warnings.push(format!(
            "{head} dans le relevé : résolu depuis, ou hors de la recherche. À vérifier avant le départ : {}.",
            absent
                .iter()
                .take(20)
                .cloned()
                .collect::<Vec<_>>()
                .join(", ")
        ));
    }
    let ids = id_map(rows);
    type RouteGroup<'a> = (String, String, Vec<(usize, &'a Value)>);
    let mut groups: Vec<RouteGroup<'_>> = Vec::new();
    for (idx, stop) in stops.iter().enumerate() {
        let tech = {
            let k = get_s(stop, "technicianKey");
            if k.is_empty() {
                get_s(tour, "technicianKey")
            } else {
                k
            }
        };
        let day = {
            let d = get_s(stop, "date");
            if d.is_empty() { get_s(tour, "date") } else { d }
        };
        if let Some(g) = groups.iter_mut().find(|g| g.0 == tech && g.1 == day) {
            g.2.push((idx, stop));
        } else {
            groups.push((tech, day, vec![(idx, stop)]));
        }
    }
    let tour_start = pt_value(&tour["start"]);
    let tour_end = pt_value(&tour["end"]);
    let tour_return = get_i(tour, "returnMinutes");
    let mut visits: Vec<Visit> = Vec::new();
    let mut technicians: Vec<Value> = Vec::new();
    let mut used_roads = 0usize;
    let mut stale_roads = false;
    let (mut work, mut travel_total, mut waiting_total) = (0i64, 0i64, 0i64);
    for (tech_key, day_str, group_stops) in groups {
        let date = parse_date_s(&day_str)?;
        let mut cursor = date.and_time(start_time);
        let day_end = date.and_time(end_time);
        let availability = arr(tour, "availability")
            .iter()
            .find(|av| get_s(av, "technicianKey") == tech_key && get_s(av, "day") == day_str);
        let mut planner = availability.map(|av| Planner::new(av, date, start_time, end_time));
        let mut incompatible = false;
        let mut point = tour_start.clone();
        let mut previous = "start".to_string();
        let (mut intervention, mut travel, mut waiting) = (0i64, 0i64, 0i64);
        let (mut distance_total, mut road_total) = (0.0f64, 0.0f64);
        let mut distance_known = true;
        let mut roads_known = true;
        let technician_name = tech_name(&tech_key, techs);
        for &(idx, stop) in &group_stops {
            if get_s(stop, "id") == target {
                cursor += TimeDelta::minutes(delay);
            }
            let (place, address, next_point, missing, site_info) = location(
                &get_s(stop, "cityId"),
                &get_s(stop, "siteId"),
                cities,
                sites,
            );
            if missing {
                warnings.push(format!("Référence absente : {place}"));
            }
            let road = find_road(
                tour,
                &day_str,
                &tech_key,
                &previous,
                &get_s(stop, "id"),
                &point,
                &next_point,
            );
            let minutes = if let Some(r) = &road {
                r.duration.ceil() as i64
            } else {
                get_i(stop, "travelMinutes")
            };
            if let Some(r) = &road {
                road_total += r.distance;
                used_roads += 1;
            } else {
                roads_known = false;
                stale_roads = stale_roads || !arr(tour, "roadLegs").is_empty();
            }
            let mut arrival = cursor + TimeDelta::minutes(minutes);
            let mut actual = arrival;
            let earliest_s = get_s(stop, "earliest");
            if !earliest_s.is_empty() {
                let e = date.and_time(parse_time_s(&earliest_s)?);
                if actual < e {
                    actual = e;
                }
            }
            let (opening_start, mut opening_closed) = fit_site_opening(
                site_info.as_ref(),
                date,
                actual,
                get_i(stop, "durationMinutes"),
            );
            if let Some(os) = opening_start {
                actual = os;
            }
            let mut finish = actual + TimeDelta::minutes(get_i(stop, "durationMinutes"));
            let mut tech_unavailable = false;
            let mut wait = (actual - arrival).num_minutes();
            if let Some(pl) = planner.as_mut() {
                let skills: Vec<String> = arr(stop, "requiredSkills")
                    .iter()
                    .filter_map(|x| x.as_str().map(|s| s.to_string()))
                    .collect();
                if let Some((fit_arrival, fit_start, fit_finish, fit_wait)) = pl.try_fit(
                    cursor,
                    minutes,
                    get_i(stop, "durationMinutes"),
                    &earliest_s,
                    site_info.as_ref(),
                    Some(&skills),
                ) {
                    arrival = fit_arrival;
                    actual = fit_start;
                    finish = fit_finish;
                    wait = fit_wait;
                    opening_closed = false;
                } else {
                    tech_unavailable = true;
                    incompatible = true;
                }
            }
            let latest_s = get_s(stop, "latest");
            let late = !latest_s.is_empty() && finish > date.and_time(parse_time_s(&latest_s)?);
            let due_exceeded = arr(stop, "ticketIds")
                .iter()
                .filter_map(Value::as_str)
                .filter_map(|id| ids.get(id))
                .filter(|indices| indices.len() == 1)
                .filter_map(|indices| parse_due_at(&rows[indices[0]], &tz))
                .any(|d| finish > d);
            let dist = distance_km(&point, &next_point);
            if let Some(d) = dist {
                distance_total += d;
            } else {
                distance_known = false;
            }
            let warning = if missing {
                "Lieu retiré du référentiel".to_string()
            } else if opening_closed {
                "Aucune plage d’ouverture ne permet cette visite".to_string()
            } else if tech_unavailable {
                "Présence, capacité ou compétence déclarée incompatible".to_string()
            } else if late {
                "Fin après la fenêtre prévue".to_string()
            } else if due_exceeded {
                "Intervention après une échéance de ticket".to_string()
            } else if let Some(r) = &road {
                format!("Trajet routier calculé · {}", r.provider)
            } else {
                "Trajet saisi · distance à vol d’oiseau".to_string()
            };
            visits.push(Visit {
                number: (idx + 1) as i64,
                stop_id: get_s(stop, "id"),
                place,
                address,
                technician: technician_name.clone(),
                arrival,
                start: actual,
                finish,
                wait,
                late,
                straight: dist,
                road_km: road.as_ref().map(|r| r.distance),
                travel_used: minutes,
                site_closed: opening_closed,
                tech_unavailable,
                due_exceeded,
                warning,
                locked: get_b(stop, "locked"),
            });
            cursor = finish;
            point = next_point;
            previous = get_s(stop, "id");
            intervention += get_i(stop, "durationMinutes");
            travel += minutes;
            waiting += wait;
        }
        let return_road = find_road(
            tour, &day_str, &tech_key, &previous, "end", &point, &tour_end,
        );
        let return_minutes = if let Some(r) = &return_road {
            r.duration.ceil() as i64
        } else {
            tour_return
        };
        if let Some(pl) = planner.as_mut() {
            if return_minutes > 0 {
                if let Some((_, _, return_finish, _)) =
                    pl.try_fit(cursor, return_minutes, 0, "", None, None)
                {
                    cursor = return_finish;
                } else {
                    cursor += TimeDelta::minutes(return_minutes);
                    incompatible = true;
                    warnings.push(format!(
                        "Retour incompatible avec la présence ou la capacité déclarée de {technician_name} le {day_str}."
                    ));
                }
            }
        } else {
            cursor += TimeDelta::minutes(return_minutes);
        }
        travel += return_minutes;
        if tour_end.lat.is_some() {
            if let Some(back) = distance_km(&point, &tour_end) {
                distance_total += back;
            } else {
                distance_known = false;
            }
            if let Some(r) = &return_road {
                road_total += r.distance;
                used_roads += 1;
            } else {
                roads_known = false;
                stale_roads = stale_roads || !arr(tour, "roadLegs").is_empty();
            }
        } else if !tour_end.label.is_empty() || tour_return > 0 {
            distance_known = false;
            roads_known = false;
        }
        let outside = cursor > day_end || incompatible;
        technicians.push(json!({
            "technician":technician_name,"stops":group_stops.len(),
            "tickets":group_stops.iter().map(|(_,s)| arr(s,"ticketIds").len()).sum::<usize>(),
            "interventionMinutes":intervention,"travelMinutes":travel,"waitMinutes":waiting,
            "finish":iso(cursor),"outsideDay":outside,
            "straightLineKm":if distance_known {Some(distance_total)} else {None},
            "date":day_str,"roadKm":if roads_known {Some(road_total)} else {None}
        }));
        work += intervention;
        travel_total += travel;
        waiting_total += waiting;
    }
    if visits.iter().any(|v| v.late) {
        warnings.push("Une ou plusieurs fenêtres horaires sont dépassées.".into());
    }
    if visits.iter().any(|v| v.site_closed) {
        warnings.push(
            "Des visites ne respectent pas les ouvertures ou fermetures déclarées des sites."
                .into(),
        );
    }
    if visits.iter().any(|v| v.tech_unavailable) {
        warnings.push(
            "Des visites ne respectent pas la présence, la capacité ou les compétences déclarées du technicien. Recalculez la répartition ou adaptez explicitement les contraintes.".into(),
        );
    }
    if visits.iter().any(|v| v.due_exceeded) {
        warnings.push(
            "Des interventions finissent après une échéance de ticket connue ; arbitrez le scénario avant de le valider.".into(),
        );
    }
    if technicians
        .iter()
        .any(|t| t["outsideDay"].as_bool().unwrap_or(false))
    {
        warnings.push("Une ou plusieurs tournées dépassent la fin de journée configurée.".into());
    }
    if stale_roads {
        warnings.push(
            "Des trajets routiers ne correspondent plus au parcours courant : durées saisies utilisées, recalcul routier nécessaire.".into(),
        );
    }
    warnings.push(if used_roads == 0 {
        "Trajets : durées de la tournée, 15 min par étape quand rien n’a été saisi ; kilomètres indicatifs à vol d’oiseau. Aucun trafic temps réel.".to_string()
    } else {
        format!("{used_roads} trajet(s) routiers issus du fournisseur choisi ; les autres durées restent saisies. Aucun trafic temps réel garanti.")
    });
    visits.sort_by(|a, b| a.start.cmp(&b.start).then(a.number.cmp(&b.number)));
    let can_export = !visits.is_empty()
        && reconciliation.iter().all(|r| {
            r.state == "Absent du relevé"
                || (r.source_index.is_some()
                    && !r.current_place_key.is_empty()
                    && r.state != "Source différente"
                    && r.state != "Lieu modifié")
        })
        && visits.iter().all(|v| !v.tech_unavailable)
        && warnings.iter().all(|w| !w.starts_with("Référence absente"));
    Ok(ScheduleData {
        late: visits.iter().filter(|v| v.late).count(),
        closed: visits.iter().filter(|v| v.site_closed).count(),
        unavailable: visits.iter().filter(|v| v.tech_unavailable).count(),
        due_exceeded: visits.iter().filter(|v| v.due_exceeded).count(),
        visits,
        technicians,
        warnings,
        can_export,
        work,
        travel: travel_total,
        waiting: waiting_total,
    })
}

fn facts(tour: &Value, rows: &[Value], schedule: &ScheduleData, tz: &Tz) -> Value {
    let ids = id_map(rows);
    let due_unknown = arr(tour, "tickets")
        .iter()
        .filter(|ticket| {
            let tid = get_s(ticket, "ticketId");
            match ids.get(&tid) {
                Some(pos) if pos.len() == 1 => parse_due_at(&rows[pos[0]], tz).is_none(),
                _ => true,
            }
        })
        .count();
    let road_km = if !schedule.technicians.is_empty()
        && schedule.technicians.iter().all(|t| !t["roadKm"].is_null())
    {
        Some(
            schedule
                .technicians
                .iter()
                .filter_map(|t| t["roadKm"].as_f64())
                .sum::<f64>(),
        )
    } else {
        None
    };
    json!({
        "name":get_s(tour,"name"),"tickets":arr(tour,"tickets").len(),"stops":arr(tour,"stops").len(),
        "interventionMinutes":schedule.technicians.iter().filter_map(|t| t["interventionMinutes"].as_i64()).sum::<i64>(),
        "travelMinutes":schedule.technicians.iter().filter_map(|t| t["travelMinutes"].as_i64()).sum::<i64>(),
        "waitingMinutes":schedule.technicians.iter().filter_map(|t| t["waitMinutes"].as_i64()).sum::<i64>(),
        "missedWindows":schedule.late,"closedSites":schedule.closed,"missedDueDates":schedule.due_exceeded,
        "unknownDueDates":due_unknown,"roadKm":road_km,
        "routedLegs":schedule.visits.iter().filter(|v| v.road_km.is_some()).count(),
        "explanation":"Échéances issues du relevé ; kilomètres routiers disponibles seulement si tous les segments ont été calculés pour ce parcours. Les paniers doivent être identiques pour comparer leur efficacité."
    })
}

fn op_stops(
    ctx: &Context<'_>,
    a: &Value,
    version: u64,
    tour: &Value,
    rows: &[Value],
    source_info: &Value,
) -> Local<Value> {
    let (offset, limit) = page(a)?;
    let (cities, sites) = build_maps(ctx.effective);
    let techs = build_techs(source_info);
    let schedule = calculate(tour, rows, &cities, &sites, &techs, source_info, ("", 0))?;
    let stops = arr(tour, "stops");
    let items: Vec<Value> = stops
        .iter()
        .enumerate()
        .skip(offset)
        .take(limit)
        .map(|(idx, stop)| {
            let (place, _, _, _, _) =
                location(&get_s(stop, "cityId"), &get_s(stop, "siteId"), &cities, &sites);
            let key = {
                let k = get_s(stop, "technicianKey");
                if k.is_empty() {
                    get_s(tour, "technicianKey")
                } else {
                    k
                }
            };
            let day = {
                let d = get_s(stop, "date");
                if d.is_empty() {
                    get_s(tour, "date")
                } else {
                    d
                }
            };
            let weather = weather_for_stop(tour, &get_s(stop, "id"), &day, &cities, &sites);
            json!({"number":idx+1,"stop":stop,"place":place,"technician":techs.iter().find(|t|t.key==key).map_or("À attribuer",|v|v.name.as_str()),
                "visit":schedule.visits.iter().find(|v| v.stop_id==get_s(stop,"id")).map(visit_json),
                "weather":weather})
        })
        .collect();
    Ok(
        json!({"revision":ctx.revision,"draftVersion":version,"total":stops.len(),
        "offset":offset,"limit":limit,"items":items}),
    )
}

fn op_calculate(
    ctx: &Context<'_>,
    a: &Value,
    version: u64,
    tour: &Value,
    rows: &[Value],
    source_info: &Value,
) -> Local<Value> {
    let (offset, limit) = page(a)?;
    let (cities, sites) = build_maps(ctx.effective);
    let techs = build_techs(source_info);
    let schedule = calculate(tour, rows, &cities, &sites, &techs, source_info, ("", 0))?;
    let tz = tz_for(&get_s(tour, "timeZoneId"))?;
    let facts_value = facts(tour, rows, &schedule, &tz);
    Ok(json!({
        "revision":ctx.revision,"draftVersion":version,"total":schedule.visits.len(),
        "offset":offset,"limit":limit,
        "items":schedule.visits.iter().skip(offset).take(limit).map(visit_json).collect::<Vec<_>>(),
        "canExportCalendar":schedule.can_export,
        "warnings":schedule.warnings,
        "totals":{"interventions":schedule.work,"travel":schedule.travel,"waiting":schedule.waiting,
            "late":schedule.late,"closed":schedule.closed,"unavailable":schedule.unavailable},
        "technicians":schedule.technicians.iter().take(448).cloned().collect::<Vec<_>>(),
        "availability":arr(tour,"availability").iter().take(448).cloned().collect::<Vec<_>>(),
        "facts":facts_value
    }))
}

fn op_delay(
    ctx: &Context<'_>,
    a: &Value,
    tour: &Value,
    rows: &[Value],
    source_info: &Value,
) -> Local<Value> {
    let delay = a
        .get("delay")
        .map_or(Some(0), |n| n.as_i64().filter(|n| (1..=1440).contains(n)))
        .ok_or("Valeur numérique hors limites : delay")?;
    let stop_id = text(a, "stopId", 40)?;
    if delay == 0 {
        return Err(ERR_DELAY);
    }
    let (cities, sites) = build_maps(ctx.effective);
    let techs = build_techs(source_info);
    let baseline = calculate(tour, rows, &cities, &sites, &techs, source_info, ("", 0))?;
    let projected = calculate(
        tour,
        rows,
        &cities,
        &sites,
        &techs,
        source_info,
        (stop_id, delay),
    )?;
    let mut sorted = projected.visits.clone();
    sorted.sort_by_key(|v| v.number);
    let items: Vec<Value> = sorted
        .iter()
        .filter_map(|v| {
            let old = baseline.visits.iter().find(|o| o.stop_id == v.stop_id)?;
            let shifted = old.start != v.start || old.finish != v.finish;
            let risk = shifted
                && (v.late
                    || v.site_closed
                    || v.tech_unavailable
                    || v.due_exceeded
                    || v.locked
                    || old.finish.date() != v.finish.date());
            Some(
                json!({"number":v.number,"place":v.place,"technician":v.technician,
                "before":iso(old.start),"start":iso(v.start),"finish":iso(v.finish),
                "shifted":shifted,"risk":risk,"warning":v.warning}),
            )
        })
        .collect();
    Ok(json!({"items":items,"warnings":projected.warnings,"technicians":projected.technicians}))
}

fn op_reconciliation(
    ctx: &Context<'_>,
    a: &Value,
    version: u64,
    tour: &Value,
    rows: &[Value],
    source_info: &Value,
) -> Local<Value> {
    let (offset, limit) = page(a)?;
    let all = reconcile(tour, rows, source_info);
    let changed_only = flag(a, "changedOnly", false)?;
    let filtered: Vec<Recon> = all
        .iter()
        .filter(|r| !changed_only || r.state != "Inchangé")
        .cloned()
        .collect();
    Ok(
        json!({"revision":ctx.revision,"draftVersion":version,"total":filtered.len(),
        "offset":offset,"limit":limit,
        "items":filtered.iter().skip(offset).take(limit).map(recon_json).collect::<Vec<_>>(),
        "missing":all.iter().filter(|r| r.source_index.is_none()).count(),
        "changed":all.iter().filter(|r| r.changed).count(),
        "completed":all.iter().filter(|r| r.completed).count()}),
    )
}

pub(super) fn op_day(a: &Value, register: &[Value]) -> Local<Value> {
    let day_str = text(a, "date", 10)?;
    document::day(day_str)?;
    let key = glpi_pilot::context::technician_display(text(a, "technician", 400)?).to_uppercase();
    let (offset, limit) = page(a)?;
    let mut all: Vec<Value> = Vec::new();
    for tour in register {
        let mut groups: Vec<(String, Vec<String>)> = Vec::new();
        for stop in arr(tour, "stops") {
            let eff_date = {
                let d = get_s(stop, "date");
                if d.is_empty() { get_s(tour, "date") } else { d }
            };
            if eff_date != day_str {
                continue;
            }
            let gkey = {
                let k = get_s(stop, "technicianKey");
                if k.is_empty() {
                    get_s(tour, "technicianKey")
                } else {
                    k
                }
            };
            let entry = match groups.iter_mut().find(|g| g.0 == gkey) {
                Some(e) => e,
                None => {
                    groups.push((gkey.clone(), Vec::new()));
                    groups.last_mut().unwrap()
                }
            };
            for tid in arr(stop, "ticketIds").iter().filter_map(|x| x.as_str()) {
                if !entry.1.iter().any(|t| t == tid) {
                    entry.1.push(tid.to_string());
                }
            }
        }
        for (gkey, tids) in groups {
            if !key.is_empty() && gkey != key {
                continue;
            }
            all.push(
                json!({"tourId":get_s(tour,"id"),"name":get_s(tour,"name"),"date":day_str,
                "state":get_s(tour,"state"),"startTime":get_s(tour,"startTime"),
                "endTime":get_s(tour,"endTime"),"technicianKey":gkey,"ticketIds":tids}),
            );
        }
    }
    all.sort_by(|x, y| {
        get_s(x, "startTime")
            .cmp(&get_s(y, "startTime"))
            .then_with(|| {
                get_s(x, "name")
                    .to_lowercase()
                    .cmp(&get_s(y, "name").to_lowercase())
            })
    });
    Ok(json!({"total":all.len(),"offset":offset,"limit":limit,
        "items":all.iter().skip(offset).take(limit).cloned().collect::<Vec<_>>()}))
}

pub(super) fn answer(
    ctx: &Context<'_>,
    op: &str,
    a: &Value,
    version: u64,
    tour: &Value,
    src: &Source,
) -> Local<Value> {
    let source_info = &src.info;
    let rows = &src.rows;
    match op {
        "terrain.tours.stops" => op_stops(ctx, a, version, tour, rows, source_info),
        "terrain.tours.calculate" => op_calculate(ctx, a, version, tour, rows, source_info),
        "terrain.tours.delay" => op_delay(ctx, a, tour, rows, source_info),
        "terrain.tours.reconciliation" => {
            op_reconciliation(ctx, a, version, tour, rows, source_info)
        }
        _ => Err(ERR_UNAVAIL),
    }
}
