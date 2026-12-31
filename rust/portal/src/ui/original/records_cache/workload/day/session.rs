//! The reference probe checks intervals, not a particular wall-clock instant.
//! Its reminders and deadlines are deliberately in 2000 and 2099.
use super::*;
use crate::ui::original::preferences;
use glpi_pilot::copies::lists::List;

fn reference() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/day-session.json").trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

fn fixture(case: &Value, run: impl FnOnce(&mut Context<'_>)) {
    let mode = text(case, "mode");
    let mut file = LocalFileState::new(
        "source fictive".into(),
        List::from_snapshot(
            serde_json::from_value(case["headers"].clone()).unwrap(),
            serde_json::from_value(case["rows"].clone()).unwrap(),
        )
        .unwrap(),
        false,
    );
    file.mapping =
        demo::correspondance::State::restored(&json!({"columnMappings":case["mappings"]})).unwrap();
    let mut settings = preferences::defaults();
    settings["portalUrl"] = case["home"].clone();
    if mode != "file" && mode != "noSource" {
        file.browser = case["home"].as_str().map(str::to_owned);
    }
    let catalog = if mode == "noSource" {
        Vec::new()
    } else {
        file.dispatch_catalog(&settings).unwrap()
    };
    let extracted = text(case, "extractedAt");
    let opened = timestamp(extracted).unwrap().naive_local();
    let session = if mode == "file" {
        json!({"fileReadComplete":true})
    } else {
        json!({"sourceKind":"browser","complete":case["complete"],"provenance":{"scopeVerified":true}})
    };
    let data = Source::local(&file.table, &session, "", opened, &file.mapping);
    let mut ctx = Context {
        data: (mode != "noSource").then_some(&data),
        catalog: &catalog,
        extracted_at: extracted,
        identity: text(case, "personalTechnician"),
        historical: mode != "noSource",
        today: opened.date(),
        revision: case["revision"].as_u64().unwrap(),
    };
    run(&mut ctx)
}

fn clock() -> Instant {
    timestamp("2026-12-30T12:00:00+01:00").unwrap()
}

fn changes(doc: &Value) -> Value {
    Value::Array(list(doc,"tickets").iter().map(|p|json!({
        "key":p["key"],"waitingFor":p["waitingFor"],"corrected":!p["waitingCorrectedAt"].is_null()
    })).collect())
}

#[test]
fn day_640_replays_43_personal_scopes_handover_and_correction_calls() {
    let reference = reference();
    let cases = list(&reference, "cases");
    assert_eq!(cases.len(), 4);
    let mut total = 0;
    for case in cases {
        let mode = text(case, "mode");
        fixture(case, |ctx| {
            let mut doc = case["doc"].clone();
            let input = Input {
                now: clock(),
                previous: &case["doc"],
                scope: "",
                tours: &[],
                actions: &Value::Null,
            };
            for (i, step) in list(case, "calls").iter().enumerate() {
                let op = text(step, "op");
                let role = Role::parse(text(step, "role")).unwrap();
                let before = doc.clone();
                let (mut output, error) =
                    match request(ctx, role, op, &step["input"], &mut doc, &input) {
                        Ok(answer) => (answer, ""),
                        Err(error) => (Value::Null, error),
                    };
                if let Some(fields) = output.as_object_mut()
                    && fields.contains_key("now")
                {
                    let now = timestamp(fields.remove("now").unwrap().as_str().unwrap()).unwrap();
                    let end = timestamp(fields.remove("end").unwrap().as_str().unwrap()).unwrap();
                    assert_eq!(now, input.now);
                    let duration = end - now;
                    assert_eq!(duration, chrono::Duration::hours(duration.num_hours()));
                    fields.insert("hours".into(), json!(duration.num_hours()));
                }
                let changed = doc != before;
                assert_eq!(error, step["error"], "{mode} {i} {op}");
                assert_eq!(output, step["result"], "{mode} {i} {op}");
                assert_eq!(changed, step["changed"], "{mode} {i} {op}");
                assert_eq!(usize::from(changed), step["events"], "{mode} {i} {op}");
                assert!(!output.to_string().contains("INTERNE"));
                if changed {
                    assert_eq!(changes(&doc), step["state"], "{mode} {i} {op}");
                    doc = serde_json::from_slice(&serde_json::to_vec(&doc).unwrap()).unwrap();
                }
                total += 1;
            }
        });
    }
    assert_eq!(total, 43)
}

#[test]
fn day_compare_only_the_previous_verified_observation_and_do_not_save_archives() {
    let reference = reference();
    let case = &reference["cases"][0];
    fixture(case, |ctx| {
        let mut doc = case["doc"].clone();
        let k = &doc["tickets"][0]["key"];
        let scope = "a".repeat(64);
        let previous = json!({"dayBaselineScope":scope,"dayBaselineAt":"2026-10-19T13:00:00+00:00",
            "dayBaseline":[{"key":k,"status":"Nouveau","due":"","mine":false}]});
        let tours = [
            json!({"date":"2026-10-22","technicianKey":"ANA","name":"Nord","startTime":"09:00","note":"INTERNE"}),
            json!({"date":"2026-10-22","technicianKey":"AUTRE","name":"Privé"}),
            json!({"date":"2026-10-21","technicianKey":"ANA","name":"Hier"}),
        ];
        let mut input = Input {
            now: clock(),
            previous: &previous,
            scope: &scope,
            tours: &tours,
            actions: &Value::Null,
        };
        let read = |ctx: &Context<'_>, doc: &mut Value, input: &Input<'_>| {
            request(
                ctx,
                Role::Admin,
                "workplace.day.get",
                &json!({}),
                doc,
                input,
            )
            .unwrap()
        };
        let archived = read(ctx, &mut doc, &input);
        assert_eq!(doc, case["doc"]);
        assert_eq!(list(&archived, "tours").len(), 1);
        assert_eq!(archived["tours"][0]["name"], "Nord");
        assert!(archived["tours"][0].get("note").is_none());
        ctx.historical = false;
        let observed = read(ctx, &mut doc, &input);
        let lines = list(&observed["briefing"], "lines");
        for kind in [
            "Affectation",
            "Apparition",
            "État modifié",
            "Échéance modifiée",
        ] {
            assert!(lines.iter().any(|r| r["kind"] == kind), "{kind}");
        }
        assert_eq!(doc["dayBaselineScope"], scope);
        assert!(
            list(&doc, "dayBaseline")
                .iter()
                .all(|v| v.get("notes").is_none() && v.get("url").is_none())
        );
        let written = doc.clone();
        let again = read(ctx, &mut doc, &input);
        assert_eq!(again, observed);
        assert_eq!(doc, written);
        input.scope = "";
        let isolated = read(ctx, &mut doc, &input);
        assert!(
            !list(&isolated["briefing"], "lines")
                .iter()
                .any(|r| r["kind"] == "Affectation")
        );
        assert_eq!(doc, written)
    })
}

#[test]
fn day_unreadable_or_stale_followup_evidence_never_overrides_an_observed_action() {
    let reference = reference();
    let case = &reference["cases"][0];
    fixture(case, |ctx| {
        let mut doc = case["doc"].clone();
        let key = text(&doc["tickets"][3], "key").to_owned();
        let mut cache = json!({});
        cache[&key] = json!({"read":"2026-10-23T12:00:00+00:00",
            "action":{"role":"requester","at":"2026-10-23T11:00:00","action":"unknown"}});
        let read = |ctx: &Context<'_>, doc: &mut Value, actions: &Value| {
            let input = Input {
                now: clock(),
                previous: &Value::Null,
                scope: "",
                tours: &[],
                actions,
            };
            let response = request(
                ctx,
                Role::Tech,
                "workplace.day.handover",
                &json!({"revision":ctx.revision}),
                doc,
                &input,
            )
            .unwrap();
            list(&response, "items")
                .iter()
                .find(|r| r["id"] == "14")
                .unwrap()["inferred"]
                .clone()
        };
        assert_eq!(read(ctx, &mut doc, &cache), "supplier");
        ctx.historical = false;
        assert_eq!(read(ctx, &mut doc, &cache), "team");
        cache[&key]["action"] = Value::Null;
        assert_eq!(read(ctx, &mut doc, &cache), "unknown");
        cache[&key]["read"] = json!("2026-10-01T12:00:00+00:00");
        assert_eq!(read(ctx, &mut doc, &cache), "supplier");
        assert_eq!(doc, case["doc"]);
    })
}
