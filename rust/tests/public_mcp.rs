//! Exercise the real child process and the generated registry without launching
//! an agent, connecting to GLPI or opening a desktop.
use serde_json::{Value, json};
use std::io::Write;
use std::process::{Command, Stdio};

#[test]
fn isolated_registry_exposes_exactly_two_public_lookups() {
    let exe = env!("CARGO_BIN_EXE_glpi-pilot");
    let config = Command::new(exe).args(["config", "noca"]).output().unwrap();
    assert!(config.status.success());
    let registry: Value = serde_json::from_slice(&config.stdout).unwrap();
    let service = &registry["servers"]["glpi_aide"];
    let command = std::path::Path::new(service["command"].as_str().unwrap());
    assert_eq!(
        command.canonicalize().unwrap(),
        std::path::Path::new(exe).canonicalize().unwrap()
    );
    assert_eq!(service["args"], json!(["mcp"]));
    let mut child = Command::new(command)
        .arg("mcp")
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .spawn()
        .unwrap();
    let mut pipe = child.stdin.take().unwrap();
    for message in [
        json!({"jsonrpc":"2.0","method":"initialize","params":{"protocolVersion":"2025-11-25"},"id":1}),
        json!({"jsonrpc":"2.0","method":"notifications/initialized"}),
        json!({"jsonrpc":"2.0","method":"tools/list","id":2}),
        json!({"jsonrpc":"2.0","method":"tools/call","id":3,"params":{"name":"chercher_aide","arguments":{"question":"Mon clavier est en QWERTY"}}}),
        json!({"jsonrpc":"2.0","method":"tools/call","id":4,"params":{"name":"lire_aide","arguments":{"source":"A1"}}}),
        json!({"jsonrpc":"2.0","method":"tools/call","id":5,"params":{"name":"host.assist","arguments":{"task":"network"}}}),
    ] {
        writeln!(pipe, "{message}").unwrap();
    }
    drop(pipe);
    let response = child.wait_with_output().unwrap();
    assert!(response.status.success());
    let rows: Vec<Value> = String::from_utf8(response.stdout)
        .unwrap()
        .lines()
        .map(|line| serde_json::from_str(line).unwrap())
        .collect();
    assert_eq!(rows.len(), 5);
    let tools = rows[1]["result"]["tools"].as_array().unwrap();
    assert_eq!(tools.len(), 2);
    for tool in tools {
        assert!(service["tool_usage"][tool["name"].as_str().unwrap()].is_string());
    }
    assert!(
        rows[3]["result"]["content"][0]["text"]
            .as_str()
            .unwrap()
            .contains("QWERTY")
    );
    assert_eq!(rows[4]["result"]["isError"], true);
}
