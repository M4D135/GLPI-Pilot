use super::*;
struct Temp(std::path::PathBuf);
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn stable(v: &mut Value, aliases: &mut BTreeMap<String, String>, fixed: &BTreeSet<String>) {
    match v {
        Value::Object(map) => {
            for (k, v) in map {
                if let Some(text) = v.as_str() {
                    if matches!(
                        k.as_str(),
                        "updatedUtc" | "createdUtc" | "atUtc" | "recoveredAt" | "at" | "created"
                    ) {
                        chrono::DateTime::parse_from_rfc3339(text).unwrap();
                        *v = json!("<time>");
                    } else if team::identifier(text) && !fixed.contains(text) {
                        assert_ne!(text, "00000000000000000000000000000000");
                        let n = aliases.len() + 1;
                        *v = json!(
                            aliases
                                .entry(text.into())
                                .or_insert_with(|| format!("f{n:031}"))
                        );
                    }
                } else {
                    stable(v, aliases, fixed);
                }
            }
        }
        Value::Array(values) => {
            for v in values {
                if let Some(key) = v.as_str().filter(|s| s.starts_with("tour:")) {
                    let fields = key.split(':').collect::<Vec<_>>();
                    assert_eq!(fields.len(), 4);
                    assert_eq!(fields[2], "stop");
                    *v = json!(format!(
                        "tour:{}:stop:{}",
                        aliases[fields[1]], aliases[fields[3]]
                    ));
                } else {
                    stable(v, aliases, fixed);
                }
            }
        }
        _ => {}
    }
}
fn run(data: &Value) -> usize {
    run_with(data, None)
}
fn run_with(data: &Value, prefs: Option<&crate::harvest::dispatch::Book>) -> usize {
    let temp = Temp(std::env::temp_dir().join(format!("glpi-tours-{}", team::guid().unwrap())));
    let mut book = Book::default();
    let mut aliases = BTreeMap::<String, String>::new();
    let mut rev = 0;
    let mut previous = -1;
    let mut file = None;
    let cities = &data["cities"];
    let fixed = ["cities", "sites", "buildings"]
        .into_iter()
        .flat_map(|k| {
            rows(cities, k)
                .unwrap()
                .iter()
                .map(|r| s(r, "id").to_owned())
        })
        .collect();
    let mut errors = 0;
    let mut mismatches = Vec::new();
    for (i, c) in rows(data, "calls").unwrap().iter().enumerate() {
        let index = c["source"].as_i64().unwrap();
        let source = if index >= 0 {
            &data["sources"][index as usize]
        } else {
            &Value::Null
        };
        if index != previous {
            previous = index;
            rev += 1;
            let mut current = super::super::tests::source(source);
            current.loaded_at = s(source, "extractedAt").into();
            current.browser = overrides::canonical(s(source, "url"));
            current.fingerprint = current.browser.as_deref().map(crate::hash);
            file = Some(current);
        }
        assert_eq!(json!(rev), c["revision"], "before {i}");
        let role = match s(c, "role") {
            "user" => Role::User,
            "tech" => Role::Tech,
            "admin" => Role::Admin,
            _ => panic!(),
        };
        let ctx = Context {
            role,
            revision: rev,
            saved: cities,
            effective: cities,
            file: file.as_ref(),
            historical: false,
        };
        let mut args = c["input"].clone();
        for field in ["id", "stopId", "otherId"] {
            if let Some((id, _)) = aliases
                .iter()
                .find(|(_, label)| args[field] == label.as_str())
            {
                args[field] = json!(id);
            }
        }
        let source = overrides::source(
            &json!({"provenance":{"sourceKind":"browser","requestedUrl":source["url"]}}),
        );
        let op = format!("terrain.tours.{}", s(c, "name"));
        let tag = format!("{i} {op}");
        let result = (|| {
            let search =
                if role != Role::User && matches!(s(c, "name"), "list" | "createFromSearch") {
                    super::super::super::calendar_tickets::search_rows(
                        ctx.file,
                        &json!({"cities":cities,"portalUrl":source}),
                        &args,
                        rev,
                    )?
                } else {
                    None
                };
            let access = Access {
                root: Some(&temp.0),
                source: &source,
                search: search.as_ref(),
                prefs,
            };
            if matches!(s(c, "name"), "route" | "weather") {
                let value = book.provider(
                    &ctx,
                    access,
                    ("test", &op),
                    &args,
                    || Ok(()),
                    |_| panic!("missing coordinates must fail before network consent"),
                )?;
                return Ok(Reply {
                    value,
                    pending: None,
                    changed: None,
                    proposal: None,
                });
            }
            if matches!(s(c, "name"), "export" | "departure") {
                let dest = temp.0.join(format!("visites-{i}.{}", s(&args, "format")));
                let write = matches!(i, 19 | 21 | 27 | 29 | 32);
                let mut value = book.briefing(
                    &ctx,
                    access,
                    &op,
                    &args,
                    || Ok(()),
                    |ext, day| {
                        assert_eq!(day, "2026-03-26");
                        assert_eq!(ext, args["format"]);
                        Ok(write.then(|| dest.clone()))
                    },
                )?;
                if let Some(path) = value["path"].as_str() {
                    assert!(write);
                    assert_eq!(Path::new(path), dest);
                    let mut data = std::fs::read_to_string(&dest).unwrap();
                    if value["format"] == "ics" {
                        for (id, label) in &aliases {
                            data = data.replace(id, label);
                        }
                        let stamp = data
                            .lines()
                            .find_map(|s| s.strip_prefix("DTSTAMP:"))
                            .unwrap()
                            .to_string();
                        chrono::NaiveDateTime::parse_from_str(&stamp, "%Y%m%dT%H%M%SZ").unwrap();
                        data = data.replace(&format!("DTSTAMP:{stamp}"), "DTSTAMP:<time>");
                    }
                    value["exportText"] = json!(data);
                    value["path"] = json!(dest.file_name().unwrap().to_str().unwrap());
                } else {
                    assert!(!dest.exists())
                }
                return Ok(Reply {
                    value,
                    pending: None,
                    changed: None,
                    proposal: None,
                });
            }
            let mut reply = book.tour(&ctx, access, &op, &args, || Ok(()))?;
            if let Some(permit) = reply.permit(&args, |proposal| {
                demo::diary::live::schedule::proposal::compare_proposal(
                    proposal,
                    file.as_ref().unwrap(),
                    &json!({"cities":cities,"portalUrl":source}),
                    prefs,
                )
            })? {
                book.tour_checked(&ctx, access, &op, &args, || Ok(()), Some(permit))
            } else {
                Ok(reply)
            }
        })();
        match result {
            Ok(mut reply) => {
                assert_eq!(c["error"], "", "{tag}");
                reply
                    .review(|proposal| {
                        demo::diary::live::schedule::proposal::compare_proposal(
                            proposal,
                            file.as_ref().unwrap(),
                            &json!({"cities":cities,"portalUrl":source}),
                            prefs,
                        )
                    })
                    .unwrap();
                stable(&mut reply.value, &mut aliases, &fixed);
                super::super::decisions::differences(
                    &tag,
                    &reply.value,
                    &c["result"],
                    &mut mismatches,
                );
                assert_eq!(
                    reply.changed.is_some(),
                    matches!(s(c, "name"), "save" | "delete" | "transition")
                );
            }
            Err(err) => {
                assert_eq!(c["error"], err, "{tag}");
                errors += 1;
            }
        }
        assert_eq!(json!(rev), c["next"]);
        journal::transact(Some(&temp.0),&mut journal::Register::default(),||Ok(()),|db|{
      let mut saved=Value::Array(db.saved.iter().map(|t|{
        let h=header(t);
        json!({"id":t["id"],"name":t["name"],"date":t["date"],"state":t["state"],"tickets":h["tickets"],"stops":h["stops"]})
      }).collect());
      stable(&mut saved,&mut aliases,&fixed);
      assert_eq!(saved,c["register"],"{tag}");
      let mut cold=Session::default();
      db.restore(&mut cold)?;
      assert_eq!(cold.dirty,c["draftOnDisk"],"{tag}");
      if cold.dirty{
        assert!(cold.recovered.is_some());
        assert_eq!(cold.draft,book.tours.session.draft);
      }
      Ok(((),false))
    }).unwrap();
    }
    assert!(mismatches.is_empty(), "{}", mismatches.join("\n"));
    errors
}
#[test]
fn tour_journal_640_replays_63_calls_and_recovers_the_sealed_draft_after_each_action() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourjournal-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&data, "calls").unwrap().len(), 63);
    assert_eq!(run(&data), 31);
}
#[test]
fn tour_schedule_640_replays_37_visit_capacity_and_reconciliation_requests() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourschedule-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&data, "calls").unwrap().len(), 37);
    assert_eq!(run(&data), 17);
}

#[test]
fn tour_draft_lost_access_stale_writers_and_second_load_with_same_clock() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourjournal-session.json"
    ))
    .unwrap();
    let temp = Temp(std::env::temp_dir().join(format!("glpi-tours-{}", team::guid().unwrap())));
    let setup = || {
        let mut file = super::super::tests::source(&data["sources"][0]);
        file.loaded_at = s(&data["sources"][0], "extractedAt").into();
        file
    };
    let a = setup();
    let b = setup();
    let mut ctx = Context {
        role: Role::Tech,
        revision: 1,
        saved: &data["cities"],
        effective: &data["cities"],
        file: Some(&a),
        historical: false,
    };
    let key = "https://terrain.invalid/glpi";
    let access = || Access {
        root: Some(&temp.0),
        source: key,
        search: None,
        prefs: None,
    };
    let mut window = Book::default();
    let mut other = Book::default();
    let select = json!({"revision":1,"rows":[0,1]});
    let create = json!({"revision":1,"name":"Astreinte","date":"2026-03-26"});
    for book in [&mut window, &mut other] {
        book.tour(&ctx, access(), "terrain.tours.select", &select, || Ok(()))
            .unwrap();
    }
    let checks = std::cell::Cell::new(0);
    let err = window.tour(&ctx, access(), "terrain.tours.create", &create, || {
        checks.set(checks.get() + 1);
        if checks.get() == 4 {
            Err(PROFILE)
        } else {
            Ok(())
        }
    });
    assert_eq!(err.err(), Some(PROFILE));
    assert!(window.tours.session.draft.is_none());
    assert!(!temp.0.join("scheduled-tours-v1").exists());
    let initial = window
        .tour(&ctx, access(), "terrain.tours.create", &create, || Ok(()))
        .unwrap()
        .value;
    assert!(initial["dirty"] == true);
    let path = temp.0.join("scheduled-tours-v1");
    let original = std::fs::read(&path).unwrap();
    assert!(!original.windows(9).any(|s| s == b"Astreinte"));
    assert!(
        other
            .tour(&ctx, access(), "terrain.tours.create", &create, || Ok(()))
            .is_err()
    );
    assert_eq!(std::fs::read(&path).unwrap(), original);
    let mut restored = Book::default();
    let saved = restored
        .tour(&ctx, access(), "terrain.tours.state", &json!({}), || Ok(()))
        .unwrap()
        .value;
    assert_eq!(saved["draft"], initial["draft"]);
    assert!(saved["recoveredAt"].is_string());
    ctx.file = Some(&b);
    let current = window
        .tour(&ctx, access(), "terrain.tours.state", &json!({}), || Ok(()))
        .unwrap()
        .value;
    assert_eq!(current["selected"], 0);
    assert_eq!(current["draft"], initial["draft"]);
    let mut corrupt = original;
    corrupt[0] ^= 1;
    std::fs::write(&path, &corrupt).unwrap();
    assert!(
        window
            .tour(&ctx, access(), "terrain.tours.list", &json!({}), || Ok(()))
            .is_err()
    );
    assert_eq!(std::fs::read(&path).unwrap(), corrupt);
}
#[test]
fn tour_changes_640_replays_42_edits_locks_and_comparisons() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourchanges-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&data, "calls").unwrap().len(), 42);
    assert_eq!(run(&data), 20);
}

#[test]
fn tour_calendar_uses_the_verified_site_only_and_locks_read_only_events() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourjournal-session.json"
    ))
    .unwrap();
    let temp =
        Temp(std::env::temp_dir().join(format!("glpi-calendar-tours-{}", team::guid().unwrap())));
    let home = "https://terrain.invalid/glpi";
    let second = "https://second.invalid/glpi";
    let mut file = super::super::tests::source(&data["sources"][0]);
    file.loaded_at = s(&data["sources"][0], "extractedAt").into();
    file.browser = Some(home.into());
    file.fingerprint = Some(crate::hash(home));
    let settings = json!({"cities":data["cities"]});
    let ctx = Context {
        role: Role::Tech,
        revision: 1,
        saved: &data["cities"],
        effective: &data["cities"],
        file: Some(&file),
        historical: false,
    };
    let mut book = Book::default();
    let mut ask = |op: &str, a: Value| {
        book.tour(
            &ctx,
            Access {
                root: Some(&temp.0),
                source: home,
                search: None,
                prefs: None,
            },
            op,
            &a,
            || Ok(()),
        )
        .unwrap()
        .value
    };
    ask("terrain.tours.select", json!({"revision":1,"rows":[0,4]}));
    ask(
        "terrain.tours.create",
        json!({"revision":1,"name":"Suivi","technician":"Test Un","date":"2026-03-26"}),
    );
    ask("terrain.tours.save", json!({"revision":1,"draftVersion":1}));
    let read = |site: &str, role| Scheduled::read(&temp.0, role, &file, &settings, site, || Ok(()));
    assert!(read(home, Role::User).is_err());
    assert!(read(second, Role::Tech).is_err());
    let mut other = super::super::tests::source(&data["sources"][0]);
    other.browser = Some(second.into());
    other.fingerprint = Some(crate::hash(second));
    let other = Scheduled::read(&temp.0, Role::Tech, &other, &settings, second, || Ok(())).unwrap();
    assert!(other.reserved("2026-03-25").is_empty());
    let schedule = read(home, Role::Tech).unwrap();
    assert_eq!(
        schedule.reserved("2026-03-26"),
        BTreeSet::from(["41", "45"])
    );
    assert!(schedule.reserved("2026-03-27").is_empty());
    let (mut appointments, mut issues) = (Vec::new(), Vec::new());
    let bad = json!({"id":"41","installation":second,"key":"wrong","title":"wrong","url":"https://second.invalid/glpi/front/ticket.form.php?id=41"});
    schedule
        .append(
            "2026-03-25T00:00:00Z".parse().unwrap(),
            "2026-03-27T00:00:00Z".parse().unwrap(),
            &[bad],
            &mut appointments,
            &mut issues,
        )
        .unwrap();
    assert!(issues.is_empty());
    assert_eq!(appointments.len(), 2);
    assert!(
        appointments
            .iter()
            .all(|v| v["readOnly"] == true && v["source"] == "tour")
    );
    assert_eq!(appointments[0]["tickets"][0]["installation"], home);
    assert_eq!(appointments[0]["tickets"][0]["url"], "");
    assert_eq!(appointments[0]["startUtc"], "2026-03-26T07:45:00+00:00");
    assert_eq!(appointments[1]["location"], "Atelier Ouest · Alpha");
}

#[test]
fn tour_selection_640_replays_24_scoped_searches_and_geographic_order_calls() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourselection-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&data, "calls").unwrap().len(), 24);
    assert_eq!(run(&data), 9);
}

#[test]
fn assigned_visits_require_capacity_and_respect_the_locked_stop() {
    let source: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourassignment-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&source, "calls").unwrap().len(), 24);
    assert_eq!(run(&source), 9);
    let known: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourstaffing-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&known, "calls").unwrap().len(), 24);
    let mut prefs = crate::harvest::dispatch::Book::new("local");
    prefs
        .set_workload_preference(
            "TEST UN",
            &json!({"dailyCapacityMinutes":120,"skills":["Réseau"],"primaryTerritories":["Alpha"]}),
        )
        .unwrap();
    prefs
        .set_workload_preference(
            "TEST DEUX",
            &json!({"dailyCapacityMinutes":60,"skills":["Support"],"primaryTerritories":["Beta"]}),
        )
        .unwrap();
    assert_eq!(run_with(&known, Some(&prefs)), 9);
}

#[test]
fn transition_640_replays_29_calls_including_reopening_and_calendar_review() {
    let source: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourstates-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&source, "calls").unwrap().len(), 29);
    assert_eq!(run(&source), 10);
}

#[test]
fn tour_briefing_640_replays_35_requests_and_compares_four_complete_files() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourbriefing-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&data, "calls").unwrap().len(), 35);
    assert_eq!(run(&data), 13);
}

#[test]
fn providers_640_replay_33_calls_with_denials_before_any_request() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/tourproviders-session.json"
    ))
    .unwrap();
    assert_eq!(rows(&data, "calls").unwrap().len(), 33);
    assert_eq!(run(&data), 26);
}
