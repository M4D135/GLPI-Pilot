use super::*;

#[test]
fn shipped_sheet_keys_and_vectors_are_current() {
    // All hashes are recomputed from the checked-in JSON. Any stale or incomplete
    // resource must fail here, before a fresh installation falls back to words.
    let index = shipped_vectors();
    assert_eq!(all().len(), 213);
    assert_eq!(index.len(), 233);
    for (number, sheet) in all().iter().enumerate() {
        assert_eq!(sheet.key, format!("fiche:{}", number + 1));
        assert!(sheet.title.len() > 3 && sheet.answer.len() > 20);
        assert_eq!(sheet.content_hash.len(), 64);
        let vector = index
            .get(&sheet.vector_text)
            .unwrap_or_else(|| panic!("Missing {}", sheet.key));
        assert!(vector.iter().any(|&v| v != 0), "{}", sheet.key);
    }
    assert!(index.get(&format!("{} ", all()[0].vector_text)).is_none());
}

#[test]
fn json_fields_utf16_cut_and_topic_weights() {
    let list = parse(
        r#"[{"Titre":"mail","Questions":["courrier MAIL","email"],"Reponse":"mail VPN VPN"},
                    {"TITRE":"Autre","reponse":"test"}]"#,
    )
    .unwrap();
    assert_eq!(list[0].weight("mail"), 6);
    assert_eq!(list[0].weight("vpn"), 1);
    assert!(list[0].is_about("courri"));
    assert!(!list[0].is_about("vpn") && !list[0].topics.contains("vpn"));
    assert_eq!(list[1].vector_text, "Autre.  test");
    assert_eq!(cut("a🦀b", 2), "a");
    assert_eq!(cut("a🦀b", 3), "a🦀");
    assert!(parse("null").unwrap().is_empty());
    assert!(parse("[{}]").is_err());
    assert!(parse("[]").unwrap().is_empty());
}

#[test]
fn lexical_reference_cases() {
    // AssistantChecks and TicketResolutionChecks/RelaisVectorChecks.
    for (text, title) in [
        ("HTTP 407", "Erreur de serveur proxy"),
        ("0x80070070", "Libérer de l'espace disque"),
        ("BSOD", "Écran bleu"),
        ("mon touchpad ne bouge plus", "Pavé tactile inactif"),
        (
            "ERR_CERT_DATE_INVALID",
            "Connexion non privée ou certificat",
        ),
        ("ma touche A écrit Q", "Clavier passé en anglais (QWERTY)"),
        (
            "comment faire une capture d’écran ?",
            "Faire une capture d'écran",
        ),
    ] {
        let by_terms = by_words(all(), text);
        assert_eq!(by_terms[0].title, title, "{text}");
        let candidates = rank(all(), text, None);
        assert_eq!(candidates[0].sheet.key, by_terms[0].key);
        assert!(candidates.iter().all(|hit| hit.closeness.is_none()));
    }
    assert!(by_words(all(), "satellite orion").is_empty());
    assert!(by_words(&[], "capture").is_empty());
}

#[test]
fn rare_title_word_and_identical_scores() {
    let list = parse(r#"[{"titre":"Fermer le navigateur","reponse":"x"},{"titre":"Navigateur lent","reponse":"x"},
                          {"titre":"Navigateur bloqué","reponse":"x"},{"titre":"Capture d’écran","reponse":"x"}]"#).unwrap();
    assert!(list[3].named_by("comment faire une capture ?", &list));
    assert!(!list[1].named_by("mon navigateur", &list));
    assert!(list[1].named_by("mon navigateur", &list[..2]));
    assert_eq!(
        by_words(&list, "navigateur")
            .iter()
            .map(|s| s.key.as_str())
            .collect::<Vec<_>>(),
        ["fiche:1", "fiche:2", "fiche:3"]
    );
}

#[test]
fn real_semantic_reference_messages_on_a_fresh_installation() {
    // Use real BGE vectors already provided by the release, never fabricated scores.
    for (message, title) in [
        (
            "J'ai perdu ou oublié quelque part mon ordinateur, mon téléphone, ma clé USB ou mon badge.",
            "Appareil perdu ou volé",
        ),
        (
            "L'antivirus a trouvé une menace active sur mon poste.",
            "Alerte de l'antivirus",
        ),
        (
            "Mon mot de passe est refusé, oublié ou expiré, ou mon compte est verrouillé.",
            "Compte verrouillé",
        ),
    ] {
        let vector = shipped_vectors()
            .get(message)
            .expect("missing message vector");
        let hits = rank(all(), "", Some(vector));
        assert_eq!(hits.len(), 60);
        assert_eq!(hits[0].sheet.title, title);
        assert!(hits.iter().all(|hit| hit.closeness.is_some()));
    }
    assert!(rank(all(), "", Some(&[1; 96])).is_empty());
}

#[test]
fn a_current_workstation_vector_precedes_a_shipped_one() {
    let first = &all()[0];
    let query = shipped_vectors().get(&all()[1].vector_text).unwrap();
    let mut options = SearchOptions::default();
    options
        .cache
        .insert(&first.key, (&first.content_hash, query));
    let local = rank_with(&all()[..1], "", Some(query), &options);
    assert_eq!(local[0].closeness, Some(1.0));
    let changed = parse(r#"[{"titre":"Autre chose","reponse":"Texte différent"}]"#).unwrap();
    assert!(rank_with(&changed, "", Some(query), &options).is_empty());
    let another = &all()[2];
    options.cache.clear();
    options
        .cache
        .insert(&another.key, (&another.content_hash, query));
    let tied = rank_with(&all()[..3], "", Some(query), &options);
    assert_eq!(tied[0].sheet.key, another.key);
    assert_eq!(tied[1].sheet.key, all()[1].key);
}

#[test]
fn recall_widens_promotes_and_excludes() {
    let list = parse(r#"[{"titre":"Se reconnecter au VPN","questions":["vpn déconnecté"],"reponse":"Cliquez sur Reconnecter dans le client VPN."},
                        {"titre":"Ventilateur bruyant","questions":["unité centrale bruyante"],"reponse":"Dépoussiérez les grilles de l’unité centrale."}]"#).unwrap();
    assert_eq!(rank(&list, "vpn unité centrale", None).len(), 2);
    let options = SearchOptions {
        widened: &["unité centrale"],
        worked: &["fiche:2"],
        ..Default::default()
    };
    let hits = rank_with(&list, "vpn", None, &options);
    assert_eq!(hits.len(), 2);
    assert_eq!(hits[0].sheet.key, "fiche:2");
    let failed = SearchOptions {
        failed: &["fiche:1"],
        ..options
    };
    assert_eq!(rank_with(&list, "vpn", None, &failed).len(), 1);
}

#[test]
fn incomplete_reranks_are_ignored_and_ineligible_positions_are_pinned() {
    let mut hits: Vec<_> = all()[..3]
        .iter()
        .map(|sheet| Hit {
            sheet,
            closeness: None,
        })
        .collect();
    hits[1].closeness = Some(0.54);
    for incomplete in [None, Some(vec![1.]), Some(vec![f32::NAN, 1.])] {
        rerank(&mut hits, "question", |_, _| incomplete);
        assert_eq!(hits[0].sheet.key, "fiche:1");
    }
    rerank(&mut hits, "question", |_, passages| {
        assert_eq!(passages.len(), 2);
        Some(vec![0., 1.])
    });
    assert_eq!(
        hits.iter()
            .map(|s| s.sheet.key.as_str())
            .collect::<Vec<_>>(),
        ["fiche:3", "fiche:2", "fiche:1"]
    );
}

#[test]
fn shared_terms_keep_generic_and_answer_only_matches_out_of_suggestions() {
    for vague in [
        "Ça ne marche pas",
        "J’ai un problème",
        "Ça plante toujours",
        "Bonjour, comment faire ?",
        "Pouvez-vous m’aider ?",
    ] {
        assert!(suggestions(all(), vague, None).is_empty(), "{vague}");
    }
    let list = parse(r#"[{"titre":"Capture écran","reponse":"Appuyez sur le clavier."}]"#).unwrap();
    assert!(!by_words(&list, "clavier").is_empty());
    assert!(suggestions(&list, "clavier", None).is_empty());
    assert!(suggestions(&list, "capture satellite", None).is_empty());
    assert_eq!(suggestions(&list, "capture écran", None).len(), 1);
    assert_eq!(
        suggestions(all(), "comment faire une capture d’écran ?", None)[0]
            .sheet
            .key,
        "fiche:2"
    );
    assert_eq!(
        suggestions(all(), "0x80070070", None)[0].sheet.title,
        "Libérer de l'espace disque"
    );
}

#[test]
fn real_sheets_do_not_recommend_a_ruled_out_remedy() {
    for (title, wrong, right) in [
        (
            "Libérer de l'espace disque",
            "La synchro est bloquée. Le disque est plein ? Non, il reste de la place.",
            "La synchro est bloquée, le disque est plein et il ne reste plus de place.",
        ),
        (
            "Carte à puce ou lecteur de badge non reconnu",
            "Le lecteur de badge à l’entrée ne s’allume plus. Impossible de rentrer dans le bâtiment.",
            "Le lecteur de badge USB branché sur mon PC ne reconnaît plus ma carte à puce.",
        ),
    ] {
        let sheet = all().iter().find(|sheet| sheet.title == title).unwrap();
        let subset = std::slice::from_ref(sheet);
        assert!(suggestions(subset, wrong, None).is_empty(), "{wrong}");
        assert_eq!(suggestions(subset, right, None).len(), 1, "{right}");
        let vector = shipped_vectors().get(&sheet.vector_text);
        assert!(suggestions(subset, wrong, vector).is_empty(), "{wrong}");
        assert_eq!(suggestions(subset, right, vector).len(), 1, "{right}");
    }
}
