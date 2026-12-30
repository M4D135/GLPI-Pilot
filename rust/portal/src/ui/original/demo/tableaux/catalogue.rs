//! The original editor uses the baseline of the current run. A cross filter
//! must not remove its own alternatives. Advertise only supported families.
use super::indicateurs::{METRICS, SERIES, UNSUP, distribution, metric_value};
use super::{Local, Source, Value, json};
use crate::signals::status;

pub(super) fn metric_label<'a>(d: &Source, key: &str, label: &'a str) -> &'a str {
    match key {
        "unassigned" if d.require(7).is_err() => "Sans groupe renseigné",
        "unassigned" if d.require(14).is_err() => "Sans technicien renseigné",
        "without-technician" => "Actifs sans technicien",
        "without-group" => "Actifs sans groupe",
        "active-incidents" => "Incidents actifs",
        "active-requests" => "Demandes actives",
        "missing-category" => "Catégorie non renseignée",
        _ => label,
    }
}
fn column(k: &str) -> usize {
    match k.trim_start_matches("active-") {
        "group" => 14,
        "assignee" => 7,
        "category" => 8,
        "priority" => 5,
        "type" => 13,
        "age" => 4,
        _ => 2,
    }
}
pub(super) fn series_label<'a>(key: &str, label: &'a str) -> &'a str {
    match key {
        "type" => "Incidents et demandes",
        "active-type" => "Incidents et demandes — actifs",
        "group" => "Groupe attribué — relevé",
        "active-group" => "Groupe attribué — actifs",
        "assignee" => "Technicien attribué — relevé",
        "active-assignee" => "Technicien attribué — actifs",
        "category" => "Catégorie — relevé",
        "active-category" => "Catégorie — actifs",
        _ => label,
    }
}
pub(super) fn build(d: &Source, baseline: &[usize]) -> Local<Value> {
    let mut metrics = Vec::with_capacity(METRICS.len());
    let mut active = false;
    for &(k, label) in METRICS {
        let (available, title) = match metric_value(d, baseline, k) {
            Ok(m) => (true, m["label"].clone()),
            Err(UNSUP) => (
                false,
                match k {
                    "old" => json!(format!("Ouverts depuis ≥ {} j", d.days(true))),
                    "stale" => json!(format!("Sans modification ≥ {} j", d.days(false))),
                    _ => json!(metric_label(d, k, label)),
                },
            ),
            Err(e) => return Err(e),
        };
        if k == "active" {
            active = available
        }
        let unit = if d.table.rows().is_empty() && d.require(0).is_ok() {
            "tickets"
        } else {
            d.grain()
        };
        metrics.push(json!({"key":k,"label":title,"available":available,"unit":unit}));
    }
    let mut distributions = Vec::with_capacity(SERIES.len());
    for &(k, label) in SERIES {
        let supported =
            d.require(column(k)).is_ok() && (!(k.starts_with("active-") || k == "age") || active);
        // Counting buckets needs no serialized rows or chart values.
        let (available, count) = if supported {
            match distribution(d, baseline, k, 0) {
                Ok(result) => (true, result["totalBuckets"].as_u64().unwrap_or_default()),
                Err(UNSUP) => (false, 0),
                Err(e) => return Err(e),
            }
        } else {
            (false, 0)
        };
        distributions.push(
            json!({"key":k,"label":series_label(k,label),"available":available,"count":count}),
        );
    }
    let mapped = |k| d.require(k).is_ok();
    let dated = active
        && mapped(4)
        && baseline
            .iter()
            .any(|&i| matches!(status(d.cell(i, 2)), 1..=4) && d.date(i, 4).is_ok());
    Ok(json!({
      "metrics":metrics,"distributions":distributions,
      "matrices":[{"key":"category-status","label":"Catégories × statuts","available":mapped(8)&&mapped(2)},
                  {"key":"group-status","label":"Groupes × statuts · actifs","available":mapped(14)&&active},
                  {"key":"type-status","label":"Types × statuts · actifs","available":mapped(13)&&active}],
      "numeric":[],"boxes":[],"scatters":[],"weather":[],
      "oldest":[{"key":"groups","label":"Plus anciens · 5 par groupe","available":dated&&mapped(14)},
                {"key":"tickets","label":"Plus anciens · 10 du périmètre","available":dated}],
      "participation":[{"key":"authors","label":"Participation des rédacteurs · suivis et tâches","available":active&&(mapped(9)||mapped(10))},
                       {"key":"comparison","label":"Rédaction et attribution par personne","available":active&&(mapped(9)||mapped(10)||mapped(7))}],
      "sites":[{"key":"sites","label":"Sites · stock et planification","available":false}],
      "dates":[{"key":"created","label":"Date d’ouverture"},{"key":"updated","label":"Dernière modification"},
               {"key":"resolved","label":"Date de résolution"},{"key":"closed","label":"Date de clôture"},{"key":"due","label":"Échéance de résolution"}],
      "kinds":["metric","distribution","weather","timeline","attention","quality","note","matrix","histogram","boxplot","scatter","history","map","oldest","participation","sites"],
      "presentations":["bars","list","compact","donut","gauge","pareto","columns","heatmap","stacked","weather-volume"],
      "styles":["surface","outline","accent","minimal"],"accents":["blue","teal","green","orange","red","purple","slate"]
    }))
}

#[cfg(test)]
mod tests {
    use super::super::{State, check_access};
    use super::*;
    use crate::ui::original::{demo::correspondance, preferences};
    use glpi_pilot::{copies::lists::List, permissions::Role};
    #[test]
    fn native_catalog_compares_mapped_indicators_before_cross_filters_and_rejects_stale_runs() {
        let cases: Value = serde_json::from_str(include_str!(
            "../../../../../../parity/indicatorcatalog-session.json"
        ))
        .unwrap();
        assert_eq!(cases.as_array().unwrap().len(), 6);
        for case in cases.as_array().unwrap() {
            let mode = &case["mode"];
            let table = List::from_snapshot(
                serde_json::from_value(case["headers"].clone()).unwrap(),
                serde_json::from_value(case["rows"].clone()).unwrap(),
            )
            .unwrap();
            let mapping = correspondance::State::default();
            let data = Source::local(
                &table,
                &Value::Null,
                "current",
                chrono::NaiveDateTime::parse_from_str("2026-10-22T09:00", "%Y-%m-%dT%H:%M")
                    .unwrap(),
                &mapping,
            );
            let mut s = preferences::defaults();
            let mut state = State::default();
            let rev = 9;
            let name = "dashboard.catalog";
            assert!(check_access(Role::User, name).is_err());
            for step in case["calls"].as_array().unwrap() {
                let fault = step["fault"].as_str().unwrap();
                let mut args = json!({"revision":rev,"runId":""});
                let mut inline = Value::Null;
                if fault != "before" {
                    let options = if fault == "filtered" {
                        json!({"crossFilters":[{"kind":"metric","sourceKey":"active"}]})
                    } else {
                        json!({})
                    };
                    let run = state
                        .dispatch(&data, "dashboard.get", &options, &mut s, rev)
                        .unwrap();
                    args["runId"] = run["runId"].clone();
                    inline = run["catalog"].clone();
                }
                if fault == "revision" {
                    args["revision"] = json!(rev - 1)
                }
                if fault == "run" {
                    args["runId"] = json!("absent")
                }
                let before = s.clone();
                let result = state.dispatch(&data, name, &args, &mut s, rev);
                assert_eq!(s, before);
                assert_eq!(step["delta"], 0);
                assert_eq!(
                    result.as_ref().err().copied().unwrap_or_default(),
                    step["error"],
                    "{mode}/{fault}"
                );
                if let Ok(actual) = result {
                    assert_eq!(actual, inline);
                    let reference = &step["answer"];
                    assert_eq!(reference, &case["initial"]);
                    for group in [
                        "kinds",
                        "styles",
                        "accents",
                        "presentations",
                        "participation",
                        "dates",
                        "oldest",
                    ] {
                        assert_eq!(actual[group], reference[group], "{mode}/{group}")
                    }
                    for group in ["metrics", "distributions", "matrices"] {
                        let rows = actual[group].as_array().unwrap();
                        let expected = reference[group].as_array().unwrap();
                        assert!(
                            rows.len()
                                >= match group {
                                    "metrics" => 22,
                                    "matrices" => 3,
                                    _ => 11,
                                }
                        );
                        for item in rows {
                            let emitted =
                                expected.iter().find(|r| r["key"] == item["key"]).unwrap();
                            assert_eq!(item, emitted, "{mode}/{group}/{}", item["key"]);
                        }
                    }
                }
            }
        }
    }
}
