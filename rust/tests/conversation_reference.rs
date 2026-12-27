//! Oracle produced with tests/RustReference --conversations.
//! Compare the actual row text and source coordinates, not only match counts.
use chrono::NaiveDate;
use glpi_pilot::ticket::treatment::{self, Filter, Section};
use serde_json::{Value, json};
#[test]
fn matches_csharp_timeline_rows_and_search_coordinates() {
    let source: Value = serde_json::from_str(include_str!("../parity/conversations.json")).unwrap();
    let sections = [Section {
        name: source["name"].as_str().unwrap().into(),
        kind: source["kind"].as_str().unwrap().into(),
        headers: serde_json::from_value(source["headers"].clone()).unwrap(),
        rows: serde_json::from_value(source["rows"].clone()).unwrap(),
    }];
    let searches = source["searches"].as_array().unwrap();
    let filters = source["filters"].as_array().unwrap();
    assert_eq!((searches.len(), filters.len()), (6, 8));
    for case in searches {
        let term = case["term"].as_str().unwrap();
        let hits=treatment::search(&sections,term,2000).into_iter().map(|h|json!({
        "sectionIndex":h.section,"rowIndex":h.row,"section":h.data.name,"kind":h.data.kind,"text":h.text()
    })).collect::<Vec<_>>();
        assert_eq!(json!(hits), case["hits"], "{term}");
    }
    for case in filters {
        let day = |name: &str| {
            case[name]
                .as_str()
                .map(|v| NaiveDate::parse_from_str(v, "%Y-%m-%d").unwrap())
        };
        let selected = treatment::select(
            &sections,
            Filter {
                kind: case["type"].as_str().unwrap(),
                author: case["author"].as_str().unwrap(),
                from: day("from"),
                to: day("to"),
            },
        );
        let actual = json!({"rows":selected.rows,"unreadableDates":selected.unreadable,"total":selected.total});
        assert_eq!(actual, case["selected"], "{case}");
    }
    println!(
        "C# / Rust • {} recherches et {} filtres de suivi identiques",
        searches.len(),
        filters.len()
    );
}
