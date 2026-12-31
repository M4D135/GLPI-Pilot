use super::*;

fn reading() -> Value {
    json!({"readAt":"2026-01-16T15:00:00+01:00","title":"Fiche test","warnings":[],"tabs":[],"sections":[]})
}

fn find<'a>(rows: &'a [[String; 2]], label: &str) -> &'a str {
    &rows.iter().find(|r| r[0] == label).unwrap()[1]
}

#[test]
fn summary_opening_640_compares_loaded_local_copies_with_the_reference_clock() {
    let seed: Value = serde_json::from_str(
        include_str!("../../../../../../../../parity/opening-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap();
    let mut count = 0;
    for case in list(&seed, "cases") {
        for call in list(case, "calls")
            .iter()
            .filter(|v| v["result"]["loaded"] == true)
        {
            let mut view = json!({"outsideList":true});
            populate(&mut view, &case["detail"], &Value::Null).unwrap();
            assert_eq!(view["outsideList"], true);
            for name in [
                "title", "warnings", "summary", "sections", "tabs", "changes", "unread",
            ] {
                assert_eq!(view[name], call["result"][name], "{} {name}", case["mode"]);
            }
            count += 1;
        }
    }
    assert_eq!(count, 7);
}

#[test]
fn summary_recognizes_exact_640_row_fingerprints_and_keeps_raw_type_groups() {
    let seed: Value = serde_json::from_str(
        include_str!("../../../../../../../../parity/sections-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap();
    let key = seed["calls"][0]["input"]["ticketKey"].as_str().unwrap();
    let detail = &seed["details"][key];
    let section = &detail["sections"][0];
    let changed = &seed["changes"][key];
    let fingerprints = &changed["newOrChangedRows"];
    let rows = &section["data"]["rows"];
    assert_eq!(
        row_fingerprint(&rows[1]).unwrap(),
        fingerprints[section_key(section)][0]
    );
    assert_eq!(
        row_fingerprint(&detail["sections"][2]["data"]["rows"][0]).unwrap(),
        fingerprints["Texte · table"][0]
    );
    // The sole marked timeline row is a task, excluded from unread follow-ups.
    assert_eq!(
        unread(detail, changed).unwrap(),
        json!({"count":0,"rows":[]})
    );
    let report = treatment_summary(detail).unwrap();
    assert_eq!(find(&report, "Suivi · entrées lues"), "4");
    assert_eq!(find(&report, "suivi · entrées lues"), "1");
    assert_eq!(find(&report, "Type absent · entrées lues"), "1");
    assert_eq!(
        find(&report, "Suivi · dernière entrée datée lue"),
        "23/10/2026 · Ana\nPanne écran"
    );
    let mut highlights = changed.clone();
    highlights["newOrChangedRows"][section_key(section)] = json!([
        row_fingerprint(&rows[0]).unwrap(),
        row_fingerprint(&rows[2]).unwrap()
    ]);
    let result = unread(detail, &highlights).unwrap();
    assert_eq!(result["count"], 3);
    assert_eq!(result["rows"][0]["index"], 2);
    assert_eq!(result["rows"][1]["index"], 0);
    assert_eq!(result["rows"][2]["index"], 5);
}

#[test]
fn summary_counts_visible_evidence_per_observation_and_never_guesses_an_ambiguous_column() {
    let mut d = reading();
    d["observedItems"] = json!([
        {"kind":"task","identity":"7","status":"Terminée","title":"ancienne","observedAt":"2026-01-14T08:00:00Z"},
        {"kind":"task","identity":"9","status":"à faire","due":"illisible","plannedEnd":"2020-03-01"},
        {"kind":"task","identity":"10","status":"en cours","due":"2026-01-15","observedAt":"2026-01-12T12:00:00Z"},
        {"kind":"validation","identity":"7","status":"Demandée"},
        {"kind":"validation","identity":"8","status":"non précisée"},
        {"kind":"waiting","identity":"a","waitingReason":"Demande","waitingStart":"15/01/2026 10:00","waitingEnd":"15/01/2026 12:30"},
        {"kind":"followup","author":"Ana","authorRole":"requester","title":"Relance","date":"15/01/2026 10:00"},
        {"kind":"followup","author":"Jo","authorRole":"technician","title":"Essai","date":"15/01/2026 11:00"}
    ]);
    d["sections"] = json!([{"name":"Liste","kind":"table","tabName":"Tâches",
        "data":{"extractedAt":"2026-01-16T09:00:00Z",
            "headers":["ID","Titre","Responsable","Assigné à","Statut","Date limite","Début planifié"],
            "rows":[["7","Intervention","Léa","Jo","À faire","2026-01-10","18/01/2026 08:15"],
                ["","","Jo","Léa","","2026-01-10","18/01/2026 08:15"]]}}]);
    let items = observations(&d).unwrap();
    assert_eq!(items.len(), 8);
    assert_eq!(items[0]["title"], "Intervention");
    assert!(text(&items[0], "owner").is_empty());
    let report = treatment_summary(&d).unwrap();
    assert_eq!(
        find(&report, "Tâches avec échéance dépassée"),
        "1 confirmées sur 3 lues ; 1 indéterminées"
    );
    assert_eq!(
        find(&report, "Prochaine tâche planifiée lue"),
        "18/01/2026 08:15 · Intervention · "
    );
    assert_eq!(
        find(&report, "Validations en attente"),
        "1 confirmées ; 1 états indéterminés"
    );
    assert!(find(&report, "Mise en attente observée").ends_with("2,5 h"));
    assert!(find(&report, "Dernier échange daté et origine").contains("Jo · Technicien"));
}

#[test]
fn summary_limits_display_rows_without_changing_the_handover_or_disclosing_selectors() {
    let mut d = reading();
    let rows = (0..23)
        .map(|i| json!(["Échéance", format!("{i}:{}", "w".repeat(12_001))]))
        .collect::<Vec<_>>();
    let hashes = rows
        .iter()
        .map(|r| row_fingerprint(r).unwrap())
        .collect::<Vec<_>>();
    d["sections"] = json!([{"name":"A","kind":"fields","data":{"complete":true,"rows":rows,"extractedAt":d["readAt"]}}]);
    d["tabs"] = json!([{"name":"A","key":"a","selector":"non exposé","category":"fields","loaded":false,"isActive":true}]);
    let changes = json!({"previousReadAt":"2026-01-12T11:00:00Z","addedSections":["A"],"missingSections":["B","C"],
        "newOrChangedRows":{"A · fields":hashes},"rowComparisonComplete":false});
    let raw = treatment_summary(&d).unwrap();
    assert_eq!(
        raw.iter().filter(|r| r[0] == "Échéance · champ lu").count(),
        20
    );
    assert_eq!(raw[2][1].len(), 12003);
    let mut view = json!({});
    populate(&mut view, &d, &changes).unwrap();
    assert!(
        view["summary"][2][1]
            .as_str()
            .unwrap()
            .ends_with("… [texte tronqué dans cet aperçu]")
    );
    assert_eq!(view["unread"]["count"], 23);
    assert_eq!(view["unread"]["rows"].as_array().unwrap().len(), 20);
    assert_eq!(view["unread"]["rows"][19]["index"], 19);
    assert!(view["tabs"][0].get("selector").is_none());
    assert_eq!(view["changes"]["rowComparisonComplete"], false);
    assert!(
        view["changes"]["summary"]
            .as_str()
            .unwrap()
            .ends_with("1 rubrique(s) nouvelle(s), 0 modifiée(s), 2 non relue(s).")
    );
    assert!(view["changes"].get("newOrChangedRows").is_none());
}
