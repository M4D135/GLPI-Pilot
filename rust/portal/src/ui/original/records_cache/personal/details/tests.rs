use super::*;
#[test]
fn replay_70_ticket_insights_links_handover_and_comparison_calls() {
    let cases: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/details-session.json"
    ))
    .unwrap();
    let mut count = 0;
    for case in list(&cases, "cases") {
        let mut file = LocalFileState::new(
            "source fictive".into(),
            List::from_snapshot(
                vec!["ID".into(), "Titre".into()],
                vec![vec!["42".into(), "Poste".into()]],
            )
            .unwrap(),
            false,
        );
        if case["mode"] == "browser" {
            file.browser = Some("https://details.invalid/glpi/".into())
        }
        file.cached = case["cached"] == true;
        let settings = json!({"portalUrl":case["portalUrl"]});
        let before = case["doc"].clone();
        for step in list(case, "calls") {
            count += 1;
            let work = Work {
                role: Role::parse(text(step, "role")).unwrap(),
                revision: case["revision"].as_u64().unwrap(),
                file: (case["mode"] != "noSource").then_some(&file),
                settings: &settings,
                auto_read: false,
                identity: "",
                now: instant(&case["now"]).unwrap(),
            };
            let op = text(step, "op");
            let input = &step["input"];
            let (answer, error) = match request(&work, op, input, &case["doc"], &case["details"]) {
                Ok(value) => (value, ""),
                Err(e) => (Value::Null, e),
            };
            assert_eq!(error, step["error"], "{} {count} {op}", case["mode"]);
            assert_eq!(answer, step["result"], "{} {count} {op}", case["mode"]);
            assert_eq!(
                step["copied"],
                error.is_empty() && op == "workplace.ticket.handover" && input["copy"] == true
            );
            assert_eq!(case["doc"], before);
        }
    }
    assert_eq!(count, 70);
}

#[test]
fn duplicate_identifiers_and_other_installations_do_not_reach_a_transfer() {
    let ticket = json!({"id":"42","url":"https://demo.invalid/glpi/front/ticket.form.php?id=42"});
    for url in [
        "https://demo.invalid/glpi/front/ticket.form.php?id=42",
        "https://demo.invalid/glpi/front/ticket.form.php?id=42&%69d=42",
        "https://demo.invalid/other/front/ticket.form.php?id=42",
        "https://demo.invalid/glpi/front/ticket.form.php?id=42#x",
    ] {
        assert!(
            validated(
                &ticket,
                &json!({"kind":"relation","relatedType":"ticket","identity":"42","url":url})
            )
            .is_err()
        );
    }
    let item = json!({"kind":"document","identity":"73","url":"https://demo.invalid/glpi/front/document.send.php?docid=73&items_id=42&itemtype=Ticket"});
    assert!(validated(&ticket, &item).is_ok());
}
