use super::*;

struct Probe {
    settings: Value,
    file: Option<(String, List)>,
    token: u64,
    busy: bool,
    commits: usize,
    exports: usize,
    written: Vec<u8>,
}
impl Default for Probe {
    fn default() -> Self {
        Self {
            settings: preferences::defaults(),
            file: None,
            token: 0,
            busy: false,
            commits: 0,
            exports: 0,
            written: vec![],
        }
    }
}
impl LocalIo for Probe {
    fn token(&mut self) -> Local<String> {
        self.token += 1;
        Ok(format!("e{:031}", self.token))
    }
    fn select(&mut self) -> Local<Option<(String, List)>> {
        Ok(self.file.take())
    }
    fn export(&mut self, table: List) -> Local<Value> {
        assert_eq!(table.headers.len(), 21);
        assert!(
            table
                .rows()
                .iter()
                .all(|r| matches!(r[0].as_str(), "Ville" | "Site" | "Bâtiment"))
        );
        self.exports += 1;
        self.written = host::encode_reference(&table)?;
        Ok(json!({"cancelled":true}))
    }
    fn commit(&mut self, cities: &Value) -> Local<()> {
        if self.busy {
            return Err(PROFILE);
        }
        let mut next = self.settings.clone();
        next["cities"] = cities.clone();
        let encrypted = pilot::snapshot(&next)?;
        assert!(!String::from_utf8_lossy(&encrypted).contains("Alpha"));
        self.settings = pilot::restore(&preferences::defaults(), &encrypted)?;
        assert_eq!(self.settings["cities"], next["cities"]);
        self.commits += 1;
        Ok(())
    }
}
pub(super) fn source(data: &Value) -> LocalFileState {
    let table = List::from_snapshot(
        serde_json::from_value(data["headers"].clone()).unwrap(),
        serde_json::from_value(data["rows"].clone()).unwrap(),
    )
    .unwrap();
    let mut file = LocalFileState::new("Exemple".into(), table, false);
    file.mapping = demo::correspondance::State::restored(
        &json!({"columnMappings":{"id":"ID","title":"Titre","status":"Statut"}}),
    )
    .unwrap();
    file
}
#[test]
fn terrain_book_replays_115_calls_17_commands_and_three_encrypted_settings_reopens() {
    let v: Value = serde_json::from_str(include_str!(
        "../../../../../../parity/terrainbook-session.json"
    ))
    .unwrap();
    let mut book = Book::default();
    let mut io = Probe::default();
    let mut stored = v["initial"].clone();
    assert_eq!(io.settings["cities"], stored);
    let mut file = None;
    let (mut current, mut rev, mut errors) = (-1, 0, 0usize);
    let mut commands = std::collections::BTreeSet::new();
    let calls = v["calls"].as_array().unwrap();
    for (i, c) in calls.iter().enumerate() {
        let index = c["source"].as_i64().unwrap();
        if current != index {
            current = index;
            rev += 1;
            file = Some(source(&v["sources"][index as usize]));
        }
        let historical = current >= 0 && v["sources"][current as usize]["historical"] == true;
        let op = s(c, "op");
        commands.insert(op);
        let tag = format!("{i} {op}");
        assert_eq!(rev, c["revision"].as_u64().unwrap(), "{tag}");
        let ctx = Context {
            saved: &stored,
            revision: rev,
            role: Role::parse(s(c, "role")).unwrap(),
            effective: if historical { &v["initial"] } else { &stored },
            file: file.as_ref(),
            historical,
        };
        if c["withFile"] == true {
            io.file = Some((s(&v, "filename").into(), List::csv(s(&v, "csv")).unwrap()));
        }
        let before = (book.version, book.draft.clone(), io.commits);
        match book.request(&ctx, op, &c["input"], &mut io) {
            Err(e) => {
                assert_eq!(e, s(c, "error"), "{tag}");
                assert!(c["result"].is_null());
                assert_eq!(
                    before,
                    (book.version, book.draft.clone(), io.commits),
                    "{tag}"
                );
                errors += 1;
            }
            Ok(answer) => {
                assert_eq!(c["error"], "", "{tag}");
                assert_eq!(answer.value, c["result"], "{tag}");
                assert_eq!(json!(answer.events), c["events"], "{tag}");
                if let Some(table) = answer.projected {
                    assert!(!historical);
                    let file = file.as_mut().unwrap();
                    file.project_terrain(table);
                    assert_eq!(native(file).unwrap().len(), 5);
                    assert_eq!(file.table.headers.len(), 7);
                    assert_eq!(&file.table.rows()[1][5..], &["", "Non repérée"]);
                    assert_eq!(&file.table.rows()[3][5..], &["Delta", "Reconnue"]);
                }
                if !c["saved"].is_null() {
                    assert_eq!(io.settings["cities"], c["saved"], "{tag}");
                    stored = io.settings["cities"].clone();
                    let mut reopened = Book::default();
                    reopened.load(&stored).unwrap();
                    assert_eq!(book.draft, reopened.draft);
                } else {
                    assert_eq!(before.2, io.commits)
                }
                rev = answer.next;
            }
        }
        assert_eq!(rev, c["next"].as_u64().unwrap(), "{tag}");
    }
    assert_eq!(
        (
            calls.len(),
            errors,
            commands.len(),
            io.commits,
            io.exports,
            io.token
        ),
        (115, 55, 17, 3, 1, 5) // four previews and one import ticket
    );
    assert_eq!(
        commands,
        OPS.iter()
            .copied()
            .filter(|op| op.starts_with("terrain.reference."))
            .collect()
    );
}

#[test]
fn stale_and_denied_writes_do_not_erase_a_pending_draft() {
    let mut io = Probe::default();
    let saved = io.settings["cities"].clone();
    let mut ctx = Context {
        role: Role::Tech,
        revision: 6,
        file: None,
        saved: &saved,
        effective: &saved,
        historical: false,
    };
    let mut book = Book::default();
    let upsert = json!({"draftVersion":1,"kind":"city","entry":{"id":"","name":"Alpha"}});
    book.request(&ctx, "terrain.reference.upsert", &upsert, &mut io)
        .unwrap();
    assert!(crate::analytics::guid(s(&book.draft["cities"][0], "id")));
    let req = json!({"revision":6,"draftVersion":2});
    let p = book
        .request(&ctx, "terrain.reference.preview", &req, &mut io)
        .unwrap();
    let apply = json!({"confirmed":true,"token":p.value["token"]});
    ctx.role = Role::User;
    assert_eq!(
        book.request(&ctx, "terrain.reference.apply", &apply, &mut io)
            .err(),
        Some(personal::DENIED)
    );
    ctx.role = Role::Admin;
    ctx.revision = 7;
    assert_eq!(
        book.request(&ctx, "terrain.reference.apply", &apply, &mut io)
            .err(),
        Some(STALE)
    );
    ctx.revision = 6;
    io.busy = true;
    assert_eq!(
        book.request(&ctx, "terrain.reference.apply", &apply, &mut io)
            .err(),
        Some(PROFILE)
    );
    assert_eq!(io.commits, 0);
    assert!(book.preview.is_some());
    let mut changed = saved.clone();
    changed["enabled"] = json!(false);
    ctx.saved = &changed;
    assert_eq!(
        book.request(&ctx, "terrain.reference.preview", &req, &mut io)
            .err(),
        Some(CONFLICT)
    );
    assert_eq!(
        book.request(&ctx, "terrain.reference.apply", &apply, &mut io)
            .err(),
        Some(STALE)
    );
    let state = book
        .request(&ctx, "terrain.reference.state", &json!({}), &mut io)
        .unwrap()
        .value;
    assert_eq!(state["dirty"], true);
    assert_eq!(state["conflicted"], true);
    assert_eq!(state["cities"], 1);
    let reset = book
        .request(&ctx, "terrain.reference.reset", &req, &mut io)
        .unwrap()
        .value;
    assert_eq!(reset["dirty"], false);
    assert_eq!(reset["configuration"]["enabled"], false);
    assert_eq!(io.commits, 0);
}

#[test]
fn title_format_is_checked_before_inference_and_explicit_alias_context_is_required() {
    let saved = preferences::defaults();
    let a = json!({"kind":"city","entry":{"name":"Alpha","rules":[{
         "term":"AZ","titlePattern":"^AZ .+$","contextColumn":"Site","requiredTerms":["Test"]
    }]}});
    let mut d = entries::edit(saved["cities"].clone(), "upsert", &a).unwrap();
    let test = |d: &Value, input: Value| {
        projection::simulate(d, &input, 1).unwrap()["match"]["state"].clone()
    };
    assert_eq!(
        test(&d, json!({"title":"AZ service","context":{"Site":"Test"}})),
        0
    );
    assert_eq!(
        test(&d, json!({"title":"Service AZ","context":{"Site":"Test"}})),
        1
    );
    assert_ne!(test(&d, json!({"title":"AZ service"})), 0);
    d["cities"][0]["rules"][0]["titlePattern"] = json!("(");
    assert_eq!(
        entries::validate(&d).err(),
        Some("Le format de titre de la règle est invalide.")
    );
}
#[test]
fn repeated_projection_preserves_the_native_columns_basket_and_colliding_headers() {
    let mut f =
        source(&json!({"headers":["ID","Titre","Ville détectée"],"rows":[["1","Alpha","source"]]}));
    f.table.add(&[0]).unwrap();
    let empty = preferences::defaults()["cities"].clone();
    let saved = entries::edit(
        empty.clone(),
        "upsert",
        &json!({"kind":"city","entry":{"name":"Alpha"}}),
    )
    .unwrap();
    for i in 0..3 {
        let ctx = Context {
            role: Role::Tech,
            revision: i,
            file: Some(&f),
            saved: &empty,
            effective: &empty,
            historical: false,
        };
        let report = projection::Report::preview(&ctx, &saved).unwrap();
        let table = report.materialize(&f).unwrap();
        f.project_terrain(table);
        assert_eq!(native(&f).unwrap().len(), 3);
        assert_eq!(f.table.headers.len(), 5);
        assert_eq!(f.table.headers[3], "Ville détectée (2)");
        assert_eq!(f.table.rows()[0][2], "source");
        assert_eq!(f.table.rows()[0][3], "Alpha");
        assert!(f.table.basket().contains(&0));
    }
}

#[test]
fn terrain_csv_640_replays_four_encodings_and_checks_every_export_byte() {
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../parity/terraincsv-session.json"
    ))
    .unwrap();
    let mut exported = 0;
    for c in data["cases"].as_array().unwrap() {
        let mut io = Probe::default();
        let saved = io.settings["cities"].clone();
        let ctx = Context {
            saved: &saved,
            effective: &saved,
            revision: c["revision"].as_u64().unwrap(),
            role: Role::Tech,
            file: None,
            historical: false,
        };
        let mut book = Book::default();
        let state = book
            .request(&ctx, "terrain.reference.state", &json!({}), &mut io)
            .unwrap();
        assert_eq!(state.value["draftVersion"], c["draftVersion"]);
        let bytes: Vec<u8> = serde_json::from_value(c["bytes"].clone()).unwrap();
        let table = match host::decode_reference(&bytes) {
            Ok(table) => table,
            Err(e) => {
                assert_eq!(e, c["error"]);
                continue;
            }
        };
        io.file = Some((s(c, "name").to_owned(), table));
        let p = book
            .request(
                &ctx,
                "terrain.reference.import",
                &json!({"draftVersion":book.version}),
                &mut io,
            )
            .unwrap();
        assert_eq!(p.value, c["preview"]);
        book.request(
            &ctx,
            "terrain.reference.importApply",
            &json!({"draftVersion":book.version,"token":p.value["token"],"confirmed":true}),
            &mut io,
        )
        .unwrap();
        book.request(
            &ctx,
            "terrain.reference.export",
            &json!({"draftVersion":book.version}),
            &mut io,
        )
        .unwrap();
        assert_eq!(io.commits, 0);
        assert_eq!(io.exports, 1);
        assert_eq!(String::from_utf8(io.written).unwrap(), c["csv"]);
        exported += 1;
    }
    assert_eq!(exported, 4);
}
