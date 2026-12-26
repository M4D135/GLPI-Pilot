use super::*;

fn invoke(lines: &[Value]) -> Vec<Value> {
    let wire = lines
        .iter()
        .map(Value::to_string)
        .collect::<Vec<_>>()
        .join("\n");
    let mut out = vec![];
    serve(wire.as_bytes(), &mut out).unwrap();
    String::from_utf8(out)
        .unwrap()
        .lines()
        .map(|line| serde_json::from_str(line).unwrap())
        .collect()
}
fn hello() -> Value {
    json!({"jsonrpc":"2.0","id":0,"method":"initialize","params":{"protocolVersion":"2025-06-18"}})
}
fn ready() -> Value {
    json!({"jsonrpc":"2.0","method":"notifications/initialized"})
}
fn tool(id: i64, session: &str, name: &str, args: Value) -> Value {
    json!({"jsonrpc":"2.0","id":id,"method":"tools/call","params":{"_meta":{"ai.opencode/sessionID":session},"name":name,"arguments":args}})
}

#[test]
fn handshake_and_explicit_public_tools_only() {
    let list = json!({"jsonrpc":"2.0","id":"tools","method":"tools/list"});
    let out = invoke(&[list.clone(), hello(), list.clone(), ready(), list]);
    assert_eq!(out.len(), 4);
    assert_eq!(out[0]["error"]["code"], -32002);
    assert_eq!(out[1]["result"]["protocolVersion"], "2025-06-18");
    assert_eq!(out[2]["error"]["code"], -32002);
    let allowed = out[3]["result"]["tools"].as_array().unwrap();
    assert_eq!(allowed.len(), 2);
    assert_eq!(allowed[0]["name"], "chercher_aide");
    assert_eq!(allowed[1]["name"], "lire_aide");
    assert!(
        allowed
            .iter()
            .all(|t| t["annotations"]["readOnlyHint"] == true)
    );
}

#[test]
fn only_the_latest_search_allows_a_citation_within_its_session() {
    let find = tool(
        1,
        "a",
        "chercher_aide",
        json!({"question":"Mon clavier est en QWERTY"}),
    );
    let read = tool(2, "a", "lire_aide", json!({"source":"[A1]"}));
    let out = invoke(&[
        hello(),
        ready(),
        read.clone(),
        find.clone(),
        read.clone(),
        tool(3, "b", "lire_aide", json!({"source":"A1"})),
        find,
        read,
        tool(4, "a", "chercher_aide", json!({"question":"zzzqqkx"})),
        tool(5, "a", "lire_aide", json!({"source":"A2"})),
    ]);
    assert_eq!(out[1]["result"]["isError"], true);
    assert!(
        out[2]["result"]["content"][0]["text"]
            .as_str()
            .unwrap()
            .contains("[A1]")
    );
    assert_eq!(out[3]["result"]["isError"], false);
    assert_eq!(out[3]["result"]["content"][1]["text"], PROVENANCE);
    for i in [4, 6, 8] {
        assert_eq!(out[i]["result"]["isError"], true);
    }
}

#[test]
fn no_access_to_the_machine_or_private_sources() {
    let mut rows = vec![hello(), ready()];
    for name in [
        "host.assist",
        "lire_ticket",
        "preparer_action",
        "bash",
        "chercher_aide",
    ] {
        rows.push(tool(
            1,
            "a",
            name,
            json!({"question":"QWERTY","path":"data"}),
        ));
    }
    rows.push(tool(
        2,
        "b",
        "chercher_aide",
        json!({"question":"a".repeat(301)}),
    ));
    for row in &invoke(&rows)[1..] {
        assert_eq!(row["result"]["isError"], true);
    }
}

#[test]
fn recover_from_bad_json_but_close_on_oversize() {
    let mut out = vec![];
    serve(
        &b"{\n{\"id\":1,\"id\":2}\n{\"jsonrpc\":\"2.0\",\"method\":\"ping\",\"id\":9}\n"[..],
        &mut out,
    )
    .unwrap();
    let text = String::from_utf8(out).unwrap();
    assert_eq!(text.matches("-32700").count(), 2);
    assert!(text.contains("\"id\":9"));
    assert!(serve(vec![b'x'; MAX_LINE as usize + 1].as_slice(), Vec::new()).is_err());
}
