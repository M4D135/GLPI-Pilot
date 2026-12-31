use super::*;
use crate::workspace;
use glpi_pilot::copies::lists::List;
const KEYS: [&str; 8] = [
    "theme",
    "interfaceZoomPercent",
    "columnPreparationMode",
    "listTimeoutSeconds",
    "detailTimeoutSeconds",
    "reconnectAttempts",
    "maxRows",
    "maxPages",
];
fn pick(v: &Value, keys: &[&str]) -> Value {
    Value::Object(
        keys.iter()
            .filter_map(|k| v.get(*k).map(|x| ((*k).into(), x.clone())))
            .collect(),
    )
}
fn visible(v: &Value) -> Value {
    let mut r = pick(
        v,
        &[
            "revision",
            "administration",
            "status",
            "loaded",
            "title",
            "rows",
            "columns",
            "complete",
            "date",
            "historical",
            "demo",
            "demoSimulation",
            "testMode",
            "simulation",
            "fileSource",
            "cachedSource",
            "fileReadComplete",
        ],
    );
    r["active"] = v["profile"]["active"].clone();
    r
}
#[test]
fn launchdesk_640_matches_public_session_limits_rights_and_no_clipboard_effect_on_error() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../parity/launchdesk-session.json"
    ))
    .unwrap();
    let mut settings = preferences::defaults();
    settings["portalUrl"] = json!("https://launch.invalid/glpi/front/ticket.php");
    assert_eq!(pick(&settings, &KEYS), data["initial"]);
    let mut revision = 0u64;
    let mut loaded = false;
    let mut cache = records_cache::State::default();
    let mut counts = (0, 0, 0);
    for (i, c) in data["calls"].as_array().unwrap().iter().enumerate() {
        if c["loaded"] == true && !loaded {
            loaded = true;
            cache.install_history(
                "https://launch.invalid/glpi",
                List::from_snapshot(
                    ["ID", "Titre", "Statut", "Autre ID", "Autre titre"]
                        .map(str::to_string)
                        .to_vec(),
                    vec![
                        [
                            "42",
                            "Observation A",
                            "Nouveau",
                            "84",
                            "Autre interprétation",
                        ]
                        .map(str::to_string)
                        .to_vec(),
                    ],
                )
                .unwrap(),
                "synthetic".into(),
            );
            revision += 1;
        }
        let profile =
            Profile::from_assignment(Some((Role::Admin, Role::Tech, false)), c["role"].as_str());
        let role = profile.active();
        let name = c["name"].as_str().unwrap();
        let mut input = c["input"].clone();
        assert_eq!(c["revision"], revision, "{i} {name}");
        let mut board = "presse-papier fictif".to_string();
        let response = (|| -> Local<Value> {
            access(role, name)?;
            Ok(match name {
                "app.bootstrap" => {
                    let model = bootstrap(profile, revision, &settings);
                    let list = model["capabilities"].as_array().unwrap();
                    let caps = [
                        "session.get",
                        "app.copy",
                        "app.diagnostic",
                        "settings.get",
                        "settings.save",
                        "settings.folder",
                        "assistant.ask",
                        "relais.ticket.create.cancel",
                        "profile.select",
                        "app.close",
                        "calendar.get",
                        "maps.preview",
                        "field.open",
                    ]
                    .into_iter()
                    .filter(|k| list.contains(&json!(k)))
                    .collect::<Vec<_>>();
                    json!({"version":model["version"],"session":visible(&model["session"]),"settings":pick(&model["settings"],&KEYS),"visible":caps})
                }
                "session.get" => {
                    let start = session(profile, revision);
                    if role == Role::User {
                        visible(&start)
                    } else {
                        visible(&cache.describe(start))
                    }
                }
                "app.diagnostic" => {
                    let d = diagnostic(vec![], revision, false);
                    json!({"hasText":d["text"].as_str().is_some_and(|s|!s.trim().is_empty()),"hasJournal":d["operations"].is_array()})
                }
                "app.copy" => {
                    if let Some(size) = input["size"].as_u64() {
                        input = json!({"text":"é".repeat(size as usize)})
                    }
                    copy(&input, |s| {
                        board = if s.encode_utf16().count() > 80 {
                            format!("length={}", s.encode_utf16().count())
                        } else {
                            s.to_owned()
                        };
                        Ok(())
                    })?
                }
                "settings.get" => pick(&settings, &KEYS),
                "settings.folder" => folder(&mut settings, Err("Choix annulé."), |_| {
                    panic!("cancelled")
                })?,
                "settings.save" => {
                    let mut next = settings.clone();
                    for (k, v) in input.as_object().unwrap() {
                        if k != "stale" {
                            next[k] = v.clone()
                        }
                    }
                    let rev = if input["stale"] == true {
                        revision as i64 - 1
                    } else {
                        revision as i64
                    };
                    let (saved, new) = archives::prepare_settings(
                        &settings,
                        &json!({"revision":rev,"settings":next}),
                        revision,
                    )?;
                    let wire = workspace::sealed(&saved)?;
                    let recovered: Value = workspace::unseal(&wire)?;
                    let mut restored = settings.clone();
                    limits(&recovered, &mut restored, true)?;
                    for key in [
                        "columnPreparationMode",
                        "browserChannel",
                        "autoMode",
                        "portalUrl",
                    ] {
                        restored[key] = recovered[key].clone()
                    }
                    assert_eq!(new, restored);
                    settings = restored;
                    revision += 1;
                    json!({"revision":revision,"settings":pick(&settings,&KEYS),"session":visible(&session(profile,revision))})
                }
                _ => panic!(),
            })
        })();
        let label = format!("{i} {name}");
        match response {
            Ok(mut actual) => {
                counts.0 += 1;
                assert_eq!(c["error"], "", "{label}");
                let mut expected = c["result"].clone();
                if loaded && role != Role::User {
                    // Native history and the reference extraction have different
                    // titles and observation times. Still compare all counters,
                    // source flags, effective roles and visibility.
                    for k in ["title", "date", "status"] {
                        assert!(actual[k].is_string() && expected[k].is_string());
                        actual.as_object_mut().unwrap().remove(k);
                        expected.as_object_mut().unwrap().remove(k);
                    }
                    counts.2 += 1;
                }
                assert_eq!(actual, expected, "{label}");
            }
            Err(message) => {
                counts.1 += 1;
                assert_eq!(c["error"], message, "{label}");
                assert!(c["result"].is_null());
            }
        }
        assert_eq!(c["clipboard"], board, "{label}");
        assert_eq!(c["after"], revision, "{label}");
        assert_eq!(c["settings"], pick(&settings, &KEYS), "{label}");
    }
    assert_eq!(counts, (25, 18, 2));
}
#[test]
fn launchdesk_640_folder_commit_failure_legacy_source_and_utf16_limit() {
    let mut settings = preferences::defaults();
    let before = settings.clone();
    let dir = std::env::temp_dir();
    assert!(folder(&mut settings, Ok(dir.clone()), |_| Err(PROFILE)).is_err());
    assert_eq!(settings, before);
    let response = folder(&mut settings, Ok(dir.clone()), |chosen| {
        assert_eq!(chosen, dir);
        Ok(())
    })
    .unwrap();
    assert_eq!(response["path"], settings["exportFolder"]);
    limits(&json!({"columnPreparationMode":"all"}), &mut settings, true).unwrap();
    assert_eq!(settings["maxPages"], before["maxPages"]);
    assert!(copy(&json!({"text":"🚲".repeat(1_000_001)}), |_| panic!()).is_err());
    assert!(copy(&json!({"text":"a\0b"}), |_| panic!()).is_err());
    assert_eq!(copy(&json!({"text":"ok"}), |_| Err(PROFILE)), Err(PROFILE));
}
