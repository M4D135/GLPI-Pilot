//! Freeze the offer per launch. Only the owner of the launch claim can interrupt it.
use super::{Local, Value, json, team};
use serde::Deserialize;
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
};
#[derive(Deserialize)]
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
pub(super) struct Offer {
    decision: Decision,
    token: String,
    attempted: bool,
    cancel: Option<Arc<AtomicBool>>,
}
impl Offer {
    pub(super) fn cold(s: &Value, check: bool) -> Local<Self> {
        // This WebView is the local renderer. It owns no authenticated portal
        // controller. Do not silently create one on the first bootstrap.
        let configured = ["portalUrl", "exportFolder"]
            .iter()
            .all(|k| s[k].as_str().is_some_and(|x| !x.trim().is_empty()));
        let decision = evaluate(
            s["automation"]["collectOnStartup"] == true,
            configured,
            &Context {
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
        );
        Ok(Self {
            decision,
            token: team::guid()?,
            attempted: false,
            cancel: None,
        })
    }
    fn state_for(&self, (reason, message): Decision) -> Value {
        json!({"reason":reason,"message":message,"eligible":reason=="ready"&&!self.attempted,"attempted":self.attempted,"token":self.token})
    }
    pub(super) fn state(&self) -> Value {
        self.state_for(if self.attempted && self.decision.0 == "ready" {
            REPEAT
        } else {
            self.decision
        })
    }
    fn claim(&mut self, a: &Value) -> Result<Arc<AtomicBool>, Decision> {
        if a["token"] != self.token {
            return Err((
                "not-ready",
                "Cette demande ne correspond pas à l’ouverture courante de l’interface.",
            ));
        }
        if self.attempted {
            return Err(REPEAT);
        }
        self.attempted = true;
        if self.decision.0 != "ready" {
            return Err(self.decision);
        }
        let signal = Arc::new(AtomicBool::new(false));
        self.cancel = Some(signal.clone());
        Ok(signal)
    }
    pub(super) fn skip(&mut self, a: &Value) -> Local<Value> {
        match self.claim(a) {
            Err(reason) => Ok(
                json!({"started":false,"skipped":true,"startupCollection":self.state_for(reason)}),
            ),
            Ok(_) => {
                self.cancel = None;
                Err("Le navigateur de collecte n’est pas attaché à cette fenêtre.")
            }
        }
    }
    pub(super) fn interrupt(&mut self, a: &Value) -> Value {
        let interrupted = a["token"] == self.token
            && self
                .cancel
                .take()
                .is_some_and(|signal| !signal.swap(true, Ordering::SeqCst));
        if interrupted {
            self.decision = (
                "ticket-consultation",
                "La collecte à l’ouverture s’arrête pour laisser consulter les tickets.",
            )
        }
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
        let mut offer = Offer::cold(&super::super::preferences::defaults(), false).unwrap();
        let a = offer.state();
        assert_eq!(a["eligible"], false);
        assert_eq!(
            offer.skip(&json!({})).unwrap()["startupCollection"]["reason"],
            "not-ready"
        );
        assert_eq!(
            offer.skip(&a).unwrap()["startupCollection"]["attempted"],
            true
        );
        assert_eq!(
            offer.skip(&a).unwrap()["startupCollection"]["reason"],
            "already-attempted"
        );
    }
    #[test]
    fn original_interrupt_only_claimed_launch_and_never_ordinary_requests() {
        let mut offer = Offer::cold(&Value::Null, false).unwrap();
        offer.decision = ("ready", "test");
        let a = offer.state();
        let signal = offer.claim(&a).unwrap();
        assert_eq!(
            offer.interrupt(&json!({"token":"invalid"}))["interrupted"],
            false
        );
        assert!(!signal.load(Ordering::SeqCst));
        assert_eq!(offer.interrupt(&a)["interrupted"], true);
        assert!(signal.load(Ordering::SeqCst));
        assert_eq!(offer.interrupt(&a)["interrupted"], false);
        assert!(offer.claim(&a).is_err());
        assert_eq!(offer.state()["reason"], "ticket-consultation");
    }
}
