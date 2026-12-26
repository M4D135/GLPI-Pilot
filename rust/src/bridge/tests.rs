use super::*;
use std::sync::mpsc;
use std::thread;

const SOURCE: &str = "https://glpi-pilot.local/index.html";
const OPS: &[&str] = &[
    "test.read",
    "test.wait",
    "operations.cancel",
    "app.closeReady",
];
const READ: &str = r#"{"id":"pabcd_1","op":"test.read","args":{"text":"<script>x</script>"}}"#;
const CANCEL: &str = r#"{"type":"cancel","id":"pabcd_1"}"#;

fn decode(text: &str) -> Value {
    serde_json::from_str(text).unwrap()
}

fn run(bridge: &WebBridge, text: &str) -> PendingCall {
    let Admission::Run(call) = bridge.receive(SOURCE, text) else {
        panic!("call refused")
    };
    call
}

fn rejection(bridge: &WebBridge, text: &str) -> Value {
    let Admission::Reply(text) = bridge.receive(SOURCE, text) else {
        panic!("expected rejection")
    };
    decode(&text)
}

#[test]
fn webview_source_is_a_trusted_argument_not_a_field() {
    assert!(is_local(SOURCE));
    assert!(is_local("HTTPS://GLPI-PILOT.LOCAL:443/?a=b#c"));
    for source in [
        "",
        "http://glpi-pilot.local",
        "https://glpi-pilot.local.attacker/",
        "https://glpi-pilot.local:444/",
        "https://glpi-pilot.local@attacker/",
        "https://user:pw@glpi-pilot.local/",
        "https://glpi-pilot.local\\@attacker/",
        "https://attacker/?https://glpi-pilot.local/",
        "file:///index.html",
    ] {
        assert_eq!(parse_request(source, READ, OPS).unwrap_err().reply(), None);
    }
    let bridge = WebBridge::new(OPS);
    let call = run(&bridge, READ);
    assert!(matches!(
        bridge.receive("https://elsewhere/", CANCEL),
        Admission::Ignore
    ));
    let text = call
        .execute(|op, args, ct| {
            assert_eq!(op, "test.read");
            ct.check()?;
            Ok(args.clone())
        })
        .unwrap();
    assert_eq!(
        decode(&text),
        json!({"id":"pabcd_1","ok":true,"result":{"text":"<script>x</script>"}})
    );
}

#[test]
fn webview_envelopes_round_trip_with_all_parameter_types() {
    for text in [
        READ,
        CANCEL,
        r#"{"op":"test.read","args":{"x":[null,true,-1,2.1,4,{"é":"💬"}]},"id":"a-B_9"}"#,
    ] {
        let request = parse_request(SOURCE, text, OPS).unwrap();
        assert_eq!(serde_json::to_value(request).unwrap(), decode(text));
    }
    let data = json!({"received":1});
    assert_eq!(
        decode(&event("operation.progress", data.clone()).unwrap()),
        json!({"type":"event","name":"operation.progress","data":data})
    );
}

#[test]
fn reject_ambiguous_documents_without_echoing_an_id() {
    let bridge = WebBridge::new(OPS);
    for text in [
        "false",
        "[]",
        "{}",
        "{",
        r#"{"id":"a"}{}"#,
        r#"{"id":"é"}"#,
        r#"{"id":"x\n"}"#,
        r#"{"id":12}"#,
        r#"{"id":""}"#,
        r#"{"id":"a","ID":"b","op":"test.read","args":{}}"#,
        r#"{"id":"a","op":"test.read","args":{"x":1,"x":2}}"#,
        r#"{"id":"a","op":"test.read","args":{"array":[{"É":1,"\u00e9":2}]}}"#,
        r#"{"id":"a","op":"test.read","args":{"x":1,"\u0058":2}}"#,
    ] {
        assert_eq!(
            rejection(&bridge, text),
            json!({"type":"event","name":"bridge.rejected","data":{"code":"INVALID_REQUEST"}})
        );
    }
    let id = |size| READ.replace("pabcd_1", &"a".repeat(size));
    assert!(parse_request(SOURCE, &id(80), OPS).is_ok());
    assert_eq!(
        parse_request(SOURCE, &id(81), OPS),
        Err(Rejection::InvalidMessage)
    );
}

#[test]
fn exact_registry_and_envelope_required_before_execution() {
    let bridge = WebBridge::new(OPS);
    for text in [
        r#"{"id":"a","op":"System.IO.File.Delete","args":{}}"#,
        r#"{"id":"a","op":"TEST.read","args":{}}"#,
        r#"{"id":"a","op":"test.read","args":[]}"#,
        r#"{"id":"a","op":"test.read","args":{},"extra":true}"#,
        r#"{"id":"a","type":"cancel","args":{}}"#,
        r#"{"id":"a","op":"test.read"}"#,
    ] {
        let result = rejection(&bridge, text);
        assert_eq!(result["error"]["code"], "INVALID_REQUEST");
        assert_eq!(result["id"], "a");
        assert_eq!(result["ok"], false);
        assert!(!result.to_string().contains("File.Delete"));
    }
    let bridge = WebBridge::new(&["test.read"]);
    let call = run(&bridge, READ);
    let denied = rejection(&bridge, r#"{"id":"a","op":"operations.cancel","args":{}}"#);
    assert_eq!(denied["error"]["code"], "INVALID_REQUEST");
    assert!(
        decode(
            &call
                .execute(|_, _, ct| {
                    ct.check()?;
                    Ok(Value::Null)
                })
                .unwrap()
        )["ok"]
            .as_bool()
            .unwrap()
    );
}

#[test]
fn character_and_container_limits_include_the_envelope() {
    let nested = |n| {
        READ.replace(
            r#""<script>x</script>""#,
            &format!("{}0{}", "[".repeat(n), "]".repeat(n)),
        )
    };
    assert!(parse_request(SOURCE, &nested(46), OPS).is_ok());
    assert_eq!(
        parse_request(SOURCE, &nested(47), OPS),
        Err(Rejection::InvalidMessage)
    );
    let mut text = READ.replace("x</script>", "💬</script>");
    text.push_str(&" ".repeat(MAX_MESSAGE_CHARACTERS - text.encode_utf16().count()));
    assert!(parse_request(SOURCE, &text, OPS).is_ok());
    text.push(' ');
    assert_eq!(
        parse_request(SOURCE, &text, OPS),
        Err(Rejection::InvalidMessage)
    );
    let deep = (0..48).fold(Value::Null, |v, _| Value::Array(vec![v]));
    assert_eq!(
        decode(&reply("a", Ok(deep)))["error"]["code"],
        "OPERATION_FAILED"
    );
}

#[test]
fn oversize_response_and_event_do_not_escape_to_webview() {
    let payload = || Value::String("x".repeat(MAX_RESULT_CHARACTERS));
    let response = reply("a", Ok(payload()));
    assert_eq!(decode(&response)["error"]["code"], "OPERATION_FAILED");
    assert!(response.len() < 500);
    assert!(event("operation.progress", payload()).is_err());
}

#[test]
fn completion_cancel_and_id_reuse_are_isolated() {
    let bridge = WebBridge::new(OPS);
    for _ in 0..50 {
        let call = run(&bridge, READ);
        assert_eq!(
            rejection(&bridge, READ)["data"]["code"],
            "DUPLICATE_REQUEST"
        );
        thread::scope(|scope| {
            let worker = scope.spawn(move || {
                call.execute(|_, _, ct| {
                    ct.check()?;
                    Ok(Value::Null)
                })
                .unwrap()
            });
            for _ in 0..5 {
                assert!(matches!(bridge.receive(SOURCE, CANCEL), Admission::Ignore));
            }
            let response = decode(&worker.join().unwrap());
            assert!(response["ok"] == true || response["error"]["code"] == "CANCELLED");
        });
    }
    let call = run(&bridge, READ);
    assert!(matches!(bridge.receive(SOURCE, CANCEL), Admission::Ignore));
    let response = call
        .execute(|_, _, _| panic!("cancelled operation entered handler"))
        .unwrap();
    assert_eq!(decode(&response)["error"]["code"], "CANCELLED");
    let restarted = run(&bridge, READ);
    assert_eq!(
        decode(
            &restarted
                .execute(|_, _, ct| {
                    ct.check()?;
                    Ok(Value::Null)
                })
                .unwrap()
        )["ok"],
        true
    );
}

#[test]
fn full_queue_reserves_control_and_cancels_active_and_waiting_calls() {
    let bridge = WebBridge::new(OPS);
    let (tx, rx) = mpsc::channel();
    let first = run(&bridge, READ);
    let worker = thread::spawn(move || {
        first
            .execute(|_, _, ct| {
                tx.send(ct.clone()).unwrap();
                while !ct.is_cancelled() {
                    thread::park_timeout(std::time::Duration::from_millis(1));
                }
                Err(OperationError::Cancelled)
            })
            .unwrap()
    });
    let token = rx.recv().unwrap();
    let waiting: Vec<_> = (1..MAX_PENDING)
        .map(|i| run(&bridge, &READ.replace("pabcd_1", &i.to_string())))
        .collect();
    assert_eq!(
        rejection(&bridge, &READ.replace("pabcd_1", "overflow"))["error"]["code"],
        "INVALID_REQUEST"
    );
    let control = run(
        &bridge,
        r#"{"id":"stop","op":"operations.cancel","args":{}}"#,
    );
    assert!(token.is_cancelled());
    assert_eq!(control.operation(), "operations.cancel");
    let response = control
        .execute(|_, _, ct| {
            ct.check()?;
            Ok(json!({"cancelled":true}))
        })
        .unwrap();
    assert_eq!(decode(&response)["ok"], true);
    assert_eq!(
        decode(&worker.join().unwrap())["error"]["code"],
        "CANCELLED"
    );
    for call in waiting {
        let text = call.execute(|_, _, _| panic!("queued mutation")).unwrap();
        assert_eq!(decode(&text)["error"]["code"], "CANCELLED");
    }
}

#[test]
fn shutdown_cancels_and_waits_for_cleanup_then_silences_messages() {
    let bridge = WebBridge::new(OPS);
    let (tx, rx) = mpsc::channel();
    let call = run(&bridge, READ);
    let worker = thread::spawn(move || {
        call.execute(|_, _, ct| {
            tx.send("entered").unwrap();
            while !ct.is_cancelled() {
                thread::park_timeout(std::time::Duration::from_millis(1));
            }
            tx.send("cleaned").unwrap();
            Err(OperationError::Cancelled)
        })
    });
    assert_eq!(rx.recv().unwrap(), "entered");
    assert!(bridge.shutdown());
    assert_eq!(rx.try_recv().unwrap(), "cleaned");
    assert!(worker.join().unwrap().is_none());
    assert!(matches!(bridge.receive(SOURCE, READ), Admission::Ignore));
    assert!(bridge.publish("app.error", Value::Null).unwrap().is_none());
    assert!(bridge.shutdown());
}

#[test]
fn delayed_close_is_a_warning_and_late_approval_is_consumed_once() {
    let mut close = CloseHandshake::default();
    assert!(!close.try_reply(None, true) && !close.try_reply(Some(""), true));
    let token = close.request([1; 16]).unwrap();
    assert_eq!(token.len(), 32);
    assert!(close.request([2; 16]).is_none() && !close.try_reply(Some("wrong"), true));
    assert_eq!(CLOSE_DELAY.as_secs(), 15);
    assert!(close.mark_delayed(&token) && !close.mark_delayed(&token) && !close.ready());
    let bridge = WebBridge::new(OPS);
    for (allow, ok) in [
        (json!("true"), false),
        (json!(true), true),
        (json!(true), false),
    ] {
        let msg = json!({"id":"close","op":"app.closeReady","args":{"token":token,"allow":allow}});
        let reply = run(&bridge, &msg.to_string())
            .execute(|_, args, _| close.close_ready(args))
            .unwrap();
        let result = decode(&reply);
        assert_eq!(result["ok"], ok);
        if ok {
            assert_eq!(result["result"]["closing"], true);
        } else {
            assert_eq!(result["error"]["code"], "OPERATION_FAILED");
        }
    }
    assert!(close.ready() && close.request([3; 16]).is_none());
}

#[test]
fn refusal_retry_and_display_failure_invalidate_old_timers_and_replies() {
    let mut close = CloseHandshake::default();
    let refused = close.request([1; 16]).unwrap();
    assert!(close.mark_delayed(&refused) && close.try_reply(Some(&refused), false));
    assert!(!close.ready() && !close.try_reply(Some(&refused), true));
    let slow = close.request([2; 16]).unwrap();
    assert!(close.mark_delayed(&slow));
    let retry = close.request([3; 16]).unwrap();
    assert_ne!(slow, retry);
    assert!(
        !close.mark_delayed(&slow)
            && !close.try_reply(Some(&slow), true)
            && !close.try_reply(Some(&slow), false)
    );
    assert!(close.try_reply(Some(&retry), true) && close.ready() && !close.mark_delayed(&retry));
    close.reset();
    let interrupted = close.request([4; 16]).unwrap();
    close.reset();
    assert!(
        !close.try_reply(Some(&interrupted), true)
            && !close.mark_delayed(&interrupted)
            && !close.ready()
    );
}
