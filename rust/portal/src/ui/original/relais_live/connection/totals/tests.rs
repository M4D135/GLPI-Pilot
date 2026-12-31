use super::*;
fn binding() -> Binding {
    Binding {
        key: hash("synthetic-local"),
        scope: "scope-a".into(),
        account: hash("one"),
        epoch: 1,
        revision: 12,
        role: Role::Tech,
        durable: true,
        home: "https://site.invalid/glpi/".into(),
    }
}
fn date(raw: &str) -> At {
    DateTime::parse_from_rfc3339(raw).unwrap()
}
fn older() -> At {
    date("2022-01-03T09:00:00+00:00")
}

#[test]
fn library_total_receipt_round_trip_errors_and_account_boundaries() {
    struct Dir(std::path::PathBuf);
    impl Drop for Dir {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }
    let dir = Dir(std::env::temp_dir().join(format!("glpi-count-{}", team::guid().unwrap())));
    std::fs::create_dir(&dir.0).unwrap();
    let root = &dir.0;
    let b = binding();
    let current = b.observation(0, older());
    let check = || Ok(());
    assert_eq!(receipt::read(root, &b), None);
    receipt::save(root, &b, &current, check).unwrap();
    assert_eq!(receipt::read(root, &binding()).as_ref(), Some(&current));
    let path = root
        .join("ticket-totals-v1")
        .join(format!("{}.bin", hash(&b.key)));
    let before = team::read(&path, 4096).unwrap();
    assert!(!String::from_utf8_lossy(&before).contains(&b.scope));
    for other in [
        Binding {
            key: hash("other"),
            ..b.clone()
        },
        Binding {
            scope: "scope-b".into(),
            ..b.clone()
        },
        Binding {
            role: Role::User,
            ..b.clone()
        },
        Binding {
            durable: false,
            ..b.clone()
        },
    ] {
        assert!(receipt::save(root, &other, &current, check).is_err());
        assert_eq!(receipt::read(root, &other), None);
    }
    for invalid in [
        b.observation(u32::MAX, older()),
        b.observation(5, now() + chrono::Duration::days(1)),
    ] {
        assert!(receipt::save(root, &b, &invalid, check).is_err());
    }
    receipt::save(
        root,
        &b,
        &b.observation(7, older() - chrono::Duration::seconds(1)),
        check,
    )
    .unwrap();
    let next = b.observation(8, older() + chrono::Duration::seconds(1));
    let calls = std::cell::Cell::new(0);
    assert_eq!(
        receipt::save(root, &b, &next, || {
            calls.set(calls.get() + 1);
            if calls.get() == 1 {
                Ok(())
            } else {
                Err(CHANGED)
            }
        }),
        Err(CHANGED)
    );
    assert_eq!(team::read(&path, 4096).unwrap(), before);
    for bytes in [vec![], vec![23; 91], vec![8; 4097]] {
        std::fs::write(&path, bytes).unwrap();
        assert_eq!(receipt::read(root, &b), None);
    }
    std::fs::write(&path, b"broken").unwrap();
    receipt::save(root, &b, &next, check).unwrap();
    assert_eq!(receipt::read(root, &b), Some(next));
}
#[test]
fn library_total_never_uses_unverified_page_rows_or_foreign_coverage() {
    let b = binding();
    let h = json!({"complete":true,"date":older().to_rfc3339(),"expectedTotal":43,"rows":7,
        "quality":{"finalTotalVerified":true},
        "provenance":{"method":"ticket-history-index","searchVerified":true,"scopeVerified":true,"scopeFingerprint":"scope-a"}});
    assert_eq!(
        Observation::history(&h, &b.key, "scope-a"),
        Some(b.observation(43, older()))
    );
    for path in [
        "/complete",
        "/date",
        "/expectedTotal",
        "/quality/finalTotalVerified",
        "/provenance/searchVerified",
        "/provenance/scopeVerified",
        "/provenance/method",
        "/provenance/scopeFingerprint",
    ] {
        let mut v = h.clone();
        *v.pointer_mut(path).unwrap() = Value::Null;
        assert_eq!(Observation::history(&v, &b.key, "scope-a"), None, "{path}");
    }
    for method in ["native-csv", "displayed-list", "local"] {
        let mut v = h.clone();
        v["provenance"]["method"] = json!(method);
        assert!(Observation::history(&v, &b.key, "scope-a").is_none());
    }
    let confirmed = b.observation(2, older());
    for (total, amount, scope) in [(12, 4, "scope-a"), (2, 2, "scope-b"), (1, 2, "scope-a")] {
        let mut observation = b.observation(total, older());
        observation.scope = scope.into();
        let titles = Titles {
            observation,
            indexed: amount,
            complete: true,
            filtered: false,
        };
        let answer = render(Some(confirmed.clone()), Some(titles), true, Some(true));
        assert_eq!(answer["total"], 2);
        assert_eq!(answer["indexed"], Value::Null);
        assert_eq!(answer["complete"], false);
        assert_eq!(
            answer["message"],
            "Tous statuts hors corbeille dans les entités actives."
        );
    }
    let warning = render(Some(confirmed), None, true, Some(false));
    assert!(warning["message"].as_str().unwrap().ends_with(RESTORE));
}

// The oracle explicitly substitutes an unusable browser and a disposable
// SQLite title reader. Replay those inputs, not the answers. In production
// an ordinary local replica cannot certify a history observation.
#[test]
fn library_total_64_session_transitions_and_denials() {
    let oracle: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/librarytotal-session.json"
    )))
    .unwrap();
    let mut saved = None;
    let mut index: Option<Titles> = None;
    let mut complete: Option<Titles> = None;
    let mut dates = std::collections::BTreeMap::new();
    let mut active = false;
    let mut reads = 0;
    for (n, step) in oracle["calls"].as_array().unwrap().iter().enumerate() {
        match step["kind"].as_str().unwrap() {
            "activity" => {
                active = matches!(
                    step["state"].as_str(),
                    Some("running" | "pausing" | "stopping")
                )
            }
            "remember" => {
                let mut b = binding();
                let variant = step["variant"].as_str().unwrap();
                if variant == "missingScope" {
                    b.scope.clear()
                }
                let v = b.observe(
                    if variant == "other" {
                        "elsewhere"
                    } else {
                        &b.home
                    },
                    variant != "filtered",
                    variant == "targeted",
                    step["total"].as_u64().and_then(|v| v.try_into().ok()),
                    date(step["date"].as_str().unwrap()),
                );
                assert_eq!(json!(v.is_some()), step["accepted"], "#{n}");
                saved = later(saved, v);
            }
            "index" => {
                let scope = step["scope"].as_str().unwrap();
                let filtered = step["filtered"] == true;
                let at = date("2023-01-01T00:00:00+00:00") + chrono::Duration::minutes(n as i64);
                dates.insert(at.to_rfc3339(), step["label"].clone());
                let candidate = step["expected"]
                    .as_u64()
                    .filter(|_| step["pages"].as_u64().unwrap() > 0)
                    .map(|total| Titles {
                        observation: Observation {
                            key: binding().key,
                            scope: scope.into(),
                            total: total as u32,
                            at,
                        },
                        indexed: step["indexed"].as_u64().unwrap() as usize,
                        complete: step["complete"] == true,
                        filtered,
                    });
                // ReadTicketTotalIndexAsync retains the preceding completed
                // all-status checkpoint during a filtered or empty generation.
                index = if (filtered || candidate.is_none())
                    && complete
                        .as_ref()
                        .is_some_and(|v| v.observation.scope == scope)
                {
                    complete.clone()
                } else {
                    candidate
                };
                if index.as_ref().is_some_and(|v| v.complete) {
                    complete = index.clone()
                }
            }
            "read" => {
                reads += 1;
                let mode = step["mode"].as_str().unwrap();
                let role = match step["role"].as_str().unwrap() {
                    "admin" => Role::Admin,
                    "tech" => Role::Tech,
                    "user" => Role::User,
                    _ => panic!(),
                };
                let actual = (|| -> Local<Value> {
                    access(role)?;
                    let mut b = binding();
                    if role == Role::Admin {
                        b.key = hash("admin")
                    }
                    if mode == "newEntity" {
                        b.scope = "scope-other".into()
                    }
                    let cached = matches!(mode, "cache" | "cacheOther");
                    let history = mode.starts_with("history");
                    let session = json!({"loaded":mode!="none","cachedSource":cached,"historical":cached||mode=="archive",
                        "fileSource":mode=="file","complete":mode!="historyPartial","date":"2022-01-11T09:00:00+00:00",
                        "quality":{"finalTotalVerified":mode!="historyUnknown"},"expectedTotal":if history{1}else{83},
                        "provenance":{"method":if history{"ticket-history-index"}else{"browser"},"searchVerified":mode!="unproved",
                            "scopeVerified":mode!="noScope","sourceKind":if mode=="local"{"local"}else{"browser"},"scopeFingerprint":b.scope}});
                    if let Some(v) = blocked(&session, !matches!(mode, "foreign" | "cacheOther")) {
                        return Ok(v);
                    }
                    let can_refresh = !active && !cached;
                    if requested(&step["args"], can_refresh)? {
                        return Err(MISMATCH);
                    }
                    let snapshot = if mode == "historyOther" {
                        None
                    } else {
                        Observation::history(&session, &b.key, &b.scope)
                    };
                    let value = later(saved.as_ref().filter(|o| b.current(o)).cloned(), snapshot);
                    let mut titles = index.clone();
                    if let Some(t) = &mut titles {
                        t.observation.key.clone_from(&b.key)
                    }
                    let mut v = render(value, titles, can_refresh, None);
                    if let Some(label) = v["observedAt"].as_str().and_then(|d| dates.get(d)) {
                        v["observedAt"] = label.clone()
                    }
                    Ok(v)
                })();
                if step["error"] == "" {
                    assert_eq!(actual, Ok(step["answer"].clone()), "#{n} {mode}")
                } else {
                    assert_eq!(
                        actual.unwrap_err(),
                        step["error"].as_str().unwrap(),
                        "#{n} {mode}"
                    )
                }
            }
            _ => panic!("Unexpected oracle input #{n}"),
        }
    }
    assert_eq!(reads, 48);
}
