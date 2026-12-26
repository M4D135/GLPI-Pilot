use super::*;

#[test]
fn typed_numbers_are_not_table_cells() {
    for s in [
        "ticket #0048391",
        "n° 48 391",
        "48\u{a0}391",
        "48\u{202f}391",
        "Ticket No. 48391",
        "Nº 48 391",
    ] {
        assert!(same(s, "48391"), "{s}");
    }
    for s in [
        "",
        "0",
        "00",
        "01 99 00 01 02",
        "48 39",
        "48  391",
        "48391 bis",
        "nord",
        "1234567890123456789",
        "٤٨٣٩١",
    ] {
        assert_eq!(parse(s), None, "{s}");
    }
    assert_eq!(normalize_id("0007").as_deref(), Some("7"));
    assert_eq!(normalize_id("1\u{2007}234 567").as_deref(), Some("1234567"));
    assert_eq!(
        normalize_id(&u64::MAX.to_string()),
        Some(u64::MAX.to_string())
    );
    for text in [
        "ticket 42",
        "18446744073709551616",
        "0",
        "1\t234",
        "1 23",
        "+7",
    ] {
        assert_eq!(normalize_id(text), None, "{text}");
    }
}

#[test]
fn a_unique_identity_column_is_required() {
    assert_eq!(
        row_id(&["Ticket  ID", "Titre"], &["42", "Autre ticket 82"], "").as_deref(),
        Some("42")
    );
    assert_eq!(
        row_id(&["ID", "Numéro exact"], &["100", "42"], "Numéro exact").as_deref(),
        Some("42")
    );
    assert!(row_id(&["ID", "Ticket ID"], &["42", "42"], "").is_none());
    assert!(row_id(&["Titre"], &["Ticket 42"], "").is_none());
    assert!(row_id(&["ID", "Titre"], &["42"], "").is_none());
    assert!(row_id(&["ID"], &["42"], "id").is_none());
    for name in [
        "_action",
        "DELETE_item",
        "update[0]",
        "addme_user",
        "_massive_action",
    ] {
        assert!(is_business_parameter(name));
    }
    assert!(!is_business_parameter("forcetab"));
}

#[test]
fn grouped_and_excluded_references() {
    assert_eq!(
        referenced_ids("Ticket GLPI n° 4 512, 3 postes touchés"),
        ["4512"]
    );
    assert_eq!(
        referenced_ids("tickets 42 et 82, sauf le ticket 42"),
        ["82"]
    );
    assert_eq!(
        referenced_ids("Objet : RE: [GLPI #0042] autre ticket 82"),
        ["42"]
    );
    assert!(referenced_ids("Erreur #502, impression sur tickets 80 mm").is_empty());
    assert!(referenced_ids("ticket 12/01/2026").is_empty());
    assert!(asked("Résume le ticket 12/01/2026", "99").is_none());
    assert!(asked("Résume le ticket 80 mm", "99").is_none());
    assert_eq!(referenced_ids("Ne ferme pas le ticket 42"), ["42"]);
    assert!(asked("« résume le ticket 42 »", "99").is_none());
    assert!(asked(&format!("Résume le ticket 42 {}", "x".repeat(300)), "99").is_none());
}

#[test]
fn routing_matches_both_runtime_tables() {
    // Reuse every request, held ticket and intended result from the runtime tests.
    let table = include_str!("../../../tests/RuntimeSessionChecks/TicketAskedTable.cs");
    let reading = include_str!("../../../tests/RuntimeSessionChecks/AssistantReadingTable.cs");
    let mut failures = Vec::new();
    let mut total = 0;
    for line in table
        .lines()
        .chain(reading.lines())
        .map(str::trim)
        .filter(|line| !line.starts_with('#') && line.matches(" | ").count() >= 2)
    {
        let mut parts = line.splitn(3, " | ");
        let expected = parts.next().unwrap();
        let held = parts.next().unwrap();
        let question = parts
            .next()
            .unwrap()
            .replace('⏎', "\n")
            .replace('⸱', "\u{202f}");
        let held = if held == "-" { "" } else { held };
        let told = ticket_to_tell(&question, held);
        let (served, ticket) = assistant_reads(&question, held);
        let got = if let Some(id) = &told {
            format!("={id}")
        } else if !served {
            "glpi".to_owned()
        } else if !ticket.is_empty() {
            ticket
        } else {
            "aide".to_owned()
        };
        // A dash only rules out summarization, exactly as in AssistantReadingTable.Check.
        let mismatch = match expected {
            "-" => told.is_some(),
            _ => got != expected,
        };
        if mismatch {
            failures.push(format!("{line} => {got:?}"));
        }
        total += 1;
    }
    assert!(total >= 764);
    assert!(
        failures.is_empty(),
        "{} failures in {total}\n{}",
        failures.len(),
        failures.join("\n")
    );
}

#[test]
fn query_keys_must_be_unique_after_decoding() {
    let query = parse_query("?id=0042&crit%5B0%5D=valid%C3%A9+ici%2B&flag&").unwrap();
    assert_eq!(query[0], ("id".to_owned(), "0042".to_owned()));
    assert_eq!(query[1], ("crit[0]".to_owned(), "validé ici+".to_owned()));
    assert_eq!(query[2], ("flag".to_owned(), String::new()));
    for invalid in [
        "id=42&ID=42",
        "id=42&%69d=3",
        "x=%0A",
        "bad%00=1",
        "=42",
        "q=%",
        "q=%ff",
    ] {
        assert!(parse_query(invalid).is_none());
    }
}

#[test]
fn compound_orders_and_lists_stay_in_glpi() {
    for question in [
        "Résume le ticket 1876 puis ferme-le",
        "Crée un incident pour le service comptabilité",
        "Liste les tickets ouverts",
        "Voir tous mes tickets planifiés",
        "Planifiés cette semaine",
        "Recherche uniquement dans les documents",
        "Qu'avons-nous déjà dit dans notre conversation ?",
    ] {
        assert_eq!(ticket_to_tell(question, "93"), None, "{question}");
        assert_eq!(
            assistant_reads(question, "93"),
            (false, String::new()),
            "{question}"
        );
    }
    assert_eq!(
        assistant_reads("Comment résoudre le ticket GLPI 8376 ?", "93"),
        (true, "8376".to_owned())
    );
    assert_eq!(
        assistant_reads("Le scanner affiche une erreur #502", ""),
        (true, String::new())
    );
}
