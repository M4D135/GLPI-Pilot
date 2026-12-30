//! Read-only quality report for the entire loaded source. Do not copy the
//! grid, use its filtered page, or apply the presentation value dictionaries.
use super::demo::correspondance::{State, state_label};
use chrono::{DateTime, FixedOffset, TimeDelta};
use glpi_pilot::{copies::lists::List, ticket::normalize_id};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(super) const EMPTY: &str = "Chargez un relevé ou la démonstration pour ouvrir cet espace.";
const DATES: [&str; 5] = ["created", "updated", "resolved", "closed", "due"];

// The GUI displays French counts irrespective of the input number culture.
fn n0(n: usize) -> String {
    let s = n.to_string();
    let mut out = String::new();
    for (i, c) in s.chars().enumerate() {
        if i > 0 && (s.len() - i).is_multiple_of(3) {
            out.push('\u{202f}');
        }
        out.push(c);
    }
    out
}
fn example_of(text: &str) -> String {
    let mut units = text.encode_utf16();
    let sample = units.by_ref().take(100).collect::<Vec<_>>();
    let mut out = String::from_utf16_lossy(&sample);
    if units.next().is_some() {
        out.push('…');
    }
    out
}
fn receipt(session: &Value, total: usize) -> String {
    let expected_total = session["expectedTotal"].as_u64().map(|n| n as usize);
    let quality = &session["quality"];
    let legacy_complete = quality.is_null()
        && session["complete"] == true
        && expected_total.is_none_or(|n| n == total);
    let confirmed = quality["allPagesRequested"] == true
        && quality["rowCountVerified"] == true
        && quality["finalTotalVerified"] != false
        && quality["sourceRows"] == total
        && quality["expectedRows"] == session["expectedTotal"];
    let label = if expected_total.is_some_and(|expected| total < expected) {
        "Réception partielle"
    } else if legacy_complete {
        "Relevé complet"
    } else if quality.is_null() {
        "Réception non documentée"
    } else if confirmed {
        "Réception complète"
    } else {
        "Réception non confirmée"
    };
    let rows = match expected_total {
        Some(expected) => format!("{} / {} lignes chargées", n0(total), n0(expected)),
        None => format!("{} lignes chargées ; total attendu indisponible", n0(total)),
    };
    let comparison = match quality["representationVerified"].as_bool() {
        Some(true) => "Concordance vérifiée sur l’échantillon.",
        Some(false) => "Concordance à vérifier sur l’échantillon.",
        None => "Contrôle de concordance indisponible.",
    };
    let detail = if quality.is_null() {
        if legacy_complete {
            "Détail des contrôles de réception indisponible. "
        } else {
            "Contrôles de réception indisponibles. "
        }
    } else {
        ""
    };
    format!("{label} · {rows}. {detail}{comparison}")
}
pub(super) fn report(
    table: &List,
    state: &State,
    stamp: DateTime<FixedOffset>,
    session: &Value,
) -> Value {
    let bindings = state.bindings(&table.headers);
    let index = |key: &str| bindings.iter().find(|r| r.key == key).and_then(|r| r.index);
    let id = index("id");
    let rows = table.rows();
    let n = rows.len();
    let unavailable: Vec<_> = bindings
        .iter()
        .filter(|b| b.index.is_none())
        .map(|b| format!("{} : {}", b.label, state_label(b.state)))
        .collect();
    let mut columns = Vec::new();
    let mut invalid_total = 0;
    let mut issues = Vec::new();
    let mut count = 0;
    let mut issue = |kind: &str, field: &str, row: usize, detail: &str| {
        count += 1;
        if issues.len() < 10_000 {
            let ticket = id.map_or("", |c| rows[row][c].as_str());
            issues.push(
                json!({"kind":kind,"field":field,"row":row,"ticketId":ticket,"detail":detail}),
            );
        }
    };
    let dates = state.quality_dates();
    let date = |raw: &str| dates.date_at(raw, *stamp.offset());
    for (i, header) in table.headers.iter().enumerate() {
        let role = bindings.iter().find(|b| b.index == Some(i));
        let key = role.map_or("", |b| b.key);
        let mut distinct = BTreeSet::new();
        let mut limited = false;
        let mut present = 0;
        let mut invalid = 0;
        let mut example = String::new();
        for (row, data) in rows.iter().enumerate() {
            let text = data[i].as_str();
            if text.trim().is_empty() {
                continue;
            }
            if present == 0 {
                example = example_of(text);
            }
            present += 1;
            if distinct.len() < 5000 {
                distinct.insert(text);
            } else if !distinct.contains(text) {
                limited = true;
            }
            let bad = match key {
                "id" => normalize_id(text).is_none(),
                "status" => crate::signals::status(text) == 0,
                k if DATES.contains(&k) => date(text).is_none(),
                _ => false,
            };
            if bad {
                invalid += 1;
                issue(
                    "Valeur non interprétable",
                    header,
                    row,
                    "La valeur source est conservée ; elle ne participe pas au calcul correspondant.",
                );
            }
        }
        invalid_total += invalid;
        let coverage = if n == 0 {
            "—".to_owned()
        } else {
            format!("{:.1} %", 100.0 * present as f64 / n as f64).replace('.', ",")
        };
        let diversity = format!("{}{}", if limited { "≥ " } else { "" }, n0(distinct.len()));
        columns.push(json!({"header":header,"role":key,"roleLabel":role.map_or("Champ libre",|b|b.label),
            "present":present,"empty":n-present,"invalid":invalid,"total":n,"example":example,
            "coverage":coverage,"distinct":distinct.len(),"distinctLimited":limited,"diversity":diversity}));
    }
    if let Some(k) = id {
        let mut seen = BTreeMap::new();
        for (row, data) in rows.iter().enumerate() {
            let Some(number) = normalize_id(&data[k]) else {
                continue;
            };
            let previous = *seen.entry(number).or_insert(row);
            if previous != row {
                let line = n0(previous + 1);
                let detail = if data == &rows[previous] {
                    format!("Ligne identique à la ligne {line}.")
                } else {
                    format!("Même identifiant que la ligne {line}, avec des valeurs différentes.")
                };
                issue("Identifiant répété", &table.headers[k], row, &detail);
            }
        }
    }
    let indices = DATES.map(index);
    let future = stamp
        .naive_local()
        .checked_add_signed(TimeDelta::minutes(5));
    for (row, data) in rows.iter().enumerate() {
        let dates = indices.map(|k| k.and_then(|i| date(&data[i])));
        if let Some(created) = dates[0] {
            for i in 1..5 {
                if dates[i].is_some_and(|d| d < created) {
                    issue(
                        "Dates incohérentes",
                        DATES[i],
                        row,
                        "Cette date précède la création du ticket.",
                    );
                }
            }
            if future.is_some_and(|limit| created > limit) {
                issue(
                    "Date future",
                    "created",
                    row,
                    "La création se situe après la date du relevé.",
                );
            }
        }
        if matches!((dates[2],dates[3]),(Some(resolved),Some(closed)) if closed<resolved) {
            issue(
                "Dates incohérentes",
                "closed",
                row,
                "La clôture précède la résolution indiquée.",
            );
        }
    }
    let completeness = receipt(session, n);
    let coverage = format!(
        "Couverture : {} / {} rôles reconnus.",
        bindings.len() - unavailable.len(),
        bindings.len()
    );
    let interpretation = format!(
        "Interprétation : {} valeurs non interprétables ; {} points à examiner. Aucune cellule source n’a été corrigée automatiquement.",
        n0(invalid_total),
        n0(count)
    );
    let summary = format!("{completeness}\n{coverage}\n{interpretation}");
    json!({"completeness":completeness,"coverage":coverage,"interpretation":interpretation,
        "columns":columns,"issues":issues,"issueCount":count,"unavailableRoles":unavailable,"summary":summary})
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_640_reports_compare_all_labels_values_and_order() {
        let cases: Vec<Value> =
            serde_json::from_str(include_str!("../../../../parity/quality-session.json")).unwrap();
        assert_eq!(cases.len(), 8);
        for case in cases {
            let mode = case["mode"].as_str().unwrap();
            assert_eq!(case["delta"], 0);
            assert_eq!(case["events"], json!([]));
            if mode == "none" {
                assert_eq!(case["error"], EMPTY);
                continue;
            }
            let rows = if mode == "limit" {
                (0..10011)
                    .map(|i| {
                        vec![
                            format!("#{i}"),
                            "T".into(),
                            "Nouveau".into(),
                            "1".into(),
                            "B".into(),
                            "".into(),
                            "".into(),
                            "".into(),
                            "".into(),
                            "".into(),
                            "".into(),
                        ]
                    })
                    .collect()
            } else {
                serde_json::from_value(case["rows"].clone()).unwrap()
            };
            let table = List::from_snapshot(
                serde_json::from_value(case["headers"].clone()).unwrap(),
                rows,
            )
            .unwrap();
            let state=State::restored(&json!({"columnMappings":case["mappings"],"numberCulture":if mode=="mapped"{"en-US"}else{"fr-FR"},
                "valueDictionaries":{"status":{"Ouvert":"Nouveau"}}})).unwrap();
            let stamp = DateTime::parse_from_rfc3339(case["stamp"].as_str().unwrap()).unwrap();
            let session = json!({"expectedTotal":case["expected"],"complete":case["complete"],"quality":case["quality"]});
            let actual = report(&table, &state, stamp, &session);
            let expected = &case["response"];
            if mode == "limit" {
                let issues = actual["issues"].as_array().unwrap();
                assert_eq!(
                    expected,
                    &json!({"count":actual["issueCount"],"retained":issues.len(),"last":issues.last().unwrap(),"column":actual["columns"][0],"summary":actual["summary"]})
                );
                continue;
            }
            for (field, v) in expected.as_object().unwrap() {
                if let Some(items) = v.as_array() {
                    for (i, item) in items.iter().enumerate() {
                        assert_eq!(actual[field][i], *item, "{mode} {field} {i}");
                    }
                }
                assert_eq!(actual[field], *v, "{mode} {field}");
            }
            assert_eq!(actual, *expected, "{mode}");
            assert_eq!(json!(table.rows()), case["rows"]);
        }
    }

    #[test]
    fn checked_receipt_must_match_the_actual_data() {
        let s = json!({"expectedTotal":1,"complete":true,"quality":{"allPagesRequested":true,"rowCountVerified":true,"sourceRows":2,"expectedRows":1}});
        assert!(receipt(&s, 1).starts_with("Réception non confirmée"));
        assert!(receipt(&s, 2).starts_with("Réception complète"));
        assert_eq!(
            example_of(&format!("{}👋!", "a".repeat(99))),
            format!("{}�…", "a".repeat(99))
        );
    }
}
