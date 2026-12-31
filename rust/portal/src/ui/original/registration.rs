//! This inventory measures advertised capabilities only. Never invoke a write
//! to determine whether an action is available to a particular audience.
use super::*;
use std::collections::BTreeSet;

fn visible(role: Role) -> BTreeSet<String> {
    let profile = Profile::from_assignment(Some((role, role, false)), None);
    let root = bootstrap(profile, 1, &preferences::defaults());
    let names = root["capabilities"].as_array().unwrap();
    let result: BTreeSet<_> = names
        .iter()
        .map(|n| n.as_str().unwrap().to_owned())
        .collect();
    assert_eq!(names.len(), result.len());
    result
}

#[test]
fn original_registry_matches_each_bootstrap() {
    let user = visible(Role::User);
    let tech = visible(Role::Tech);
    let admin = visible(Role::Admin);
    let host = [
        "app.ready",
        "app.closeReady",
        "host.screen",
        "host.screens",
        "host.editor",
        "host.assist",
    ];
    assert_eq!(KNOWN.len(), 537);
    let mut rows = String::new();
    for &op in KNOWN.iter() {
        let registered = OPS.contains(&op);
        let message = json!({"id":"audit","op":op,"args":{}}).to_string();
        assert_eq!(Original::parse(&message, &OPS).is_ok(), registered, "{op}");
        let exposed = registered && !host.contains(&op);
        assert_eq!(tech.contains(op), exposed, "{op}");
        assert_eq!(admin.contains(op), exposed, "{op}");
        assert_eq!(
            user.contains(op),
            exposed && permissions::user_operation(op),
            "{op}"
        );
        rows.push_str(&format!(
            "ROUTE\t{op}\t{}\t{}\t{}\t{}\t{}\n",
            u8::from(registered),
            u8::from(host.contains(&op)),
            u8::from(user.contains(op)),
            u8::from(tech.contains(op)),
            u8::from(admin.contains(op))
        ));
    }
    assert!(OPS.iter().all(|op| KNOWN.contains(op)));
    assert!(user.is_subset(&tech));
    println!(
        "\n{rows}SUMMARY registered={} requester={} tech={} admin={}",
        OPS.iter().collect::<BTreeSet<_>>().len(),
        user.len(),
        tech.len(),
        admin.len()
    );
}

#[test]
#[ignore = "requires the pinned C# source or a Git checkout with 6.3.1"]
fn requester_allowlist_631_checks_every_operation() {
    let source = if let Some(dir) = std::env::var_os("GLPI_REFERENCE_631") {
        std::fs::read(
            std::path::PathBuf::from(dir)
                .parent()
                .unwrap()
                .join("Runtime/PilotApplication.OperatorProfile.cs"),
        )
        .unwrap()
    } else {
        let output=std::process::Command::new("git").args(["show","b8b521dc998dc695e1e393f50fa58309617747ce:src/GlpiPilot/Runtime/PilotApplication.OperatorProfile.cs"]).output().unwrap();
        assert!(output.status.success());
        output.stdout
    };
    assert_eq!(
        crate::document::hash(&source),
        "cb33683aaca1fc9472e80a450b102eb0ed854c01b2b52762357dc076e4c179d4"
    );
    let text = std::str::from_utf8(&source).unwrap();
    let filter = text
        .split_once("bool UserOperation(string name)")
        .unwrap()
        .1
        .split_once(';')
        .unwrap()
        .0;
    let allowed: BTreeSet<_> = filter.split('"').skip(1).step_by(2).collect();
    assert_eq!(allowed.len(), 29);
    assert!(allowed.iter().all(|op| KNOWN.contains(op)));
    for &op in KNOWN.iter() {
        assert_eq!(
            permissions::user_operation(op),
            allowed.contains(op),
            "{op}"
        );
    }
    println!(
        "Requester filter 6.3.1: {} names checked, {} allowed before registration.",
        KNOWN.len(),
        allowed.len()
    );
}

#[test]
fn continuity_routes_are_local_extensions_only() {
    assert_eq!(ACCEPTED.len(), KNOWN.len() + NATIVE.len());
    for operation in NATIVE {
        assert!(!KNOWN.contains(operation));
        assert!(!OPS.contains(operation));
        assert!(!permissions::user_operation(operation));
        let input = json!({"id":"extension","op":operation,"args":{"revision":4}}).to_string();
        assert!(Original::parse(&input, &KNOWN).is_err());
        assert!(Original::parse(&input, &ACCEPTED).is_ok());
    }
}
