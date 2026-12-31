//! Real ticket source, sealed preference book, appointment journal and
//! availability inputs. The fixture never instantiates a window or shell icon.
use super::*;
use crate::ui::original::records_cache::{technicians, ticket_trace};

fn data() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../../../../parity/calendaradvice-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

fn run(
    bench: &mut Bench,
    input: &LocalFileState,
    now: Instant,
    operation: &str,
    a: &Value,
    role: Role,
) -> Local<Value> {
    bench.notices.clear();
    slots::access(role)?;
    if !matches!(operation, "suggest" | "tickets" | "reminders.check") {
        return bench.call(operation, a, role);
    }
    let store = bench.file.open();
    let roster = store.identity_roster(role)?;
    let personal = roster.calendar_personal().unwrap_or_default();
    let mut settings = bench.sites.clone();
    settings["dashboard"]["personalTechnician"] = json!(personal);
    let (book, mode) = store.agenda_snapshot(role)?;
    let reminders_only = operation == "reminders.check";
    let mut plan = Plan::read(&book, mode, reminders_only)?;
    let catalog = if reminders_only {
        Vec::new()
    } else {
        plan.directory = store.calendar_directory(role, Some(input))?;
        resources::attach(&mut plan, &roster)?;
        input.calendar_catalog(&settings)?
    };
    let mut ctx = source(&plan, personal, bench.revision);
    ctx.zone = &bench.zone;
    ctx.settings = &settings;
    ctx.catalog = &catalog;
    ctx.loaded = true;
    ctx.now = now;
    match operation {
        "suggest" => ctx.render("calendar.suggest", a, None),
        "tickets" => ticket_trace::with_calendar(input, &settings, role, bench.revision, a, || {
            ctx.booked_for(a)
        }),
        "reminders.check" => {
            assert_ne!(a["notify"], true);
            let out = ctx.reminders(a)?;
            bench.notices.push(
                json!({"name":"calendar.reminders.due","data":reminders::reminder_event(&out)?}),
            );
            Ok(out)
        }
        _ => unreachable!(),
    }
}

#[test]
fn calendar_editor_640_advice_reopened_filters_rooms_reminders_and_inactive_choices() {
    const HOME: &str = "https://calendar.invalid/glpi/";
    let trace = data();
    assert_eq!(trace["home"], HOME);
    let calls = trace["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 39);
    let mut bench = Bench::at(HOME);
    let input = ticket_trace::source(&trace).unwrap();
    bench.zone = trace["zone"].as_str().unwrap().to_owned();
    bench.sites = ticket_trace::settings(&trace);
    bench.sites["cities"] = json!({"sites":trace["sites"],"cities":[]});
    bench.revision = calls[0]["revision"].as_u64().unwrap();
    coverage::seed(&bench.file, &trace);
    let prefs = bench
        .file
        .open()
        .dispatch(Role::Tech, &technicians::key())
        .unwrap();
    let now = trace["date"].as_str().unwrap().parse::<Instant>().unwrap();
    let mut replacements = 0;
    for (i, c) in calls.iter().enumerate() {
        if i == 1 {
            let store = bench.file.open();
            let visits = trace["documents"]
                .as_array()
                .unwrap()
                .iter()
                .map(|d| {
                    (
                        0,
                        team::Item::private_visit(d, "Technicien", false, None).unwrap(),
                    )
                })
                .collect();
            store
                .commit_shared_agenda(Role::Tech, visits, || Ok(()))
                .unwrap();
        }
        let role = match c["role"].as_str().unwrap() {
            "tech" => Role::Tech,
            "admin" => Role::Admin,
            "user" => Role::User,
            _ => panic!(),
        };
        let op = c["op"].as_str().unwrap();
        let a = &c["input"];
        assert_eq!(bench.revision, c["revision"], "before {i}");
        let before = serde_json::to_value(bench.file.open().calendar_cache().0).unwrap();
        match run(&mut bench, &input, now, op, a, role) {
            Ok(reply) => {
                assert_eq!(c["error"], "", "case {i} {op}");
                assert!(!reply.to_string().contains("PRIVE-ESSAI"));
                compare(&format!("calendar {i} {op}"), &reply, &c["answer"]);
                replacements += reply["rejected"]
                    .as_array()
                    .into_iter()
                    .flatten()
                    .filter(|v| !v["alternative"].is_null())
                    .count();
            }
            Err(error) => {
                assert!(c["answer"].is_null(), "case {i} {op} {error}");
                if error == slots::ROOMS_TYPE {
                    assert_eq!(op, "suggest");
                    assert_eq!(a["compatibleRooms"], false);
                    // Match JsonException at the root, never its OS-localized wording.
                    assert_eq!(c["error"], "JsonException:$");
                } else {
                    assert_eq!(error, c["error"], "case {i} {op}");
                }
            }
        }
        let store = bench.file.open();
        let cache = store.calendar_cache().0;
        let after = serde_json::to_value(cache).unwrap();
        assert!(!after.to_string().contains("PRIVE-ESSAI"));
        if matches!(op, "tickets" | "suggest" | "reminders.check") || c["error"] != "" {
            assert_eq!(before, after, "unexpected edit {i}");
        }
        assert_eq!(
            cache.pending.len(),
            c["pending"].as_u64().unwrap() as usize,
            "pending {i}"
        );
        let roster = store.identity_roster(Role::Tech).unwrap();
        assert_eq!(
            roster.calendar_personal().unwrap_or_default(),
            c["personal"],
            "identity {i}"
        );
        assert!(
            roster.personal().is_err(),
            "an inactive resource cannot attest availability"
        );
        assert_eq!(bench.revision, c["next"], "revision {i}");
        compare(&format!("events {i}"), &json!(bench.notices), &c["events"]);
    }
    assert!(replacements > 0);
    assert!(
        prefs
            == bench
                .file
                .open()
                .dispatch(Role::Tech, &technicians::key())
                .unwrap()
    );
}

#[test]
fn calendar_editor_interrupted_choice_compensates_only_its_own_publication() {
    let bench = Bench::new();
    let role = Role::Tech;
    let store = bench.file.open();
    let mut roster = store.identity_roster(role).unwrap();
    let path = store.clash_storage_path();
    let read = || team::read(&path, 16 * 1024 * 1024);
    let original = read().unwrap();
    let reached = std::cell::Cell::new(false);
    let a = json!({"resource":{"key":"BEN","label":"Astreinte","active":false},"chooseAsMe":true,"expectedRevision":0});
    let edit = resources::Edit::parse(&a, "Europe/Paris").unwrap();
    let result = resources::save_shared(&store, role, &mut roster, edit, "Technicien", || {
        if read()? != original {
            reached.set(true);
            Err(PROFILE)
        } else {
            Ok(())
        }
    });
    assert!(reached.get());
    assert_eq!(result, Err(PROFILE));
    assert!(read().unwrap() == original);
    drop(store);
    let store = bench.file.open();
    assert!(store.calendar_cache().0.pending.is_empty());
    assert!(
        store
            .identity_roster(role)
            .unwrap()
            .calendar_personal()
            .is_err()
    );
}

#[test]
fn calendar_editor_private_inactive_choice_keeps_presence_unavailable() {
    let file = Fixture::new();
    let role = Role::Tech;
    let store = file.open();
    let mut roster = store.identity_roster(role).unwrap();
    let r = json!({"key":"BEN","label":"Renfort","active":false,"timeZoneId":"Europe/Paris","teamKeys":[],"workPeriods":[],"capacityDays":[]});
    roster.calendar_save(&r, Some(0), false).unwrap();
    store.save_identity(role, &roster).unwrap();
    store
        .choose_calendar_person(
            role,
            &mut roster,
            &json!({"key":"BEN"}),
            "Technicien",
            || Ok(()),
            (None, &Value::Null, "Europe/Paris"),
        )
        .unwrap();
    drop(store);
    let store = file.open();
    let roster = store.identity_roster(role).unwrap();
    assert_eq!(roster.calendar_personal(), Ok("BEN"));
    assert!(roster.personal().is_err());
    let date = NaiveDate::from_ymd_opt(2040, 1, 3).unwrap();
    assert!(
        roster
            .presence("BEN", date, chrono_tz::Europe::Paris)
            .is_err()
    );
    assert!(store.calendar_cache().0.pending.is_empty());
}
