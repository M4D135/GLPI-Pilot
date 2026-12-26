//! No model files or running engine required.
mod common;
use serde_json::Value;
use std::io::Write;
use std::process::{Command, Output, Stdio};

fn run(args: &[&str]) -> Output {
    Command::new(common::pilot()).args(args).output().unwrap()
}

#[test]
fn local_report_distinguishes_absent_and_broken_models() {
    let root = std::env::temp_dir()
        .canonicalize()
        .unwrap()
        .join(format!("glpi-selection-{}", std::process::id()));
    std::fs::create_dir(&root).unwrap();
    let run_local = || {
        Command::new(common::pilot())
            .args(["models", "34359738368", "26843545600", "--relais"])
            .arg(&root)
            .output()
            .unwrap()
    };
    let empty = run_local();
    assert!(empty.status.success());
    let value: Value = serde_json::from_slice(&empty.stdout).unwrap();
    assert_eq!(value["local"]["selectedInstalled"], false);
    assert_eq!(value["local"]["installed"], serde_json::json!([]));
    assert!(!root.join("models").exists());
    assert_eq!(value["shortlist"][0], "qwen4-35b-a3b");
    let models = root.join("models");
    std::fs::create_dir(&models).unwrap();
    std::fs::write(
        models.join("qwen4-35b-a3b-gsq-rco-iq3_xxs-00001-of-00002.gguf"),
        b"GGUF",
    )
    .unwrap();
    std::fs::write(root.join("selected-model.txt"), "FICTIF_NE_PAS_AFFICHER").unwrap();
    let broken = run_local();
    std::fs::remove_dir_all(&root).unwrap();
    assert!(broken.status.success() && broken.stderr.is_empty());
    assert!(!String::from_utf8_lossy(&broken.stdout).contains("FICTIF_NE_PAS_AFFICHER"));
    let value: Value = serde_json::from_slice(&broken.stdout).unwrap();
    assert_eq!(
        value["local"]["incomplete"],
        serde_json::json!(["qwen4-35b-a3b"])
    );
    assert_eq!(value["shortlist"][0], "qwen4-35b-a3b-iq3-xxs");
    let unchanged = run(&["models", "34359738368", "26843545600"]);
    assert!(
        serde_json::from_slice::<Value>(&unchanged.stdout)
            .unwrap()
            .get("local")
            .is_none()
    );
}

#[test]
fn weights_reports_both_missing_parts_without_echoing_the_directory() {
    let path = std::env::temp_dir()
        .canonicalize()
        .unwrap()
        .join(format!("glpi-fixture-{}", std::process::id()));
    std::fs::create_dir(&path).unwrap();
    let output = Command::new(common::pilot())
        .args(["weights", "qwen4-35b-a3b"])
        .arg(&path)
        .arg("--sha256")
        .output()
        .unwrap();
    std::fs::remove_dir(&path).unwrap();
    assert!(!output.status.success());
    let value: Value = serde_json::from_slice(&output.stdout).unwrap();
    let files = value["files"].as_array().unwrap();
    assert_eq!(files.len(), 2);
    assert!(files.iter().all(|p| p["status"] == "missing"));
    assert_eq!(value["verified"], false);
    assert!(!String::from_utf8_lossy(&output.stdout).contains("glpi-fixture"));
    assert!(!String::from_utf8_lossy(&output.stderr).contains("glpi-fixture"));
}

fn with_input(args: &[&str], input: &str) -> Output {
    let mut child = Command::new(common::pilot())
        .args(args)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()
        .unwrap();
    child
        .stdin
        .take()
        .unwrap()
        .write_all(input.as_bytes())
        .unwrap();
    child.wait_with_output().unwrap()
}

#[test]
fn plan_offline_graphics_without_reading_or_launching_a_model() {
    let input = r#"{"model":"qwen4-35b-a3b","mode":"auto","depth":"deep","processors":16,
                    "shared":true,"graphics":true,"tokens":384,"temperature":0.00001}"#;
    let output = with_input(&["engine-plan"], input);
    assert!(output.status.success());
    let args: Vec<String> = serde_json::from_slice(&output.stdout).unwrap();
    assert!(args.iter().any(|a| a == "--offline"));
    for pair in [
        ["-ngl", "auto"],
        ["-t", "4"],
        ["-tb", "4"],
        ["-b", "512"],
        ["-ub", "512"],
        ["--temp", "1E-05"],
    ] {
        assert!(args.windows(2).any(|p| p == pair));
    }
}

#[test]
fn malformed_plan_does_not_echo_input() {
    let input = r#"{"model":"qwen4-35b-a3b","mode":"auto","depth":"deep","processors":4,
                     "shared":false,"tokens":128,"prompt":"DONNEE_FICTIVE"}"#;
    let output = with_input(&["engine-plan"], input);
    assert!(!output.status.success() && output.stdout.is_empty());
    assert!(!String::from_utf8_lossy(&output.stderr).contains("DONNEE_FICTIVE"));
}

#[test]
fn measure_command_only_returns_numbers() {
    let input = "DONNEE_FICTIVE\n0.01.969.369 I common_perf_print: prompt eval time = 409.23 ms / 23 tokens (17.79 ms per token, 56.20 tokens per second)\r\nllama_perf_context_print: eval time = 277.18 ms / 6 runs (46.20 ms per token, 21.65 tokens per second)";
    let output = with_input(&["engine-measure", "2000"], input);
    assert!(output.status.success() && output.stderr.is_empty());
    let value: Value = serde_json::from_slice(&output.stdout).unwrap();
    assert_eq!(
        value,
        serde_json::json!({"loadMs":0.0,"promptTokens":23,"promptMs":409.23,
        "generatedTokens":6,"generationMs":277.18,"overheadMs":1313.6})
    );
}

#[test]
fn display_memory_and_loaded_model_without_selecting_anything() {
    let output = run(&["models", "17179869184", "3221225472", "qwen3.8-9b-distill"]);
    assert!(output.status.success());
    let report: Value = serde_json::from_slice(&output.stdout).unwrap();
    assert_eq!(report["availableBytes"], 3_u64 << 30);
    assert_eq!(
        report["adjustedAvailableBytes"],
        (3_u64 << 30) + (82_u64 << 30) / 10
    );
    assert_eq!(report["models"].as_array().unwrap().len(), 13);
    assert_eq!(report["shortlist"][0], "qwen3.8-9b-distill");
    assert_eq!(report["models"][1]["recommended"], true);
    assert_eq!(report["models"][1]["memoryBytes"], (82_u64 << 30) / 10);
}

#[test]
fn do_not_guess_an_invalid_memory_or_loaded_model() {
    for args in [
        &["models", "0", "1"][..],
        &["models", "-1", "0"],
        &["models", "16", "2", "absent"],
        &["models", "8"],
    ] {
        let output = run(args);
        assert!(!output.status.success() && output.stdout.is_empty());
    }
}

#[test]
fn writing_and_ticket_review_do_not_share_sampling_settings() {
    let output = run(&["profile", "qwen4-35b-a3b", "auto", "deep", "0.65"]);
    assert!(output.status.success());
    let turn: Value = serde_json::from_slice(&output.stdout).unwrap();
    assert_eq!(turn["tickets"], "doubt");
    assert_eq!(turn["writing"]["temperature"], 0.65);
    assert_eq!(turn["writing"]["thinking"], "off");
    assert_eq!(turn["planning"]["temperature"], 0.0);
    assert_eq!(turn["copying"]["temperature"], 0.65);
    assert_eq!(turn["review"]["thinking"], "high");
    assert_eq!(turn["review"]["temperature"], 0.0);
    assert_eq!(turn["decision"]["thoughtTokens"], 0);
}

#[test]
fn reject_bad_sampling_settings_without_emitting_a_profile() {
    for (model, mode, depth, temp) in [
        ("not-a-model", "off", "deep", "1"),
        ("gemma-4-e4b", "max", "deep", "1"),
        ("gemma-4-e4b", "off", "fastest", "1"),
        ("gemma-4-e4b", "off", "fast", "-0.1"),
        ("gemma-4-e4b", "off", "fast", "2.1"),
        ("gemma-4-e4b", "off", "fast", "NaN"),
        ("gemma-4-e4b", "off", "fast", "inf"),
    ] {
        let output = run(&["profile", model, mode, depth, temp]);
        assert!(!output.status.success() && output.stdout.is_empty());
    }
}
