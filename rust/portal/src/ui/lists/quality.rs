//! Column interpretation and quality checks for private, imported tables.
//! Grouping is by canonical GLPI number, never by title.
use super::{View, clean, mapping};
use chrono::{NaiveDateTime, TimeDelta};
use glpi_pilot::{history::parse_date, ticket::normalize_id};
use std::collections::{BTreeMap, BTreeSet};
use std::fmt::Write as _;
const DATES: [&str; 5] = ["created", "updated", "resolved", "closed", "due"];
fn date(s: &str) -> Option<NaiveDateTime> {
    parse_date(s).or_else(|| {
        chrono::DateTime::parse_from_rfc3339(s.trim())
            .ok()
            .map(|t| t.naive_utc())
    })
}
pub(super) fn interpret(raw: &str, role: &str) -> String {
    if raw.is_empty() {
        return "Non renseigné".into();
    }
    if DATES.contains(&role) {
        return date(raw)
            .map(|d| d.format("%Y-%m-%d %H:%M:%S").to_string())
            .unwrap_or("Date non interprétable".into());
    }
    match role {
        "assignee" | "group" => crate::harvest::dispatch::labels(raw).join(" | "),
        "satisfaction" => raw
            .trim()
            .replace(['\u{a0}', '\u{202f}', ' '], "")
            .replace(',', ".")
            .parse::<f64>()
            .ok()
            .filter(|n| n.is_finite())
            .map(|n| n.to_string())
            .unwrap_or("Nombre non interprétable".into()),
        _ => raw.into(),
    }
}
#[derive(Default, Debug)]
struct Column {
    role: &'static str,
    present: usize,
    invalid: usize,
    distinct: usize,
    limited: bool,
    example: String,
}
#[derive(Default)]
struct Quality {
    columns: Vec<Column>,
    issues: Vec<(&'static str, String, usize)>,
    count: usize,
    unresolved: Vec<&'static str>,
}
impl Quality {
    fn issue(&mut self, kind: &'static str, field: &str, row: usize) {
        self.count += 1;
        if self.issues.len() < 10000 {
            self.issues.push((kind, clean(field, 120), row))
        }
    }
    fn analyze(v: &View, as_of: NaiveDateTime) -> Self {
        let mut report = Self::default();
        let data = v.table.rows();
        let roles = mapping::resolve(&v.table.headers, &v.map);
        let index = |k: &str| roles.iter().find(|r| r.key == k).and_then(|r| r.index);
        report.unresolved = roles
            .iter()
            .filter(|b| b.index.is_none())
            .map(|b| b.label)
            .collect();
        for (k, name) in v.table.headers.iter().enumerate() {
            let role = roles
                .iter()
                .find(|r| r.index == Some(k))
                .map_or("", |r| r.key);
            let mut column = Column {
                role,
                ..Column::default()
            };
            let mut unique = BTreeSet::new();
            for &i in &v.indices {
                let s = &data[i][k];
                if s.trim().is_empty() {
                    continue;
                }
                column.present += 1;
                if column.example.is_empty() {
                    column.example = clean(s, 100)
                }
                if unique.len() < 5000 {
                    unique.insert(s);
                } else if !unique.contains(s) {
                    column.limited = true;
                }
                let bad = match role {
                    "id" => normalize_id(s).is_none(),
                    "status" => crate::signals::status(s) == 0,
                    r if DATES.contains(&r) => date(s).is_none(),
                    _ => false,
                };
                if bad {
                    column.invalid += 1;
                    report.issue("Valeur non interprétable", name, i)
                }
            }
            column.distinct = unique.len();
            report.columns.push(column);
        }
        if let Some(k) = index("id") {
            let mut ids = BTreeMap::new();
            for &i in &v.indices {
                if let Some(id) = normalize_id(&data[i][k]) {
                    match ids.entry(id) {
                        std::collections::btree_map::Entry::Vacant(slot) => {
                            slot.insert(i);
                        }
                        std::collections::btree_map::Entry::Occupied(first) => {
                            let other = *first.get();
                            let kind = if data[other] == data[i] {
                                "ligne identique"
                            } else {
                                "valeurs différentes"
                            };
                            report.issue("Identifiant répété", &v.table.headers[k], i);
                            if report.count <= 10000
                                && let Some(last) = report.issues.last_mut()
                            {
                                let _ = write!(last.1, " • {kind}, ligne {}", other + 1);
                            }
                        }
                    }
                }
            }
        }
        let dates = DATES.map(index);
        for &i in &v.indices {
            let d = dates.map(|k| k.and_then(|k| date(&data[i][k])));
            if let Some(created) = d[0] {
                for n in 1..5 {
                    if d[n].is_some_and(|t| t < created) {
                        report.issue("Dates incohérentes", DATES[n], i)
                    }
                }
                if created > as_of + TimeDelta::minutes(5) {
                    report.issue("Date future", "created", i)
                }
            }
            if matches!((d[2],d[3]),(Some(a),Some(b)) if b<a) {
                report.issue("Dates incohérentes", "closed", i)
            }
        }
        report
    }
}
pub(in super::super) fn exercise_quality(
    list: &super::List,
    at: NaiveDateTime,
) -> super::Local<serde_json::Value> {
    analyze_source(list, at, "de simulation")
}
pub(in super::super) fn analyze_source(
    list: &super::List,
    at: NaiveDateTime,
    origin: &str,
) -> super::Local<serde_json::Value> {
    use serde_json::json;
    let table = super::List::from_snapshot(list.headers.clone(), list.rows().to_vec())?;
    let n = table.rows().len();
    let view = View {
        name: String::new(),
        tasks: None,
        table,
        description: String::new(),
        indices: (0..n).collect(),
        map: super::Overrides::new(),
        only: false,
        layout: vec![],
    };
    let report = Quality::analyze(&view, at);
    let roles = mapping::resolve(&list.headers, &view.map);
    let id = roles.iter().find(|r| r.key == "id").and_then(|r| r.index);
    let columns:Vec<_>=report.columns.iter().enumerate().map(|(i,c)|{
 let label=roles.iter().find(|r|r.index==Some(i)).map_or("Champ libre",|r|r.label);
 json!({"header":list.headers[i],"role":c.role,"roleLabel":label,"coverage":format!("{} / {n}",c.present),"empty":n-c.present,"invalid":c.invalid,"diversity":format!("{}{}",c.distinct,if c.limited{"+"}else{""}),"example":c.example})
 }).collect();
    let issues:Vec<_>=report.issues.into_iter().map(|(kind,field,row)|json!({"kind":kind,"field":field,"ticketId":id.map(|k|&list.rows()[row][k]),"row":row,"detail":format!("Ligne {} du relevé {origin}",row+1)})).collect();
    Ok(
        json!({"columns":columns,"issues":issues,"issueCount":report.count,"unavailableRoles":report.unresolved,"coverage":format!("{n} lignes {origin} et {} colonnes contrôlées.",list.headers.len()),"interpretation":"Contrôle local des numéros, des valeurs et de la chronologie du relevé."}),
    )
}
pub(super) fn render(v: &View, as_of: NaiveDateTime, page: usize) -> super::Local<String> {
    let report = Quality::analyze(v, as_of);
    let pages = report.issues.len().div_ceil(50).max(1);
    if page >= pages {
        return Err("Page d’anomalies hors limites.");
    }
    let mut out = format!(
        "{} ligne(s) • {} point(s) à examiner • page {} sur {} • contrôle local à {} UTC. Aucune cellule modifiée.",
        v.indices.len(),
        report.count,
        page + 1,
        pages,
        as_of.format("%Y-%m-%d %H:%M")
    );
    if report.count > 10000 {
        out.push_str("\r\nDétail limité aux 10 000 premiers points.")
    }
    if page == 0 {
        for (name, c) in v.table.headers.iter().zip(&report.columns) {
            let label = if c.role.is_empty() { "libre" } else { c.role };
            let prefix = if c.limited { "≥ " } else { "" };
            let _ = write!(
                out,
                "\r\n{} • {label} • {} renseignées • {} vides • {} non interprétées • {prefix}{} distinctes",
                clean(name, 120),
                c.present,
                v.indices.len() - c.present,
                c.invalid,
                c.distinct
            );
            if out.len() > 150_000 {
                out.push_str("\r\nAffichage des colonnes limité.");
                break;
            }
        }
        if !report.unresolved.is_empty() {
            let _ = write!(
                out,
                "\r\nRôles absents ou ambigus • {}",
                report.unresolved.join(", ")
            );
        }
    }
    for (kind, field, i) in report.issues.iter().skip(50 * page).take(50) {
        let _ = write!(out, "\r\nLigne {} • {kind} • {field}", i + 1);
    }
    Ok(out)
}

#[cfg(test)]
mod tests {
    use super::super::{List, Overrides};
    use super::*;
    use serde_json::Value;
    fn view(sample: &Value) -> View {
        let headers = serde_json::from_value(sample["Headers"].clone()).unwrap();
        let rows = serde_json::from_value(sample["Rows"].clone()).unwrap();
        let table = List::from_snapshot(headers, rows).unwrap();
        View {
            name: String::new(),
            tasks: None,
            layout: vec![],
            description: String::new(),
            indices: (0..table.rows().len()).collect(),
            table,
            map: Overrides::new(),
            only: false,
        }
    }
    #[test]
    fn quality_reference_counts_interpretation_and_chronology() {
        let sample: Value =
            serde_json::from_str(include_str!("../../../../parity/quality.json")).unwrap();
        let v = view(&sample);
        let at = parse_date("2026-10-26 12:00").unwrap();
        let report = Quality::analyze(&v, at);
        assert_eq!(
            report.count,
            sample["IssueCount"].as_u64().unwrap() as usize
        );
        assert_eq!(
            report.columns.len(),
            sample["Columns"].as_array().unwrap().len()
        );
        for (c, x) in report
            .columns
            .iter()
            .zip(sample["Columns"].as_array().unwrap())
        {
            assert_eq!(x["Role"], c.role);
            assert_eq!(x["Present"], c.present);
            assert_eq!(x["Invalid"], c.invalid);
            assert_eq!(x["Distinct"], c.distinct);
            assert_eq!(x["DistinctLimited"], c.limited);
            assert_eq!(x["Example"], c.example);
        }
        for ((kind, field, row), x) in report
            .issues
            .iter()
            .zip(sample["issues"].as_array().unwrap())
        {
            assert_eq!(x["Kind"], *kind);
            assert_eq!(x["Row"], *row);
            assert_eq!(x["Field"], field.split(" • ").next().unwrap())
        }
        for example in sample["interpretation"].as_array().unwrap() {
            assert_eq!(
                example["expected"],
                interpret(
                    example["value"].as_str().unwrap(),
                    example["kind"].as_str().unwrap()
                )
            )
        }
        assert!(render(&v, at, 0).unwrap().contains("valeurs différentes"));
        assert!(render(&v, at, 1).is_err());
    }
    #[test]
    fn quality_caps_distinct_count_and_details_not_totals() {
        let mut v = view(&serde_json::json!({"Headers":["ID","Titre"],"Rows":[["41","A"]]}));
        let rows = (0..10011)
            .map(|i| vec![format!("bad{i}"), "Titre".into()])
            .collect();
        v.table = List::from_snapshot(v.table.headers.clone(), rows).unwrap();
        v.indices = (0..10011).collect();
        let report = Quality::analyze(&v, parse_date("2026-10-26").unwrap());
        assert_eq!(report.count, 10011);
        assert_eq!(report.issues.len(), 10000);
        assert!(report.columns[0].limited);
        assert_eq!(report.columns[0].distinct, 5000);
    }
}
