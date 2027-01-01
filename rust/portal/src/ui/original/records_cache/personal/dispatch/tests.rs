//! These calls never authorize a real submission. The inputs replace two
//! inert preview positions and a read-only list of synthetic form observations.
use super::*;
use std::cell::Cell;

fn fixture() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../../../parity/confirmation-session.json"
    ))
    .unwrap()
}

fn setup(case: &Value) -> (LocalFileState, Value, Value) {
    let mut file = LocalFileState::new(
        "source fictive".into(),
        List::from_snapshot(
            vec!["ID".into(), "Titre".into()],
            vec![vec!["42".into(), "Observation A".into()]],
        )
        .unwrap(),
        false,
    );
    file.cached = case["cached"] == true;
    if !file.cached && case["mode"] != "file" {
        file.browser = Some("https://confirmation.invalid/glpi/".into());
    }
    let settings = json!({"portalUrl":case["portalUrl"],"activeSourceId":"isolated",
        "sources":[{"id":"isolated","url":case["portalUrl"]}]});
    let mut registry = case["registry"].clone();
    if case["copies"] == 500 {
        let receipt = registry["receipts"][0].clone();
        registry["receipts"] = Value::Array(vec![receipt; 500]);
    } else {
        assert_eq!(case["copies"], 1);
    }
    (file, settings, registry)
}
fn work<'a>(case: &Value, file: &'a LocalFileState, settings: &'a Value, role: Role) -> Work<'a> {
    Work {
        role,
        revision: case["revision"].as_u64().unwrap(),
        file: (case["mode"] != "noSource").then_some(file),
        settings,
        auto_read: false,
        identity: "",
        now: DateTime::parse_from_rfc3339("2026-01-18T12:32:56+01:00").unwrap(),
    }
}
fn binding(work: &Work<'_>) -> Binding {
    Binding {
        installation: "https://confirmation.invalid/glpi/".into(),
        ticket: 42,
        revision: work.revision,
        frame: 103,
        role: work.role,
        live: true,
        locked: false,
        unresolved: false,
    }
}
fn arguments(call: &Value) -> Value {
    let mut args = call["input"].clone();
    match call["shape"].as_str().unwrap() {
        "" | "omitted" => {}
        "null" => args["token"] = Value::Null,
        "wrongType" => args["token"] = json!(1),
        "tooLong" => args["token"] = json!(format!("{}😀", "x".repeat(63))),
        "first" | "expired" => args["token"] = json!("first"),
        "absent" => args["token"] = json!("absent"),
        "longValue" => args["value"] = json!(format!("{}😀", "x".repeat(19999))),
        other => panic!("Unexpected test input {other}"),
    }
    args
}
fn observations(rows: &Value, page: &str) -> Vec<Value> {
    let mut forms = rows.as_array().unwrap().clone();
    match page {
        "normal" => {}
        "absent" => forms.clear(),
        "changed" => {
            for f in &mut forms {
                f["structure"] = json!(format!("{} ", f["structure"].as_str().unwrap()));
            }
        }
        "ambiguous" => forms.extend_from_within(..),
        "private" | "public" | "unknown" => {
            for f in &mut forms {
                f["visibility"] = json!(page);
            }
        }
        _ => panic!("Unexpected page shape"),
    }
    forms
}

fn preview_call(
    ctx: &Context<'_, '_>,
    case: &Value,
    call: &Value,
    forms: &Value,
    ordinal: usize,
    slots: &Cell<[bool; 2]>,
) -> Local<Value> {
    let page = call["page"].as_str().unwrap();
    let mut inspections = 0;
    // The test prefix and fixed clock are exactly the deterministic values
    // substituted by the C# probe after it verifies the generated preview.
    let key = format!("0123456789ab{ordinal:020x}");
    let result = ctx.preview(
        &arguments(call),
        &case["inspection"],
        || slots.set([false; 2]),
        |adapter| {
            assert_eq!(slots.get(), [false; 2]);
            assert_eq!(adapter["key"], call["input"]["adapterKey"]);
            if page == "closed" {
                return Err(
                    "La fiche GLPI n’est plus ouverte. Inspectez à nouveau son formulaire.",
                );
            }
            inspections += 1;
            Ok((binding(ctx.work), observations(forms, page)))
        },
        key.clone(),
    );
    assert_eq!(call["inspectors"], inspections);
    let pending = result?;
    assert_eq!(pending.key, call["input"]["ticketKey"]);
    assert_eq!(pending.revision, ctx.work.revision);
    assert_eq!(
        pending.expires,
        ctx.work.now + chrono::TimeDelta::seconds(120)
    );
    let mut answer = pending.response;
    let fields = answer.as_object_mut().unwrap();
    assert_eq!(fields.remove("token").unwrap(), key);
    let expiry = fields.remove("expiresAt").unwrap();
    assert_eq!(
        instant(&expiry),
        Some(ctx.work.now + chrono::TimeDelta::seconds(120))
    );
    assert_eq!(
        answer["after"]
            .as_str()
            .unwrap()
            .ends_with("\n\n[Référence GLPI Pilot : 0123456789ab]"),
        call["reads"] == 1
    );
    Ok(answer)
}

fn refused_confirmation(
    ctx: &Context<'_, '_>,
    call: &Value,
    slots: &Cell<[bool; 2]>,
) -> Local<Value> {
    let outcome = ctx.consume(&arguments(call), |id| {
        let (position, number) = match id {
            "first" => (0, call["slotTicket"].as_str().unwrap()),
            "second" => (1, "45"),
            _ => return None,
        };
        let mut available = slots.get();
        if !available[position] {
            return None;
        }
        available[position] = false;
        slots.set(available);
        let row = ctx.doc["tickets"]
            .as_array()
            .unwrap()
            .iter()
            .find(|r| r["id"] == number)
            .unwrap();
        let delta = if position == 0 && call["shape"] == "expired" {
            -5
        } else {
            5
        };
        Some((
            row["key"].as_str().unwrap().to_owned(),
            ctx.work.now + chrono::TimeDelta::minutes(delta),
            (),
        ))
    });
    assert!(
        outcome.is_err(),
        "No confirmation in this fixture may authorize a submission"
    );
    outcome.map(|()| Value::Null)
}

#[test]
fn dispatch_replays_87_640_calls_and_the_lifetime_of_both_preview_slots() {
    let data = fixture();
    let mut count = 0;
    let mut confirmations = 0;
    let mut errors = 0;
    let mut successes = 0;
    for case in data["cases"].as_array().unwrap() {
        let (file, settings, registry) = setup(case);
        for call in case["calls"].as_array().unwrap() {
            count += 1;
            let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
            let work = work(case, &file, &settings, role);
            let ctx = Context {
                work: &work,
                doc: &case["doc"],
                session: &case["session"],
                registry: &registry,
            };
            let slots = Cell::new([true; 2]);
            let result = match call["op"].as_str().unwrap() {
                "workplace.actions.confirm" => {
                    confirmations += 1;
                    refused_confirmation(&ctx, call, &slots)
                }
                "workplace.actions.preview" => {
                    preview_call(&ctx, case, call, &data["forms"], count, &slots)
                }
                _ => panic!("Unexpected confirmation operation"),
            };
            assert_eq!(
                json!(slots.get()),
                call["remaining"],
                "slot state at {count}"
            );
            match result {
                Err(error) => {
                    errors += 1;
                    assert!(
                        call["result"].is_null(),
                        "unexpected refusal at {count}: {error}"
                    );
                    assert_eq!(
                        error,
                        call["error"].as_str().unwrap(),
                        "case {}, call {count}",
                        case["mode"]
                    );
                }
                Ok(answer) => {
                    successes += 1;
                    assert_eq!(call["error"], "");
                    assert_eq!(
                        answer, call["result"],
                        "case {}, call {count}",
                        case["mode"]
                    );
                }
            }
        }
    }
    assert_eq!((count, confirmations, successes, errors), (87, 35, 11, 76));
}

#[test]
fn dispatch_expiry_at_the_current_instant_consumes_once_and_never_grants_confirmation() {
    let case = &fixture()["cases"][0];
    let (file, settings, registry) = setup(case);
    let work = work(case, &file, &settings, Role::Admin);
    let ctx = Context {
        work: &work,
        doc: &case["doc"],
        session: &case["session"],
        registry: &registry,
    };
    let key = case["inspection"]["ticketKey"].as_str().unwrap();
    let args = json!({"ticketKey":key,"token":"first","confirmed":true});
    let mut slot = Some((key.to_owned(), work.now, ()));
    for _ in 0..2 {
        let result = ctx.consume(&args, |handle| {
            assert_eq!(handle, "first");
            slot.take()
        });
        assert_eq!(result, Err(EXPIRED));
        assert!(slot.is_none());
    }
}

#[test]
fn dispatch_rejects_an_unavailable_source_or_dossier_before_accessing_any_form() {
    let case = &fixture()["cases"][0];
    let (file, settings, registry) = setup(case);
    for role in [Role::User, Role::Tech, Role::Admin] {
        let work = work(case, &file, &settings, role);
        let mut session = case["session"].clone();
        session["provenance"]["searchVerified"] = json!(role != Role::Tech);
        let ctx = Context {
            work: &work,
            doc: &case["doc"],
            session: &session,
            registry: &registry,
        };
        let key = if role == Role::Admin {
            "missing"
        } else {
            case["inspection"]["ticketKey"].as_str().unwrap()
        };
        let args = json!({"ticketKey":key,"adapterKey":"followup","value":"Exemple local"});
        let attempt = ctx.preview(
            &args,
            &case["inspection"],
            || panic!("Unauthorized preview cleared existing work"),
            |_| panic!("Unexpected form access"),
            "0123456789ab00000000000000000000".into(),
        );
        let expected = match role {
            Role::User => DENIED,
            Role::Tech => CURRENT,
            Role::Admin => MISSING,
        };
        assert_eq!(attempt.err(), Some(expected));
    }
}

#[test]
fn atelier_rp02_bind_the_intended_audience_to_the_observed_form_before_preview() {
    let data = fixture();
    let case = &data["cases"][0];
    let (file, settings, registry) = setup(case);
    let work = work(case, &file, &settings, Role::Tech);
    let ctx = Context {
        work: &work,
        doc: &case["doc"],
        session: &case["session"],
        registry: &registry,
    };
    for kind in ["followup", "task"] {
        let call = case["calls"]
            .as_array()
            .unwrap()
            .iter()
            .find(|c| c["input"]["adapterKey"] == kind && c["result"]["audience"].is_string())
            .unwrap();
        let mut incomplete = arguments(call);
        incomplete["expectedVisibility"] = json!("public");
        incomplete["value"] = json!("Intervention le {{date prévue}}");
        assert_eq!(
            ctx.preview(
                &incomplete,
                &case["inspection"],
                || {},
                |_| panic!("lecture prématurée"),
                team::guid().unwrap()
            )
            .err(),
            Some("Complétez les champs du modèle avant de préparer l’aperçu.")
        );
        for page in ["public", "private", "unknown"] {
            for wanted in ["private", "public", "", "unknown"] {
                let mut a = arguments(call);
                a["expectedVisibility"] = json!(wanted);
                let mut cleared = false;
                let result = ctx.preview(
                    &a,
                    &case["inspection"],
                    || cleared = true,
                    |_| Ok((binding(&work), observations(&data["forms"], page))),
                    team::guid().unwrap(),
                );
                assert!(cleared);
                if wanted == page && page != "unknown" {
                    let pending = result.unwrap();
                    assert_eq!(pending.response["verifiedVisibility"], page);
                    assert_eq!(
                        pending.response["audience"],
                        if page == "public" {
                            "Visible par le demandeur"
                        } else {
                            "Privé : le demandeur ne verra pas ce message"
                        }
                    );
                } else {
                    assert_eq!(result.err(), Some(AUDIENCE));
                }
            }
        }
    }
}
