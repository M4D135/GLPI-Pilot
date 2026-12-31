use super::*;
use crate::ui::original::preferences;

#[test]
fn workload_640_replays_55_planning_actions_reopens_state_and_compares_proposals() {
    let reference: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/planning-session.json"
    ))
    .unwrap();
    let mut total = 0;
    for case in reference["cases"].as_array().unwrap() {
        let mode = case["mode"].as_str().unwrap();
        let file = super::super::session::archive_source(case);
        let mut settings = preferences::defaults();
        settings["portalUrl"] = case["home"].clone();
        let catalog = file.dispatch_catalog(&settings).unwrap();
        let extracted = case["extractedAt"].as_str().unwrap();
        let opened = chrono::DateTime::parse_from_rfc3339(extracted)
            .unwrap()
            .naive_local();
        let session = if mode == "file" {
            json!({"fileReadComplete":true})
        } else {
            json!({"sourceKind":"browser","complete":true,"provenance":{"scopeVerified":true}})
        };
        let data = Source::local(&file.table, &session, "", opened, &file.mapping);
        let ctx = Context {
            data: Some(&data),
            historical: true,
            catalog: &catalog,
            extracted_at: extracted,
            today: opened.date(),
            identity: "",
            revision: case["revision"].as_u64().unwrap(),
        };
        let mut book = Book::new(&"a".repeat(64));
        for seed in case["seeds"].as_array().unwrap() {
            ctx.request(Role::Tech, "workplace.technicians.save", seed, &mut book)
                .unwrap();
        }
        for (i, s) in case["calls"].as_array().unwrap().iter().enumerate() {
            let op = s["op"].as_str().unwrap();
            let input = &s["input"];
            let role = Role::parse(s["role"].as_str().unwrap()).unwrap();
            let mut exported = Value::Null;
            let before = book.clone();
            let answer = if op == "workplace.planning.export" {
                demo::tableaux::check_access(role, op)
                    .and_then(|_| csv(&ctx, &book, input))
                    .map(|doc| {
                        if s["cancel"] == true {
                            return json!({"saved":false});
                        }
                        assert_eq!(doc.name, "GLPI-Repartition-20261022.csv");
                        let result = doc.result(&format!("scenario-{i}.csv"));
                        exported = json!(String::from_utf8(doc.bytes).unwrap());
                        result
                    })
            } else {
                ctx.request(role, op, input, &mut book)
            };
            let (answer, error) = match answer {
                Ok(value) => (value, ""),
                Err(e) => (Value::Null, e),
            };
            assert_eq!(error, s["error"], "{mode} {i} {op}");
            assert_eq!(answer, s["result"], "{mode} {i} {op}");
            assert_eq!(exported, s["csv"], "{mode} {i} {op}");
            if input["copy"] == true {
                assert_eq!(answer["text"], s["copy"])
            }
            assert_eq!(book != before, s["changed"], "{mode} {i} {op}");
            book = serde_json::from_slice(&serde_json::to_vec(&book).unwrap()).unwrap();
            book.check(&before.key).unwrap();
            assert_eq!(
                book.original_plan.as_ref(),
                Some(&s["state"]),
                "{mode} {i} {op}"
            );
            total += 1;
        }
    }
    assert_eq!(total, 55)
}

#[test]
fn preferences_keep_entry_order_in_the_coverage_matrix_after_serialization() {
    let mut book = Book::new(&"a".repeat(64));
    let ctx = Context {
        data: None,
        identity: "",
        revision: 7,
        today: "2026-10-22".parse().unwrap(),
        catalog: &[],
        historical: false,
        extracted_at: "",
    };
    for (technician, skill, place) in [
        ("ZÉLIE", "Réseau", "Sud"),
        ("ANA", "Poste", "Est"),
        ("ZÉLIE", "Routeur", "Nord"),
    ] {
        ctx.request(Role::Tech,"workplace.technicians.save",&json!({
            "technicianKey":technician,"preference":{"skills":[skill],"primaryTerritories":[place]}
        }),&mut book).unwrap();
    }
    let mut restored: Book = serde_json::from_slice(&serde_json::to_vec(&book).unwrap()).unwrap();
    let result = ctx
        .request(
            Role::Admin,
            "workplace.technicians.coverage",
            &json!({"revision":7,"days":1}),
            &mut restored,
        )
        .unwrap();
    assert_eq!(result["territories"], json!(["Nord", "Est"]));
    assert_eq!(result["skills"], json!(["Routeur", "Poste"]));
    assert_eq!(book, restored);
}

#[test]
fn failed_proposals_do_not_replace_the_last_persisted_batch() {
    let date = "2026-10-22".parse().unwrap();
    let mut book = Book::new(&"a".repeat(64));
    let mut previous = fresh(date);
    add(
        &mut previous,
        &json!({"key":"1".repeat(64),"id":"18"}),
        "JO",
        30,
        "essai",
    )
    .unwrap();
    book.original_plan = Some(previous.clone());
    let ctx = Context {
        data: None,
        identity: "",
        revision: 7,
        today: date,
        catalog: &[],
        historical: false,
        extracted_at: "",
    };
    let save = "workplace.planning.save";
    let args = json!({"name":"Nouveau","clear":true});
    assert_eq!(ctx.request(Role::Tech, save, &args, &mut book), Err(CLEAR));
    assert!(
        ctx.request(
            Role::User,
            save,
            &json!({"clear":true,"confirmed":true}),
            &mut book
        )
        .is_err()
    );
    assert_eq!(book.original_plan.as_ref(), Some(&previous));
    let mut corrupt = book.clone();
    corrupt.original_plan.as_mut().unwrap()["assignments"][0]["estimatedMinutes"] = json!(0);
    assert_eq!(
        ctx.request(Role::Tech, save, &json!({}), &mut corrupt),
        Err(INVALID)
    );
    assert_eq!(
        ctx.request(
            Role::Tech,
            save,
            &json!({"clear":true,"confirmed":true}),
            &mut book
        )
        .unwrap()["count"],
        0
    );
}
