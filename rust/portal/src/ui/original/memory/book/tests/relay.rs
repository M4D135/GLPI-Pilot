//! RelayDesk.cs, ticket solutions kept by a technical profile only.
//! Replay against the actual encrypted local library and private journal.
use super::super::host::Reading;
use super::*;
use crate::library::{Library, paper};
const VOTE: &str = "relais.memory.feedback";
const QUESTION: &str = "Imprimante XR45 en panne ?";
const CHAT: &str = "fiche-fictive";
const SITE: &str = "https://library.invalid/support";
fn library(root: &Fixture) -> Library {
    Library::open(&root.0, SITE, Role::Tech).unwrap()
}
fn fixtures(root: &Fixture) -> Value {
    let data: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/relaydesk-session.json"
    )))
    .unwrap();
    assert_eq!(data["site"], SITE);
    let mut db = library(root);
    for fact in data["facts"].as_array().unwrap() {
        let doc = crate::document::relay_example(SITE, fact);
        paper::tests::insert_document(&mut db, doc);
        let id = fact["id"].as_str().unwrap().parse().unwrap();
        let evidence = db
            .cited_solution(Role::Tech, fact["key"].as_str().unwrap(), id)
            .unwrap();
        assert_eq!(evidence.title, fact["title"].as_str().unwrap());
        assert_eq!(evidence.solution, fact["solution"].as_str().unwrap());
    }
    data
}
fn answer(root: &Fixture, role: Role, q: &str) -> Citations {
    let shown = library(root).local_answer(q, role, yes).unwrap();
    assert_eq!(shown["sources"].as_array().unwrap().len(), 2);
    Query::new(
        role,
        7,
        &json!({"question":q,"conversationId":CHAT,"installation":SITE}),
    )
    .cited(&shown)
}
fn scope(role: Role, owner: Option<&str>) -> Scope<'static> {
    Scope::new(role, owner, SITE, "Auteur fictif", 7, 1).unwrap()
}
fn vote(data: &Value) -> Value {
    let v = &data["calls"][8];
    assert_eq!(v["op"], VOTE);
    v["args"].clone()
}
#[test]
fn relaydesk_640_manual_learning_confirmations_versions_exports_and_deletions() {
    let root = Fixture::new();
    let data = fixtures(&root);
    let calls = data["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 69);
    let mut handles = Handles::default();
    let mut pending = Pending::default();
    let mut refusals = 0;
    let mut requests = 0;
    let first = now();
    for (i, c) in calls.iter().enumerate() {
        let op = c["op"].as_str().unwrap();
        if op == "@reopen" {
            // The new queue has no one-shot confirmations from the old session.
            pending = Pending::default();
            assert!(
                c["answer"].is_null() && c["error"] == "" && c["dialogs"] == 0 && c["text"] == ""
            );
            continue;
        }
        requests += 1;
        let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
        // Only the isolated fixture can supply a synthetic user identity.
        let scope = scope(role, c["owner"].as_str());
        let args = handles.inputs(&c["args"]);
        let previous = std::fs::read(root.file()).ok();
        let dialogs = Cell::new(0);
        let exported = RefCell::new(String::new());
        let cited = (role != Role::User
            && matches!(op, VOTE | "relais.memory.correct" | "relais.memory.save"))
        .then(|| answer(&root, role, args["question"].as_str().unwrap_or(QUESTION)));
        let reading = Reading {
            root: &root.0,
            scope: &scope,
            cited: cited.as_ref(),
            guard: &yes,
        };
        let hooks = Hooks {
            guard: &yes,
            inspect: &|site, ticket, phrases| {
                reading.inspect(
                    (op == "relais.memory.save").then_some(&args),
                    site,
                    ticket,
                    phrases,
                )
            },
            confirm: &|_| true,
            export: &|bytes| {
                dialogs.set(dialogs.get() + 1);
                assert!(bytes.starts_with(&[0xef, 0xbb, 0xbf]));
                // Only these three save pickers were accepted in the source session.
                if !matches!(i, 30 | 36 | 57) {
                    return Ok(None);
                }
                let body = std::str::from_utf8(&bytes[3..])
                    .unwrap()
                    .replace(&view::day(&first.to_rfc3339())?, "@jour")
                    .replace(&view::day(&now().to_rfc3339())?, "@jour");
                *exported.borrow_mut() = body;
                Ok(Some("souvenirs.txt".into()))
            },
            legacy: None,
        };
        let result = if Reading::is_vote(op, &args) {
            reading.reserve(&args).and_then(|store| {
                let _lock = store.expect("no anonymous vote in this book");
                pending.request(&root.0, &scope, op, &args, &hooks)
            })
        } else {
            pending.request(&root.0, &scope, op, &args, &hooks)
        };
        let (mut value, error) = match result {
            Ok(v) => (v, ""),
            Err(e) => {
                refusals += 1;
                (Value::Null, e)
            }
        };
        handles.stable(&mut value, first);
        assert_eq!(error, c["error"].as_str().unwrap(), "refusal {i} {op}");
        assert_eq!(value, c["answer"], "result {i} {op}");
        assert_eq!(json!(dialogs.get()), c["dialogs"], "save dialog {i}");
        assert_eq!(json!(exported.into_inner()), c["text"], "export {i}");
        if !error.is_empty()
            || value["known"] == true
            || value["saved"] == false
            || matches!(op, "relais.memory.list" | "relais.memory.export")
            || op.ends_with(".preview")
        {
            assert_eq!(std::fs::read(root.file()).ok(), previous, "disk state {i}");
        }
    }
    assert_eq!(
        (requests, refusals, handles.ids.len(), handles.tokens.len()),
        (67, 19, 10, 7)
    );
    assert!(Book::open(&root.file()).unwrap().items.is_empty());
}

fn try_vote(reading: &Reading<'_>, args: &Value, confirm: &dyn Fn(&str) -> bool) -> Local<Value> {
    let _locked = reading.reserve(args)?.ok_or("Avis historique")?;
    Pending::default().request(
        reading.root,
        reading.scope,
        VOTE,
        args,
        &Hooks {
            guard: reading.guard,
            inspect: &|site, ticket, phrases| reading.inspect(None, site, ticket, phrases),
            confirm,
            export: &|_| panic!("Aucun export demandé"),
            legacy: None,
        },
    )
}
#[test]
fn relaydesk_uses_only_the_latest_proof_both_before_and_after_the_native_prompt() {
    let root = Fixture::new();
    let data = fixtures(&root);
    let args = vote(&data);
    let cited = answer(&root, Role::Tech, QUESTION);
    let tech = scope(Role::Tech, None);
    let ok = Cell::new(true);
    let check = || if ok.get() { Ok(()) } else { Err(STALE) };
    let reading = Reading {
        root: &root.0,
        scope: &tech,
        cited: Some(&cited),
        guard: &check,
    };
    let unexpected = |_: &str| -> bool { panic!("Ne doit pas ouvrir une confirmation") };
    for (field, value) in [
        ("conversationId", json!("ailleurs")),
        ("question", json!("Une demande nouvelle")),
        ("chunkKey", json!("autre")),
        ("chunkKey", json!(false)),
        ("key", json!("site:ticket:42")),
        ("installation", json!("https://autre.invalid")),
        ("source", json!("live")),
        ("number", json!(42)),
        ("revision", json!(1)),
        ("solution", json!("autre")),
        ("works", json!(1)),
    ] {
        let mut bad = args.clone();
        bad[field] = value;
        assert!(
            try_vote(&reading, &bad, &unexpected).is_err(),
            "rejet {field}"
        );
    }
    for role in [Role::Admin, Role::User] {
        let changed = scope(role, Some("alpha"));
        assert!(
            try_vote(
                &Reading {
                    scope: &changed,
                    ..reading
                },
                &args,
                &unexpected
            )
            .is_err()
        );
    }
    assert!(
        try_vote(
            &Reading {
                cited: None,
                ..reading
            },
            &args,
            &unexpected
        )
        .is_err()
    );
    let mut stale = scope(Role::Tech, None);
    stale.revision += 1;
    assert!(
        try_vote(
            &Reading {
                scope: &stale,
                ..reading
            },
            &args,
            &unexpected
        )
        .is_err()
    );
    assert_eq!(
        try_vote(&reading, &args, &|text| {
            assert!(
                text.contains("ticket #42")
                    && text.contains(QUESTION)
                    && text.contains("export manuel")
            );
            false
        }),
        Err("Choix annulé.")
    );
    assert_eq!(
        try_vote(&reading, &args, &|_| {
            ok.set(false);
            true
        }),
        Err(STALE)
    );
    ok.set(true);
    assert!(!root.file().exists());
    // Simulate a later sync closing and reopening this private database
    // while the confirmation is displayed. The old citation is now stale.
    let mut changed = data["facts"][0].clone();
    changed["solution"] = json!("Autre procédure après vérification sur le poste.");
    assert_eq!(
        try_vote(&reading, &args, &|_| {
            paper::tests::insert_document(
                &mut library(&root),
                crate::document::relay_example(SITE, &changed),
            );
            true
        }),
        Err(MISSING)
    );
    assert!(!root.file().exists());
    let update = answer(&root, Role::Tech, QUESTION);
    let fresh = Reading {
        cited: Some(&update),
        ..reading
    };
    assert_eq!(try_vote(&fresh, &args, &|_| true).unwrap()["saved"], true);
    let sealed = std::fs::read(root.file()).unwrap();
    assert!(
        !sealed
            .windows(QUESTION.len())
            .any(|x| x == QUESTION.as_bytes())
    );
    let book = Book::open(&root.file()).unwrap();
    assert_eq!(book.items.len(), 1);
    let solution = changed["solution"].as_str().unwrap();
    assert_eq!(book.items[0].passage, hash(solution));
    assert!(!serde_json::to_string(&book).unwrap().contains(solution));
    paper::tests::insert_document(
        &mut library(&root),
        crate::document::relay_example(SITE, &data["facts"][0]),
    );
    let later = answer(&root, Role::Tech, QUESTION);
    assert_eq!(
        try_vote(
            &Reading {
                cited: Some(&later),
                ..reading
            },
            &args,
            &unexpected
        ),
        Err(REPLACED)
    );
    assert_eq!(std::fs::read(root.file()).unwrap(), sealed);
}
#[test]
fn relaydesk_preserves_opaque_ratings_and_rejects_forged_links() {
    let root = Fixture::new();
    let data = fixtures(&root);
    let args = vote(&data);
    let home = Site::parse(SITE).unwrap();
    let role = Role::Tech;
    let original = {
        let store = workspace::Store::open(&root.0, home.home(), role).unwrap();
        let initial = store.ratings(role).unwrap();
        let mut old = initial.clone();
        let evidence = library(&root).evidence(42, role).unwrap();
        assert!(old.rate(&evidence, QUESTION, Some(true)).unwrap());
        store.save_ratings(role, &initial, &old).unwrap();
        old
    };
    let cited = answer(&root, role, QUESTION);
    let tech = scope(role, None);
    let reading = Reading {
        root: &root.0,
        scope: &tech,
        cited: Some(&cited),
        guard: &yes,
    };
    assert!(reading.reserve(&args).unwrap().is_none());
    let mut alternate = args;
    alternate["works"] = json!(false);
    assert!(reading.reserve(&alternate).unwrap().is_none());
    let mut supplied = data["calls"][22]["args"].clone();
    supplied["conversationId"] = json!("conversation périmée");
    assert_eq!(
        reading.inspect(
            Some(&supplied),
            SITE,
            supplied["key"].as_str().unwrap(),
            &[]
        ),
        Err(MISSING)
    );
    assert!(!root.file().exists());
    let store = workspace::Store::open(&root.0, home.home(), role).unwrap();
    assert_eq!(store.ratings(role).unwrap(), original);
}
