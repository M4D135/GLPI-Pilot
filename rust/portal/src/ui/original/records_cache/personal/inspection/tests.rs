use super::*;

fn reference() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/inspection-session.json"
    ))
    .unwrap()
}

fn binding() -> Binding {
    Binding {
        installation: crate::fixture::HOME.into(),
        ticket: 42,
        revision: 7,
        frame: 103,
        role: Role::Tech,
        live: true,
        locked: false,
        unresolved: false,
    }
}

fn project_fixture(rows: Value) -> Local<Value> {
    let binding = binding();
    let key = team::ticket_key(&Site::parse(&binding.installation).unwrap(), binding.ticket)?;
    project(&binding, &key, Role::Tech, rows)
}

#[test]
fn inspection_six_observed_forms_match_the_640_candidate_transformation() {
    let data = reference();
    let mut observed = project_fixture(data["forms"].clone()).unwrap();
    let mut ids = BTreeSet::new();
    for row in observed["candidates"].as_array_mut().unwrap() {
        let key = row["adapter"]["key"].as_str().unwrap();
        assert!(team::identifier(key) && ids.insert(key.to_string()));
        row["adapter"]["key"] = json!("");
        assert!(row.get("snapshot").is_none());
        assert!(row.get("structure").is_none());
    }
    assert_eq!(ids.len(), 6);
    assert_eq!(observed, data["result"]);
}

#[test]
fn inspection_refuses_untrusted_inputs_and_wrong_ticket_before_decoding() {
    let binding = binding();
    let key =
        team::ticket_key(&Site::parse(&binding.installation).unwrap(), binding.ticket).unwrap();
    assert_eq!(
        project(&binding, "absent", Role::Tech, json!([])),
        Err(WRONG)
    );
    assert_eq!(project(&binding, &key, Role::User, json!([])), Err(DENIED));
    assert_eq!(project(&binding, &key, Role::Admin, json!([])), Err(DENIED));
    for (locked, live, unresolved) in [
        (true, true, false),
        (false, false, false),
        (false, true, true),
    ] {
        let stale = Binding {
            locked,
            live,
            unresolved,
            ..binding.clone()
        };
        assert_eq!(project(&stale, &key, Role::Tech, json!([])), Err(WRONG));
    }
    assert_eq!(project_fixture(Value::Null), Err(CHANGED));
    assert_eq!(project_fixture(json!([])).unwrap()["candidates"], json!([]));
    let forms = reference()["forms"].clone();
    assert_eq!(
        project_fixture(Value::Array(vec![forms[0].clone(); 101])),
        Err(CHANGED)
    );
    for (field, bad) in [
        (
            "destination",
            json!("https://other.invalid/support/front/ticket.form.php"),
        ),
        (
            "destination",
            json!("https://glpi.invalid/support/front/ticket.form.php?id=43"),
        ),
        ("actionPath", json!("/support/front/ticket_user.form.php")),
        ("submitName", json!("delete")),
        ("selector", json!("invalid\nselector")),
        ("structure", json!("{}")),
        ("snapshot", json!("unexpected")),
        ("current", json!("texte non masqué")),
        (
            "choices",
            json!([{"label":"A","value":"1"},{"label":"B","value":"1"}]),
        ),
    ] {
        let mut rows = forms.clone();
        rows[0][field] = bad;
        assert_eq!(project_fixture(rows), Err(CHANGED), "{field}");
    }
    let mut rows = forms;
    rows[3]["current"] = json!("Ne jamais réafficher ce contenu");
    assert_eq!(project_fixture(rows), Err(CHANGED));
}

#[test]
fn inspection_recheck_ignores_only_fresh_random_keys() {
    let forms = &reference()["forms"];
    let prior = project_fixture(forms.clone()).unwrap();
    let second = project_fixture(forms.clone()).unwrap();
    assert_ne!(prior, second);
    assert_eq!(unchanged(&prior, second.clone()), Ok(()));
    for pointer in [
        "/ticketKey",
        "/candidates/0/adapter/structureHash",
        "/candidates/1/adapter/formSelector",
        "/candidates/0/choices/0/label",
        "/candidates/3/currentValue",
        "/candidates/4/otherFields",
    ] {
        let mut changed = second.clone();
        *changed.pointer_mut(pointer).unwrap() = json!("changed");
        assert_eq!(unchanged(&prior, changed), Err(CHANGED), "{pointer}");
    }
    let mut changed = second;
    changed["candidates"].as_array_mut().unwrap().swap(0, 1);
    assert_eq!(unchanged(&prior, changed), Err(CHANGED));
    let mut duplicate = prior.clone();
    duplicate["candidates"][1]["adapter"]["key"] = prior["candidates"][0]["adapter"]["key"].clone();
    assert_eq!(unchanged(&duplicate, prior), Err(CHANGED));
}

#[test]
fn inspection_expression_is_read_only_and_binds_its_target() {
    let script = expression(&binding());
    assert!(script.contains(r#""url":"https://glpi.invalid/support/front/ticket.form.php?id=42""#));
    for forbidden in [
        ".click(",
        ".submit(",
        ".requestSubmit(",
        "dispatchEvent(",
        "fetch(",
        "XMLHttpRequest",
        "document.cookie",
        "localStorage",
        "sessionStorage",
        "postMessage(",
        "window.open(",
    ] {
        assert!(!script.contains(forbidden), "{forbidden}");
    }
}
