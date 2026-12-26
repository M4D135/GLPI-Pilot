//! Portable policy for MainForm.AssistLocalDesktop. The native host alone
//! reads Windows state, asks for consent and performs any approved action.

use crate::bridge::{Cancellation, is_local};
use crate::permissions::{Role, Session};
use serde::Deserialize;
use serde_json::Value;
use std::sync::Mutex;

pub const OPERATION: &str = "host.assist";

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Command {
    label: &'static str,
    destination: Option<&'static str>,
}

impl Command {
    /// Decode raw arguments before a JSON map could collapse duplicate keys.
    pub fn parse(json: &str) -> Option<Self> {
        #[derive(Deserialize)]
        #[serde(deny_unknown_fields)]
        struct Arguments {
            task: String,
        }
        // Serde also accepts positional arrays for structs.
        if !json.trim_start().starts_with('{') {
            return None;
        }
        let args: Arguments = serde_json::from_str(json).ok()?;
        Self::for_task(&args.task)
    }

    /// For arguments already checked for duplicates by bridge::parse_request.
    pub fn from_args(args: &Value) -> Option<Self> {
        let map = args.as_object()?;
        if map.len() != 1 {
            return None;
        }
        Self::for_task(map.get("task")?.as_str()?)
    }

    fn for_task(task: &str) -> Option<Self> {
        let (label, destination) = match task {
            "sound" => ("Son", Some("ms-settings:sound")),
            "display" => ("Affichage", Some("ms-settings:display")),
            "printers" => ("Imprimantes et scanners", Some("ms-settings:printers")),
            "network" => ("Réseau et Internet", Some("ms-settings:network-status")),
            "bluetooth" => ("Bluetooth et appareils", Some("ms-settings:bluetooth")),
            "storage" => ("Stockage", Some("ms-settings:storagesense")),
            "updates" => ("Windows Update", Some("ms-settings:windowsupdate")),
            "diagnostic" => ("Diagnostic local", None),
            _ => return None,
        };
        Some(Self { label, destination })
    }

    pub fn label(self) -> &'static str {
        self.label
    }

    /// None means the fixed, read-only Windows version and RAM diagnostic.
    pub fn destination(self) -> Option<&'static str> {
        self.destination
    }
}

/// Trusted native observations only. Never deserialize these from the page.
#[derive(Clone, Copy)]
pub struct State<'a> {
    pub session: Session<'a>,
    /// Re-read the deployment ceiling, independently of the active profile.
    pub ceiling: Option<Role>,
    pub revision: i64,
    /// Incremented on session switches and navigation, even after unlocking.
    pub session_version: i64,
    pub disposed: bool,
    pub simulation_root: bool,
    pub test_environment: bool,
    pub source_kind: Option<&'a str>,
    pub current_operation: Option<&'a str>,
    /// Windows, interactive, outside Terminal Services, active console session.
    pub local_console: bool,
    /// Ready, navigated, healthy, alive and visible, outside shutdown.
    pub window_ready: bool,
    pub foreground: bool,
    pub webview_source: &'a str,
}

impl State<'_> {
    /// Menu capability, independent of temporary window focus.
    pub fn can_assist(&self) -> bool {
        let role = self.session.profile.active();
        !self.disposed
            && !self.session.locked
            && !self.session.test_mode
            && !self.simulation_root
            && !self.test_environment
            && self.source_kind != Some("demo")
            && !matches!(
                self.current_operation,
                Some(
                    "app.demo"
                        | "records.test.import"
                        | "records.test.exit"
                        | "profile.select"
                        | "profile.configure"
                )
            )
            && self.local_console
            && matches!(role, Role::Tech | Role::Admin)
            && self.ceiling.is_some_and(|c| c.choices().contains(&role))
    }

    fn access(self) -> Option<(Role, i64, i64)> {
        (self.window_ready && self.foreground && is_local(self.webview_source) && self.can_assist())
            .then_some((
                self.session.profile.active(),
                self.revision,
                self.session_version,
            ))
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Refusal {
    Busy,
    UnknownTask,
    Cancelled,
    AccessDenied,
    SessionChanged,
}

impl Refusal {
    pub fn message(self) -> &'static str {
        match self {
            Self::Busy => "Une confirmation Windows est déjà en cours.",
            Self::UnknownTask => "Cette tâche Windows est inconnue.",
            Self::Cancelled => "Demande annulée.",
            Self::AccessDenied => {
                "Cette assistance nécessite un profil technique sur le poste local déverrouillé."
            }
            Self::SessionChanged => "Demande annulée ou session modifiée.",
        }
    }
}

/// Share one gate per host window. A nested request must never queue a prompt.
#[derive(Default)]
pub struct Desktop {
    prompt: Mutex<()>,
}

impl Desktop {
    /// Use the arguments and cancellation token from PendingCall::execute.
    /// A positive decision covers only this command, immediately upon return.
    /// No Windows action is performed or reported as executed by this module.
    pub fn authorize<'a>(
        &self,
        args: &Value,
        cancellation: &Cancellation,
        mut read_state: impl FnMut() -> Option<State<'a>>,
        confirm: impl FnOnce(Command) -> bool,
    ) -> Result<Command, Refusal> {
        let _guard = self.prompt.try_lock().map_err(|_| Refusal::Busy)?;
        let command = Command::from_args(args).ok_or(Refusal::UnknownTask)?;
        if cancellation.is_cancelled() {
            return Err(Refusal::Cancelled);
        }
        let before = read_state()
            .and_then(State::access)
            .ok_or(Refusal::AccessDenied)?;
        if cancellation.is_cancelled() || !confirm(command) {
            return Err(Refusal::Cancelled);
        }
        if read_state().and_then(State::access) != Some(before) || cancellation.is_cancelled() {
            return Err(Refusal::SessionChanged);
        }
        Ok(command)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::bridge::{Admission, WebBridge};
    use crate::permissions::{Profile, Source};
    use serde_json::json;

    const ORIGIN: &str = "https://glpi-pilot.local/index.html";

    fn state(role: Role) -> State<'static> {
        State {
            session: Session {
                profile: Profile::from_assignment(Some((Role::Admin, role, false)), None),
                source: Source::Unknown,
                portal: None,
                locked: false,
                test_mode: false,
                historical: false,
                unsaved_site_changes: false,
            },
            ceiling: Some(Role::Admin),
            revision: 4,
            session_version: 9,
            disposed: false,
            simulation_root: false,
            test_environment: false,
            source_kind: None,
            current_operation: None,
            local_console: true,
            window_ready: true,
            foreground: true,
            webview_source: ORIGIN,
        }
    }

    #[test]
    fn exact_task_maps_to_one_confirmed_action() {
        let desktop = Desktop::default();
        for (task, page) in [
            ("sound", Some("ms-settings:sound")),
            ("display", Some("ms-settings:display")),
            ("printers", Some("ms-settings:printers")),
            ("network", Some("ms-settings:network-status")),
            ("bluetooth", Some("ms-settings:bluetooth")),
            ("storage", Some("ms-settings:storagesense")),
            ("updates", Some("ms-settings:windowsupdate")),
            ("diagnostic", None),
        ] {
            let args = json!({"task": task});
            let expected = Command::parse(&args.to_string()).unwrap();
            assert_eq!(expected.destination(), page);
            assert!(!expected.label().is_empty());
            for role in [Role::Tech, Role::Admin] {
                let mut reads = 0;
                let mut prompted = false;
                let approved = desktop.authorize(
                    &args,
                    &Cancellation::default(),
                    || {
                        reads += 1;
                        Some(state(role))
                    },
                    |command| {
                        prompted = true;
                        command == expected
                    },
                );
                assert_eq!(approved, Ok(expected));
                assert!(prompted);
                assert_eq!(reads, 2);
            }
        }
    }

    #[test]
    fn strict_raw_arguments_and_bridge_reject_duplicates() {
        let bridge = WebBridge::new(&[OPERATION]);
        for raw in [
            r#"{"task":"sound","task":"network"}"#,
            r#"{"task":"sound","t\u0061sk":"sound"}"#,
            r#"{"task":"sound","Task":"sound"}"#,
        ] {
            assert_eq!(Command::parse(raw), None);
            let request = format!(r#"{{"id":"a","op":"host.assist","args":{raw}}}"#);
            assert!(matches!(
                bridge.receive(ORIGIN, &request),
                Admission::Reply(_)
            ));
        }
        assert!(Command::parse(r#"{"task":"sound"}{}"#).is_none());
        for args in [
            Value::Null,
            json!(["sound"]),
            json!({}),
            json!({"Task":"sound"}),
            json!({"task":null}),
            json!({"task":1}),
            json!({"task":{"sound":null}}),
            json!({"task":"sound","args":[]}),
            json!({"task":"diagnostic","confirmed":true}),
            json!({"task":"SOUND"}),
            json!({"task":"sound "}),
            json!({"task":"ms-settings:sound"}),
            json!({"task":"https://example.invalid/"}),
        ] {
            assert_eq!(Command::parse(&args.to_string()), None);
            assert_eq!(
                Desktop::default().authorize(
                    &args,
                    &Cancellation::default(),
                    || panic!(),
                    |_| panic!()
                ),
                Err(Refusal::UnknownTask)
            );
        }
    }

    #[test]
    fn technical_profile_on_local_unlocked_production_console_only() {
        let base = state(Role::Tech);
        assert!(
            State {
                ceiling: Some(Role::Tech),
                ..base
            }
            .can_assist()
        );
        for op in [
            "app.demo",
            "records.test.import",
            "records.test.exit",
            "profile.select",
            "profile.configure",
        ] {
            assert!(
                !State {
                    current_operation: Some(op),
                    ..base
                }
                .can_assist()
            );
        }
        for denied in [
            state(Role::User),
            State {
                ceiling: None,
                ..base
            },
            State {
                ceiling: Some(Role::User),
                ..base
            },
            State {
                ceiling: Some(Role::Tech),
                ..state(Role::Admin)
            },
            State {
                session: Session {
                    locked: true,
                    ..base.session
                },
                ..base
            },
            State {
                session: Session {
                    test_mode: true,
                    ..base.session
                },
                ..base
            },
            State {
                simulation_root: true,
                ..base
            },
            State {
                test_environment: true,
                ..base
            },
            State {
                source_kind: Some("demo"),
                ..base
            },
            State {
                disposed: true,
                ..base
            },
            State {
                local_console: false,
                ..base
            },
        ] {
            assert!(!denied.can_assist());
            assert_eq!(denied.access(), None);
        }
    }

    #[test]
    fn window_and_profile_are_checked_again_after_consent() {
        let desktop = Desktop::default();
        let args = json!({"task":"diagnostic"});
        let ct = Cancellation::default();
        let initial = state(Role::Tech);
        for changed in [
            None,
            Some(State {
                window_ready: false,
                ..initial
            }),
            Some(State {
                foreground: false,
                ..initial
            }),
            Some(State {
                webview_source: "https://glpi-pilot.local.invalid",
                ..initial
            }),
            Some(State {
                ceiling: None,
                ..initial
            }),
            Some(State {
                session: Session {
                    locked: true,
                    ..initial.session
                },
                ..initial
            }),
            Some(state(Role::Admin)),
            Some(State {
                revision: 5,
                ..initial
            }),
            Some(State {
                session_version: 10,
                ..initial
            }),
        ] {
            if changed.and_then(State::access).is_none() {
                assert_eq!(
                    desktop.authorize(&args, &ct, || changed, |_| panic!()),
                    Err(Refusal::AccessDenied)
                );
            }
            let mut snapshots = [Some(initial), changed].into_iter();
            assert_eq!(
                desktop.authorize(&args, &ct, || snapshots.next().unwrap(), |_| true),
                Err(Refusal::SessionChanged)
            );
        }
    }

    #[test]
    fn nested_and_declined_prompts_cannot_authorize() {
        let desktop = Desktop::default();
        let args = json!({"task":"bluetooth"});
        let ct = Cancellation::default();
        let read = || Some(state(Role::Tech));
        let result = desktop.authorize(&args, &ct, read, |_| {
            assert_eq!(
                desktop.authorize(&args, &ct, read, |_| panic!()),
                Err(Refusal::Busy)
            );
            false
        });
        assert_eq!(result, Err(Refusal::Cancelled));
        assert!(desktop.authorize(&args, &ct, read, |_| true).is_ok());
    }

    #[test]
    fn real_bridge_cancellation_blocks_confirmation_and_late_approval() {
        let bridge = WebBridge::new(&[OPERATION]);
        let request = r#"{"id":"a","op":"host.assist","args":{"task":"display"}}"#;
        let Admission::Run(call) = bridge.receive(ORIGIN, request) else {
            panic!()
        };
        let response = call
            .execute(|op, args, ct| {
                assert_eq!(op, OPERATION);
                let desktop = Desktop::default();
                let result = desktop.authorize(
                    args,
                    ct,
                    || Some(state(Role::Tech)),
                    |_| {
                        assert!(matches!(
                            bridge.receive(ORIGIN, r#"{"id":"a","type":"cancel"}"#),
                            Admission::Ignore
                        ));
                        true
                    },
                );
                assert_eq!(result, Err(Refusal::SessionChanged));
                assert_eq!(
                    desktop.authorize(args, ct, || panic!(), |_| panic!()),
                    Err(Refusal::Cancelled)
                );
                Ok(json!({"executed":false,"message":result.unwrap_err().message()}))
            })
            .unwrap();
        let reply: Value = serde_json::from_str(&response).unwrap();
        assert_eq!(
            reply["result"],
            json!({"executed":false,"message":"Demande annulée ou session modifiée."})
        );
    }
}
