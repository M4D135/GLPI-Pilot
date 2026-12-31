use super::*;
const SITE: &str = "https://recheck.invalid/glpi/";
fn ticket42() -> Reference {
    Reference {
        id: "42".into(),
        url: format!("{SITE}front/ticket.form.php?id=42"),
    }
}
#[test]
fn enrichment_replays_103_calls_in_fresh_encrypted_queue_views() {
    let all: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/fillqueue-session.json"
    ))
    .unwrap();
    let mut count = 0;
    for case in all["cases"].as_array().unwrap() {
        let mut file = LocalFileState::new(
            "source fictive".into(),
            List::from_snapshot(
                vec!["ID".into(), "Titre".into()],
                ["42", "75", "42", "T3"]
                    .into_iter()
                    .map(|s| vec![s.into(), format!("Dossier {s}")])
                    .collect(),
            )
            .unwrap(),
            false,
        );
        if case["mode"] != "file" {
            file.browser = Some(SITE.into())
        }
        file.cached = case["cached"] == true;
        let settings = json!({"portalUrl":case["portalUrl"],"activeSourceId":"isolated",
        "sources":[{"id":"isolated","url":case["portalUrl"]}]});
        let mut registry = json!({"adapters":[],"receipts":[]});
        let mut doc = fresh();
        let mut row = ticket(&ticket42().record().unwrap());
        row["notes"] = json!("Préserver");
        row["title"] = json!("Dossier privé");
        doc["tickets"] = json!([row]);
        for call in case["calls"].as_array().unwrap() {
            count += 1;
            let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
            let work = Work {
                role,
                revision: case["revision"].as_u64().unwrap(),
                file: (case["mode"] != "noSource").then_some(&file),
                settings: &settings,
                auto_read: false,
                identity: "",
                now: DateTime::parse_from_rfc3339("2026-01-18T12:34:56+01:00").unwrap(),
            };
            let mut queue = ReadingQueue::load(&registry, &settings).unwrap();
            let op = call["op"].as_str().unwrap();
            let input = &call["input"];
            let mut reads = 0;
            let mut events = vec![];
            let (response, error) = match queue.request(
                &work,
                &case["session"],
                op,
                input,
                &mut doc,
            ) {
                Ok(Action::Result(answer)) => (answer, ""),
                Ok(Action::Save(answer, notice)) => {
                    queue.save(&mut registry, &settings).unwrap();
                    if let Some(data) = notice {
                        events.push(json!({"name":CHANGED,"data":data}))
                    }
                    (answer, "")
                }
                Ok(Action::Run(mut batch)) => {
                    let mut record = batch.next().unwrap().unwrap();
                    assert_eq!(record["id"], "42");
                    record["title"] = json!("Ticket 42");
                    let body = json!({"ticket":ticket42(),"readAt":"2026-01-18T12:34:56+01:00",
                        "sections":[{"kind":"fields","data":{"rows":[["Statut","En attente"],["Description","Lecture fictive"]]}}]});
                    transfers::remember_closed(&mut doc, &record).unwrap();
                    let data = batch.advance(&mut queue, Ok(body), |_| Ok(())).unwrap();
                    reads += 1;
                    assert!(batch.next().unwrap().is_none());
                    events.push(json!({"name":PROGRESS,"data":data}));
                    queue.save(&mut registry, &settings).unwrap();
                    (batch.finish(&queue, work.revision, false).unwrap(), "")
                }
                Err(e) => (Value::Null, e),
            };
            let tickets = doc["tickets"]
                .as_array()
                .unwrap()
                .iter()
                .map(|row| select(row, &["key", "id", "url", "title", "notes"]))
                .collect::<Vec<_>>();
            assert_eq!(error, call["error"], "{} {count} {op}", case["mode"]);
            assert_eq!(response, call["result"], "{} {count} {op}", case["mode"]);
            assert_eq!(json!(queue), call["queue"], "{count} {op}");
            assert_eq!(json!(tickets), call["tickets"], "{count} {op}");
            assert_eq!(json!(events), call["events"], "{count} {op}");
            assert_eq!(call["reads"], reads);
            assert!(doc["openTicketKeys"].as_array().unwrap().is_empty());
        }
    }
    assert_eq!(count, 103);
}

#[test]
fn failed_cancelled_and_conflicting_statuses_survive_encrypted_reopen() {
    let root = std::env::temp_dir().join(format!("glpi-queue-{}", team::guid().unwrap()));
    std::fs::create_dir(&root).unwrap();
    let settings = json!({"portalUrl":SITE});
    let mut q = ReadingQueue {
        tickets: ["42", "43", "75"]
            .into_iter()
            .map(|id| Reference {
                id: id.into(),
                url: format!("{SITE}front/ticket.form.php?id={id}"),
            })
            .collect(),
        ..ReadingQueue::default()
    };
    let mut batch = q.plan(&settings).unwrap();
    let body = json!({"ticket":ticket42(),"readAt":"2026-01-18T12:34:56+01:00",
        "sections":[{"kind":"fields","data":{"rows":[["Statut","En attente"],["État","Nouveau"]]}}]});
    let mut invalid = q.plan(&settings).unwrap();
    let rejected = invalid
        .advance(
            &mut q,
            Ok(json!({"ticket":ticket42(),"sections":[],"readAt":"not a date"})),
            |_| panic!("unvalidated copy"),
        )
        .unwrap();
    assert_eq!(rejected["outcome"]["state"], "Échec");
    let p = batch.advance(&mut q, Ok(body), |_| Ok(())).unwrap();
    assert_eq!(
        p["outcome"]["observedStatus"],
        "Champs contradictoires ; vérifier GLPI"
    );
    assert_eq!(
        batch
            .advance(&mut q, Err("Fiche absente"), |_| unreachable!())
            .unwrap()["outcome"]["state"],
        "Échec"
    );
    assert_eq!(
        batch.interrupt(&mut q).unwrap()[0]["outcome"]["state"],
        "Non lu"
    );
    let summary = batch.finish(&q, 1, true).unwrap();
    assert_eq!(summary["attempted"], 2);
    assert_eq!(summary["interrupted"], true);
    let role = Role::Admin;
    let store = crate::workspace::Store::open(&root, SITE, role).unwrap();
    let before = store.private_records(role, fresh).unwrap();
    let mut registry = json!({"adapters":[],"receipts":[]});
    q.save(&mut registry, &settings).unwrap();
    store
        .commit_private(role, &before, fresh(), None, Some(registry.clone()), || {
            Ok(())
        })
        .unwrap();
    assert!(
        store
            .commit_private(role, &before, fresh(), None, Some(registry), || Ok(()))
            .is_err()
    );
    drop(store);
    let store = crate::workspace::Store::open(&root, SITE, role).unwrap();
    let after = store.private_records(role, fresh).unwrap();
    let q = ReadingQueue::load(&after.registry, &settings).unwrap();
    let retry = q.plan(&settings).unwrap();
    assert_eq!(retry.next().unwrap().unwrap()["id"], "43");
    assert_eq!(retry.remaining.len(), 2);
    drop(store);
    std::fs::remove_dir_all(&root).unwrap();
}
