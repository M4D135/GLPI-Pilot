//! Windows reference without a pack, models, real operator or network.
use super::*;
use std::{cell::Cell, fs, path::PathBuf};

struct Fixture(PathBuf);
impl Fixture {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-harnessdesk-{}", team::guid().unwrap()));
        fs::create_dir(&dir).unwrap();
        Self(dir)
    }
    fn component(&self) -> Component {
        Component::fixture(self.0.join("Relais/assistant"), self.0.join("bundle"))
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

fn no_worker() -> Local<Job> {
    panic!("no install or network call may be started in this test")
}
fn no_picker() -> Local<Option<PathBuf>> {
    panic!("no file dialog expected")
}

#[test]
fn harnessdesk_all_74_responses_roles_tiny_invalid_file_and_cancellation() {
    let oracle: Value = serde_json::from_str(include_str!(
        "../../../../../parity/harnessdesk-session.json"
    ))
    .unwrap();
    let cases = oracle["calls"].as_array().unwrap();
    assert_eq!(cases.len(), 74);
    let temp = Fixture::new();
    let root = temp.0.join("Relais/assistant");
    let archive = temp.0.join("invalid.zip");
    let active = root.join("actif");
    let private = temp.0.join("espaces/Relais");
    let previous = temp.0.join("Relais");
    fs::write(&archive, [0x50, 0x4b, 0, 1]).unwrap();
    let mut transfer = Install::default();
    let cancel = Arc::<Progress>::default();
    let make_job = || Job {
        revision: 1,
        epoch: 0,
        progress: cancel.clone(),
        last: u64::MAX,
        worker: None,
    };
    let mut phase = "idle";
    let mut failures = 0;
    for (i, c) in cases.iter().enumerate() {
        let op = c["command"].as_str().unwrap();
        let args = &c["args"];
        let role = match c["role"].as_str().unwrap() {
            "tech" => Role::Tech,
            "admin" => Role::Admin,
            "user" => Role::User,
            _ => panic!("role"),
        };
        let seed = c["seed"].as_str().unwrap();
        if !seed.is_empty() {
            assert!(matches!(seed, "1.0.0" | "2.4.2"));
            fs::create_dir_all(&root).unwrap();
            fs::write(&active, seed).unwrap();
        }
        let next = c["phase"].as_str().unwrap();
        if next != phase {
            // Same test-only scheduler state injected into the 6.4 application.
            match (phase, next) {
                ("idle", "downloading") => {
                    cancel.count_component(42_001);
                    transfer.active = Some(make_job());
                }
                ("downloading", "cancelled") => {
                    assert!(cancel.check().is_err());
                    let job = transfer.active.take().unwrap();
                    transfer.last = job.outcome(cancel.check());
                }
                ("cancelled", "failed") => {
                    transfer.last = make_job().outcome(Err("Archive de test refusée."))
                }
                _ => panic!("phase"),
            }
            phase = next;
        }
        let component = temp.component(); // re-read version choices from disk
        let actual = if op.starts_with("relais.graphics.") {
            // HarnessDesk clears the task holder before the GPU section.
            transfer.last = Value::Null;
            acceleration::graphics_request(role, op, args, &private, &previous, false, || Ok(()))
        } else {
            Panel {
                component: &component,
                role,
                transfer: &mut transfer,
                isolated: false,
                occupied: false,
            }
            .request(
                op,
                args,
                || Ok(()),
                || {
                    assert_ne!(role, Role::User);
                    assert_eq!(op, "relais.harness.import");
                    Ok((c["pick"] == true).then(|| archive.clone()))
                },
                |_| {
                    assert_ne!(role, Role::User);
                    assert!(matches!(
                        op,
                        "relais.harness.import" | "relais.harness.remove"
                    ));
                    true
                },
                no_worker,
            )
        };
        let (answer, error) = match actual {
            Ok(v) => (v, ""),
            Err(e) => {
                failures += 1;
                (Value::Null, e)
            }
        };
        assert_eq!(error, c["error"].as_str().unwrap(), "#{i} {op}");
        assert_eq!(answer, c["answer"], "#{i} {op}");
        assert_eq!(
            c["changed"], false,
            "#{i} {op} has no session revision write"
        );
        assert_eq!(c["cancelled"], cancel.check().is_err(), "#{i} {op}");
        let choice = if active.exists() {
            fs::read_to_string(&active).unwrap()
        } else {
            String::new()
        };
        assert_eq!(c["accepted"], choice, "#{i} {op}");
        let gpu = private.join("puce-graphique");
        let value = if gpu.exists() {
            fs::read_to_string(gpu).unwrap()
        } else {
            "auto".into()
        };
        assert_eq!(c["graphics"], value, "#{i} {op}");
        assert_eq!(fs::read(&archive).unwrap(), [0x50, 0x4b, 0, 1]);
        assert!(!root.join("opencode-2.4.2").exists());
    }
    assert_eq!(failures, 31);
}

#[test]
fn harnessdesk_denied_confirmations_and_profile_loss_protect_the_existing_preferences() {
    let temp = Fixture::new();
    let c = temp.component();
    let root = temp.0.join("Relais/assistant");
    let active = root.join("actif");
    fs::create_dir_all(&root).unwrap();
    fs::write(&active, b"2.4.2").unwrap();
    let mut transfer = Install::default();
    let mut panel = Panel {
        component: &c,
        transfer: &mut transfer,
        role: Role::Tech,
        isolated: false,
        occupied: false,
    };
    for op in ["relais.harness.remove", "relais.harness.install"] {
        assert_eq!(
            panel.request(op, &json!({}), || Ok(()), no_picker, |_| false, no_worker),
            Err(CHOICE)
        );
    }
    let valid = Cell::new(true);
    let check = || if valid.get() { Ok(()) } else { Err(PROFILE) };
    assert_eq!(
        panel.request(
            "relais.harness.remove",
            &Value::Null,
            check,
            no_picker,
            |_| {
                valid.set(false);
                true
            },
            no_worker
        ),
        Err(PROFILE)
    );
    valid.set(true);
    assert_eq!(
        panel.request(
            "relais.harness.import",
            &json!({}),
            check,
            || {
                valid.set(false);
                Ok(Some(temp.0.join("ignored.zip")))
            },
            |_| panic!("profile changed"),
            no_worker
        ),
        Err(PROFILE)
    );
    valid.set(true);
    assert_eq!(
        panel.request(
            "relais.harness.import",
            &json!({}),
            check,
            || Ok(Some(temp.0.join("ignored.zip"))),
            |_| false,
            no_worker
        ),
        Ok(json!({"cancelled":true}))
    );
    panel.isolated = true;
    for &op in OPS {
        let result = panel.request(op, &json!({}), check, no_picker, |_| panic!(), no_worker);
        if op == "relais.harness.status" {
            let state = result.unwrap();
            assert_eq!(state["available"], false);
            assert_eq!(state["enabled"], false);
            assert!(state["install"].is_null());
        } else {
            assert_eq!(result, Err(LOCKED));
        }
    }
    assert_eq!(fs::read(&active).unwrap(), b"2.4.2");
    panel.isolated = false;
    fs::create_dir(root.join("opencode-2.4.2")).unwrap();
    let keep = root.join("opencode-2.4.2/keep");
    fs::write(&keep, b"other").unwrap();
    assert!(
        panel
            .request(
                "relais.harness.remove",
                &json!({}),
                check,
                no_picker,
                |_| true,
                no_worker
            )
            .is_err()
    );
    assert_eq!(fs::read(keep).unwrap(), b"other");
}

#[test]
fn harnessdesk_private_graphics_override_and_cpu_report_are_independent() {
    let f = Fixture::new();
    let previous = f.0.join("Relais");
    let private = f.0.join("espaces/Relais");
    fs::create_dir(&previous).unwrap();
    let old = previous.join("puce-graphique");
    fs::write(&old, "toujours").unwrap();
    let apply = |args: &Value| {
        acceleration::graphics_request(
            Role::Admin,
            "relais.graphics.use",
            args,
            &private,
            &previous,
            true,
            || Ok(()),
        )
    };
    let state = acceleration::graphics_request(
        Role::Tech,
        "relais.graphics.status",
        &Value::Null,
        &private,
        &previous,
        true,
        || Ok(()),
    )
    .unwrap();
    assert_eq!(state["use"], "toujours");
    assert_eq!(state["active"], false);
    assert!(state["cause"].as_str().unwrap().contains("processeur"));
    assert_eq!(apply(&json!({"use":"auto"})).unwrap()["use"], "auto");
    assert_eq!(fs::read_to_string(&old).unwrap(), "toujours");
    assert_eq!(
        apply(&json!({"use":"😀".repeat(8)})),
        Err("Choix inconnu pour la puce graphique.")
    );
    assert_eq!(
        apply(&json!({"use":"😀".repeat(9)})),
        Err("Champ texte invalide : use")
    );
    assert_eq!(
        apply(&json!({"use":null})),
        Err("Choix inconnu pour la puce graphique.")
    );
    assert_eq!(
        fs::read_to_string(private.join("puce-graphique")).unwrap(),
        "auto"
    );
}

// Optional qualification with the same published archive as --opencodehp.
// This never starts OpenCode. It uses unique, disposable roots and no pack.
#[test]
#[ignore = "requires the pinned official OpenCode ZIP on an isolated Windows machine"]
fn hp_pinned_opencode_242_import_toggle_remove_and_reopen() {
    let path =
        PathBuf::from(std::env::var_os("GLPI_OPENCODE_ZIP").expect("missing pinned test input"));
    assert!(path.is_absolute());
    let fixture = Fixture::new();
    let cases: Value = serde_json::from_str(include_str!(
        "../../../../../parity/opencodehp-session.json"
    ))
    .unwrap();
    assert_eq!(
        cases["archiveSha256"],
        glpi_pilot::models::opencode::ARCHIVE
    );
    assert_eq!(
        cases["executableSha256"],
        glpi_pilot::models::opencode::EXECUTABLE
    );
    let mut transfer = Install::default();
    let mut total = 0;
    for step in cases["calls"].as_array().unwrap() {
        let command = format!("relais.harness.{}", step["command"].as_str().unwrap());
        let component = fixture.component();
        let reply = Panel {
            component: &component,
            transfer: &mut transfer,
            role: Role::Tech,
            isolated: false,
            occupied: false,
        }
        .request(
            &command,
            &step["args"],
            || Ok(()),
            || Ok(Some(path.clone())),
            |_| true,
            no_worker,
        )
        .unwrap();
        assert_eq!(reply, step["answer"], "{command}");
        let reopened = fixture.component().status(false).unwrap();
        let root = fixture.0.join("Relais/assistant");
        let active = root.join("actif");
        let marker = if active.exists() {
            fs::read_to_string(active).unwrap()
        } else {
            String::new()
        };
        assert_eq!(step["active"], marker);
        assert_eq!(step["installed"], reopened["installed"]);
        assert_eq!(
            step["installed"],
            root.join("opencode-2.4.2/opencode.exe").is_file()
        );
        assert_eq!(reopened["running"], false);
        total += 1;
    }
    assert_eq!(total, 9);
    assert!(!fixture.0.join("Relais/assistant/opencode-2.4.2").exists());
    println!("OpenCode archive PASS 2.4.2: 9 actions, two pinned digests, no process, clean");
}

#[test]
#[ignore = "explicit bench only: downloads the pinned GitHub release into a new temporary directory"]
fn hp_opencode_242_winhttp_download() {
    assert_eq!(
        std::env::var("GLPI_OPENCODE_TEST_DOWNLOAD").as_deref(),
        Ok("1")
    );
    let fixture = Fixture::new();
    let c = fixture.component();
    let progress = Progress::default();
    progress.component(&c, || Ok(())).unwrap();
    assert_eq!(progress.count(), glpi_pilot::models::opencode::BYTES as u64);
    let state = fixture.component().status(false).unwrap();
    assert_eq!(state["installed"], true);
    assert_eq!(state["enabled"], false);
    assert_eq!(state["running"], false);
    c.remove(|| Ok(())).unwrap();
    assert_eq!(
        fixture.component().status(false).unwrap()["installed"],
        false
    );
    println!("OpenCode WinHTTP PASS: 132591756 bytes, disabled, no process, clean");
}
