//! Freeze the offer per launch. Only the owner of the launch claim can interrupt it.
//! The admission follows PilotApplication.StartupCollection.cs of 6.4 step by step.
use super::{Local, Value, json, team};
use serde::Deserialize;
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
};
#[derive(Clone, Copy, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Context {
    simulation: bool,
    local_source: bool,
    historical_source: bool,
    already_collected: bool,
    session_locked: bool,
    editor_open: bool,
    busy: bool,
    browser_available: bool,
    network_available: bool,
}
type Decision = (&'static str, &'static str);
const REPEAT: Decision = (
    "already-attempted",
    "La collecte à l’ouverture a déjà été demandée pendant ce lancement.",
);
fn evaluate(enabled: bool, configured: bool, c: &Context) -> Decision {
    for (hold, reason, message) in [
        (
            !enabled,
            "disabled",
            "La collecte à l’ouverture est désactivée sur ce poste.",
        ),
        (
            c.simulation,
            "simulation",
            "La démonstration et la simulation conservent leurs données locales.",
        ),
        (
            c.local_source,
            "local-source",
            "Le fichier ou le relevé local reste affiché ; aucune collecte GLPI ne démarre à l’ouverture.",
        ),
        (
            c.historical_source,
            "history-source",
            "L’historique ouvert reste affiché ; aucune collecte GLPI ne démarre automatiquement.",
        ),
        (
            c.already_collected,
            "already-collected",
            "Une collecte a déjà été lancée pendant cette ouverture.",
        ),
        (
            c.session_locked,
            "session-locked",
            "La session est verrouillée ; la collecte à l’ouverture n’est pas lancée.",
        ),
        (
            c.editor_open,
            "editor-open",
            "Un formulaire est ouvert ; la collecte à l’ouverture n’est pas lancée.",
        ),
        (
            c.busy,
            "busy",
            "Un traitement est déjà en cours ; la collecte à l’ouverture n’est pas mise en attente.",
        ),
        (
            !configured,
            "configuration-incomplete",
            "Renseignez la recherche GLPI et le dossier d’export pour collecter à l’ouverture.",
        ),
        (
            !c.browser_available,
            "browser-unavailable",
            "Le navigateur configuré est indisponible sur ce poste.",
        ),
        (
            !c.network_available,
            "offline",
            "La connexion réseau n’est pas disponible ; le dernier relevé reste affiché.",
        ),
    ] {
        if hold {
            return (reason, message);
        }
    }
    (
        "ready",
        "La recherche GLPI active sera collectée après l’ouverture de l’interface.",
    )
}
const UNOPENED: Decision = (
    "not-ready",
    "L’interface doit terminer son ouverture avant la collecte.",
);
const FOREIGN: Decision = (
    "not-ready",
    "Cette demande ne correspond pas à l’ouverture courante de l’interface.",
);
/// What the host observes when a request arrives. The two stamps identify
/// the settings and the displayed reading without exposing their content.
pub(super) struct Live {
    enabled: bool,
    configured: bool,
    context: Context,
    configuration: String,
    source: String,
}
pub(super) struct Offer {
    decision: Option<Decision>,
    token: String,
    attempted: bool,
    reserved: bool,
    other: bool,
    configuration: String,
    source: String,
    cancel: Option<Arc<AtomicBool>>,
}
impl Offer {
    fn new() -> Self {
        Self {
            decision: None,
            token: String::new(),
            attempted: false,
            reserved: false,
            other: false,
            configuration: String::new(),
            source: String::new(),
            cancel: None,
        }
    }
    fn evaluate(&self, live: &Live) -> Decision {
        let mut context = live.context;
        context.already_collected |= self.other;
        evaluate(live.enabled, live.configured, &context)
    }
    // The first bootstrap freezes one offer. A later refresh or settings
    // change never arms another collection during the same launch.
    fn prepare(&mut self, live: &Live) -> Local<Value> {
        if self.decision.is_none() {
            self.token = team::guid()?;
            let decision = self.evaluate(live);
            if decision.0 == "ready" {
                self.configuration.clone_from(&live.configuration);
                self.source.clone_from(&live.source);
            }
            self.decision = Some(decision);
        }
        Ok(self.state())
    }
    pub(super) fn cold(s: &Value, check: bool) -> Local<Self> {
        // This WebView is the local renderer. It owns no authenticated portal
        // controller. Do not silently create one on the first bootstrap.
        let mut offer = Self::new();
        offer.prepare(&Self::unattached(s, check))?;
        Ok(offer)
    }
    fn unattached(s: &Value, check: bool) -> Live {
        let configured = ["portalUrl", "exportFolder"]
            .iter()
            .all(|k| s[k].as_str().is_some_and(|x| !x.trim().is_empty()));
        Live {
            enabled: s["automation"]["collectOnStartup"] == true,
            configured,
            context: Context {
                simulation: check,
                local_source: false,
                historical_source: false,
                already_collected: false,
                session_locked: false,
                editor_open: false,
                busy: false,
                browser_available: false,
                network_available: false,
            },
            configuration: String::new(),
            source: String::new(),
        }
    }
    fn state_for(&self, (reason, message): Decision) -> Value {
        json!({"reason":reason,"message":message,"eligible":reason=="ready"&&!self.attempted,"attempted":self.attempted,"token":self.token})
    }
    pub(super) fn state(&self) -> Value {
        let decision = self.decision.unwrap_or(UNOPENED);
        self.state_for(if self.attempted && decision.0 == "ready" {
            REPEAT
        } else {
            decision
        })
    }
    fn skipped(&self, reason: Option<Decision>) -> Value {
        let state = match reason {
            Some(reason) => {
                let mut state = self.state_for(reason);
                state["eligible"] = json!(false);
                state
            }
            None => self.state(),
        };
        json!({"started":false,"skipped":true,"startupCollection":state})
    }
    fn valid(&self, a: &Value) -> bool {
        a["token"].as_str() == Some(self.token.as_str())
    }
    // A valid request is consumed at once, including a busy one. An invalid
    // token cannot consume the offer of the window. Err carries the reply.
    fn admit(&mut self, a: &Value, busy: bool, locked: bool, editor: bool) -> Result<(), Value> {
        let Some(decision) = self.decision.filter(|_| self.valid(a)) else {
            return Err(self.skipped(Some(FOREIGN)));
        };
        if self.attempted {
            return Err(self.skipped(Some(REPEAT)));
        }
        self.attempted = true;
        if decision.0 != "ready" {
            return Err(self.skipped(None));
        }
        let held = if busy {
            Some((
                "busy",
                "Un traitement est déjà en cours ; la collecte à l’ouverture n’est pas mise en attente.",
            ))
        } else if locked {
            Some((
                "session-locked",
                "La session est verrouillée ; aucune collecte à l’ouverture ne sera lancée plus tard.",
            ))
        } else if editor {
            Some((
                "editor-open",
                "Un formulaire est ouvert ; la collecte à l’ouverture n’est pas lancée.",
            ))
        } else {
            None
        };
        if held.is_some() {
            self.decision = held;
            return Err(self.skipped(None));
        }
        self.reserved = true;
        Ok(())
    }
    // Once the execution gate is held, look again: the settings, the reading
    // or the workstation may have changed since the window opened.
    fn begin(&mut self, a: &Value, live: &Live) -> Result<Arc<AtomicBool>, Value> {
        if !self.reserved || !self.valid(a) {
            let message = self.state()["message"]
                .as_str()
                .unwrap_or_default()
                .to_owned();
            let mut reply = self.skipped(None);
            reply["startupCollection"]["reason"] = json!("not-ready");
            reply["startupCollection"]["message"] = json!(message);
            reply["startupCollection"]["eligible"] = json!(false);
            return Err(reply);
        }
        self.reserved = false;
        let mut decision = self.evaluate(live);
        if decision.0 == "ready" && self.configuration != live.configuration {
            decision = (
                "configuration-changed",
                "Les réglages ont changé depuis l’ouverture ; lancez la collecte depuis la recherche choisie.",
            );
        } else if decision.0 == "ready" && self.source != live.source {
            decision = (
                "source-changed",
                "Le relevé affiché a changé depuis l’ouverture ; aucune collecte automatique ne le remplace.",
            );
        }
        self.configuration.clear();
        self.source.clear();
        self.decision = Some(decision);
        if decision.0 != "ready" {
            return Err(self.skipped(None));
        }
        let signal = Arc::new(AtomicBool::new(false));
        self.cancel = Some(signal.clone());
        Ok(signal)
    }
    fn end(&mut self, signal: &Arc<AtomicBool>) {
        if self
            .cancel
            .as_ref()
            .is_some_and(|own| Arc::ptr_eq(own, signal))
        {
            self.cancel = None;
        }
    }
    #[cfg(test)]
    fn started(&self, result: Value) -> Value {
        json!({"started":true,"skipped":false,"startupCollection":self.state(),"result":result})
    }
    // Reading tickets stops the automatic collection. Any other collection
    // requested during this launch disarms the offer.
    #[cfg(test)]
    fn other(&mut self, op: &str) {
        if matches!(
            op,
            "records.list" | "workplace.ticket.list" | "workplace.ticket.open"
        ) {
            self.interrupt_for_tickets();
        }
        if matches!(
            op,
            "collect.run"
                | "collect.manual"
                | "collect.campaign"
                | "collect.captureDownload"
                | "automation.recipe"
                | "library.capture"
        ) {
            self.other = true;
        }
    }
    pub(super) fn skip(&mut self, a: &Value, s: &Value, check: bool) -> Local<Value> {
        if let Err(reply) = self.admit(a, false, false, false) {
            return Ok(reply);
        }
        match self.begin(a, &Self::unattached(s, check)) {
            Err(reply) => Ok(reply),
            Ok(signal) => {
                self.end(&signal);
                Err("Le navigateur de collecte n’est pas attaché à cette fenêtre.")
            }
        }
    }
    // Only the automatic startup owns this signal. The ordinary execution
    // gate stays closed until its cleanup has finished.
    fn interrupt_for_tickets(&mut self) -> bool {
        let live = self
            .cancel
            .as_ref()
            .is_some_and(|signal| !signal.swap(true, Ordering::SeqCst));
        if live {
            self.decision = Some((
                "ticket-consultation",
                "La collecte à l’ouverture s’arrête pour laisser consulter les tickets.",
            ));
        }
        live
    }
    pub(super) fn interrupt(&mut self, a: &Value) -> Value {
        let interrupted = self.valid(a) && self.interrupt_for_tickets();
        json!({"interrupted":interrupted,"startupCollection":self.state()})
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_startup_pinned_precedence_and_no_network_on_cold_boot() {
        let cases: Vec<Value> = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/startup.json"
        )))
        .unwrap();
        assert_eq!(cases.len(), 12);
        for case in cases {
            let c = serde_json::from_value(case["context"].clone()).unwrap();
            let (reason, message) =
                evaluate(case["enabled"] == true, case["configured"] == true, &c);
            assert_eq!(
                json!({"reason":reason,"message":message,"eligible":reason=="ready"}),
                case["decision"]
            );
        }
        let settings = super::super::preferences::defaults();
        let mut offer = Offer::cold(&settings, false).unwrap();
        let a = offer.state();
        assert_eq!(a["eligible"], false);
        assert_eq!(
            offer.skip(&json!({}), &settings, false).unwrap()["startupCollection"]["reason"],
            "not-ready"
        );
        assert_eq!(
            offer.skip(&a, &settings, false).unwrap()["startupCollection"]["attempted"],
            true
        );
        assert_eq!(
            offer.skip(&a, &settings, false).unwrap()["startupCollection"]["reason"],
            "already-attempted"
        );
    }
    #[test]
    fn original_interrupt_only_claimed_launch_and_never_ordinary_requests() {
        let mut offer = Offer::cold(&Value::Null, false).unwrap();
        offer.decision = Some(("ready", "test"));
        let a = offer.state();
        offer.admit(&a, false, false, false).unwrap();
        let signal = offer.begin(&a, &clear("", "")).unwrap();
        assert_eq!(
            offer.interrupt(&json!({"token":"invalid"}))["interrupted"],
            false
        );
        assert!(!signal.load(Ordering::SeqCst));
        assert_eq!(offer.interrupt(&a)["interrupted"], true);
        assert!(signal.load(Ordering::SeqCst));
        assert_eq!(offer.interrupt(&a)["interrupted"], false);
        assert!(offer.admit(&a, false, false, false).is_err());
        assert_eq!(offer.state()["reason"], "ticket-consultation");
    }
    fn clear(configuration: &str, source: &str) -> Live {
        Live {
            enabled: true,
            configured: true,
            context: Context {
                simulation: false,
                local_source: false,
                historical_source: false,
                already_collected: false,
                session_locked: false,
                editor_open: false,
                busy: false,
                browser_available: true,
                network_available: true,
            },
            configuration: configuration.to_owned(),
            source: source.to_owned(),
        }
    }
    const START: &str = "collect.startup";
    const STOP: &str = "collect.startup.interrupt";
    const TICKETS: [&str; 3] = [
        "records.list",
        "workplace.ticket.list",
        "workplace.ticket.open",
    ];
    // Same substitutions as the 6.4 session: only the ordinary collection
    // and the ticket bodies are fictitious. No browser, network or profile.
    struct Bench<'a> {
        mode: &'a str,
        role: &'a str,
        expected: &'a [Value],
        seen: usize,
        offer: Offer,
        token: String,
        dispatches: Vec<&'static str>,
        cleanup: bool,
        running: Option<Arc<AtomicBool>>,
        enabled: bool,
        configured: bool,
        browser: bool,
        network: bool,
        editor: bool,
        locked: bool,
        busy: bool,
        local: bool,
        history: bool,
        configuration: String,
        source: String,
    }
    impl Bench<'_> {
        fn live(&self) -> Live {
            let mut live = clear(&self.configuration, &self.source);
            live.enabled = self.enabled;
            live.configured = self.configured;
            live.context.local_source = self.local;
            live.context.historical_source = self.history;
            live.context.session_locked = self.locked;
            live.context.editor_open = self.editor;
            live.context.browser_available = self.browser;
            live.context.network_available = self.network;
            live
        }
        fn args(&self, input: &str) -> Value {
            match input {
                "foreign" => json!({"token":"other"}),
                "missing" => json!({}),
                "numeric" => json!({"token":3}),
                _ => json!({"token":self.token}),
            }
        }
        // Admission, then the second look once the execution gate is held.
        fn launch(&mut self, a: &Value) -> Result<Arc<AtomicBool>, Value> {
            self.offer.admit(a, self.busy, self.locked, self.editor)?;
            let live = self.live();
            let signal = self.offer.begin(a, &live)?;
            self.dispatches.push(START);
            Ok(signal)
        }
        fn record(
            &mut self,
            op: &str,
            input: &str,
            who: &str,
            answer: Value,
            error: &str,
            cancelled: bool,
        ) {
            let mut answer = answer;
            let own = self.offer.token.clone();
            let stable = |state: &mut Value| {
                if !own.is_empty() && state["token"] == own.as_str() {
                    state["token"] = json!("@launch");
                }
            };
            stable(&mut answer);
            if answer.get("startupCollection").is_some() {
                stable(&mut answer["startupCollection"]);
            }
            let row = json!({"op":op,"input":input,"role":who,"answer":answer,"error":error,
                "cancelled":cancelled,"count":self.dispatches.len()});
            assert_eq!(
                self.expected[self.seen], row,
                "{} · {}",
                self.mode, self.seen
            );
            self.seen += 1;
        }
        fn step(&mut self, op: &str, input: &str, audience: Option<&str>) {
            let who = audience.unwrap_or(self.role).to_owned();
            let a = self.args(input);
            if who == "user" {
                let refused = "Cette opération nécessite le profil Technicien ou Administrateur.";
                return self.record(op, input, &who, Value::Null, refused, false);
            }
            let (answer, error) = match op {
                "app.bootstrap" => {
                    let live = self.live();
                    let state = self.offer.prepare(&live).unwrap();
                    self.token = self.offer.token.clone();
                    (state, "")
                }
                STOP => (self.offer.interrupt(&a), ""),
                "collect.run" => {
                    self.offer.other(op);
                    self.dispatches.push("collect.run");
                    (json!({"fixture":true,"displayedSearch":false}), "")
                }
                _ => match self.launch(&a) {
                    Err(reply) => (reply, ""),
                    Ok(signal) => {
                        let reply = if self.mode == "failure" {
                            (Value::Null, "Lecture fictive interrompue.")
                        } else {
                            let result = json!({"fixture":true,"displayedSearch":true});
                            (self.offer.started(result), "")
                        };
                        self.offer.end(&signal);
                        reply
                    }
                },
            };
            self.record(op, input, &who, answer, error, false);
        }
        fn finish(&mut self) {
            let signal = self.running.take().unwrap();
            let cancelled = signal.load(Ordering::SeqCst);
            let answer = if cancelled {
                // The cancelled reading restores the GLPI view before leaving.
                self.cleanup = true;
                Value::Null
            } else {
                self.offer
                    .started(json!({"fixture":true,"displayedSearch":true}))
            };
            self.offer.end(&signal);
            let role = self.role.to_owned();
            self.record(START, "finish", &role, answer, "", cancelled);
        }
    }
    #[test]
    fn collectdesk_640_one_offer_second_look_interruption_and_ticket_priority() {
        let fixture: Value = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/collectdesk-session.json"
        )))
        .unwrap();
        let cases = fixture["cases"].as_array().unwrap();
        assert_eq!(cases.len(), 25);
        for case in cases {
            let mode = case["mode"].as_str().unwrap();
            let ticket = TICKETS.contains(&mode);
            let interrupt = mode == "interrupt" || ticket;
            let mut b = Bench {
                mode,
                role: case["role"].as_str().unwrap(),
                expected: case["calls"].as_array().unwrap(),
                seen: 0,
                offer: Offer::new(),
                token: String::new(),
                dispatches: Vec::new(),
                cleanup: false,
                running: None,
                enabled: mode != "disabled",
                configured: mode != "missing",
                browser: mode != "browser",
                network: mode != "offline",
                editor: mode == "editor",
                locked: mode == "locked",
                busy: false,
                local: matches!(mode, "file" | "local"),
                history: mode == "history",
                configuration: "A".into(),
                source: "0".into(),
            };
            assert_eq!(b.role, if mode == "admin" { "admin" } else { "tech" });
            if mode == "ready" {
                b.step(START, "foreign", None);
                b.step(STOP, "missing", None);
            }
            b.step("app.bootstrap", "valid", None);
            assert!(!b.token.is_empty());
            if matches!(mode, "ready" | "admin") {
                b.step(START, "valid", Some("user"));
                b.step(STOP, "valid", Some("user"));
                b.step(START, "missing", None);
                b.step(START, "numeric", None);
                b.step(START, "foreign", None);
                b.step(STOP, "foreign", None);
                b.step(STOP, "valid", None);
                b.step("app.bootstrap", "valid", None);
            }
            match mode {
                "disabled" => b.enabled = true,
                "missing" => b.configured = true,
                "configuration" => b.configuration = "A+1".into(),
                "source" => b.configuration = "B".into(),
                "observation" => b.source = "1".into(),
                "laterEditor" => b.editor = true,
                "laterLock" => b.locked = true,
                "laterOffline" => b.network = false,
                "laterBrowser" => b.browser = false,
                "other" => b.step("collect.run", "valid", None),
                _ => {}
            }
            if mode == "busy" {
                b.busy = true;
                b.step(START, "valid", None);
                b.busy = false;
            } else if mode == "ready" || interrupt {
                let a = b.args("valid");
                b.running = Some(b.launch(&a).unwrap());
                b.step(START, "valid", None);
                b.step(STOP, "foreign", None);
                if interrupt {
                    if ticket {
                        // The waiting reader is admitted behind the cleanup.
                        b.offer.other(mode);
                    } else {
                        b.step(STOP, "valid", None);
                    }
                    assert!(!b.cleanup);
                    b.step(STOP, "valid", None);
                }
                b.finish();
                if ticket {
                    let role = b.role.to_owned();
                    let after = json!({"afterCleanup":b.cleanup});
                    b.record(mode, "finish", &role, after, "", false);
                }
            } else {
                b.step(START, "valid", None);
            }
            b.locked = false;
            b.editor = false;
            b.step(STOP, "valid", None);
            b.step(START, "valid", None);
            b.step("app.bootstrap", "valid", None);
            if mode == "ready" {
                b.step("collect.run", "valid", None);
            }
            assert_eq!(b.seen, b.expected.len(), "{mode}");
            assert_eq!(json!(b.dispatches), case["dispatches"], "{mode}");
            assert_eq!(json!(b.cleanup), case["cleanup"], "{mode}");
        }
    }
}
