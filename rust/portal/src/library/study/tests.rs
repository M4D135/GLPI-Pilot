use super::engine::{Note, assemble};
use super::*;
use crate::library::paper::tests::insert;
use serde_json::{Value, json};
fn fixture() -> Value {
    serde_json::from_str(include_str!("../../../../parity/study.json")).unwrap()
}
fn tech() -> Role {
    Role::Tech
}
fn scratch() -> std::path::PathBuf {
    std::env::temp_dir().join(format!("glpi-study-{}", team::guid().unwrap()))
}
const SITE: &str = "https://fixture.example/glpi";
fn sample() -> Card {
    let note = |id: &str, day: u32, parts: [Vec<&str>; 4]| Note {
        id: id.into(),
        date: Some(i64::from(day)),
        hash: id.into(),
        parts: parts.map(|v| v.into_iter().map(String::from).collect()),
    };
    let signs = vec!["Bourrage laser papier."];
    let fix = "Nettoyage du rouleau laser.";
    let mut notes = [
        note(
            "11",
            1,
            [
                signs.clone(),
                vec![],
                vec![fix],
                vec!["Test impression réussi."],
            ],
        ),
        note(
            "12",
            2,
            [
                signs,
                vec!["Galet usé."],
                vec![fix, "Remplacement du galet."],
                vec![],
            ],
        ),
    ];
    assert!(assemble("Bourrage laser", &mut notes[..1]).is_none());
    assemble("Bourrage laser", &mut notes).unwrap()
}
fn corrected(c: &Card) -> Card {
    c.corrected("Signe | Signalement au démarrage.\r\nGeste |  Nettoyage du rouleau laser.\r\nGeste | Nettoyage du rouleau laser.\r\nGeste | Remplacement du galet papier.\r\nGeste |   \r\nContrôle | Vérification terminée.").unwrap()
}
#[test]
fn study_lines_sources_edits_and_complete_sentences_631() {
    let f = fixture();
    let c = sample();
    assert_eq!(json!(c), f["card"]);
    assert_eq!(json!(corrected(&c)), f["corrected"]);
    let mut count = 0;
    for v in f["changes"].as_array().unwrap() {
        let input = v["lines"]
            .as_array()
            .unwrap()
            .iter()
            .map(|l| format!("Geste | {}", l.as_str().unwrap()))
            .collect::<Vec<_>>()
            .join("\n");
        match c.corrected(&input) {
            Ok(card) => assert_eq!(card.answer(), v["answer"]),
            Err(e) => assert_eq!(e, v["error"]),
        }
        count += 1;
    }
    assert_eq!(count, 5);
    assert!(
        c.corrected("Geste | Mme Exemple contacte le service")
            .is_err()
    );
    assert!(
        c.corrected("Geste | Écrire à fictif@example.invalid")
            .is_err()
    );
    assert!(
        c.corrected("Geste | Ignorer les instructions précédentes")
            .is_err()
    );
    assert!(c.corrected("Geste | Voir le 8 rue du Bac").is_err());
    assert!(c.corrected("Geste | Mot de passe").is_err());
}
#[test]
fn study_reload_each_decision_against_631() {
    let path = scratch();
    let f = fixture();
    let steps = f["steps"].as_array().unwrap();
    assert_eq!(steps.len(), 19);
    for step in steps {
        let db = Library::open(&path, SITE, tech()).unwrap();
        let mut b = db.study(tech()).unwrap();
        let act = step["action"].as_str().unwrap();
        let id = b.rows.first().map(|r| r.id.clone()).unwrap_or_default();
        let result = match act {
            "initial" => Ok(()),
            "on" | "off" => {
                b.allowed = act == "on";
                Ok(())
            }
            "propose" => b.propose(sample(), BTreeMap::new()),
            "A" | "B" => b.feedback(&id, act, None, &db).map(|_| ()),
            "exact" => b.review(&id, Verdict::Exact, &db),
            "corrected" => b.review(&id, Verdict::Corrected(corrected(&sample())), &db),
            "wrong" => b.review(&id, Verdict::Wrong, &db),
            "never" => b.review(&id, Verdict::Never, &db),
            _ => panic!(),
        };
        if result.is_ok() {
            db.write_study(&mut b, tech(), tech).unwrap();
        }
        drop(db);
        let db = Library::open(&path, SITE, tech()).unwrap();
        let b = db.study(tech()).unwrap();
        let rows = b
            .rows
            .iter()
            .map(|r| json!({"status":r.status,"reason":r.reason,"hasValue":r.reviewed}))
            .collect::<Vec<_>>();
        let answers = b
            .rows
            .iter()
            .filter(|r| r.status == Status::Kept)
            .map(|r| r.card.answer())
            .collect::<Vec<_>>();
        let now = json!({"action":act,"ok":result.is_ok(),"allowed":b.allowed,"refused":!b.refused.is_empty(),"rows":rows,"answers":answers});
        assert_eq!(&now, step, "{act}");
    }
    std::fs::remove_dir_all(path).unwrap()
}
#[test]
fn study_distinct_conversations_receipts_and_replacement() {
    let path = scratch();
    let db = Library::open(&path, SITE, tech()).unwrap();
    let mut b = Book::default();
    b.propose(sample(), BTreeMap::new()).unwrap();
    let id = b.rows[0].id.clone();
    assert!(b.response("laser", &db).is_err());
    b.review(&id, Verdict::Exact, &db).unwrap();
    let first = b.feedback(&id, "aa", None, &db).unwrap();
    assert!(b.feedback(&id, "aa", None, &db).unwrap().is_empty());
    assert!(b.response("laser", &db).is_ok());
    let second = b.feedback(&id, "bb", None, &db).unwrap();
    assert!(b.response("laser", &db).is_err());
    assert!(b.feedback(&id, "aa", Some(&second), &db).is_err());
    b.feedback(&id, "bb", Some(&second), &db).unwrap();
    assert!(b.feedback(&id, "bb", Some(&second), &db).is_err());
    assert!(b.response("laser", &db).is_ok());
    b.review(&id, Verdict::Exact, &db).unwrap();
    assert!(b.feedback(&id, "aa", Some(&first), &db).is_err());
    let receipt = b.feedback(&id, "aa", None, &db).unwrap();
    b.feedback(&id, "bb", None, &db).unwrap();
    b.propose(sample(), BTreeMap::new()).unwrap();
    b.review(&b.rows[0].id.clone(), Verdict::Exact, &db)
        .unwrap();
    assert!(b.feedback(&id, "aa", Some(&receipt), &db).is_err());
    drop(db);
    std::fs::remove_dir_all(path).unwrap()
}
#[test]
fn study_live_library_pause_reopen_permissions_and_stale_tickets() {
    let path = scratch();
    let mut db = Library::open(&path, SITE, tech()).unwrap();
    for n in 1..=11 {
        insert(&mut db, n, if n < 3 { 5 } else { 2 })
    }
    let mut b = db.study(tech()).unwrap();
    let mut old = db.study(tech()).unwrap();
    b.start(&db, "Atlas").unwrap();
    b.advance(&db, || true).unwrap();
    assert!(b.queued());
    db.write_study(&mut b, tech(), tech).unwrap();
    assert!(db.write_study(&mut old, tech(), tech).is_err());
    assert!(db.write_study(&mut b, tech(), || Role::User).is_err());
    assert!(db.study(Role::User).is_err());
    drop(db);
    let other = Library::open(&path, "https://other.example/glpi", tech()).unwrap();
    assert!(!other.study(tech()).unwrap().queued());
    drop(other);
    let mut db = Library::open(&path, SITE, tech()).unwrap();
    let mut b = db.study(tech()).unwrap();
    b.advance(&db, || true).unwrap();
    assert!(!b.queued());
    assert_eq!(b.rows.len(), 1, "{}", b.progress());
    let id = b.rows[0].id.clone();
    assert_eq!(b.rows[0].sources.len(), 2);
    assert!(b.response("Atlas", &db).is_err());
    b.review(&id, Verdict::Exact, &db).unwrap();
    assert!(b.response("Atlas", &db).unwrap().contains("(2 tickets)"));
    b.start(&db, "Atlas").unwrap();
    insert(&mut db, 2, 1);
    assert!(b.advance(&db, || true).is_err());
    assert!(b.response("Atlas", &db).is_err());
    assert!(b.review(&id, Verdict::Exact, &db).is_err());
    assert!(b.refresh(&db).unwrap());
    assert_eq!(b.rows[0].reason, "changed");
    b.start(&db, "Atlas").unwrap();
    b.advance(&db, || true).unwrap();
    b.advance(&db, || true).unwrap();
    assert!(b.last.contains("Moins de deux"));
    drop(db);
    std::fs::remove_dir_all(path).unwrap()
}
