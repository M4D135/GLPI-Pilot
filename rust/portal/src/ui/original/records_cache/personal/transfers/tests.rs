use super::*;

fn cases() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/transfers-session.json"
    ))
    .unwrap()
}

fn setup(case: &Value) -> LocalFileState {
    let mut file = LocalFileState::new(
        "source fictive".into(),
        List::from_snapshot(
            vec!["ID".into(), "Titre".into()],
            vec![vec!["42".into(), "Observation A".into()]],
        )
        .unwrap(),
        false,
    );
    file.cached = case["cached"] == true;
    if !file.cached && case["mode"] != "file" {
        file.browser = Some("https://transfers.invalid/glpi/".into());
    }
    file
}
fn context<'a>(
    case: &Value,
    file: &'a LocalFileState,
    settings: &'a Value,
    role: Role,
) -> Work<'a> {
    Work {
        role,
        revision: case["revision"].as_u64().unwrap(),
        file: (case["mode"] != "noSource").then_some(file),
        settings,
        auto_read: false,
        identity: "",
        now: DateTime::parse_from_rfc3339("2026-01-18T17:00:00+01:00").unwrap(),
    }
}

#[test]
fn transfers_replay_77_calls_against_640_up_to_the_native_file_chooser() {
    let mut refused = 0;
    let mut opened = 0;
    let mut dialogs = 0;
    for case in cases()["cases"].as_array().unwrap() {
        let mut doc = case["doc"].clone();
        let file = setup(case);
        let settings = json!({"portalUrl":case["portalUrl"]});
        for (i, call) in case["calls"].as_array().unwrap().iter().enumerate() {
            let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
            let work = context(case, &file, &settings, role);
            let before = doc.clone();
            let input = &call["input"];
            let op = call["op"].as_str().unwrap();
            let actual = request(&work, op, input, &mut doc, &case["details"]);
            match actual {
                Err(error) => {
                    assert_eq!(
                        error,
                        call["error"].as_str().unwrap(),
                        "case {} call {i}",
                        case["mode"]
                    );
                    assert_eq!(doc, before);
                    refused += 1;
                }
                Ok(Transfer::Internal(result)) => {
                    assert_eq!(call["error"], "");
                    assert_eq!(op, RELATION);
                    assert_eq!(result, call["result"]);
                    let key = &result["ticketKey"];
                    let saved = doc["tickets"]
                        .as_array()
                        .unwrap()
                        .iter()
                        .find(|t| t["key"] == *key)
                        .unwrap();
                    assert_eq!(
                        select(
                            saved,
                            &[
                                "key",
                                "id",
                                "title",
                                "url",
                                "pinned",
                                "offline",
                                "lastOpenedAt",
                                "notes",
                                "checklist",
                                "followupDraft"
                            ]
                        ),
                        call["saved"]
                    );
                    let mut retained = before;
                    let tickets = retained["tickets"].as_array_mut().unwrap();
                    if let Some(record) = tickets.iter_mut().find(|t| t["key"] == *key) {
                        record["title"] = call["saved"]["title"].clone();
                    } else {
                        tickets.push(ticket(&call["saved"]));
                    }
                    assert_eq!(doc, retained);
                    valid(&doc).unwrap();
                    opened += 1;
                }
                Ok(Transfer::Document {
                    ticket,
                    item,
                    target,
                    filename,
                }) => {
                    assert_eq!(call["error"], "");
                    assert_eq!(op, DOCUMENT);
                    let source = &case["details"][input["ticketKey"].as_str().unwrap()];
                    assert_eq!(ticket, source["ticket"]);
                    assert_eq!(
                        item,
                        source["observedItems"][input["index"].as_u64().unwrap() as usize]
                    );
                    assert_eq!(target.as_str(), item["url"].as_str().unwrap());
                    assert_eq!(
                        filename,
                        call["dialogs"][0]["suggestedName"].as_str().unwrap()
                    );
                    // The Windows reference host declined the chooser. Rust
                    // returns the observed request to its caller, not a save.
                    assert_eq!(call["result"], json!({"saved":false,"cancelled":true}));
                    assert_eq!(doc, before);
                    dialogs += 1;
                }
                Ok(Transfer::Relation { .. }) => {
                    panic!("An internal ticket was treated as external")
                }
            }
        }
    }
    assert_eq!((refused, opened, dialogs), (65, 8, 4));
}

#[test]
fn an_external_relation_is_a_request_only_and_cannot_be_substituted_by_the_page() {
    let case = &cases()["cases"][0];
    let mut doc = case["doc"].clone();
    let file = setup(case);
    let settings = json!({"portalUrl":case["portalUrl"]});
    let work = context(case, &file, &settings, Role::Admin);
    let key = doc["activeTicketKey"].as_str().unwrap().to_string();
    let input = json!({"ticketKey":key,"index":19,"url":"https://unused.invalid/","identity":"81","relatedType":"ticket"});
    let request_only = request(&work, RELATION, &input, &mut doc, &case["details"]).unwrap();
    let Transfer::Relation {
        ticket,
        item,
        target,
    } = request_only
    else {
        panic!("No native request")
    };
    assert_eq!(
        target.as_str(),
        "https://transfers.invalid/glpi/front/computer.form.php?id=80"
    );
    assert_eq!(ticket["id"], "42");
    assert_eq!(item["identity"], "80");
    assert_eq!(item["relatedType"], "computer");
    assert_eq!(doc, case["doc"]);
    let mut stale = case["details"].clone();
    stale[&key]["ticket"]["id"] = json!("84");
    assert!(matches!(
        request(&work, RELATION, &input, &mut doc, &stale),
        Err(WRONG)
    ));
    assert_eq!(doc, case["doc"]);
}

#[test]
fn a_full_dossier_retains_open_pinned_and_non_disposable_tickets() {
    let case = &cases()["cases"][0];
    let mut doc = case["doc"].clone();
    let file = setup(case);
    let settings = json!({"portalUrl":case["portalUrl"]});
    let work = context(case, &file, &settings, Role::Tech);
    let input = json!({"ticketKey":doc["activeTicketKey"],"index":1});
    let tickets = doc["tickets"].as_array_mut().unwrap();
    for row in tickets.iter_mut() {
        row["pinned"] = json!(true);
    }
    for n in 1001..=1496 {
        let path = "https://transfers.invalid/glpi/front/ticket.form.php";
        let mut row = ticket(&json!({"id":n.to_string(),"url":format!("{path}?id={n}"),
            "key":crate::hash(format!("{path}\n{n}")),"title":"Conservé"}));
        row["notes"] = json!("Travail à reprendre");
        tickets.push(row);
    }
    valid(&doc).unwrap();
    let before = doc.clone();
    assert!(matches!(
        request(&work, RELATION, &input, &mut doc, &case["details"]),
        Err(FULL)
    ));
    assert_eq!(doc, before);
    doc["tickets"][4]["notes"] = json!("");
    doc["tickets"][5]["notes"] = json!("");
    doc["tickets"][4]["lastOpenedAt"] = json!("2026-01-15T10:00:00+01:00");
    assert!(matches!(
        request(&work, RELATION, &input, &mut doc, &case["details"]),
        Ok(Transfer::Internal(_))
    ));
    assert_eq!(doc["tickets"].as_array().unwrap().len(), 500);
    assert_eq!(doc["tickets"][4]["id"], "1001");
    assert_eq!(doc["tickets"][5]["id"], "1003");
    assert_eq!(doc["tickets"][499]["id"], "44");
    assert_eq!(doc["openTicketKeys"], before["openTicketKeys"]);
    assert_eq!(doc["activeTicketKey"], before["activeTicketKey"]);
    valid(&doc).unwrap();
}
