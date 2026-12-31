use super::*;

const SECTION: &str = "workplace.ticket.section";
const CELL: &str = "workplace.ticket.cell";
const SEARCH: &str = "workplace.ticket.search";

fn fixture() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/sections-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

#[test]
fn sections_640_replays_62_section_cell_and_search_calls() {
    let seed = fixture();
    let calls = seed["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 62);
    for (i, step) in calls.iter().enumerate() {
        let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
        let op = step["op"].as_str().unwrap();
        let (result, error) = match request(
            role,
            op,
            &step["input"],
            &seed["doc"],
            &seed["details"],
            &seed["changes"],
        ) {
            Ok(value) => (value, ""),
            Err(error) => (Value::Null, error),
        };
        assert_eq!(error, step["error"], "{i} {op}");
        assert_eq!(result, step["result"], "{i} {op}");
    }
}

#[test]
fn sections_refuse_cross_ticket_details_and_never_accept_detail_or_markers_from_arguments() {
    let seed = fixture();
    let key = seed["calls"][0]["input"]["ticketKey"].as_str().unwrap();
    let doc = &seed["doc"];
    let details = &seed["details"];
    let args = json!({"ticketKey":key,"details":details,"changes":seed["changes"],"role":"admin"});
    for op in [SECTION, CELL, SEARCH] {
        assert_eq!(
            request(
                Role::User,
                op,
                &args,
                &Value::Null,
                &Value::Null,
                &Value::Null
            ),
            Err(DENIED)
        );
        assert_eq!(
            request(Role::Tech, op, &args, doc, &Value::Null, &Value::Null),
            Err(NOT_READ)
        );
        let mut wrong = details.clone();
        wrong[key]["ticket"]["url"] =
            json!("https://other.invalid/glpi/front/ticket.form.php?id=42");
        assert_eq!(
            request(Role::Tech, op, &args, doc, &wrong, &Value::Null),
            Err(WRONG)
        );
    }
    let no_changes = request(Role::Admin, SECTION, &args, doc, details, &Value::Null).unwrap();
    assert!(no_changes["previousReadAt"].is_null());
    assert_eq!(no_changes["changedRowsComplete"], false);
    assert!(
        no_changes["rows"]
            .as_array()
            .unwrap()
            .iter()
            .all(|r| r["changed"] == false)
    );
}

#[test]
fn sections_limit_search_to_2000_hits_and_100_types_without_losing_source_indices() {
    let mut seed = fixture();
    let key = seed["calls"][0]["input"]["ticketKey"]
        .as_str()
        .unwrap()
        .to_owned();
    let rows = (0..2050)
        .map(|i| json!([format!("entrée {i}"), "21/10/2026", "Ana"]))
        .collect::<Vec<_>>();
    seed["details"][&key]["sections"][0]["data"]["rows"] = Value::Array(rows);
    let args = json!({"ticketKey":key,"search":"ENTREE","pageSize":100,"focusRowIndex":2049});
    let call = |op| {
        request(
            Role::Tech,
            op,
            &args,
            &seed["doc"],
            &seed["details"],
            &Value::Null,
        )
        .unwrap()
    };
    let results = call(SEARCH);
    assert_eq!(results.as_array().unwrap().len(), 2000);
    assert_eq!(results[1999]["rowIndex"], 1999);
    let page = call(SECTION);
    assert_eq!(page["total"], 2050);
    assert_eq!(page["types"].as_array().unwrap().len(), 100);
    assert_eq!(page["page"], 20);
    assert_eq!(page["rows"][49]["index"], 2049);
}

#[test]
fn sections_clip_utf16_without_losing_the_original_text() {
    assert_eq!(clip(["ab", "cd"], 4), ("abcd".to_string(), false));
    assert_eq!(clip(["a", "😀", "z"], 2), (format!("a�{TRUNCATED}"), true));
    let seed = fixture();
    let key = &seed["calls"][0]["input"]["ticketKey"];
    let page = request(
        Role::Tech,
        SECTION,
        &json!({"ticketKey":key,"sectionIndex":2}),
        &seed["doc"],
        &seed["details"],
        &seed["changes"],
    )
    .unwrap();
    assert_eq!(page["rows"][0]["truncatedColumns"], json!([0]));
    assert_eq!(page["rows"][0]["changed"], true);
    let cell = request(
        Role::Tech,
        CELL,
        &json!({"ticketKey":key,"sectionIndex":2,
        "readAt":page["readAt"],"rowIndex":0,"columnIndex":0}),
        &seed["doc"],
        &seed["details"],
        &seed["changes"],
    )
    .unwrap();
    assert!(cell["text"].as_str().unwrap().ends_with("😀 fin"));
}
