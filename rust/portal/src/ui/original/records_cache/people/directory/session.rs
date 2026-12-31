//! Real, local store in a disposable installation. The same store is
//! reopened before and after each operation, including every refusal.
use super::*;
use crate::{
    library::sharing::Settings,
    ui::original::records_cache::{technicians, ticket_trace},
};

const HOME: &str = "https://equipe.invalid/glpi/";
const LOCAL: &str = "Europe/Paris";
const TECH: Role = Role::Tech;
const PRIVATE: &str = "PRIVE-ESSAI";
fn cases() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/identitybook-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

struct Fixture(std::path::PathBuf);
impl Fixture {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-identity-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        Self(dir)
    }
    fn open(&self) -> Store {
        Store::open(&self.0, HOME, TECH).unwrap()
    }
    fn seed(&self, c: &Value) -> Settings {
        let folder = self.0.join("peer");
        std::fs::create_dir(&folder).unwrap();
        let prefs = Settings::parse(&json!({"syncMode":"folder","sharedFolder":folder})).unwrap();
        let mut store = self.open();
        store.attach(&folder, true, || Role::Admin).unwrap();
        store.save(Role::Admin, true).unwrap();
        seed_planning(&store, c);
        let mut rows = vec![];
        for raw in c["resources"][0].as_array().unwrap() {
            rows.push((0, team::Item::calendar_resource(raw, "Essai", 0).unwrap()));
        }
        for (k, name) in [("ABSENT TEST", "Absent Test"), ("FIN TEST", "Fin Test")] {
            let doc = json!({"key":k,"label":name,"teamKeys":[],"timeZoneId":"UTC","active":true,"workPeriods":[],"capacityDays":[]});
            let mut item = team::Item::calendar_resource(&doc, "Essai", 0).unwrap();
            item.deleted = true;
            rows.push((0, item));
        }
        store.commit_shared_agenda(TECH, rows, || Ok(())).unwrap();
        prefs
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}

fn seed_planning(store: &Store, c: &Value) {
    let before = store.dispatch(TECH, &technicians::key()).unwrap();
    let mut next = before.clone();
    for row in c["seeds"].as_array().unwrap() {
        let mut raw = row["preference"].clone();
        raw["notes"] = json!(PRIVATE);
        raw["availabilityNote"] = json!(PRIVATE);
        next.set_workload_preference(row["key"].as_str().unwrap(), &raw)
            .unwrap();
    }
    store.save_dispatch(TECH, &before, next).unwrap();
    if c["source"] != true {
        return;
    }
    // Rust persists the effective technician on every stop. Compare the
    // inherited person and the explicitly assigned stop reported by 6.4.
    let keys = &c["tourKeys"];
    assert_eq!(*keys, json!(["TOUR EST", "TOUR SUD"]));
    let before = store.tours(TECH, &crate::hash(HOME)).unwrap();
    let mut raw = serde_json::to_value(&before).unwrap();
    let stop = |n: usize| {
        json!({"place":format!("Site {n}"),"ids":[41+n],"tech":keys[n],
        "date":"2026-03-26","travel":0,"work":45,"earliest":null,"latest":null,"locked":false})
    };
    raw["saved"] = json!([{"id":"ab".repeat(16),"name":"Tournée fictive","date":"2026-03-26","begin":540,
        "end":1020,"back":0,"state":"Draft","stops":[stop(0),stop(1)],"history":[],
        "baseline":{"41":{"status":1,"stamp":crate::hash("41")},"42":{"status":6,"stamp":crate::hash("42")}}}]);
    store
        .save_tours(TECH, &before, serde_json::from_value(raw).unwrap())
        .unwrap();
}

fn source(c: &Value) -> (Value, Option<LocalFileState>) {
    let input = json!({"source":if c["source"]==true{"browser"}else{"none"},
        "home":HOME,"headers":c["headers"],"rows":c["rows"],"fingerprint":crate::hash(HOME),
        "columns":{"id":"ID","title":"Titre","status":"Statut","assignee":"Technicien","group":"Groupe"}});
    (ticket_trace::settings(&input), ticket_trace::source(&input))
}
fn state(store: &Store) -> Value {
    let (book, mode) = store.calendar_cache();
    assert_eq!(mode, "folder");
    let mut out = BTreeMap::new();
    let mut removed = BTreeSet::new();
    for item in book
        .items
        .values()
        .filter(|v| !book.pending.contains_key(&v.id))
        .chain(book.pending.values().map(|p| &p.item))
    {
        assert_eq!(item.kind, "calendar-resource");
        let mut doc = serde_json::to_value(item).unwrap()["payload"].take();
        let id = doc["key"].as_str().unwrap().to_owned();
        if item.deleted {
            removed.insert(id);
            continue;
        }
        if doc["timeZoneId"] == LOCAL {
            doc["timeZoneId"] = json!("@local");
        }
        assert!(out.insert(id, doc).is_none());
    }
    assert_eq!(
        removed,
        BTreeSet::from(["FIN TEST".to_owned(), "ABSENT TEST".to_owned()])
    );
    Value::Array(out.into_values().collect())
}

#[test]
fn identity_book_640_planning_tours_inactive_deleted_restrictions_and_restart() {
    let data = cases();
    let mut count = 0;
    let mut errors = 0;
    for c in data["cases"].as_array().unwrap() {
        let bench = Fixture::new();
        let prefs = bench.seed(c);
        let (settings, file) = source(c);
        let initial = bench.open().dispatch(TECH, &technicians::key()).unwrap();
        assert_eq!(
            initial.workload_preference("PLAN NORD").unwrap()["notes"],
            PRIVATE
        );
        let mut revision = 0;
        for row in c["calls"].as_array().unwrap() {
            count += 1;
            let role = match row["role"].as_str().unwrap() {
                "tech" => TECH,
                "admin" => Role::Admin,
                "user" => Role::User,
                _ => panic!(),
            };
            let op = format!("identity.{}", row["command"].as_str().unwrap());
            let mut events = vec![];
            let store = bench.open();
            let before = serde_json::to_value(store.calendar_cache().0).unwrap();
            let mut roster = store.identity_roster(TECH).unwrap();
            let prev = roster.calendar_personal().ok().map(str::to_owned);
            assert_eq!(row["revision"], revision, "revision {count}");
            assert_eq!(
                state(&store),
                c["resources"][row["before"].as_u64().unwrap() as usize],
                "before {count}"
            );
            let dir = Directory {
                store: &store,
                role,
                settings: &settings,
                file: file.as_ref(),
                author: prefs.calendar_author(&store).unwrap(),
                local_zone: LOCAL,
                revision,
            };
            let mut calendar = None;
            let reply = dir.request(&mut roster, &op, &row["input"], &mut calendar, || Ok(()));
            assert_eq!(
                json!(calendar.as_slice()),
                row["calendar"],
                "calendar.changed {count}"
            );
            match reply {
                Ok(answer) => {
                    assert_eq!(row["error"], "", "{op} {count}");
                    assert_eq!(answer, row["answer"], "{op} {count}");
                    assert!(!answer.to_string().contains(PRIVATE));
                    if op != "identity.get" {
                        let changed = prev.as_deref() != roster.calendar_personal().ok();
                        revision += u64::from(changed);
                        events.extend_from_slice(identity_events(changed));
                    }
                }
                Err(error) => {
                    errors += 1;
                    assert!(row["answer"].is_null(), "{op} {count} {error}");
                    assert_eq!(error, row["error"], "{op} {count}");
                }
            }
            assert_eq!(json!(events), row["events"], "events {count}");
            assert_eq!(row["next"], revision, "revision after {count}");
            drop(store);
            let restored = bench.open();
            let roster = restored.identity_roster(TECH).unwrap();
            assert_eq!(
                row["personal"],
                roster.calendar_personal().unwrap_or_default(),
                "after {count}"
            );
            assert_eq!(
                state(&restored),
                c["resources"][row["after"].as_u64().unwrap() as usize],
                "after {count}"
            );
            let after = serde_json::to_value(restored.calendar_cache().0).unwrap();
            assert!(!after.to_string().contains(PRIVATE));
            if row["after"] == row["before"] {
                assert_eq!(before, after, "unexpected agenda edit {count}")
            }
            assert!(initial == restored.dispatch(TECH, &technicians::key()).unwrap());
        }
    }
    assert_eq!((count, errors), (86, 35));
}

#[test]
fn identity_book_private_create_ignores_page_fields_and_failure_keeps_old_selection() {
    let bench = Fixture::new();
    let mut settings = preferences::defaults();
    settings["dashboard"]["multiValueSeparators"] = json!("|/");
    {
        let store = bench.open();
        seed_planning(&store, &cases()["cases"][0]);
        let mut roster = store.identity_roster(TECH).unwrap();
        let dir = Directory {
            store: &store,
            role: TECH,
            settings: &settings,
            file: None,
            author: "",
            local_zone: "Romance Standard Time",
            revision: 9,
        };
        assert_eq!(
            dir.request(
                &mut roster,
                "identity.create",
                &json!({"revision":9,"label":"A/B"}),
                &mut None,
                || Ok(())
            ),
            Err(ONE)
        );
        assert_eq!(
            dir.request(
                &mut roster,
                "identity.create",
                &json!({"revision":9,"label":"😀".repeat(151)}),
                &mut None,
                || Ok(())
            ),
            Err("Champ texte invalide : label")
        );
        let args = json!({"revision":9,"label":"Renfort","resource":{"key":"PAUSE","active":false},
           "timeZoneId":"UTC","teamKeys":["forbidden"],"expectedRevision":30,"workPeriods":[{}]});
        let answer = dir
            .request(&mut roster, "identity.create", &args, &mut None, || Ok(()))
            .unwrap();
        assert_eq!(
            answer,
            json!({"key":"RENFORT","label":"Renfort","revision":10})
        );
    }
    {
        let store = bench.open();
        let mut roster = store.identity_roster(TECH).unwrap();
        assert_eq!(roster.calendar_personal(), Ok("RENFORT"));
        assert_eq!(
            roster.calendar_resources().unwrap(),
            vec![json!({"key":"RENFORT","label":"Renfort","active":true,
           "workPeriods":[],"capacityDays":[],"teamKeys":[],"timeZoneId":LOCAL,"revision":1})]
        );
        let dir = Directory {
            store: &store,
            role: TECH,
            settings: &settings,
            file: None,
            author: "",
            local_zone: LOCAL,
            revision: 10,
        };
        // Reject after preparation, before the protected file replacement.
        let guards = std::cell::Cell::new(0);
        let refused = dir.request(
            &mut roster,
            "identity.set",
            &json!({"revision":10,"key":"PLAN NORD"}),
            &mut None,
            || {
                guards.set(guards.get() + 1);
                if guards.get() >= 4 {
                    Err(PROFILE)
                } else {
                    Ok(())
                }
            },
        );
        assert_eq!(refused, Err(PROFILE));
    }
    let store = bench.open();
    let mut roster = store.identity_roster(TECH).unwrap();
    assert_eq!(roster.calendar_personal(), Ok("RENFORT"));
    assert_eq!(roster.calendar_resources().unwrap().len(), 1);
    let dir = Directory {
        store: &store,
        role: TECH,
        settings: &settings,
        file: None,
        author: "",
        local_zone: LOCAL,
        revision: 10,
    };
    let answer = dir
        .request(
            &mut roster,
            "identity.set",
            &json!({"revision":10,"key":"PLAN NORD"}),
            &mut None,
            || Ok(()),
        )
        .unwrap();
    assert_eq!(answer["revision"], 11);
    assert_eq!(
        roster.calendar_resources().unwrap()[0]["workPeriods"][0]["capacityMinutes"],
        120
    );
    assert!(store.calendar_cache().0.pending.is_empty());
    let other = Store::open(&bench.0, "https://other.invalid/glpi/", TECH).unwrap();
    assert!(
        other
            .identity_roster(TECH)
            .unwrap()
            .calendar_resources()
            .unwrap()
            .is_empty()
    );
    assert!(
        other
            .calendar_directory(TECH, None)
            .unwrap()
            .keys()
            .next()
            .is_none()
    );
}

#[test]
fn identity_book_tours_only_for_the_verified_observation_and_button_does_not_scan_it() {
    let data = cases();
    let c = &data["cases"][1];
    let bench = Fixture::new();
    let prefs = bench.seed(c);
    let (settings, file) = source(c);
    let mut file = file.unwrap();
    let store = bench.open();
    let mut roster = store.identity_roster(TECH).unwrap();
    let lookup = |roster: &mut Roster, file: &LocalFileState, only: bool| {
        let dir = Directory {
            store: &store,
            role: TECH,
            settings: &settings,
            file: Some(file),
            author: prefs.calendar_author(&store).unwrap(),
            local_zone: LOCAL,
            revision: 2,
        };
        dir.request(
            roster,
            "identity.get",
            &json!({"currentOnly":only,"search":"tour"}),
            &mut None,
            || Ok(()),
        )
    };
    assert_eq!(lookup(&mut roster, &file, false).unwrap()["total"], 2);
    file.fingerprint = Some(crate::hash("other"));
    assert_eq!(lookup(&mut roster, &file, false).unwrap()["total"], 0);
    file.fingerprint = Some(crate::hash(HOME));
    file.browser = Some("https://other.invalid/glpi/".into());
    assert!(lookup(&mut roster, &file, false).is_err());
    assert_eq!(lookup(&mut roster, &file, true).unwrap()["total"], 0);
    file.browser = None;
    assert_eq!(lookup(&mut roster, &file, false).unwrap()["total"], 0);
}
