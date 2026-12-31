//! Same operations and projection as SourceSessionReference/RelaisExam.cs.
//! Never resolve a model or use a profile from this machine.
use super::*;
use std::collections::BTreeSet;
use std::fs;

fn fixture() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../parity/relaisexam-session.json"
    ))
    .unwrap()
}
struct Root(PathBuf);
impl Drop for Root {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}
fn isolated() -> (Root, Scope) {
    let base = std::env::temp_dir().join(format!("glpi-banc-{}", team::guid().unwrap()));
    fs::create_dir(&base).unwrap();
    (
        Root(base.clone()),
        Scope {
            base,
            home: "https://fixture.example/glpi/".into(),
            epoch: 0,
            role: Role::Tech,
            source: vec![],
        },
    )
}
fn insert(scope: &Scope, z: &Value) {
    let mut s = Sources::open(scope, false).unwrap();
    for q in z["tickets"].as_array().unwrap() {
        paper::tests::insert_document(&mut s.db, crate::document::bench_example(q));
    }
}
fn pick(v: &Value, keys: &str) -> Value {
    let mut out = json!({});
    for key in keys.split_ascii_whitespace() {
        if let Some(value) = v.get(key) {
            out[key] = value.clone();
        }
    }
    out
}
fn fixed(mut value: Value) -> Value {
    // JsonNode writes integral doubles without a trailing decimal point.
    match &mut value {
        Value::Array(a) => {
            for item in a {
                *item = fixed(item.take());
            }
        }
        Value::Object(o) => {
            for item in o.values_mut() {
                *item = fixed(item.take());
            }
        }
        Value::Number(n) if n.is_f64() && n.as_f64().unwrap().fract() == 0. => {
            return json!(n.as_f64().unwrap() as i64);
        }
        _ => (),
    }
    value
}
fn row(v: &Value) -> Value {
    if v["confidentielle"] == true {
        assert!(v["question"].is_null());
        assert!(v["reponse"].get("texte").is_none());
        assert!(v["reponse"].get("extraits").is_none());
    }
    let mut result = pick(
        v,
        "id categorie question confidentielle enchaine verdict criteres ignoree ticketAttendu lectureGlpi bilanGlpi familleRecherche examen",
    );
    result["reponse"] = pick(
        &v["reponse"],
        "sources solutionsVerifiees ticketsDistincts documentsCites syntheseTentee syntheseVerifiee sansSolutionDocumentee",
    );
    result
}
fn totals(v: &Value) -> Value {
    pick(
        v,
        "questions reussies echouees observees erreurs ignorees tauxReussite sansSolutionDocumentee ticketsAttendus ticketsAttendusTrouves tauxTicketAttendu parCategorie examen",
    )
}
fn finished(value: &Value, run: &str, folder: &std::path::Path) -> Value {
    assert_eq!(json!(folder), value["folder"]);
    let raw = value["report"].as_str().unwrap();
    let markdown = value["markdown"].as_str().unwrap();
    assert_eq!(
        fs::read_to_string(folder.join("rapport-a-transmettre.json")).unwrap(),
        raw
    );
    assert_eq!(
        fs::read_to_string(folder.join("rapport-a-transmettre.md")).unwrap(),
        markdown
    );
    for secret in [
        "orion",
        "vega",
        "tambour",
        "réencodage",
        "traces noires",
        "fixture.example",
        "session-glpi",
    ] {
        assert!(!format!("{raw}{markdown}").to_lowercase().contains(secret));
    }
    let r: Value = serde_json::from_str(raw).unwrap();
    assert_eq!(r["numeroEssai"], run);
    let mut result = pick(
        &r,
        "format sourcesStables varianteRecherche niveau nombreQuestions documents jeu source fichesIntegrees raisonnement profil rechercheSeule textesInclus complet",
    );
    result["questions"] = json!(
        r["questions"]
            .as_array()
            .unwrap()
            .iter()
            .map(row)
            .collect::<Vec<_>>()
    );
    result["totaux"] = totals(&r["totaux"]);
    assert_eq!(result["totaux"], totals(&value["totals"]));
    result
}
#[test]
fn original_exam_57_calls_against_64() {
    let (_root, mut scope) = isolated();
    let z = fixture();
    for (name, raw) in z["files"].as_object().unwrap() {
        assert_eq!(
            std::path::Path::new(name).file_name().unwrap(),
            name.as_str()
        );
        fs::write(scope.base.join(name), raw.as_str().unwrap()).unwrap();
    }
    let mut state = State::default();
    let mut run = String::new();
    let mut ids = BTreeSet::new();
    let mut folder = PathBuf::new();
    let calls = z["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 57);
    for (i, c) in calls.iter().enumerate() {
        if i == z["populateAfter"].as_u64().unwrap() as usize {
            insert(&scope, &z);
        }
        scope.role = Role::parse(text(c, "role")).unwrap();
        let op = text(c, "op");
        let mut a = c["args"].clone();
        if a["runId"] == "@run" {
            a["runId"] = json!(run);
        }
        let mut dialogs = 0;
        let got = (|| -> Local<Value> {
            allowed(scope.role)?;
            match op {
                "relais.bench.load" => {
                    let file = text(c, "file");
                    let path = (!file.is_empty()).then(|| scope.base.join(file));
                    state.open_file(path.as_deref(), || Ok(()))
                }
                "relais.bench.exam" => {
                    let db = Sources::open(&scope, false)?;
                    state.generate(&db.db, true, &a, || scope.role)
                }
                "relais.bench.start" => {
                    let start = state.start(&scope, 1, &a, || Ok(()))?;
                    run = text(&start, "runId").into();
                    assert!(crate::analytics::guid(&run));
                    assert!(ids.insert(run.clone()));
                    folder = PathBuf::from(text(&start, "folder"));
                    assert!(folder.starts_with(&scope.base) && folder.is_dir());
                    Ok(pick(&start, "total tuning shortProcess source rerank"))
                }
                "relais.bench.next" => {
                    let Some(turn) = state.prepare(&a, scope.role, 1)? else {
                        return state.done(&a);
                    };
                    let out = turn.run(&scope, || Ok(()))?;
                    let mut v = state.commit(out, 1, || Ok(()))?;
                    let n = v["index"].as_u64().unwrap();
                    let protected = fs::read(folder.join(format!("{n:03}-PRIVE.dpapi"))).unwrap();
                    let private: Value = workspace::unseal(&protected)?;
                    assert_eq!(private["evaluation"], v["row"]);
                    v["row"] = row(&v["row"]);
                    Ok(v)
                }
                "relais.bench.finish" => Ok(finished(
                    &state.finish(&scope, 1, &a, || Ok(()))?,
                    &run,
                    &folder,
                )),
                "relais.bench.save" => {
                    let raw = state.report(1)?;
                    dialogs += 1;
                    let dest = (c["save"] == true).then(|| scope.base.join("rapport-fictif.json"));
                    let mut v = host::save(raw, dest.as_deref(), || Ok(()))?;
                    if let Some(path) = dest {
                        assert_eq!(fs::read(&path).unwrap(), raw);
                        v["path"] = json!(path.file_name().unwrap().to_str().unwrap());
                    }
                    Ok(v)
                }
                _ => panic!("{op}"),
            }
        })();
        assert_eq!(c["dialogs"], dialogs, "{i} {op}");
        assert_eq!(
            got.as_ref().err().copied().unwrap_or_default(),
            text(c, "error"),
            "{i} {op}"
        );
        assert_eq!(fixed(got.unwrap_or(Value::Null)), c["answer"], "{i} {op}");
    }
}
#[test]
fn no_blind_publication_after_cancellation_changed_source_or_replay() {
    let (_root, scope) = isolated();
    let z = fixture();
    insert(&scope, &z);
    let mut state = State::default();
    let raw = z["files"]["petit.json"].as_str().unwrap().as_bytes();
    state.load("petit.json", raw, false).unwrap();
    let start = state
        .start(
            &scope,
            1,
            &json!({"source":"cache","searchOnly":true,"sheets":false,"documents":false}),
            || Ok(()),
        )
        .unwrap();
    assert_eq!(state.prepare(&start, Role::User, 1).err(), Some(DENIED));
    assert_eq!(state.prepare(&start, Role::Tech, 2).err(), Some(CHANGED));
    let prepare = || state.prepare(&start, Role::Tech, 1).unwrap().unwrap();
    assert_eq!(prepare().run(&scope, || Err(STOP)).err(), Some(STOP));
    let a = prepare().run(&scope, || Ok(())).unwrap();
    let b = prepare().run(&scope, || Ok(())).unwrap();
    let c = prepare().run(&scope, || Ok(())).unwrap();
    assert_eq!(state.commit(a, 1, || Err(CHANGED)), Err(CHANGED));
    assert_eq!(state.commit(b, 1, || Ok(())).unwrap()["index"], 1);
    assert_eq!(state.commit(c, 1, || Ok(())), Err(CHANGED));
    {
        let mut s = Sources::open(&scope, false).unwrap();
        paper::tests::insert(&mut s.db, 74001, 6);
    }
    assert_eq!(
        state
            .prepare(&start, Role::Tech, 1)
            .unwrap()
            .unwrap()
            .run(&scope, || Ok(()))
            .err(),
        Some(CHANGED)
    );
    let summary = state.finish(&scope, 1, &start, || Ok(())).unwrap();
    let summary: Value = serde_json::from_str(summary["report"].as_str().unwrap()).unwrap();
    assert_eq!(summary["sourcesStables"], false);
    assert_eq!(summary["complet"], false);
    assert_eq!(state.report(2), Err(CHANGED));
}
#[test]
fn withheld_words_and_exact_references_are_not_published() {
    let q = json!({"id":"a","confidentiel":true,"question":"Badge Orion","attendu":{"tousLesMots":"secret","unDesMots":["trace","rouleau"],"motsInterdits":"nom","ticketsCites":["1","2"],"citationsExactes":true,"sourcesMin":2,"solutionVerifiee":true,"abstention":false,"reponseModele":false,"dureeMaxSecondes":1}});
    let observation = reader::Observation {
        answer: "Trace • nom".into(),
        cited: vec!["2".into(), "3".into()],
        sources: vec![json!({}), json!({})],
        seconds: 1.5,
        ..Default::default()
    };
    let result = judge::row(&q, &observation, None, true);
    assert_eq!(result["verdict"], "echouee");
    assert_eq!(result["criteres"].as_array().unwrap().len(), 9);
    assert_eq!(
        result["criteres"][3]["obtenu"],
        "1 manquant(s), 1 inattendu(s)"
    );
    assert_eq!(result["ticketAttendu"], true);
    assert!(!result.to_string().contains("secret"));
    assert!(result["reponse"].get("texte").is_none());
    let public = judge::row(
        &json!({"id":"a","question":"Essai"}),
        &reader::Observation {
            answer: "https://example.test/privé fictif@example.test 192.0.2.1 01 02 03 04 05"
                .into(),
            ..Default::default()
        },
        None,
        true,
    );
    assert_eq!(public["reponse"]["texte"], "[lien] [adresse] [ip] [numéro]");
}
#[test]
fn overrides_are_per_run_and_cannot_inject_switches() {
    let e = reader::Engine::new(&json!({"searchOnly":true,"tuning":{"threads":3,"batch":64}}))
        .unwrap()
        .unwrap();
    assert_eq!(e.tuning_label(), "-t 3 -tb 3 -b 64 -ub 64");
    for invalid in [
        json!({"batch":64,"microBatch":128}),
        json!({"threads":"-m"}),
        json!({"commande":1}),
    ] {
        assert!(reader::Engine::new(&json!({"searchOnly":true,"tuning":invalid})).is_err());
    }
    let normal = reader::Engine::new(&json!({"searchOnly":true}))
        .unwrap()
        .unwrap();
    assert!(normal.tuning_label().is_empty());
}
