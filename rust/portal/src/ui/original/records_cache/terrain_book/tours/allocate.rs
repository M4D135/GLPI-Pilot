//! Répartition des étapes sur plusieurs jours/techniciens (terrain.tours.allocate).
use super::*;
use chrono::{Datelike, NaiveDate, NaiveDateTime};
use std::cmp::Ordering;
use std::collections::{BTreeMap, HashMap, HashSet};

const AVAIL_ERR: &str = "Disponibilités : au maximum 32 techniciens sur 14 jours, sans doublon, avec plages et capacités valides.";
const LOCKED_ERR: &str = "Une étape verrouillée ne respecte pas la disponibilité, la capacité déclarée ou les compétences. Vérifiez-la avant de répartir.";
const LOCKED_LOAD_ERR: &str =
    "Les étapes verrouillées dépassent une capacité ou une plage d’ouverture.";
const DONE_ERR: &str = "Revenez au brouillon pour répartir une tournée effectuée.";
const EMPTY_ERR: &str = "Déclarez au moins une disponibilité pour répartir les étapes.";
const UNASSIGNED_REASON: &str = "Aucun créneau compatible avec les compétences, disponibilités, capacités déclarées et ouvertures ; étape laissée sans technicien.";

fn is_text_str(s: &str, max: usize) -> bool {
    s.encode_utf16().count() <= max && !s.chars().any(|c| c.is_control())
}
fn avail_cap(item: &Value, key: &str, max: i64) -> Local<Option<i64>> {
    match item.get(key) {
        None | Some(Value::Null) => Ok(None),
        Some(v) => v
            .as_i64()
            .filter(|n| (0..=max).contains(n))
            .map(Some)
            .ok_or(AVAIL_ERR),
    }
}
fn validate_availability(availability: &[Value]) -> Local<()> {
    if availability.len() > 448 {
        return Err(AVAIL_ERR);
    }
    let mut pairs = HashSet::new();
    let mut techs = HashSet::new();
    let mut days = HashSet::new();
    let mut spans_all: Vec<Vec<(i64, i64)>> = Vec::new();
    for item in availability {
        if !item.is_object() {
            return Err(AVAIL_ERR);
        }
        let Some(tech) = item
            .get("technicianKey")
            .and_then(Value::as_str)
            .filter(|s| !s.trim().is_empty() && is_text_str(s, 400))
        else {
            return Err(AVAIL_ERR);
        };
        let Some(day) = item.get("day").and_then(Value::as_str).filter(|s| {
            NaiveDate::parse_from_str(s, "%Y-%m-%d")
                .is_ok_and(|d| (2000..=2100).contains(&d.year()))
        }) else {
            return Err(AVAIL_ERR);
        };
        if !pairs.insert((tech.to_owned(), day.to_owned())) {
            return Err(AVAIL_ERR);
        }
        techs.insert(tech.to_owned());
        days.insert(day.to_owned());
        avail_cap(item, "capacityMinutes", 1440)?;
        avail_cap(item, "morningCapacityMinutes", 720)?;
        avail_cap(item, "afternoonCapacityMinutes", 720)?;
        for key in ["skills", "territories"] {
            let Some(list) = item.get(key).and_then(Value::as_array) else {
                return Err(AVAIL_ERR);
            };
            if list.len() > 100
                || list.iter().any(|v| {
                    !v.as_str()
                        .is_some_and(|s| !s.trim().is_empty() && is_text_str(s, 120))
                })
            {
                return Err(AVAIL_ERR);
            }
        }
        let mut spans = Vec::new();
        if let Some(windows) = item.get("workWindows").filter(|v| !v.is_null()) {
            let Some(list) = windows.as_array() else {
                return Err(AVAIL_ERR);
            };
            if list.len() > 56 {
                return Err(AVAIL_ERR);
            }
            for w in list {
                let (Some(from), Some(until)) = (
                    w.get("fromMinute").and_then(Value::as_i64),
                    w.get("untilMinute").and_then(Value::as_i64),
                ) else {
                    return Err(AVAIL_ERR);
                };
                if from < 0 || until > 1440 || from >= until {
                    return Err(AVAIL_ERR);
                }
                match w.get("capacityMinutes") {
                    None | Some(Value::Null) => {}
                    Some(v) => {
                        if !v
                            .as_i64()
                            .is_some_and(|c| (0..=(until - from)).contains(&c))
                        {
                            return Err(AVAIL_ERR);
                        }
                    }
                }
                spans.push((from, until));
            }
            spans.sort_by_key(|(from, _)| *from);
        }
        spans_all.push(spans);
    }
    if techs.len() > 32 || days.len() > 14 {
        return Err(AVAIL_ERR);
    }
    for spans in spans_all {
        if spans.windows(2).any(|pair| pair[1].0 < pair[0].1) {
            return Err("Deux plages de présence d’un technicien se chevauchent.");
        }
    }
    Ok(())
}
fn str_list(v: &Value, key: &str) -> Vec<String> {
    v.get(key)
        .and_then(Value::as_array)
        .map(|a| {
            a.iter()
                .filter_map(|x| x.as_str().map(str::to_owned))
                .collect()
        })
        .unwrap_or_default()
}
fn has_skills(stop: &Value, avail: &Value) -> bool {
    let known = str_list(avail, "skills");
    str_list(stop, "requiredSkills").iter().all(|req| {
        known
            .iter()
            .any(|k| schedule::token_key(k) == schedule::token_key(req))
    })
}
fn eff_day(stop: &Value, tour: &Value) -> String {
    let d = s(stop, "date");
    if d.is_empty() {
        s(tour, "date").to_owned()
    } else {
        d.to_owned()
    }
}
fn due_of(
    stop: &Value,
    ids: &HashMap<String, Vec<usize>>,
    rows: &[Value],
    tz: &chrono_tz::Tz,
) -> Option<NaiveDateTime> {
    str_list(stop, "ticketIds")
        .iter()
        .filter_map(|id| ids.get(id.trim()))
        .filter(|pos| pos.len() == 1)
        .filter_map(|pos| schedule::parse_due_at(&rows[pos[0]], tz))
        .min()
}
fn fits(
    trial: &Value,
    avail: &Value,
    cities: &HashMap<String, &Value>,
    sites: &HashMap<String, &Value>,
    techs: &[schedule::Tech],
    src: &Source,
) -> Local<(bool, i64)> {
    let schedule = schedule::calculate(trial, &src.rows, cities, sites, techs, &src.info, ("", 0))?;
    let name = schedule::tech_name(s(avail, "technicianKey"), techs);
    let day = s(avail, "day");
    let mut minutes = 0;
    let mut bad = false;
    for t in &schedule.technicians {
        if s(t, "date") == day && s(t, "technician") == name {
            minutes += t["interventionMinutes"].as_i64().unwrap_or(0)
                + t["travelMinutes"].as_i64().unwrap_or(0)
                + t["waitMinutes"].as_i64().unwrap_or(0);
            if t["outsideDay"].as_bool().unwrap_or(false) {
                bad = true;
            }
        }
    }
    match avail.get("capacityMinutes").and_then(Value::as_i64) {
        Some(cap) if minutes <= cap => {}
        _ => bad = true,
    }
    if schedule.visits.iter().any(|v| {
        v.start.format("%Y-%m-%d").to_string() == day
            && v.technician == name
            && (v.late || v.site_closed || v.tech_unavailable)
    }) {
        bad = true;
    }
    Ok((!bad, minutes))
}

pub(super) fn distribute(
    ctx: &Context<'_>,
    src: &Source,
    tour: &Value,
    availability: &[Value],
    now: &str,
) -> Local<(Value, usize, Vec<Value>)> {
    document::validate_tour(tour)?;
    if s(tour, "state") == "done" {
        return Err(DONE_ERR);
    }
    validate_availability(availability)?;
    if availability.is_empty() {
        return Err(EMPTY_ERR);
    }
    let (cities, sites) = schedule::build_maps(ctx.effective);
    let techs = schedule::build_techs(&src.info);
    let mut copy = tour.clone();
    document::edited(
        &mut copy,
        now,
        "Répartition sur plusieurs journées ou techniciens",
    )?;
    let tour_tech = s(&copy, "technicianKey").to_owned();
    for stop in copy["stops"].as_array_mut().ok_or(document::BAD)? {
        if s(stop, "technicianKey").is_empty() {
            stop["technicianKey"] = json!(tour_tech);
        }
    }
    copy["technicianKey"] = json!("");
    copy["availability"] = Value::Array(availability.to_vec());
    let stops = rows(&copy, "stops")?.to_vec();
    let mut allocated: Vec<Value> = Vec::new();
    for stop in &stops {
        if !stop["locked"].as_bool().unwrap_or(false) {
            continue;
        }
        let day = eff_day(stop, &copy);
        let Some(constraint) = availability
            .iter()
            .find(|a| s(a, "day") == day && s(a, "technicianKey") == s(stop, "technicianKey"))
        else {
            return Err(LOCKED_ERR);
        };
        if constraint["unavailable"].as_bool().unwrap_or(false)
            || constraint["capacityMinutes"].as_i64().is_none()
            || !has_skills(stop, constraint)
        {
            return Err(LOCKED_ERR);
        }
        allocated.push(stop.clone());
    }
    let mut loads: HashMap<(String, String), i64> = HashMap::new();
    {
        let mut initial = copy.clone();
        initial["stops"] = json!(allocated.clone());
        for constraint in availability {
            if allocated.iter().any(|stop| {
                eff_day(stop, &copy) == s(constraint, "day")
                    && s(stop, "technicianKey") == s(constraint, "technicianKey")
            }) {
                let (ok, minutes) = fits(&initial, constraint, &cities, &sites, &techs, src)?;
                if !ok {
                    return Err(LOCKED_LOAD_ERR);
                }
                loads.insert(
                    (
                        s(constraint, "technicianKey").to_owned(),
                        s(constraint, "day").to_owned(),
                    ),
                    minutes,
                );
            }
        }
    }
    let ids = schedule::id_map(&src.rows);
    let tz = schedule::tz_for(s(&copy, "timeZoneId"))?;
    let mut order: Vec<(usize, Option<NaiveDateTime>, i64)> = rows(&copy, "stops")?
        .iter()
        .enumerate()
        .filter(|(_, stop)| !stop["locked"].as_bool().unwrap_or(false))
        .map(|(idx, stop)| {
            (
                idx,
                due_of(stop, &ids, &src.rows, &tz),
                stop["durationMinutes"].as_i64().unwrap_or(0),
            )
        })
        .collect();
    order.sort_by(|a, b| {
        let due = match (a.1, b.1) {
            (None, None) => Ordering::Equal,
            (None, Some(_)) => Ordering::Greater,
            (Some(_), None) => Ordering::Less,
            (Some(x), Some(y)) => x.cmp(&y),
        };
        due.then_with(|| b.2.cmp(&a.2))
    });
    let mut issues = Vec::new();
    for (idx, _, _) in order {
        let stop = rows(&copy, "stops")?[idx].clone();
        let duration = stop["durationMinutes"].as_i64().unwrap_or(0);
        let travel = stop["travelMinutes"].as_i64().unwrap_or(0);
        let city = cities.get(s(&stop, "cityId")).copied();
        let mut candidates: Vec<&Value> = availability
            .iter()
            .filter(|a| {
                !a["unavailable"].as_bool().unwrap_or(false)
                    && a["capacityMinutes"].as_i64().is_some_and(|c| c > 0)
                    && has_skills(&stop, a)
            })
            .collect();
        let ratio = |x: &Value| {
            loads
                .get(&(s(x, "technicianKey").to_owned(), s(x, "day").to_owned()))
                .copied()
                .unwrap_or(0) as f64
                / x["capacityMinutes"].as_i64().unwrap_or(1) as f64
        };
        let bonus = |x: &Value| {
            city.is_some_and(|c| {
                str_list(x, "territories").iter().any(|t| {
                    [
                        s(c, "name"),
                        s(c, "sector"),
                        s(c, "department"),
                        s(c, "region"),
                    ]
                    .iter()
                    .any(|n| schedule::token_key(n) == schedule::token_key(t))
                })
            })
        };
        candidates.sort_by(|a, b| {
            s(a, "day")
                .cmp(s(b, "day"))
                .then_with(|| ratio(a).partial_cmp(&ratio(b)).unwrap_or(Ordering::Equal))
                .then_with(|| bonus(b).cmp(&bonus(a)))
                .then_with(|| s(a, "technicianKey").cmp(s(b, "technicianKey")))
        });
        let mut assigned = false;
        for candidate in candidates {
            let cap = candidate["capacityMinutes"].as_i64().unwrap_or(0);
            let load = loads
                .get(&(
                    s(candidate, "technicianKey").to_owned(),
                    s(candidate, "day").to_owned(),
                ))
                .copied()
                .unwrap_or(0);
            if load + duration + travel > cap {
                continue;
            }
            let mut item = stop.clone();
            item["date"] = json!(s(candidate, "day"));
            item["technicianKey"] = json!(s(candidate, "technicianKey"));
            let mut proposed: BTreeMap<String, Value> = allocated
                .iter()
                .map(|st| (s(st, "id").to_owned(), st.clone()))
                .collect();
            proposed.insert(s(&item, "id").to_owned(), item.clone());
            let mut trial = copy.clone();
            trial["stops"] = json!(
                rows(&copy, "stops")?
                    .iter()
                    .filter_map(|st| proposed.get(s(st, "id")))
                    .cloned()
                    .collect::<Vec<_>>()
            );
            let (ok, minutes) = fits(&trial, candidate, &cities, &sites, &techs, src)?;
            if !ok {
                continue;
            }
            copy["stops"][idx]["date"] = json!(s(candidate, "day"));
            copy["stops"][idx]["technicianKey"] = json!(s(candidate, "technicianKey"));
            allocated.push(item);
            loads.insert(
                (
                    s(candidate, "technicianKey").to_owned(),
                    s(candidate, "day").to_owned(),
                ),
                minutes,
            );
            assigned = true;
            break;
        }
        if !assigned {
            copy["stops"][idx]["date"] = json!("");
            copy["stops"][idx]["technicianKey"] = json!("");
            let place =
                schedule::place_name(s(&stop, "cityId"), s(&stop, "siteId"), &cities, &sites);
            issues.push(json!({
                "stopId": s(&stop, "id"),
                "place": place,
                "reason": UNASSIGNED_REASON
            }));
        }
    }
    document::validate_tour(&copy)?;
    Ok((copy, allocated.len(), issues))
}
