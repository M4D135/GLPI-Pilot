use super::*;
use std::collections::HashSet;

struct Estimate {
    minutes: Option<u32>,
    minimum: Option<u32>,
    maximum: Option<u32>,
    evidence: String,
}

fn key_norm(s: &str) -> String {
    s.split(' ')
        .filter(|v| !v.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
        .to_uppercase()
}

fn add_opt(a: Option<i64>, b: Option<i64>) -> Option<i64> {
    Some(a? + b?)
}

fn sub_opt(a: Option<i64>, b: Option<i64>) -> Option<i64> {
    Some(a? - b?)
}

fn fmt_n0(v: i64) -> String {
    let s = v.to_string();
    let mut result = String::new();
    for (i, c) in s.chars().enumerate() {
        if i > 0 && (s.len() - i).is_multiple_of(3) {
            result.push('\u{202f}')
        }
        result.push(c);
    }
    result
}
fn as_str_arr(p: &Value, key: &str) -> Vec<String> {
    p.get(key)
        .and_then(Value::as_array)
        .map(|a| {
            a.iter()
                .filter_map(|v| v.as_str().map(str::to_owned))
                .collect()
        })
        .unwrap_or_default()
}

fn get_u32(v: &Value) -> Option<u32> {
    v.as_i64()
        .filter(|n| (0..=u32::MAX as i64).contains(n))
        .map(|n| n as u32)
}

fn field_u32(p: &Value, key: &str) -> Option<u32> {
    p.get(key).and_then(get_u32)
}

fn estimate_for(p: &Value, category: &str) -> Estimate {
    let e = planning::estimate(p, category);
    Estimate {
        minutes: field_u32(&e, "minutes"),
        minimum: field_u32(&e, "minimumMinutes"),
        maximum: field_u32(&e, "maximumMinutes"),
        evidence: e["evidence"].as_str().unwrap_or_default().into(),
    }
}
fn current_matches(row: &[String], key: &str) -> bool {
    row.get(7)
        .map(|s| s.trim().to_uppercase() == key.trim().to_uppercase())
        .unwrap_or(false)
}

fn baseline_load(d: &Demo, key: &str, p: &Value) -> Local<(Option<i64>, Option<i64>, Option<i64>)> {
    let (mut middle, mut low, mut high) = (Some(0), Some(0), Some(0));
    for row in d.table.rows() {
        if !current_matches(row, key) || !super::super::classify(row, d.opened)?[0] {
            continue;
        }
        let est = estimate_for(p, row.get(8).map(String::as_str).unwrap_or(""));
        middle = add_opt(middle, est.minutes.map(i64::from));
        low = add_opt(low, est.minimum.map(i64::from));
        high = add_opt(high, est.maximum.map(i64::from));
    }
    Ok((middle, low, high))
}

// Only a row with verified ID, installation and active status is eligible.
fn proposals<'a>(d: &Demo, assignments: &'a [Value]) -> Local<Vec<(usize, &'a str, i64)>> {
    let mut v = vec![];
    for a in assignments {
        let id = field(a, "ticketId", 160)?;
        if planning::key(id)? != a["ticketKey"] {
            return Err(BAD);
        }
        let mut matched = d
            .table
            .rows()
            .iter()
            .enumerate()
            .filter(|(_, r)| r[0] == id);
        let Some((i, row)) = matched.next() else {
            continue;
        };
        if matched.next().is_some() {
            return Err(BAD);
        }
        if super::super::classify(row, d.opened)?[0] {
            v.push((
                i,
                field(a, "technicianKey", 400)?,
                a["estimatedMinutes"].as_i64().ok_or(BAD)?,
            ));
        }
    }
    Ok(v)
}
pub(super) fn recommend(
    d: &Demo,
    index: usize,
    date: NaiveDate,
    skills: &[String],
    assignments: &[Value],
) -> Local<Vec<Value>> {
    let rows = d.table.rows();
    let row = rows
        .get(index)
        .ok_or("Ticket absent ou identité ambiguë dans ce scénario.")?;
    let category = row.get(8).map(String::as_str).unwrap_or("");
    let territory = &d.terrain.label(row)?;

    let mut required: Vec<String> = Vec::new();
    let mut seen = HashSet::new();
    for s in skills {
        let n = key_norm(s);
        if !n.is_empty() && seen.insert(n.clone()) {
            required.push(n);
        }
    }

    let planned_rows = proposals(d, assignments)?;
    let mut out: Vec<(bool, i32, String, Value)> = Vec::new();

    for (key, name) in &d.seed_people {
        let p = d.people.get(key)?;
        let capacity = prefs::capacities(&p, date)?[2];
        let unavailable = capacity == Some(0);
        let estimate = estimate_for(&p, category);
        let mut evidence: Vec<String> = Vec::new();
        let mut score: i32 = 0;

        evidence.push(if unavailable {
            "Indisponibilité déclarée à cette date".to_string()
        } else {
            "Aucune indisponibilité déclarée à cette date ; présence non vérifiée".to_string()
        });

        let skill_set: HashSet<String> = as_str_arr(&p, "skills")
            .iter()
            .map(|s| key_norm(s))
            .collect();
        let missing: Vec<String> = required
            .iter()
            .filter(|r| !skill_set.contains(*r))
            .cloned()
            .collect();
        if !required.is_empty() {
            evidence.push(if missing.is_empty() {
                "Compétences demandées déclarées".to_string()
            } else {
                format!("Compétences non déclarées : {}", missing.join(", "))
            });
            score += 20 * (required.len() - missing.len()) as i32;
        } else {
            evidence.push("Aucune compétence exigée dans ce scénario".to_string());
        }

        evidence.push(match estimate.minutes {
            Some(m) => format!(
                "{} · intervention {m} min ({}–{})",
                estimate.evidence,
                estimate
                    .minimum
                    .map(|v| v.to_string())
                    .unwrap_or_else(|| "?".to_string()),
                estimate
                    .maximum
                    .map(|v| v.to_string())
                    .unwrap_or_else(|| "?".to_string())
            ),
            None => format!("{} · durée indisponible", estimate.evidence),
        });

        if !territory.is_empty() {
            if as_str_arr(&p, "primaryTerritories")
                .iter()
                .any(|v| key_norm(v) == key_norm(territory))
            {
                score += 40;
                evidence.push("Secteur principal déclaré".to_string());
            } else if as_str_arr(&p, "backupTerritories")
                .iter()
                .any(|v| key_norm(v) == key_norm(territory))
            {
                score += 20;
                evidence.push("Secteur de remplacement déclaré".to_string());
            } else {
                evidence.push("Secteur non déclaré".to_string());
            }
        } else {
            evidence.push("Localisation du ticket indisponible".to_string());
        }

        let mut load = baseline_load(d, key, &p)?.0;
        for &(planned_idx, tech, minutes) in &planned_rows {
            if planned_idx == index {
                continue;
            }
            let Some(planned) = rows.get(planned_idx) else {
                continue;
            };
            if super::super::classify(planned, d.opened)?[0] && current_matches(planned, key) {
                let old = estimate_for(&p, planned.get(8).map(String::as_str).unwrap_or(""));
                load = sub_opt(load, old.minutes.map(i64::from));
            }
            if tech == key {
                load = add_opt(load, Some(minutes));
            }
        }
        if let Some(v) = load {
            load = Some(v.max(0));
        }

        if let (Some(load_v), Some(cap_v)) = (load, capacity) {
            if cap_v > 0 {
                let ratio = load_v as f64 / cap_v as f64;
                score += (20.0 * (1.0 - ratio).max(0.0)).round_ties_even() as i32;
                evidence.push(format!(
                    "Charge indicative {} min / capacité déclarée {} min ; modèles par catégorie quand le ticket est identifié, sinon estimation générale",
                    fmt_n0(load_v),
                    fmt_n0(cap_v as i64)
                ));
            } else {
                evidence.push("Charge ou capacité en minutes non renseignée".to_string());
            }
        } else {
            evidence.push("Charge ou capacité en minutes non renseignée".to_string());
        }
        if capacity == Some(0) {
            evidence.push("Capacité déclarée nulle".to_string());
        }

        let available = !unavailable && missing.is_empty() && capacity != Some(0);
        out.push((
            available,
            score,
            name.to_lowercase(),
            json!({
                "technicianKey": key,
                "name": name,
                "availableForScenario": available,
                "score": score,
                "estimatedLoadMinutes": load,
                "capacityMinutes": capacity,
                "evidence": evidence.join(" · ")
            }),
        ));
    }

    out.sort_by(|a, b| b.0.cmp(&a.0).then(b.1.cmp(&a.1)).then(a.2.cmp(&b.2)));
    Ok(out.into_iter().map(|(_, _, _, v)| v).collect())
}

pub(super) fn loads(d: &Demo, date: NaiveDate, assignments: &[Value]) -> Local<Vec<Value>> {
    let rows = d.table.rows();
    let mut out = Vec::new();

    let planned_rows = proposals(d, assignments)?;
    for (key, name) in &d.seed_people {
        let p = d.people.get(key)?;
        let capacity = prefs::capacities(&p, date)?[2];
        let (before, before_low, before_high) = baseline_load(d, key, &p)?;
        let (mut after, mut low, mut high) = (before, before_low, before_high);
        let mut proposals: usize = 0;

        for &(planned_idx, tech, minutes) in &planned_rows {
            let Some(ticket) = rows.get(planned_idx) else {
                continue;
            };
            if super::super::classify(ticket, d.opened)?[0] && current_matches(ticket, key) {
                let old = estimate_for(&p, ticket.get(8).map(String::as_str).unwrap_or(""));
                after = sub_opt(after, old.minutes.map(i64::from));
                low = sub_opt(low, old.minimum.map(i64::from));
                high = sub_opt(high, old.maximum.map(i64::from));
            }
            if tech == key {
                proposals += 1;
                after = add_opt(after, Some(minutes));
                low = None;
                high = None;
            }
        }
        if let Some(v) = after {
            after = Some(v.max(0));
        }

        out.push(json!({
            "technician": name,
            "beforeMinutes": before,
            "afterMinutes": after,
            "capacityMinutes": capacity,
            "proposedTickets": proposals,
            "coverage": if before.is_none() {
                "Actifs ou durée déclarée indisponibles"
            } else {
                "Somme des modèles déclarés par catégorie ; durée générale pour les autres actifs. Fourchette inconnue si un actif ou une proposition n’a pas de bornes déclarées. La proposition remplace les affectations du ticket."
            },
            "beforeMinimumMinutes": before_low,
            "beforeMaximumMinutes": before_high,
            "afterMinimumMinutes": low.map(|v| v.max(0)),
            "afterMaximumMinutes": high.map(|v| v.max(0)),
        }));
    }
    Ok(out)
}
