use super::*;

const HOME: &str = "https://jobs.invalid/glpi/";
struct Scratch(std::path::PathBuf);
impl Scratch {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-ops-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        Self(dir)
    }
    fn open(&self) -> Log {
        Log::open(&self.0, HOME, Role::Tech).unwrap()
    }
}
impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn source_key(id: &str) -> Source {
    let url = format!("{HOME}front/ticket.php?search=not-recorded#page");
    Source::checked(HOME,&json!({"portalUrl":url,"activeSourceId":id,"sources":[{"name":"Source A","id":id,"url":url}]})).unwrap()
}

#[test]
fn jobsdesk_640_compares_snapshots_health_logs_and_recovers_only_after_release() {
    let data: Value =
        serde_json::from_str(include_str!("../../../../../parity/jobsdesk-session.json")).unwrap();
    let tmp = Scratch::new();
    let start = chrono::DateTime::parse_from_rfc3339(data["at"].as_str().unwrap())
        .unwrap()
        .timestamp();
    let mut trace = Trace::default();
    let source = source_key(data["sourceId"].as_str().unwrap());
    let mut log = tmp.open();
    let mut applied = 0;
    let mut listed = 0;
    for step in data["calls"].as_array().unwrap() {
        while applied < step["applied"].as_u64().unwrap() as usize {
            let change = &data["changes"][applied];
            let state = match change["state"].as_str().unwrap() {
                "En cours" => State::Running,
                "Terminé" => State::Collected,
                "À vérifier" => State::Review,
                "Annulé" => State::Cancelled,
                "Échec" => State::Timeout,
                _ => panic!("unexpected collection transition"),
            };
            let id = format!("{:032x}", change["number"].as_u64().unwrap());
            let at = start + change["minute"].as_i64().unwrap() * 60;
            log.start_at(&source, id, at).unwrap();
            if let Some(seconds) = change["seconds"].as_i64() {
                let count = change["detail"]
                    .as_str()
                    .unwrap()
                    .strip_suffix(" titres")
                    .map(|s| s.parse::<usize>().unwrap());
                log.finish_at(&source, state, count, at + seconds).unwrap();
            }
            trace.record(HOME, state);
            applied += 1;
        }
        if step["role"] == "user" || step["op"] == "operations.cancel" {
            continue;
        }
        let result = if step["op"] == "operations.acknowledge" {
            log.acknowledge(step["input"]["id"].as_str().unwrap())
                .unwrap();
            json!({"saved":true})
        } else {
            listed += 1;
            log.snapshot(&trace)
        };
        assert_eq!(result, step["result"], "step after {applied} changes");
    }
    assert_eq!((listed, applied), (5, 6));
    let live = log.snapshot(&trace);
    assert_eq!(live["entries"][0]["code"], "RUNNING");
    assert!(Log::open(&tmp.0, HOME, Role::Admin).is_err());
    let raw = std::fs::read(&log.path).unwrap();
    assert!(!String::from_utf8_lossy(&raw).contains("Source A"));
    drop(log);
    let next = tmp.open().snapshot(&Trace::default());
    for name in ["id", "state", "code", "detail"] {
        assert_eq!(next["entries"][0][name], data["interruption"][name]);
    }
    assert_eq!(next["health"], live["health"]);
    assert_eq!(next["log"], json!([]));
    assert_eq!(next["entries"][3]["acknowledged"], true);
    assert!(!next.to_string().contains("not-recorded"));
    assert_eq!(tmp.open().snapshot(&Trace::default()), next);
    let mut trace = Trace::default();
    for i in 0..500 {
        trace.push(HOME, format!("Message {i}"));
    }
    trace.push(HOME, "Fin de la file".into());
    let lines = trace.lines(HOME);
    assert_eq!(
        json!({"count":lines.len(),"first":lines.first(),"last":lines.last()}),
        data["limit"]
    );
}

#[test]
fn jobsdesk_no_foreign_trace_or_source_data_and_bounded_health() {
    let tmp = Scratch::new();
    let other = "https://jobs.invalid/another/";
    assert!(Source::checked(HOME, &json!({"portalUrl":other})).is_err());
    let stale = Source::checked(
        HOME,
        &json!({"portalUrl":HOME,"activeSourceId":"old","sources":[
        {"id":"old","url":other,"name":"Other"}]}),
    )
    .unwrap();
    assert!(stale.id.is_empty());
    assert_eq!(stale.name, "Source courante");
    let mut traces = Trace::default();
    traces.record(HOME, State::Running);
    let mut log = tmp.open();
    for n in 0..105 {
        log.book
            .record(&source_key(&n.to_string()), State::Collected, 20);
    }
    assert_eq!(log.book.health.len(), 100);
    assert_eq!(log.book.health[0].id, "5");
    let source = source_key("104");
    for t in 0..1010 {
        log.book.record(&source, State::Review, t + 30);
    }
    log.book.record(&source, State::Cancelled, 1055);
    assert_eq!(log.book.health[99].failures, 999);
    assert_eq!(log.book.health[99].success, Some(20));
    assert_eq!(log.book.health[99].attempt, 1039);
    log.book.record(&source, State::Collected, 1060);
    assert_eq!(log.book.health[99].failures, 0);
    assert!(log.book.valid_health());
    log.book.health[0].id = "104".into();
    assert!(!log.book.valid_health());
    assert!(Log::open(&tmp.0, other, Role::User).is_err());
    assert_eq!(
        Log::open(&tmp.0, other, Role::Tech)
            .unwrap()
            .snapshot(&traces),
        json!({"entries":[],"log":[],"health":[]})
    );
}

#[test]
fn jobsdesk_legacy_encrypted_journal_can_be_read_without_adding_invented_metadata() {
    let tmp = Scratch::new();
    let log = tmp.open().start().unwrap();
    let encoded = serde_json::to_value(&log.book).unwrap();
    assert!(encoded.get("health").is_none());
    assert!(encoded["rows"][0].get("portal").is_none());
    log.finish(State::Collected, Some(4)).unwrap();
    let reopened = tmp.open();
    let value = reopened.snapshot(&Trace::default());
    assert_eq!(value["entries"][0]["source"], "Collecte locale");
    assert_eq!(value["entries"][0]["detail"], "4 titres");
    assert_eq!(value["health"], json!([]));
}
