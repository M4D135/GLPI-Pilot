//! No model files or running engine required.
use serde_json::Value;
use std::process::{Command, Output};

fn run(args: &[&str]) -> Output {
    Command::new(env!("CARGO_BIN_EXE_glpi-pilot"))
        .args(args)
        .output()
        .unwrap()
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
