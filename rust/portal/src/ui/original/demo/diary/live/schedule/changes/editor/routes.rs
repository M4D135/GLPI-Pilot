//! The session comes from disposable 6.4 stores. Reopen the encrypted Rust
//! register and the real agenda for each call. There is no UI or network.
use super::*;
use crate::ui::original::records_cache::{terrain_book::Scheduled, ticket_trace};

const HOME: &str = "https://calendar.invalid/glpi/";

fn fixture() -> (Value, Bench, LocalFileState) {
    let trace: Value = serde_json::from_str(
        include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/calendarroutes-session.json"
        ))
        .trim_start_matches('\u{feff}'),
    )
    .unwrap();
    let mut bench = Bench::at(HOME);
    assert_eq!(trace["home"], HOME);
    bench.zone = trace["zone"].as_str().unwrap().to_owned();
    bench.sites = ticket_trace::settings(&trace);
    bench.sites["cities"] = json!({"sites":trace["sites"],"cities":[]});
    bench.revision = trace["calls"][0]["revision"].as_u64().unwrap();
    let input = ticket_trace::source(&trace).unwrap();
    (trace, bench, input)
}

fn read(
    bench: &Bench,
    file: &LocalFileState,
    now: Instant,
    op: &str,
    a: &Value,
    role: Role,
) -> Local<Value> {
    slots::access(role)?;
    let store = bench.file.open();
    let roster = store.identity_roster(role)?;
    let personal = roster.calendar_personal().unwrap_or_default();
    let mut settings = bench.sites.clone();
    settings["dashboard"]["personalTechnician"] = json!(personal);
    let (book, mode) = store.agenda_snapshot(role)?;
    let mut plan = Plan::collect(&book, mode)?;
    plan.directory = store.calendar_directory(role, Some(file))?;
    resources::attach(&mut plan, &roster)?;
    let catalog = file.calendar_catalog(&settings)?;
    let mut scheduled = Scheduled::read(&bench.file.0, role, file, &settings, HOME, || Ok(()))?;
    scheduled.refresh(&store)?;
    assert!(
        scheduled
            .saved_tours()
            .iter()
            .all(|t| t["sourceKey"] == HOME.trim_end_matches('/'))
    );
    // SessionFixture's symbolic scope is not a storage key. Only the empty
    // older per-observation book needs the native 64-digit key.
    let key = crate::hash(file.calendar_scope().ok_or(INVALID)?);
    let tours = TourScope {
        book: store.tours(role, &key)?,
        scheduled,
        home: HOME.to_owned(),
        places: BTreeMap::new(),
    };
    let mut ctx = source(&plan, personal, bench.revision);
    ctx.zone = &bench.zone;
    ctx.settings = &settings;
    ctx.catalog = &catalog;
    ctx.tours = Some(&tours);
    ctx.loaded = true;
    ctx.now = now;
    match op {
        "tickets" => ticket_trace::with_calendar(file, &settings, role, bench.revision, a, || {
            ctx.booked_for(a)
        }),
        "suggest" => ctx.render("calendar.suggest", a, None),
        "resources" => Ok(Value::Array(ctx.resources(&Range::parse(
            a,
            now,
            false,
            &bench.zone,
        )?)?)),
        _ => unreachable!(),
    }
}

#[test]
fn calendar_routes_640_saved_and_completed_stops_privacy_booking_and_slot_conflicts() {
    let (trace, bench, file) = fixture();
    let now = trace["date"].as_str().unwrap().parse::<Instant>().unwrap();
    let path = bench.file.0.join("scheduled-tours-v1");
    let mut stage = None;
    let mut counts = (0, 0, 0, 0, 0);
    for (i, c) in trace["calls"].as_array().unwrap().iter().enumerate() {
        let n = c["stage"].as_u64().unwrap() as usize;
        if stage != Some(n) {
            let routes = trace["stages"][n].as_array().unwrap();
            Scheduled::fixture_routes(&bench.file.0, routes).unwrap();
            stage = Some(n);
        }
        let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
        let op = c["op"].as_str().unwrap();
        let bytes = std::fs::read(&path).unwrap();
        assert!(!String::from_utf8_lossy(&bytes).contains("foreign.invalid"));
        let before = serde_json::to_value(bench.file.open().calendar_cache().0).unwrap();
        assert_eq!(bench.revision, c["revision"], "before {i}");
        match op {
            "tickets" => counts.0 += 1,
            "suggest" => counts.1 += 1,
            _ => panic!(),
        }
        match read(&bench, &file, now, op, &c["input"], role) {
            Ok(reply) => {
                assert_eq!(c["error"], "", "case {i} {op}");
                assert!(!reply.to_string().contains("foreign.invalid"));
                compare(&format!("routes {i} {op}"), &reply, &c["answer"]);
                counts.3 += reply["suggestions"].as_array().map_or(0, Vec::len);
                counts.4 += reply["rejected"].as_array().map_or(0, Vec::len);
            }
            Err(error) => {
                assert!(c["answer"].is_null(), "case {i} {op}: {error}");
                assert_eq!(c["error"], error, "case {i} {op}");
                counts.2 += 1;
            }
        }
        let reopened = bench.file.open();
        let cache = reopened.calendar_cache().0;
        assert_eq!(serde_json::to_value(cache).unwrap(), before, "calendar {i}");
        assert_eq!(cache.pending.len(), c["pending"].as_u64().unwrap() as usize);
        assert_eq!(bench.revision, c["next"], "revision {i}");
        assert_eq!(std::fs::read(&path).unwrap(), bytes, "tour register {i}");
    }
    assert_eq!(counts, (17, 14, 4, 22, 147));
}

#[test]
fn calendar_routes_exclude_other_portals_locked_profiles_and_corrupt_registers() {
    let (trace, bench, file) = fixture();
    let now = trace["date"].as_str().unwrap().parse::<Instant>().unwrap();
    let stage = trace["stages"][1].as_array().unwrap();
    Scheduled::fixture_routes(&bench.file.0, stage).unwrap();
    let args = &trace["calls"][3]["input"];
    let result = read(&bench, &file, now, "resources", args, Role::Tech).unwrap();
    let people = result
        .as_array()
        .unwrap()
        .iter()
        .map(|r| r["key"].as_str().unwrap())
        .collect::<BTreeSet<_>>();
    assert_eq!(people, BTreeSet::from(["ADA", "BEN", "CAM"]));
    for (home, role) in [
        (HOME, Role::User),
        ("https://calendar.invalid/other/", Role::Tech),
        ("https://foreign.invalid/glpi/", Role::Admin),
    ] {
        assert!(
            Scheduled::read(&bench.file.0, role, &file, &bench.sites, home, || Ok(())).is_err()
        );
    }
    let local=ticket_trace::source(&json!({"source":"file","columns":trace["columns"],"headers":trace["headers"],"rows":trace["rows"]})).unwrap();
    assert!(
        Scheduled::read(
            &bench.file.0,
            Role::Tech,
            &local,
            &bench.sites,
            HOME,
            || Ok(())
        )
        .is_err()
    );
    let path = bench.file.0.join("scheduled-tours-v1");
    let before = std::fs::read(&path).unwrap();
    let checks = std::cell::Cell::new(0);
    assert!(
        Scheduled::read(&bench.file.0, Role::Tech, &file, &bench.sites, HOME, || {
            checks.set(checks.get() + 1);
            if checks.get() == 1 {
                Ok(())
            } else {
                Err(INVALID)
            }
        })
        .is_err()
    );
    assert_eq!(checks.get(), 2);
    // Duplicate tour ids cannot replace the last valid journal.
    assert!(
        Scheduled::fixture_routes(&bench.file.0, &[stage[0].clone(), stage[0].clone()]).is_err()
    );
    assert_eq!(std::fs::read(&path).unwrap(), before);
    std::fs::write(&path, b"broken-test-register").unwrap();
    assert!(read(&bench, &file, now, "tickets", args, Role::Tech).is_err());
    assert!(
        read(
            &bench,
            &file,
            now,
            "suggest",
            &trace["calls"][17]["input"],
            Role::Tech
        )
        .is_err()
    );
    assert_eq!(std::fs::read(path).unwrap(), b"broken-test-register");
}

#[test]
fn calendar_routes_midnight_utc_exclusive_end_and_two_overlapping_tours() {
    let (trace, bench, file) = fixture();
    let now = trace["date"].as_str().unwrap().parse::<Instant>().unwrap();
    let mut routes = trace["stages"][1].as_array().unwrap().clone();
    // In January, local 00:15 belongs to the previous day in UTC. This
    // scheduled visit is in addition to the one already crossing midnight.
    let stop = &mut routes[5];
    stop["sourceKey"] = json!(HOME.trim_end_matches('/'));
    stop["date"] = json!("2021-01-05");
    stop["startTime"] = json!("00:15");
    stop["technicianKey"] = json!("BEN");
    stop["stops"][0]["durationMinutes"] = json!(45);
    Scheduled::fixture_routes(&bench.file.0, &routes).unwrap();
    let pending = |day: &str, end: &str, tz: &str| {
        let args = json!({"from":day,"to":end,"timeZoneId":tz,"unplanned":true});
        let out = read(&bench, &file, now, "tickets", &args, Role::Tech).unwrap();
        out["rows"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v["id"].as_str().unwrap().to_owned())
            .collect::<Vec<_>>()
    };
    assert_eq!(
        pending("2021-01-04", "2021-01-05", "UTC"),
        ["41", "42", "45"]
    );
    assert_eq!(
        pending("2021-01-05", "2021-01-06", "UTC"),
        ["45", "46", "47"]
    );
    assert_eq!(pending("2021-01-05", "2021-01-06", "Europe/Paris"), ["45"]);
    routes[5]["startTime"] = json!("10:15");
    Scheduled::fixture_routes(&bench.file.0, &routes).unwrap();
    let rejected = read(
        &bench,
        &file,
        now,
        "suggest",
        &trace["calls"][17]["input"],
        Role::Tech,
    )
    .unwrap();
    assert_eq!(
        rejected["rejected"][0]["constraints"],
        json!([{"kind":"overlap","count":2}])
    );
    assert_eq!(
        rejected["rejected"][0]["reasons"].as_array().unwrap().len(),
        1
    );
}
