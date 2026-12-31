use super::*;

const COPY: &str = "workplace.draft.copy";
const COMPOSE: &str = "workplace.draft.compose";
const UNCHANGED: &str = "Presse-papiers de test inchangé";

fn reference() -> Value {
    serde_json::from_str(
        include_str!("../../../../../../../parity/drafting-session.json")
            .trim_start_matches('\u{feff}'),
    )
    .unwrap()
}

#[test]
fn drafting_640_replays_55_compositions_copies_failures_and_saves() {
    let seed = reference();
    let mut count = 0;
    for case in seed["cases"].as_array().unwrap() {
        let mode = case["mode"].as_str().unwrap();
        let mut doc = case["doc"].clone();
        for (i, step) in case["calls"].as_array().unwrap().iter().enumerate() {
            count += 1;
            let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
            let op = step["op"].as_str().unwrap();
            let mut args = step["input"].clone();
            if step["large"] == true {
                for name in ["findings", "action", "nextStep"] {
                    args[name] = json!("z".repeat(6000));
                }
            }
            let key = args["ticketKey"].as_str().unwrap_or_default();
            let detail = &case["details"][key];
            let mut expected = doc.clone();
            let mut clipboard = json!(UNCHANGED);
            let mut events = json!([]);
            let (response, error) = match request(role, op, &args, &mut doc, detail) {
                Ok(mut answer) => {
                    if op == COPY {
                        clipboard = answer.as_object_mut().unwrap().remove("_text").unwrap();
                    }
                    if host::writes(op, &args) {
                        events = json!([{"name":"workplace.changed","data":{"revision":case["revision"]}}]);
                        let n = index(&expected, &args).unwrap();
                        expected["tickets"][n]["followupDraft"] = step["result"]["text"].clone();
                    }
                    (answer, "")
                }
                Err(error) => (Value::Null, error),
            };
            assert_eq!(error, step["error"], "{mode} {i} {op}");
            assert_eq!(response, step["result"], "{mode} {i} {op}");
            assert_eq!(events, step["events"], "{mode} {i} {op}");
            assert_eq!(clipboard, step["clipboard"], "{mode} {i} {op}");
            assert!(!clipboard.to_string().contains("NOTE-PRIVÉE"));
            assert_eq!(doc, expected, "unrelated state changed in {mode} {i} {op}");
            doc = serde_json::from_slice(&serde_json::to_vec(&doc).unwrap()).unwrap();
        }
    }
    assert_eq!(count, 55);
}

#[test]
fn drafting_honors_the_exact_windows_utf16_limit_before_line_endings_are_normalized() {
    let seed = reference();
    let initial = &seed["cases"][0]["doc"];
    let draft = &initial["tickets"][0];
    let input =
        json!({"ticketKey":draft["key"],"findings":"😀".repeat(3000),"action":"Essai\r\nétapes"});
    let piece = body(draft, &Value::Null, &input).unwrap();
    let remaining = MAX - piece.encode_utf16().count() - 2;
    for extra in [0, 1] {
        let mut doc = initial.clone();
        let existing = "a".repeat(remaining + extra);
        doc["tickets"][0]["followupDraft"] = json!(existing);
        let before = doc.clone();
        let response = request(Role::Admin, COMPOSE, &input, &mut doc, &Value::Null);
        if extra > 0 {
            assert_eq!(response, Err(APPEND));
            assert_eq!(doc, before);
        } else {
            let expected = format!("{existing}\n\n{}", piece.replace("\r\n", "\n"));
            assert_eq!(response.unwrap()["text"], expected);
            assert_eq!(
                request(Role::Admin, COPY, &input, &mut doc, &Value::Null).unwrap()["_text"],
                expected
            );
        }
    }
}

#[test]
fn drafting_rejects_a_foreign_body_and_never_takes_clipboard_content_from_arguments() {
    let seed = reference();
    let case = &seed["cases"][0];
    let mut doc = case["doc"].clone();
    let initial = doc.clone();
    let row = &initial["tickets"][1];
    let foreign = &case["details"][initial["tickets"][2]["key"].as_str().unwrap()];
    assert!(foreign.is_object());
    let args = json!({"ticketKey":row["key"],"contextRows":[0],"text":"forged","_text":"forged","detail":foreign});
    assert!(request(Role::Tech, COMPOSE, &args, &mut doc, foreign).is_err());
    assert_eq!(
        request(Role::Tech, COMPOSE, &args, &mut doc, &Value::Null),
        Err(STALE)
    );
    let copied = request(Role::Tech, COPY, &args, &mut doc, &Value::Null).unwrap();
    assert_eq!(copied["_text"], row["followupDraft"]);
    assert_eq!(doc, initial);
}

#[test]
fn save_then_copy_uses_the_stored_normalized_draft_after_reopening() {
    let save = "workplace.draft.save";
    let args = json!({"ticketKey":"synthetic","text":"  Diagnostic\r\nSuite  "});
    let mut doc = json!({"tickets":[{"key":"synthetic","followupDraft":"ancien"},{"key":"other","followupDraft":"ne pas toucher"}]});
    let old = doc.clone();
    assert!(host::writes(save, &args));
    assert_eq!(
        request(Role::User, save, &args, &mut doc, &Value::Null),
        Err(DENIED)
    );
    assert_eq!(doc, old);
    assert_eq!(
        request(Role::Tech, save, &args, &mut doc, &Value::Null),
        Ok(json!({"saved":true}))
    );
    let mut reopened: Value = serde_json::from_slice(&serde_json::to_vec(&doc).unwrap()).unwrap();
    assert_eq!(
        request(Role::Admin, COPY, &args, &mut reopened, &Value::Null).unwrap()["_text"],
        "Diagnostic\nSuite"
    );
    for invalid in [json!("😀".repeat(10_001)), json!("bad\u{0}text"), json!(42)] {
        let input = json!({"ticketKey":"synthetic","text":invalid});
        assert!(request(Role::Admin, save, &input, &mut reopened, &Value::Null).is_err());
        assert_eq!(reopened, doc);
    }
    request(
        Role::Tech,
        save,
        &json!({"ticketKey":"synthetic","text":""}),
        &mut reopened,
        &Value::Null,
    )
    .unwrap();
    assert_eq!(reopened["tickets"][0]["followupDraft"], "");
    assert_eq!(reopened["tickets"][1], old["tickets"][1]);
}
