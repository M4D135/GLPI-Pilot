use super::*;
struct Temp(std::path::PathBuf);
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
fn compare(got: &Value, want: &Value, label: &str) {
    match (got, want) {
        (Value::Object(l), Value::Object(r)) => {
            assert_eq!(
                l.len(),
                r.len(),
                "{label}: {:?} / {:?}",
                l.keys().collect::<Vec<_>>(),
                r.keys().collect::<Vec<_>>()
            );
            for (k, w) in r {
                compare(
                    l.get(k).unwrap_or_else(|| panic!("{label}/{k}")),
                    w,
                    &format!("{label}/{k}"),
                )
            }
        }
        (Value::Array(l), Value::Array(r)) => {
            assert_eq!(l.len(), r.len(), "{label}: count");
            for (i, (a, b)) in l.iter().zip(r).enumerate() {
                compare(a, b, &format!("{label}/{i}"))
            }
        }
        _ => assert_eq!(got, want, "{label}"),
    }
}
#[test]
fn mapdesk_640_restores_drafts_tracks_coordinates_and_refuses_outdated_selection() {
    let f: Value = serde_json::from_str(include_str!(
        "../../../../../../../../parity/mapdesk-session.json"
    ))
    .unwrap();
    let tmp =
        Temp(std::env::temp_dir().join(format!("glpi-workspace-map-{}", team::guid().unwrap())));
    let mut book = Book::default();
    let mut aliases = BTreeMap::<String, String>::new();
    let mut file = None;
    let mut current = 0;
    let cities = &f["cities"];
    let mut total = 0;
    let mut errors = 0;
    let mut failures = Vec::new();
    for (i, c) in rows(&f, "calls").unwrap().iter().enumerate() {
        let name = s(c, "name");
        if name == "tiles" && c["role"] != "user" {
            continue;
        }
        let rev = c["revision"].as_u64().unwrap();
        let data = &f["sources"][(rev - 1) as usize];
        if rev != current {
            let mut observed = super::super::super::tests::source(data);
            if data["headers"]
                .as_array()
                .unwrap()
                .iter()
                .any(|name| name == "Type")
            {
                observed.mapping=demo::correspondance::State::restored(&json!({"columnMappings":{"id":"ID","title":"Titre","status":"Statut","type":"Type"}})).unwrap();
            }
            observed.loaded_at = s(data, "extractedAt").to_owned();
            observed.browser = overrides::canonical(s(data, "url"));
            observed.fingerprint = observed.browser.as_deref().map(crate::hash);
            file = Some(observed);
            current = rev;
        }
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
        let source = overrides::source(
            &json!({"provenance":{"sourceKind":"browser","requestedUrl":data["url"]}}),
        );
        let access = Access {
            root: Some(&tmp.0),
            source: &source,
            search: None,
            prefs: None,
        };
        let mut settings = preferences::defaults();
        settings["cities"] = cities.clone();
        settings["dashboard"]["personalTechnician"] = data["personal"].clone();
        let mut args = c["input"].clone();
        for field in ["token", "previewToken"] {
            if let Some((k, _)) = aliases.iter().find(|(_, v)| args[field] == v.as_str()) {
                args[field] = json!(k);
            }
        }
        let mut copied = String::new();
        let token = team::guid().unwrap();
        let response = if let Err(e) = Host::map_access(role) {
            Err(e)
        } else {
            let choice = Choice {
                command: name.strip_prefix("workspace.").unwrap_or(name),
                arguments: &args,
                token: &token,
                settings: &settings,
                personal: s(data, "personal"),
                epoch: 2,
                focus: None,
            };
            book.map_request(
                &ctx,
                access,
                choice,
                || Ok(()),
                |v| {
                    copied = v;
                    Ok(())
                },
            )
        };
        let tag = format!("#{i} {name}");
        match response {
            Ok(mut value) => {
                assert_eq!(c["error"], "", "{tag}");
                for k in ["token", "tourId"] {
                    if let Some(raw) = value[k].as_str() {
                        assert!(team::identifier(raw) && raw != "00000000000000000000000000000000");
                        let n = aliases.len() + 1;
                        value[k] = json!(
                            aliases
                                .entry(raw.into())
                                .or_insert_with(|| format!("f{n:031}"))
                        );
                    }
                }
                if std::panic::catch_unwind(|| compare(&value, &c["result"], &tag)).is_err() {
                    failures.push(tag.clone());
                }
            }
            Err(e) => {
                errors += 1;
                assert_eq!(e, s(c, "error"), "{tag}");
                assert!(c["result"].is_null())
            }
        }
        assert_eq!(c["copied"], copied, "{tag}");
        assert_eq!(c["hasDraft"], book.tours.session.dirty, "{tag}");
        if book.tours.session.dirty {
            let mut fresh = Session::default();
            journal::transact(
                Some(&tmp.0),
                &mut journal::Register::default(),
                || Ok(()),
                |db| {
                    assert!(db.saved.is_empty());
                    db.restore(&mut fresh)?;
                    Ok(((), false))
                },
            )
            .unwrap();
            assert_eq!(fresh.draft, book.tours.session.draft);
        }
        total += 1;
    }
    assert!(failures.is_empty(), "différences {failures:?}");
    assert_eq!((total, errors), (98, 43));
}

#[test]
fn mapdesk_640_planned_visits_use_the_observed_installation_and_personal_filter() {
    let cities = json!({"sites":[],"cities":[{"id":"c","name":"Centre"}]});
    let ctx = Context {
        role: Role::Tech,
        revision: 1,
        saved: &cities,
        effective: &cities,
        file: None,
        historical: false,
    };
    let mut model = json!({"filters":{"technicianKeys":[],"visitDate":"2026-03-26","mine":true,"focusKeys":[],"statusCodes":[1,2,3,4],"type":"all"},
        "choices":{"technicians":[{"key":"AA","name":"Aa"}],"personalKey":"AA"}});
    let mut draft = json!({"id":"essai","sourceKey":"first","date":"2026-03-26","state":"ready","technicianKey":"AA",
        "stops":[{"id":"local","ticketIds":["45","99"],"cityId":"c"},{"id":"other","technicianKey":"BB","ticketIds":["45"],"cityId":"c"}]});
    let local = draft.clone();
    draft["sourceKey"] = json!("second");
    let list = [local, draft];
    visits(
        &ctx,
        &list,
        "first",
        &[json!({"id":"45"})],
        &mut model,
        false,
    )
    .unwrap();
    let found = rows(&model, "visits").unwrap();
    assert_eq!(found.len(), 1);
    assert_eq!(found[0]["id"], "essai:local");
    assert_eq!(found[0]["count"], 2);
    assert_eq!(found[0]["inScope"], 1);
    visits(
        &ctx,
        &list,
        "first",
        &[json!({"id":"17"})],
        &mut model,
        true,
    )
    .unwrap();
    assert_eq!(model["visits"], json!([]));
}

// The shipped records page converts selected places into a list of indices.
// Feed the real Rust map result to both writers. No location name, search
// token or client-side locationScope is accepted as an export authorization.
#[test]
fn mapexport_640_current_view_csv_and_xlsx_use_only_the_selected_places() {
    let fixture: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/mapexport-session.json"
    )))
    .unwrap();
    let data = &fixture["source"];
    let mut file = super::super::super::tests::source(data);
    file.loaded_at = s(data, "extractedAt").to_owned();
    file.browser = overrides::canonical(s(data, "url"));
    file.fingerprint = file.browser.as_deref().map(crate::hash);
    let rev = fixture["revision"].as_u64().unwrap();
    let tmp = Temp(std::env::temp_dir().join(format!("glpi-map-export-{}", team::guid().unwrap())));
    let mut book = Book::default();
    let cities = &fixture["cities"];
    let mut settings = preferences::defaults();
    settings["cities"] = cities.clone();
    let source = overrides::source(
        &json!({"provenance":{"sourceKind":"browser","requestedUrl":data["url"]}}),
    );
    let mut request = |command: &str, args: &Value, file: &LocalFileState| {
        let ctx = Context {
            role: Role::Tech,
            revision: rev,
            saved: cities,
            effective: cities,
            file: Some(file),
            historical: false,
        };
        let access = Access {
            root: Some(&tmp.0),
            source: &source,
            search: None,
            prefs: None,
        };
        let token = team::guid().unwrap();
        let choice = Choice {
            command,
            arguments: args,
            token: &token,
            settings: &settings,
            personal: s(data, "personal"),
            epoch: 2,
            focus: None,
        };
        book.map_request(&ctx, access, choice, || Ok(()), |_| panic!("clipboard"))
            .unwrap()
    };
    let map = request("get", &json!({"includeEmptySites":true}), &file);
    file.table.add(&[0, 2, 4]).unwrap();
    let cases = fixture["calls"].as_array().unwrap();
    assert_eq!(cases.len(), 40);
    let selections = fixture["selections"].as_array().unwrap();
    assert_eq!(selections.len(), 4);
    for (i, pick) in selections.iter().enumerate() {
        let mut args = json!({"token":map["token"]});
        if pick["keys"] != json!([]) {
            args["placeKeys"] = pick["keys"].clone();
        }
        let result = request("search", &args, &file);
        assert_eq!(result["indices"], pick["indices"], "selection {i}");
        for case in &cases[i * 10..i * 10 + 10] {
            let mut input = case["a"].clone();
            let ids = &result["indices"];
            if input["indices"] != *ids {
                let mut invalid = ids.clone();
                invalid.as_array_mut().unwrap().push(json!(1000));
                assert_eq!(input["indices"], invalid);
                assert!(case["error"].is_string());
            } else {
                input["indices"] = ids.clone();
            }
            crate::ui::original::records_cache::export::tests::from_map(&file, rev, &input, case);
        }
    }
}
