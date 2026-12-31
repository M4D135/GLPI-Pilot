//! Read-only queue measurements at the instant of collection, independent of
//! the wall clock. Never infer a reply from a modification date or a status.
use super::*;
use glpi_pilot::copies::lists::mapping::norm;

const INVALID: &str = "Vérifiez les hypothèses, les files et le nombre de tickets à déplacer.";
const STATUS: &str = "Choisissez une colonne de statut unique dans les correspondances.";

fn forecast(active: usize, a: &Value) -> Local<Value> {
    let count = |k: &str, bound| a[k].as_u64().filter(|n| *n <= bound).ok_or(INVALID);
    let days = count("days", 7)?;
    let min = count("min", 100_000)?;
    let max = count("max", 100_000)?;
    let capacity = count("capacity", 100_000)? * days;
    if min > max {
        return Err(INVALID);
    }
    let balance = |rate: u64| (active as u64 + rate * days).saturating_sub(capacity);
    Ok(json!({"capacity":capacity,"low":balance(min),"high":balance(max)}))
}

#[derive(Default, Clone, Copy)]
struct Count {
    tickets: usize,
    late: usize,
    unknown: usize,
}
impl Count {
    fn include(&mut self, ticket: &Ticket) {
        self.tickets += 1;
        self.late += usize::from(ticket.late == Some(true));
        self.unknown += usize::from(ticket.late.is_none());
    }
    fn view(self) -> Value {
        json!({"total":self.tickets,"late":self.late,"unknown":self.unknown})
    }
}
struct Ticket {
    row: usize,
    number: u64,
    group: Option<String>,
    site: Option<String>,
    age: Option<i64>,
    late: Option<bool>,
    no_public: Option<bool>,
}

fn ages(tickets: &[Ticket], a: &Value) -> Local<Value> {
    let axis = a["axis"].as_str().ok_or(INVALID)?;
    let selected = a["label"].as_str().ok_or(INVALID)?;
    if !matches!(axis, "all" | "group" | "site") || (axis == "all" && !selected.is_empty()) {
        return Err(INVALID);
    }
    let mut labels = BTreeSet::new();
    let mut ranked = Vec::new();
    let mut total = 0;
    let mut known = 0;
    let mut no_public = 0;
    for t in tickets {
        let label = match axis {
            "group" => &t.group,
            "site" => &t.site,
            _ => &None,
        };
        if let Some(s) = label {
            labels.insert(s);
        }
        if !selected.is_empty() && label.as_deref() != Some(selected) {
            continue;
        }
        total += 1;
        known += usize::from(t.no_public.is_some());
        no_public += usize::from(t.no_public == Some(true));
        if let Some(age) = t.age {
            ranked.push((age, t));
        }
    }
    if !selected.is_empty() && total == 0 {
        return Err(INVALID);
    }
    ranked.sort_unstable_by_key(|(age, t)| (std::cmp::Reverse(*age), t.number));
    let n = ranked.len();
    let median = (n > 0).then(|| (ranked[(n - 1) / 2].0 + ranked[n / 2].0) as f64 / 2.0);
    // p90 by nearest rank on the ascending series. The drill-down covers
    // ceil(n/10) rows even when several tickets tie on that boundary.
    let p90 = ranked.get(n / 10).map(|p| p.0);
    let oldest = ranked
        .iter()
        .find(|(_, t)| t.no_public == Some(true))
        .map(|(age, t)| json!({"number":t.number.to_string(),"row":t.row,"age":age}));
    let rows = ranked
        .iter()
        .take(n.div_ceil(10))
        .map(|(_, t)| t.row)
        .collect::<Vec<_>>();
    Ok(
        json!({"labels":labels,"total":total,"dated":n,"median":median,"p90":p90,
        "publicKnown":known,"noPublic":no_public,"oldest":oldest,"rows":rows}),
    )
}

fn distribution(tickets: &[Ticket], a: &Value) -> Local<Value> {
    let (from, to, count) = if a.is_null() {
        ("", "", 0)
    } else {
        (
            a["from"].as_str().ok_or(INVALID)?,
            a["to"].as_str().ok_or(INVALID)?,
            a["count"]
                .as_u64()
                .and_then(|n| usize::try_from(n).ok())
                .ok_or(INVALID)?,
        )
    };
    let mut before = BTreeMap::<&str, Count>::new();
    let mut after = BTreeMap::<&str, Count>::new();
    let mut moved = Vec::new();
    // Deterministic: in the order of the source rows, never by a hidden score.
    for t in tickets {
        let group = t.group.as_deref().unwrap_or_default();
        before.entry(group).or_default().include(t);
        let target = if group == from && moved.len() < count {
            moved.push(t.row);
            to
        } else {
            group
        };
        after.entry(target).or_default().include(t);
    }
    if !a.is_null()
        && (count == 0
            || from == to
            || from.is_empty()
            || to.is_empty()
            || !before.contains_key(to)
            || moved.len() != count)
    {
        return Err(INVALID);
    }
    let groups = before
        .into_iter()
        .map(|(name, n)| {
            json!({"name":name,"before":n.view(),
        "after":after.get(name).copied().unwrap_or_default().view()})
        })
        .collect::<Vec<_>>();
    Ok(json!({"groups":groups,"moved":moved}))
}

pub(super) fn measure(file: &LocalFileState, settings: &Value, a: &Value) -> Local<Value> {
    let now = DateTime::parse_from_rfc3339(&file.loaded_at).map_err(|_| BAD)?;
    let headers = &file.table.headers;
    let columns = file.mapping.indices(headers);
    let status = *columns.get("status").ok_or(STATUS)?;
    let public = headers
        .iter()
        .enumerate()
        .filter_map(|(i, h)| {
            matches!(
                norm(h).as_str(),
                "nombre de suivis publics" | "public followup count"
            )
            .then_some(i)
        })
        .collect::<Vec<_>>();
    let mut tickets = Vec::new();
    let mut closed = 0;
    let mut unknown = 0;
    let ids = ticket_indices(file, settings)?;
    let all = file.table.rows();
    for (number, index) in ids {
        let Some(row) = index else { continue };
        let raw = &all[row];
        let state = crate::signals::status(file.mapping.normalize("status", raw[status].trim()));
        match state {
            1..=4 => (),
            5 | 6 => {
                closed += 1;
                continue;
            }
            _ => {
                unknown += 1;
                continue;
            }
        }
        let cell = |key: &str| columns.get(key).map(|&i| raw[i].trim()).unwrap_or_default();
        let date = |key: &str| file.mapping.date_at(cell(key), *now.offset());
        let age = date("created")
            .filter(|d| *d <= now.naive_local())
            .map(|d| (now.naive_local() - d).num_days());
        let late = date("due").map(|due| state != 4 && due < now.naive_local());
        let names = file.mapping.names("group", cell("group"));
        let group = match names.as_slice() {
            [one] if !one.trim().is_empty() => Some(one.clone()),
            _ => None,
        };
        let site = file.mapping.normalize("location", cell("location")).trim();
        let no_public = match public.as_slice() {
            [i] => raw[*i].trim().parse::<u32>().ok().map(|n| n == 0),
            _ => None,
        };
        tickets.push(Ticket {
            row,
            number,
            group,
            site: (!site.is_empty()).then(|| site.to_owned()),
            age,
            late,
            no_public,
        });
    }
    tickets.sort_unstable_by_key(|t| t.row);
    let n = tickets.len();
    Ok(
        json!({"observed":file.loaded_at,"total":all.len(),"excluded":all.len()-n-closed-unknown,
        "closed":closed,"unknownStatus":unknown,"active":n,
        "forecast":forecast(n,a)?,"ages":ages(&tickets,a)?,
        "distribution":distribution(&tickets,&a["move"])?}),
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    fn sample() -> LocalFileState {
        let headers = [
            "ID",
            "Statut",
            "Date d'ouverture",
            "Échéance",
            "Groupe",
            "Lieu",
            "Nombre de suivis publics",
        ];
        let rows = [
            ["8", "Nouveau", "20/12/2026", "30/12/2026", "A", "Nord", "1"],
            [
                "2",
                "En attente",
                "21/12/2026",
                "25/12/2026",
                "B",
                "Nord",
                "0",
            ],
            ["3", "Attribué", "30/12/2026", "", "B", "Sud", "0"],
            ["1", "Nouveau", "31/12/2026", "", "A", "Sud", ""],
            [
                "6",
                "En cours (planifié)",
                "31/02/2026",
                "",
                "A;B",
                "Est",
                "1",
            ],
            ["7", "Résolu", "31/12/2026", "", "A", "Nord", ""],
            ["9", "Nouveau", "01/01/2027", "", "A", "Nord", ""],
            ["42", "Autre", "", "", "A", "Nord", ""],
            ["5", "5", "", "", "A", "Nord", ""],
            ["5", "Nouveau", "", "", "A", "Nord", "0"],
            ["abc", "Nouveau", "", "", "A", "Nord", "0"],
        ];
        let mut f = LocalFileState::new(
            "source".into(),
            List::from_snapshot(
                headers.into_iter().map(String::from).collect(),
                rows.into_iter()
                    .map(|r| r.into_iter().map(String::from).collect())
                    .collect(),
            )
            .unwrap(),
            false,
        );
        f.loaded_at = "2026-12-31T12:00:00+01:00".into();
        f
    }
    fn scenario() -> Value {
        json!({"days":5,"min":2,"max":5,"capacity":3,"axis":"all","label":""})
    }

    #[test]
    fn workload_observed_age_scopes_coverage_proof_and_redistribution() {
        let mut f = sample();
        let original = f.table.rows().to_owned();
        let mut a = scenario();
        let result = measure(&f, &json!({}), &a).unwrap();
        assert_eq!(result["active"], 6);
        assert_eq!(result["closed"], 1);
        assert_eq!(result["unknownStatus"], 1);
        assert_eq!(result["excluded"], 3);
        let ages = &result["ages"];
        assert_eq!(ages["median"], 5.5);
        assert_eq!(ages["p90"], 11);
        assert_eq!(ages["dated"], 4);
        assert_eq!(ages["rows"], json!([0]));
        assert_eq!(ages["oldest"]["number"], "2");
        assert_eq!(ages["publicKnown"], 4);
        a["axis"] = json!("site");
        a["label"] = json!("Nord");
        a["move"] = json!({"from":"A","to":"B","count":1});
        let next = measure(&f, &json!({}), &a).unwrap();
        assert_eq!(next["ages"]["total"], 3);
        assert_eq!(next["distribution"]["moved"], json!([0]));
        let groups = next["distribution"]["groups"].as_array().unwrap();
        for field in ["total", "late", "unknown"] {
            let sum = |k: &str| {
                groups
                    .iter()
                    .map(|g| g[k][field].as_u64().unwrap())
                    .sum::<u64>()
            };
            assert_eq!(sum("before"), sum("after"));
        }
        let b = groups.iter().find(|g| g["name"] == "B").unwrap();
        assert_eq!(b["after"]["late"], 1);
        assert_eq!(b["before"]["late"], 0);
        assert_eq!(original, f.table.rows());
        for m in [
            json!({"from":"A","to":"B","count":4}),
            json!({"from":"A","to":"A","count":1}),
            json!({"from":"A","to":"C","count":1}),
            json!({"from":"","to":"B","count":1}),
        ] {
            a["move"] = m;
            assert!(measure(&f, &json!({}), &a).is_err());
        }
        f.table.headers[6] = "Informations".into();
        let no_proof = measure(&f, &json!({}), &scenario()).unwrap();
        assert_eq!(no_proof["ages"]["publicKnown"], 0);
        assert!(no_proof["ages"]["oldest"].is_null());
        f.table.headers[6] = "Ticket ID".into();
        assert!(measure(&f, &json!({}), &scenario()).is_err());
    }
    #[test]
    fn workload_rounding_ties_and_bounded_week() {
        let series = (0..11)
            .map(|row| Ticket {
                row,
                number: 11 - row as u64,
                age: Some(2),
                group: None,
                site: None,
                late: None,
                no_public: None,
            })
            .collect::<Vec<_>>();
        let mut a = scenario();
        assert_eq!(ages(&series, &a).unwrap()["rows"], json!([10, 9]));
        assert_eq!(ages(&[], &a).unwrap()["median"], Value::Null);
        assert_eq!(
            forecast(10, &a).unwrap(),
            json!({"capacity":15,"low":5,"high":20})
        );
        assert_eq!(forecast(1, &a).unwrap()["low"], 0);
        a["days"] = json!(0);
        assert_eq!(forecast(2, &a).unwrap()["high"], 2);
        for (field, v) in [("min", 6), ("days", 8), ("capacity", -1), ("max", 100_001)] {
            let mut a = scenario();
            a[field] = json!(v);
            assert!(forecast(1, &a).is_err());
        }
    }
}
