use super::*;
use glpi_pilot::permissions::Role;
use serde_json::{Value, json};
const DAY: &str = "2026-10-26";
const TODAY: &str = "2026-10-28";
fn example() -> (Run, Atlas, Value) {
    let d: Value = serde_json::from_str(include_str!("../../../../parity/tours.json")).unwrap();
    let headers: Vec<String> = serde_json::from_value(d["Headers"].clone()).unwrap();
    let rows: Vec<Vec<String>> = serde_json::from_value(d["Rows"].clone()).unwrap();
    let mut run = Run::default();
    run.titles_only();
    for _ in 0..2 {
        run.page(&headers, &rows, Some(4), false).unwrap();
    }
    let mut map = Atlas::default();
    for row in [
        "PAR;Paris;48.85;2.35",
        "LYO;Lyon;45.76;4.83",
        "NCE;Nice;43.7;7.26",
    ] {
        map.enter(row).unwrap();
    }
    (run, map, d)
}
fn tour(src: &Source<'_>) -> Tour {
    let mut t = src
        .create(&[101, 102, 103, 104, 102], "Essai", DAY, "Alice")
        .unwrap();
    t.begin = 540;
    t.end = 780;
    t.back = 10;
    t.stops[0].earliest = Some(580);
    t.stops[1].work = 35;
    t.stops[1].latest = Some(660);
    t.stops[2].date = "2026-10-27".into();
    t
}
#[test]
fn reference_631_schedule_delay_and_load() {
    let (run, a, d) = example();
    let src = Source::new(&run, &a).unwrap();
    let t = tour(&src);
    let groups = t
        .stops
        .iter()
        .map(|s| s.ids.iter().map(u64::to_string).collect::<Vec<_>>())
        .collect::<Vec<_>>();
    assert_eq!(json!(groups), d["groups"]);
    let offset = |d: &str| if d == DAY { 0 } else { 1440 };
    for row in d["plan"].as_array().unwrap() {
        let delay = row["delay"].as_u64().unwrap() as u32;
        let schedule = t.schedule(Some((0, delay)));
        let visits = schedule
            .visits
            .iter()
            .zip(&t.stops)
            .map(|(v, s)| {
                let m = offset(&s.date);
                [
                    v.arrival + m,
                    v.start + m,
                    v.finish + m,
                    v.start - v.arrival,
                    u32::from(v.late),
                ]
            })
            .collect::<Vec<_>>();
        let loads = schedule
            .loads
            .iter()
            .map(|((date, _), l)| {
                [
                    l.visits,
                    l.tickets,
                    l.work,
                    l.travel,
                    l.wait,
                    l.finish + offset(date),
                    u32::from(l.outside),
                ]
            })
            .collect::<Vec<_>>();
        assert_eq!(json!(visits), row["visits"], "delay {delay}");
        assert_eq!(json!(loads), row["loads"]);
    }
    for row in d["limits"].as_array().unwrap() {
        let n = row["m"].as_i64().unwrap() as u32;
        let mut s = t.stops[0].clone();
        s.work = n;
        assert_eq!(s.check().is_ok(), row["duration"]);
        let mut s = t.stops[0].clone();
        s.travel = n;
        assert_eq!(s.check().is_ok(), row["travel"]);
    }
}
#[test]
fn reference_631_moves_state_dates_copy_and_distribution() {
    let (run, a, d) = example();
    let src = Source::new(&run, &a).unwrap();
    let t = tour(&src);
    for row in d["moves"].as_array().unwrap() {
        let mut moved = t.clone();
        moved.stops[0].locked = row["locked"].as_bool().unwrap();
        let ok = moved
            .shift(
                row["index"].as_u64().unwrap() as usize,
                row["delta"].as_i64().unwrap() as i32,
            )
            .is_ok();
        assert_eq!(ok, row["ok"]);
        if ok {
            assert_eq!(
                json!(
                    moved
                        .stops
                        .iter()
                        .map(|s| s.ids[0].to_string())
                        .collect::<Vec<_>>()
                ),
                row["order"]
            )
        }
    }
    let mut distributed = t.clone();
    distributed.allocate("Alice,Bob").unwrap();
    assert_eq!(
        json!(
            distributed
                .stops
                .iter()
                .map(|s| &s.tech)
                .collect::<Vec<_>>()
        ),
        d["distributed"]
    );
    let mut ready = t.clone();
    ready.transition(&src, State::Ready, "Test", TODAY).unwrap();
    let mut done = ready.clone();
    done.transition(&src, State::Done, "Test", TODAY).unwrap();
    let check = |x: &Tour, to, why, now| x.clone().transition(&src, to, why, now).is_ok();
    assert_eq!(
        json!([
            check(&t, State::Done, "Test", TODAY),
            check(&t, State::Ready, "", TODAY),
            check(&t, State::Ready, "Test", TODAY),
            check(&ready, State::Ready, "Test", TODAY),
            check(&ready, State::Done, "Test", TODAY),
            check(&done, State::Ready, "Test", TODAY),
            check(&done, State::Draft, "Test", TODAY),
            check(&ready, State::Done, "Test", "2026-10-24")
        ]),
        d["states"]
    );
    let copy = done.duplicate("Copie").unwrap();
    assert_eq!(copy.history.len(), d["copy"]["history"]);
    assert_eq!(copy.id != t.id, d["copy"]["newId"]);
    assert_eq!(copy.state == State::Draft, d["copy"]["State"] == "draft");
    let days = [DAY, "2026-10-27", TODAY].map(|day| {
        t.stops
            .iter()
            .filter(|s| s.date == day)
            .flat_map(|s| s.ids.iter().map(u64::to_string))
            .collect::<Vec<_>>()
    });
    assert_eq!(json!(days), d["dates"]);
}
#[test]
fn ambiguous_absent_or_moved_is_not_a_valid_departure() {
    let (mut run, mut a, _) = example();
    let t = tour(&Source::new(&run, &a).unwrap());
    run.locations[0] = "Nice".into();
    let src = Source::new(&run, &a).unwrap();
    assert_eq!(src.changes(&t), [(101, "Lieu modifié")]);
    assert!(src.csv(&t).is_err());
    let mut locked = t.clone();
    locked.stops[0].locked = true;
    assert!(src.rebuild(&locked, false, false).is_err());
    let fresh = src.rebuild(&t, false, false).unwrap();
    assert!(src.changes(&fresh).is_empty());
    assert_eq!(fresh.stops.iter().map(|s| s.ids.len()).sum::<usize>(), 4);
    run.entries.pop();
    let src = Source::new(&run, &a).unwrap();
    assert!(src.changes(&t).contains(&(104, "Absent du relevé")));
    assert!(src.rebuild(&t, false, false).is_err());
    assert_eq!(src.rebuild(&t, false, true).unwrap().baseline.len(), 3);
    a.enter("A;Nice;1;2").unwrap();
    let src = Source::new(&run, &a).unwrap();
    assert!(src.ticket(101).is_err());
}
#[test]
fn capacity_limits_locks_and_unchanged_simulation() {
    let (r, a, _) = example();
    let mut t = tour(&Source::new(&r, &a).unwrap());
    t.stops[1].latest = None;
    t.stops[0].earliest = None;
    t.end = 600;
    t.back = 0;
    assert!(t.spread(DAY, 2, "Alice").is_err());
    let planned = t.spread("2026-03-28", 3, "Alice").unwrap();
    assert!(planned.schedule(None).fits());
    assert_eq!(planned.stops[2].date, "2026-03-30");
    t.stops[0].locked = true;
    assert!(t.spread("2026-03-28", 3, "Alice").is_err());
    t.stops[0].work = 480;
    assert!(t.spread(DAY, 31, "Alice,Bob").is_err());
    assert!(minutes("24:00").is_err());
    assert!(day("2101-01-01").is_err());
}
#[test]
fn persisted_tours_are_scoped_and_locked_export_never_truncates() {
    use crate::workspace::Store;
    use std::{fs, os::windows::fs::OpenOptionsExt};
    let (r, a, _) = example();
    let src = Source::new(&r, &a).unwrap();
    let mut t = tour(&src);
    t.name = "=1+1".into();
    let bytes = src.csv(&t).unwrap();
    assert!(bytes.starts_with(b"\xef\xbb\xbf"));
    assert!(std::str::from_utf8(&bytes).unwrap().contains("\"'=1+1\""));
    let root = std::env::temp_dir().join(format!("Tournées Équipe {}", team::guid().unwrap()));
    let k = "a".repeat(64);
    let site = "https://terrain.example.invalid/glpi";
    let store = Store::open(&root, site, Role::Tech).unwrap();
    assert!(store.tours(Role::User, &k).is_err());
    let before = store.tours(Role::Tech, &k).unwrap();
    let mut next = before.clone();
    next.keep(&t).unwrap();
    assert!(store.save_tours(Role::User, &before, next.clone()).is_err());
    store.save_tours(Role::Tech, &before, next).unwrap();
    assert!(
        store
            .save_tours(Role::Tech, &before, before.clone())
            .is_err()
    );
    drop(store);
    let store = Store::open(&root, site, Role::Tech).unwrap();
    assert_eq!(store.tours(Role::Tech, &k).unwrap().saved, [t]);
    assert!(
        store
            .tours(Role::Tech, &"b".repeat(64))
            .unwrap()
            .saved
            .is_empty()
    );
    let file = root.join("tournée équipe.csv");
    team::write(&file, b"original", false).unwrap();
    let held = fs::OpenOptions::new()
        .read(true)
        .share_mode(0)
        .open(&file)
        .unwrap();
    assert!(team::write(&file, &bytes, false).is_err());
    drop(held);
    assert_eq!(fs::read(&file).unwrap(), b"original");
    drop(store);
    fs::remove_dir_all(root).unwrap()
}

#[test]
fn reference_631_calendar_and_inert_briefing() {
    let (r, a, d) = example();
    let src = Source::new(&r, &a).unwrap();
    let mut t = src
        .create(
            &[101],
            &format!("<script>test</script>,{}", "é".repeat(90)),
            DAY,
            "Alice",
        )
        .unwrap();
    t.stops[0].travel = 0;
    for row in d["windows"].as_array().unwrap() {
        t.begin = minutes(row["start"].as_str().unwrap()).unwrap();
        t.stops[0].date = row["date"].as_str().unwrap().into();
        let exported = t.calendar(&src, "Europe/Paris");
        assert_eq!(exported.is_ok(), row["ok"]);
        if let Ok(bytes) = exported {
            let text = String::from_utf8(bytes).unwrap();
            assert!(text.split("\r\n").all(|line| line.len() <= 75));
            assert!(text.contains("\\,") && text.contains("\r\n "));
            let times = text
                .lines()
                .filter(|l| l.starts_with("DTSTART:") || l.starts_with("DTEND:"))
                .collect::<Vec<_>>();
            assert_eq!(json!(times), row["times"]);
        }
    }
    assert!(t.calendar(&src, "Europe/Inconnue").is_err());
    let html = String::from_utf8(crate::ical::printable(&t.name, "<img src=x>").unwrap()).unwrap();
    assert!(
        !html.contains("<script>") && !html.contains("<img ") && html.contains("&lt;script&gt;")
    );
}
#[test]
fn lifecycle_and_projection_reject_changed_context() {
    let (run, a, _) = example();
    let mut book = Book::new("x");
    let mut desk = Desk::default();
    let action = |desk: &mut Desk, book: &mut Book, n, input: &str| {
        desk.command(&run, &a, book, n, input, TODAY)
    };
    action(&mut desk, &mut book, 5, "Équipe;2026-10-26;Alice;Paris").unwrap();
    let draft = desk.current().unwrap().clone();
    assert_eq!(draft.baseline.len(), 2);
    assert!(action(&mut desk, &mut book, 9, "1;Alice;2026-10-26;0;0;;;non").is_err());
    assert_eq!(desk.current().unwrap(), &draft);
    book.revision = 1;
    assert!(action(&mut desk, &mut book, 19, "").is_err());
    assert!(book.saved.is_empty());
    book.revision = 0;
    action(&mut desk, &mut book, 19, "").unwrap();
    action(&mut desk, &mut book, 34, "a.html").unwrap();
    assert!(
        action(&mut desk, &mut book, 35, "")
            .unwrap()
            .report
            .contains("identique")
    );
    action(&mut desk, &mut book, 7, "Autre;10:00;14:00;0").unwrap();
    assert!(
        action(&mut desk, &mut book, 35, "")
            .unwrap()
            .report
            .contains("modifié")
    );
    assert!(action(&mut desk, &mut book, 21, &draft.id).is_err());
    action(&mut desk, &mut book, 26, "tous").unwrap();
    action(&mut desk, &mut book, 27, "1;1").unwrap();
    action(&mut desk, &mut book, 28, "").unwrap();
    assert_eq!(book.order.len(), 3);
    let mut other = a.clone();
    other.places[0].name = "Nouveau".into();
    assert!(
        desk.command(&run, &other, &mut book, 29, "a.csv", TODAY)
            .is_err()
    );
}

#[test]
fn agenda_checks_travel_turnaround_and_ambiguous_identity() {
    let (run, a, _) = example();
    let mut t = tour(&Source::new(&run, &a).unwrap());
    t.stops.truncate(1);
    t.baseline.retain(|id, _| t.stops[0].ids.contains(id));
    t.stops[0].work = 30;
    t.stops[0].travel = 20;
    let desk = Desk {
        draft: Some(t),
        ..Default::default()
    };
    let mut cache = crate::team::Cache::default();
    let report = |c: &crate::team::Cache| desk.check_agenda(&run, &a, c, "UTC").unwrap();
    assert!(report(&cache).contains("inconnue"));
    for row in [
        "Avant\n2026-10-26T08:30;2026-10-26T09:00;UTC;Alice",
        "Aller\n2026-10-26T09:05;2026-10-26T09:10;UTC;Alice",
        "Retour\n2026-10-26T10:15;2026-10-26T10:20;UTC;Alice",
        "Après\n2026-10-26T10:20;2026-10-26T10:35;UTC;Alice",
    ] {
        cache.meeting(16, row).unwrap()
    }
    let result = report(&cache);
    assert!(
        result.contains("2 alerte(s)")
            && result.contains("Aller")
            && result.contains("Retour")
            && !result.contains("Après")
            && !result.contains("Avant"),
        "{result}"
    );
    cache
        .meeting(16, "Autre\n2026-10-26T09:00;2026-10-26T09:10;UTC;ALICE")
        .unwrap();
    assert!(report(&cache).contains("ambiguë"));
}

#[test]
fn shared_tour_roundtrip_and_reconciliation() {
    let (run, a, _) = example();
    let mut t = tour(&Source::new(&run, &a).unwrap());
    t.id = "1234567890abcdef1234567890abcdef".to_string();
    let k = "a".repeat(64);
    let mut b = Book::new(&k);
    let site = "https://fixture.example/glpi/";
    let input = format!("{};Europe/Paris", t.id);
    let build = |b: &Book, key: &str, v: &str| b.contribution(key, site, &run, &a, v);
    assert!(build(&b, &k, &input).is_err());
    b.keep(&t).unwrap();
    assert!(build(&b, &"b".repeat(64), &input).is_err());
    assert!(build(&b, &k, &t.id).is_err());
    let change = build(&b, &k, &input).unwrap();
    let before = change.item.tour_summary().unwrap();
    let wire = serde_json::to_value(&change.item).unwrap();
    let reference: Value =
        serde_json::from_str(include_str!("../../../../parity/shared-tour.json")).unwrap();
    let t = &wire["payload"]["tour"];
    let rows = reference["stops"].as_array().unwrap();
    assert_eq!(rows.len(), t["stops"].as_array().unwrap().len());
    assert_eq!(reference["Installation"], wire["payload"]["installation"]);
    assert_eq!(reference["tickets"], t["tickets"].as_array().unwrap().len());
    for key in [
        "name",
        "date",
        "startTime",
        "endTime",
        "timeZoneId",
        "returnMinutes",
        "state",
    ] {
        assert_eq!(
            reference[format!("{}{}", key[..1].to_uppercase(), &key[1..])],
            t[key]
        )
    }
    for (i, row) in rows.iter().enumerate() {
        for key in [
            "date",
            "ticketIds",
            "technicianKey",
            "travelMinutes",
            "durationMinutes",
            "earliest",
            "latest",
        ] {
            assert_eq!(
                row[format!("{}{}", key[..1].to_uppercase(), &key[1..])],
                t["stops"][i][key]
            )
        }
    }
    assert_eq!(reference["foreign"], true);
    assert_eq!(reference["duplicate"], true);
    let mut invalid = wire["payload"].clone();
    invalid["installation"] = json!("https://other.invalid");
    assert!(share::summary(&invalid).is_err());
    invalid = wire["payload"].clone();
    invalid["tour"]["stops"][0]["ticketIds"] = json!(["101", "101"]);
    assert!(share::summary(&invalid).is_err());
    assert!(!before.contains("48.85"));
    assert!(before.contains("101") && before.contains("ALICE"));
    if let Some(path) = std::env::var_os("GLPI_TEST_TOUR_OUT") {
        let f = std::fs::File::create_new(path).unwrap();
        serde_json::to_writer(f, &wire["payload"]).unwrap();
    }
    let dir = std::env::temp_dir().join(format!("glpi-tour-{}", team::guid().unwrap()));
    let registry = dir.join("common");
    team::make_local(&registry).unwrap();
    let admin = || Role::Admin;
    let tech = || Role::Tech;
    let mut one = crate::workspace::Store::open(&dir.join("one"), site, admin()).unwrap();
    one.attach(&registry, true, admin).unwrap();
    let mut two = crate::workspace::Store::open(&dir.join("two"), site, tech()).unwrap();
    two.attach(&registry, false, tech).unwrap();
    let id = change.item.id.clone();
    one.cache().unwrap().stage(change).unwrap();
    one.save(tech(), false).unwrap();
    assert!(one.sync(true, || Role::User).is_err());
    one.sync(true, tech).unwrap();
    two.sync(false, tech).unwrap();
    assert_eq!(
        two.cache().unwrap().items[&id].tour_summary().unwrap(),
        before
    );
    drop((one, two));
    std::fs::remove_dir_all(dir).unwrap();
    b.saved[0].baseline.get_mut(&101).unwrap().stamp = "9".repeat(64);
    assert!(build(&b, &k, &input).is_err());
}
