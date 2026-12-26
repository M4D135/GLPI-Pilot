//! Admission policy from Runtime/PilotApplication.Lanes.cs. The host still
//! checks registration and permissions before submitting an operation.
use super::Lane;
use serde_json::Value;

const QUESTIONS: &[&str] = &[
    "assistant.ask",
    "relais.agent.ask",
    "library.relais.ask",
    "relais.files.assist",
    "relais.files.web",
    "relais.pilot.navigate",
];

const BESIDE: &[&str] = &[
    "session.get",
    "settings.get",
    "identity.get",
    "operations.list",
    "app.copy",
    "app.appearance",
    "workplace.reminders.check",
    "library.collection.reception",
    "assistant.picture.read",
    "workplace.overview",
    "workplace.overview.rows",
    "workplace.day.get",
    "calendar.summary",
    "dashboard.business.bootstrap",
    "alerts.get",
    "workplace.queue.move",
    "records.list",
    "calendar.get",
    "calendar.item",
    "calendar.tickets",
    "calendar.forTicket",
    "calendar.conflicts.list",
    "calendar.preview",
    "calendar.suggest",
    "calendar.save",
    "calendar.shift",
    "calendar.remove",
    "calendar.undo",
    "library.get",
    "library.search",
    "library.ticket",
    "library.open",
    "library.capture.latest",
    "library.capture.entries",
    "sharing.business.status",
    "workspace.list",
    "workplace.get",
    "workplace.scope",
    "workplace.preferences.save",
    "workplace.personal.save",
    "workplace.draft.save",
    "workplace.ticket.list",
    "workplace.ticket.open",
    "workplace.ticket.close",
    "workplace.ticket.section",
    "workplace.ticket.cell",
    "workplace.ticket.position",
    "workplace.ticket.search",
    "workplace.ticket.insights",
    "workplace.ticket.links",
    "workplace.ticket.intelligence",
    "workplace.ticket.recurrence",
    "workplace.ticket.compare",
    "records.schema",
    "records.cell",
    "records.columns",
    "records.views",
    "dashboard.data",
    "dashboard.rows",
    "dashboard.catalog",
    "dashboard.layout.get",
    "dashboard.selection.get",
    "dashboard.history",
    "cache.state",
    "records.quality",
    "deployment.state",
    "library.index.get",
    "trial.state",
    "trial.pause",
    "trial.finish",
    "trial.item",
    "trial.grade",
    "trial.report",
    "trial.copy",
    "trial.erase",
    "study.view",
];

const STOPS: &[&str] = &[
    "profile.select",
    "profile.configure",
    "sources.select",
    "cache.restore",
    "records.file.close",
    "records.test.exit",
    "app.demo",
];

/// Opaque results of SourceContextSignature and SessionConfigurationSignature.
/// The host computes both. Do not copy signatures from the request body.
#[derive(Clone, Copy, PartialEq, Eq)]
pub struct Signatures<'a> {
    pub source: &'a str,
    pub configuration: &'a str,
}

#[derive(Clone, Copy)]
pub struct ValidatedSave<'a> {
    pub current: Signatures<'a>,
    pub sent: Signatures<'a>,
}

/// Capture this for a single request under the host's session lock. Supply
/// `save` only after reading that request's AppSettings and clearing any
/// mismatched ActiveSourceId (ReadSentSettings / ForgetOtherSource).
#[derive(Clone, Copy, Default)]
pub struct Context<'a> {
    pub locations_loaded: bool,
    pub test_mode: bool,
    pub save: Option<ValidatedSave<'a>>,
}

impl Context<'_> {
    fn checked_save(&self, arguments: &Value) -> Option<ValidatedSave<'_>> {
        arguments.get("settings")?.as_object()?;
        self.save
    }

    pub fn lane_of(&self, operation: &str, arguments: &Value) -> Lane {
        match operation {
            "settings.save"
                if self
                    .checked_save(arguments)
                    .is_some_and(|s| s.current == s.sent) =>
            {
                Lane::Beside
            }
            "dashboard.get"
                if !self.locations_loaded
                    && arguments.get("businessView").and_then(Value::as_str) == Some("sites") =>
            {
                Lane::Exclusive
            }
            "dashboard.get" => Lane::Beside,
            name if QUESTIONS.contains(&name) => Lane::Question,
            name if BESIDE.contains(&name) => Lane::Beside,
            _ => Lane::Exclusive,
        }
    }

    /// Also used as the barrier flag for OperationLanes::enter. The host
    /// cancels the outstanding questions before it waits at that barrier.
    pub fn stops_questions(&self, operation: &str, arguments: &Value) -> bool {
        match operation {
            "relais.agent.unload" => !self.test_mode,
            "settings.save" => self
                .checked_save(arguments)
                .is_some_and(|s| s.current.source != s.sent.source),
            name => STOPS.contains(&name),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::{Lane::*, *};
    use serde_json::json;
    use std::collections::BTreeMap;

    // Test only. Read the operation patterns on the left of each C# arm,
    // excluding argument literals such as "businessView" and "sites".
    fn switch(method: &str) -> BTreeMap<String, String> {
        let source = include_str!("../../../src/GlpiPilot/Runtime/PilotApplication.Lanes.cs");
        let body = source
            .split_once(method)
            .unwrap()
            .1
            .split_once("=> operation switch")
            .unwrap()
            .1
            .split_once('{')
            .unwrap()
            .1
            .split_once("};")
            .unwrap()
            .0;
        let clean = body
            .lines()
            .map(str::trim)
            .filter(|line| !line.starts_with("//"))
            .collect::<Vec<_>>()
            .join("\n");
        let mut cases = BTreeMap::new();
        for arm in clean.trim().split(",\n") {
            let (names, rule) = arm.trim().split_once("=>").unwrap();
            let rule = rule.split_whitespace().collect::<Vec<_>>().join(" ");
            for name in names.split_whitespace().filter(|word| *word != "or") {
                let name = name.trim_matches('"').to_owned();
                assert!(cases.insert(name, rule.clone()).is_none());
            }
        }
        cases
    }

    #[test]
    fn all_registered_operations_follow_the_csharp_switches_with_empty_arguments() {
        let mut lanes = switch("OperationLane LaneOf(");
        let mut stops = switch("bool StopsQuestions(");
        assert_eq!(lanes.remove("_").unwrap(), "OperationLane.Exclusive");
        assert_eq!(stops.remove("_").unwrap(), "false");
        assert_eq!(
            lanes.remove("settings.save").unwrap(),
            concat!(
                "ReadSentSettings(arguments) is { } sent && SourceContextSignature(Settings) == SourceContextSignature(sent) ",
                "&& SessionConfigurationSignature(Settings) == SessionConfigurationSignature(sent) ? OperationLane.Beside : OperationLane.Exclusive"
            )
        );
        assert_eq!(
            lanes.remove("dashboard.get").unwrap(),
            concat!(
                r#"arguments.TryGetProperty("businessView", out var view) && view.ValueKind == JsonValueKind.String && view.ValueEquals("sites") "#,
                "&& Locations is null ? OperationLane.Exclusive : OperationLane.Beside"
            )
        );
        assert_eq!(
            stops.remove("settings.save").unwrap(),
            "ReadSentSettings(arguments) is { } sent && SourceContextSignature(Settings) != SourceContextSignature(sent)"
        );
        assert_eq!(stops.remove("relais.agent.unload").unwrap(), "!IsTestMode");
        assert_eq!(lanes.len(), QUESTIONS.len() + BESIDE.len());
        assert_eq!(stops.len(), STOPS.len());
        let context = Context::default();
        let args = json!({});
        for op in include_str!("../../parity/operations.txt").lines() {
            let lane = match lanes.remove(op).as_deref() {
                Some("OperationLane.Question") => Question,
                Some("OperationLane.Beside") => Beside,
                None if op == "dashboard.get" => Beside,
                None => Exclusive,
                Some(rule) => panic!("unexpected admission rule {op}: {rule}"),
            };
            let stop = match stops.remove(op).as_deref() {
                Some("true") => true,
                None => op == "relais.agent.unload",
                Some(rule) => panic!("unexpected stop rule {op}: {rule}"),
            };
            assert_eq!(context.lane_of(op, &args), lane, "{op}");
            assert_eq!(context.stops_questions(op, &args), stop, "{op}");
        }
        assert!(lanes.is_empty() && stops.is_empty(), "{lanes:?} {stops:?}");
    }

    #[test]
    fn source_change_stops_questions_while_configuration_change_only_waits() {
        let current = Signatures {
            source: "source-a",
            configuration: "rules-1",
        };
        let args = json!({"settings":{"interfaceZoomPercent":110}});
        for (source, configuration, lane, stop) in [
            ("source-a", "rules-1", Beside, false),
            ("source-a", "rules-2", Exclusive, false),
            ("source-b", "rules-1", Exclusive, true),
            ("source-b", "rules-2", Exclusive, true),
        ] {
            let sent = Signatures {
                source,
                configuration,
            };
            let context = Context {
                save: Some(ValidatedSave { current, sent }),
                ..Context::default()
            };
            assert_eq!(context.lane_of("settings.save", &args), lane);
            assert_eq!(context.stops_questions("settings.save", &args), stop);
            for bad in [
                json!({}),
                json!({"settings":null}),
                json!({"settings":[]}),
                json!({"settings":"invalid"}),
            ] {
                assert_eq!(context.lane_of("settings.save", &bad), Exclusive);
                assert!(!context.stops_questions("settings.save", &bad));
            }
        }
    }

    #[test]
    fn the_page_cannot_supply_a_validated_save_or_override_the_host_state() {
        let context = Context::default();
        let args = json!({"settings": {}, "current": "a", "sent": "a", "testMode":true, "locationsLoaded": true, "businessView":"sites"});
        assert_eq!(context.lane_of("settings.save", &args), Exclusive);
        assert!(!context.stops_questions("settings.save", &args));
        assert_eq!(context.lane_of("dashboard.get", &args), Exclusive);
        assert!(context.stops_questions("relais.agent.unload", &args));
        let test = Context {
            test_mode: true,
            locations_loaded: true,
            ..context
        };
        assert_eq!(test.lane_of("dashboard.get", &args), Beside);
        assert_eq!(test.lane_of("relais.agent.unload", &args), Exclusive);
        assert!(!test.stops_questions("relais.agent.unload", &args));
        assert!(test.stops_questions("records.test.exit", &args));
    }

    #[test]
    fn dashboard_first_site_load_and_operation_names_are_exact() {
        let context = Context::default();
        for view in [
            json!("Sites"),
            json!("sites "),
            json!("other"),
            json!(null),
            json!(["sites"]),
        ] {
            assert_eq!(
                context.lane_of("dashboard.get", &json!({"businessView":view})),
                Beside
            );
        }
        for op in [
            "",
            "assistant.ask ",
            "Assistant.ask",
            "assistant.ask.more",
            "unknown",
            "PROFILE.SELECT",
        ] {
            assert_eq!(context.lane_of(op, &json!({})), Exclusive);
            assert!(!context.stops_questions(op, &json!({})));
        }
    }
}
