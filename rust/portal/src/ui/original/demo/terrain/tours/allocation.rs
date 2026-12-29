//! Share the validated work-period, exception and absence model with the
//! original roster. No implicit capacity when declarations are missing.
use super::*;
use crate::harvest::dispatch::original::capacities;
use crate::workspace::providers::Settings;
use chrono::Datelike;
pub(super) fn services(slot: &mut Option<Value>, a: &Value, save: bool) -> Local<Value> {
    if save {
        let s = &a["settings"];
        let raw = json!({"RoutingEndpoint":s["routingEndpoint"],"RoutingProfile":s["routingProfile"],"WeatherEndpoint":s["weatherEndpoint"]});
        let validated = Settings::parse(&raw.to_string())?;
        let v = json!(validated);
        *slot = Some(
            json!({"routingEndpoint":v["RoutingEndpoint"],"routingProfile":v["RoutingProfile"],"weatherEndpoint":v["WeatherEndpoint"]}),
        );
    }
    Ok(slot.clone().unwrap_or_else(
        || json!({"routingEndpoint":"","routingProfile":"driving","weatherEndpoint":""}),
    ))
}
pub(super) fn availability(d: &Demo, key: &str, date: NaiveDate) -> Local<Value> {
    let p = d.people.get(key)?;
    let [am, pm, total] = capacities(&p, date)?;
    let mut territories = BTreeSet::new();
    for k in ["primaryTerritories", "backupTerritories"] {
        for s in p[k].as_array().ok_or(BAD)? {
            territories.insert(s.as_str().ok_or(BAD)?);
        }
    }
    let periods = p["workPeriods"].as_array().ok_or(BAD)?;
    let windows=(!periods.is_empty()).then(||periods.iter().filter(|w|w["day"]==date.weekday().num_days_from_sunday()).map(|w|json!({"fromMinute":w["startMinute"],"untilMinute":w["endMinute"],"capacityMinutes":w["capacityMinutes"]})).collect::<Vec<_>>());
    Ok(
        json!({"technicianKey":key,"day":date.to_string(),"capacityMinutes":total,"morningCapacityMinutes":am,"afternoonCapacityMinutes":pm,"skills":p["skills"],"territories":territories,"unavailable":total==Some(0),"workWindows":windows}),
    )
}
fn skills(e: &Details, p: &Value) -> bool {
    e.required_skills.iter().all(|skill| {
        p["skills"].as_array().is_some_and(|v| {
            v.iter().any(|k| {
                k.as_str()
                    .is_some_and(|s| s.trim().to_uppercase() == skill.trim().to_uppercase())
            })
        })
    })
}
pub(super) struct Load {
    pub(super) data: Value,
    am: i64,
    pm: i64,
    used: BTreeMap<usize, i64>,
}
impl Load {
    pub(super) fn new(data: Value) -> Self {
        Self {
            data,
            am: 0,
            pm: 0,
            used: BTreeMap::new(),
        }
    }
    pub(super) fn charge(&mut self, from: i64, until: i64, stop: Option<&Details>) -> bool {
        if from == until {
            return true;
        }
        let p = &self.data;
        let mut ok = p["unavailable"] != true && stop.is_none_or(|e| skills(e, p));
        self.am += (until.min(720) - from).max(0);
        self.pm += (until - from.max(720)).max(0);
        if let Some(windows) = p["workWindows"].as_array() {
            let Some((i, w)) = windows.iter().enumerate().find(|(_, w)| {
                w["fromMinute"].as_i64().is_some_and(|start| start <= from)
                    && w["untilMinute"].as_i64().is_some_and(|end| end >= until)
            }) else {
                return false;
            };
            let used = self.used.entry(i).or_default();
            *used += until - from;
            ok &= w["capacityMinutes"].as_i64().is_none_or(|n| *used <= n);
        }
        ok && p["morningCapacityMinutes"]
            .as_i64()
            .is_none_or(|n| self.am <= n)
            && p["afternoonCapacityMinutes"]
                .as_i64()
                .is_none_or(|n| self.pm <= n)
            && p["capacityMinutes"]
                .as_i64()
                .is_none_or(|n| self.am + self.pm <= n)
    }
}
impl Tour {
    pub(super) fn capacity(&self, d: &Demo, a: &Value) -> Local<Vec<Value>> {
        let days = number(a, "days", 5, 1, 14)?;
        let mut result = vec![];
        let keys = a["technicians"]
            .as_array()
            .filter(|v| !v.is_empty() && v.len() <= 32)
            .ok_or(BAD)?;
        let known = technicians(&d.table);
        let mut seen = BTreeSet::new();
        for key in keys {
            let k = key.as_str().ok_or(BAD)?.trim().to_uppercase();
            if !known.contains_key(&k) {
                return Err("Technicien absent du relevé.");
            }
            if !seen.insert(k.clone()) {
                continue;
            }
            for i in 0..days {
                let date = day(&self.h.date)? + TimeDelta::days(i);
                day(&date.to_string())?;
                result.push(availability(d, &k, date)?)
            }
        }
        Ok(result)
    }
    pub(super) fn distribute(&mut self, d: &Demo, options: &[Value]) -> Local<Value> {
        if self.state == "done" {
            return Err("Revenez au brouillon pour répartir cette tournée.");
        }
        for stop in &mut self.stops {
            if stop.edit.technician_key.is_empty() {
                stop.edit.technician_key.clone_from(&self.h.technician_key)
            }
        }
        self.h.technician_key.clear();
        let mut order = (0..self.stops.len()).collect::<Vec<_>>();
        order.sort_by_key(|&i| {
            let stop = &self.stops[i];
            let due = stop
                .ticket_ids
                .iter()
                .filter_map(|id| d.table.rows().iter().find(|r| &r[0] == id))
                .filter_map(|r| time(&r[21]).ok())
                .min()
                .unwrap_or(NaiveDateTime::MAX);
            (
                !stop.edit.locked,
                due,
                std::cmp::Reverse(stop.edit.duration_minutes),
            )
        });
        let mut claimed = BTreeSet::new();
        let mut issues = vec![];
        let mut loads = vec![0i64; options.len()];
        for i in order {
            let mut s = self.stops[i].clone();
            let mut candidates = options
                .iter()
                .enumerate()
                .filter(|(_, p)| {
                    p["capacityMinutes"].as_i64().is_some_and(|n| n > 0)
                        && skills(&s.edit, p)
                        && (!s.edit.locked
                            || (p["technicianKey"] == s.key(self).0 && p["day"] == s.key(self).1))
                })
                .collect::<Vec<_>>();
            candidates.sort_by_key(|(j, p)| {
                let city = s.loc.city().to_uppercase();
                let local = p["territories"].as_array().is_some_and(|v| {
                    v.iter()
                        .any(|t| t.as_str().is_some_and(|s| s.to_uppercase() == city))
                });
                (
                    p["day"].to_string(),
                    loads[*j] * 1_000_000 / p["capacityMinutes"].as_i64().unwrap_or(1),
                    !local,
                    p["technicianKey"].to_string(),
                )
            });
            let mut assigned = false;
            for (j, p) in candidates {
                let key = p["technicianKey"].as_str().ok_or(BAD)?;
                let date = p["day"].as_str().ok_or(BAD)?;
                let mut trial = self.clone();
                if !s.edit.locked {
                    s.edit.technician_key = key.to_owned();
                    s.edit.date = date.to_owned();
                }
                trial.stops[i] = s.clone();
                trial.stops = trial
                    .stops
                    .iter()
                    .enumerate()
                    .filter(|(n, v)| {
                        (*n == i || claimed.contains(n)) && v.key(&trial) == (key, date)
                    })
                    .map(|(_, v)| v.clone())
                    .collect();
                if let Some(minutes) = trial.fits(d)? {
                    loads[j] = minutes;
                    claimed.insert(i);
                    assigned = true;
                    self.stops[i] = s.clone();
                    break;
                }
            }
            if !assigned {
                if s.edit.locked {
                    return Err("Étape verrouillée incompatible avec les disponibilités.");
                }
                self.stops[i].edit.technician_key.clear();
                self.stops[i].edit.date.clear();
                issues.push(json!({"stopId":s.id,"place":s.loc.label(),"reason":"Aucun créneau déclaré compatible avec les compétences et la charge."}))
            }
        }
        self.change("draft", "Répartition sur plusieurs journées ou techniciens");
        Ok(
            json!({"assignedStops":claimed.len(),"unassigned":issues,"method":"Proposition par échéance, charge et territoire. Les étapes verrouillées et les horaires déclarés sont contrôlés."}),
        )
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn settings_are_local_and_invalid_endpoint_keeps_previous() {
        let mut value = None;
        let mut args = json!({"settings":{"routingEndpoint":"https://route.example.invalid","routingProfile":"driving","weatherEndpoint":""}});
        let expected = services(&mut value, &args, true).unwrap();
        assert_eq!(expected, args["settings"]);
        args["settings"]["routingEndpoint"] = json!("https://example.invalid/?extra=x");
        assert!(services(&mut value, &args, true).is_err());
        assert_eq!(services(&mut value, &json!({}), false).unwrap(), expected);
    }
    #[test]
    fn missing_capacity_is_not_free_time_and_half_day_ceiling_is_binding() {
        let mut d = Demo::at(Value::Null, time("01/03/2024 16:00").unwrap()).unwrap();
        let p = json!({"revision":7,"technicians":["Alex Exemple"],"days":1});
        let mut t = Tour::create(
            &d,
            &BTreeSet::from([0, 1]),
            &json!({"name":"A","date":"2024-03-04"}),
        )
        .unwrap();
        let mut choices = t.capacity(&d, &p).unwrap();
        assert!(choices[0]["capacityMinutes"].is_null());
        assert_eq!(t.distribute(&d, &choices).unwrap()["assignedStops"], 0);
        d.people_op("workplace.technicians.save",&json!({"revision":7,"technicianKey":"ALEX EXEMPLE","preference":{"capacityDays":[{"date":"2024-03-04","morningMinutes":45,"afternoonMinutes":60}]}}),7).unwrap();
        choices = t.capacity(&d, &p).unwrap();
        assert_eq!(choices[0]["capacityMinutes"], 105);
        assert_eq!(t.distribute(&d, &choices).unwrap()["assignedStops"], 1);
    }
}
