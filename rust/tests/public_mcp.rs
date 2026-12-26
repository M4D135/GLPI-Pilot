//! Exercise the real child process and the generated registry without launching
//! an agent, connecting to GLPI or opening a desktop.
use serde_json::{Value, json};
use std::io::Write;
use std::process::{Command, Stdio};

#[test]
fn isolated_registry_exposes_exactly_two_public_lookups() {
    for client in ["noca", "opencode", "opencode-v1"] {
        check_registry(client);
    }
}

fn check_registry(client: &str) {
    let exe = env!("CARGO_BIN_EXE_glpi-pilot");
    let config = Command::new(exe).args(["config", client]).output().unwrap();
    assert!(config.status.success());
    let registry: Value = serde_json::from_slice(&config.stdout).unwrap();
    let service = match client {
        "noca" => &registry["servers"]["glpi_aide"],
        "opencode" => &registry["mcp"]["servers"]["glpi_aide"],
        _ => &registry["mcp"]["glpi_aide"],
    };
    let path = if client == "noca" {
        assert_eq!(service["args"], json!(["mcp"]));
        &service["command"]
    } else {
        assert_eq!(service["type"], "local");
        let command = service["command"].as_array().unwrap();
        assert_eq!(&command[1..], &[json!("mcp")]);
        &command[0]
    };
    let command = std::path::Path::new(path.as_str().unwrap());
    assert_eq!(
        command.canonicalize().unwrap(),
        std::path::Path::new(exe).canonicalize().unwrap()
    );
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
        json!({"jsonrpc":"2.0","method":"tools/call","id":6,"params":{"name":"chercher_aide","arguments":{"question":"Mon clavier est en QWERTY","sans_effet":"A1"}}}),
        json!({"jsonrpc":"2.0","method":"tools/call","id":7,"params":{"name":"lire_aide","arguments":{"source":"A1"}}}),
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
    assert_eq!(rows.len(), 7);
    let tools = rows[1]["result"]["tools"].as_array().unwrap();
    assert_eq!(tools.len(), 2);
    if client == "noca" {
        for tool in tools {
            assert!(service["tool_usage"][tool["name"].as_str().unwrap()].is_string());
        }
    }
    let lookup = tools.iter().find(|t| t["name"] == "chercher_aide").unwrap();
    assert_eq!(
        lookup["inputSchema"]["properties"]["sans_effet"]["type"],
        "string"
    );
    assert_eq!(lookup["inputSchema"]["required"], json!(["question"]));
    assert!(
        rows[3]["result"]["content"][0]["text"]
            .as_str()
            .unwrap()
            .contains("QWERTY")
    );
    assert_eq!(rows[4]["result"]["isError"], true);
    assert_eq!(rows[5]["result"]["isError"], false);
    assert!(
        !rows[5]["result"]["content"][0]["text"]
            .as_str()
            .unwrap()
            .contains("QWERTY")
    );
    assert_eq!(rows[6]["result"]["isError"], true);
}
