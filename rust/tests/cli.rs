mod common;
use serde_json::Value;
use std::io::Write;
use std::process::{Command, Output, Stdio};

const INPUT: &str =
    r#"{"revision":7,"readAt":"2027-01-01","rows":18,"ticket":{"id":42,"title":"Dossier fictif"}}"#;
fn run(args: &[&str], data: &str) -> Output {
    let mut child = Command::new(common::pilot())
        .args(args)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .unwrap();
    if !data.is_empty() {
        child
            .stdin
            .take()
            .unwrap()
            .write_all(data.as_bytes())
            .unwrap()
    }
    child.wait_with_output().unwrap()
}
#[test]
fn shell_filter_matches_the_typed_session_without_exposing_values_in_logs() {
    let single = run(&["ticket", "show", "42"], INPUT);
    assert!(single.status.success());
    assert!(single.stderr.is_empty());
    let session = run(
        &["--log", "session"],
        &format!("{INPUT}\ninventory count\nticket.summary\nexit\n"),
    );
    assert!(session.status.success());
    let text = String::from_utf8(session.stdout).unwrap();
    assert_eq!(
        text,
        format!("18\n{}", String::from_utf8(single.stdout).unwrap())
    );
    let log = String::from_utf8(session.stderr).unwrap();
    assert!(!log.contains("Dossier fictif"));
    let events = log
        .lines()
        .map(|s| serde_json::from_str::<Value>(s).unwrap())
        .collect::<Vec<_>>();
    assert_eq!(events.len(), 4);
    assert_eq!(events[3]["id"], 2);
    assert_eq!(events[3]["name"], "ticket.summary");
    assert_eq!(events[3]["status"], "ok");
    assert_eq!(events[3]["origin"], "cli");
}
#[test]
fn refused_commands_and_forged_profiles_never_return_ticket_data() {
    for (args, data, status) in [
        (vec!["ticket", "show", "41"], INPUT, 3),
        (vec!["ticket", "show", "42;echo"], "", 2),
        (
            vec!["inventory", "count"],
            r#"{"revision":1,"rows":17,"readAt":"test","role":"admin"}"#,
            2,
        ),
        (vec!["inventory", "count"], "", 2),
        (vec!["workplace.actions.confirm"], "", 2),
    ] {
        let result = run(&args, data);
        assert_eq!(result.status.code(), Some(status));
        assert!(result.stdout.is_empty());
    }
    let r = run(&["commands"], "");
    let list: Value = serde_json::from_slice(&r.stdout).unwrap();
    assert_eq!(list.as_array().unwrap().len(), 5);
}

#[test]
fn desktop_pipes_drive_the_same_tabs_and_layout() {
    let output = run(
        &["desk"],
        concat!(
            "{\"op\":\"visit\",\"tab\":\"home\"}\n",
            "{\"op\":\"visit\",\"tab\":\"records\"}\n",
            "{\"op\":\"split\",\"tab\":\"records\",\"mode\":\"wide\"}\n",
            "{\"op\":\"undo\"}\n"
        ),
    );
    assert!(output.status.success());
    let lines = String::from_utf8(output.stdout).unwrap();
    let states: Vec<Value> = lines
        .lines()
        .map(|line| serde_json::from_str(line).unwrap())
        .collect();
    assert_eq!(states.len(), 4);
    assert_eq!(
        states[2]["layout"]["panes"],
        serde_json::json!(["records", "home"])
    );
    assert_eq!(states[3]["layout"]["panes"], serde_json::json!([]));
}

#[test]
fn the_shell_search_can_only_see_the_explicit_selection() {
    let data = r#"{"revision":7,"readAt":"2027-01-01","rows":20,"selection":[{"id":7,"title":"Bureau A"},{"id":8,"title":"Bureau B"}]}"#;
    let r = run(&["--log", "tickets", "search", "Bureau A"], data);
    assert!(r.status.success());
    assert_eq!(
        serde_json::from_slice::<Value>(&r.stdout).unwrap(),
        serde_json::json!([{"id":7,"title":"Bureau A"}])
    );
    let log = String::from_utf8(r.stderr).unwrap();
    assert!(log.contains("tickets.search") && !log.contains("Bureau"));
    assert_eq!(
        run(&["tickets", "search", "Bureau"], INPUT).status.code(),
        Some(3)
    );
    assert_eq!(run(&["ticket", "show", "7"], data).status.code(), Some(3));
}
