//! Explicit management actions on the original settings screen. The client
//! never starts the component. Re-check the active profile after each dialog.
use super::*;
use crate::harness::component::Component;
pub(super) const OPS: &[&str] = &[
    "relais.harness.status",
    "relais.harness.import",
    "relais.harness.enable",
    "relais.harness.remove",
];
impl Host {
    pub(super) fn opencode(&self, win: &Window, op: &str, args: &Value) -> Local<Value> {
        let guard = || {
            if policy::blocked()
                || policy::profile() != self.profile
                || self.profile.active() == Role::User
                || self.assistant.busy()
                || self.pending.is_some()
            {
                return Err(PROFILE);
            }
            if self.demo.is_some() || self.check {
                return Err(
                    "Déverrouillez le poste et fermez la simulation pour gérer les modèles.",
                );
            }
            Ok(())
        };
        let c = Component::system()?;
        if op == "relais.harness.status" {
            return c.status(self.check || self.demo.is_some());
        }
        guard()?;
        match op {
            "relais.harness.enable" => {
                let on = args["on"].as_bool().ok_or(PROFILE)?;
                if on&&!win.confirm("Enregistrer votre choix d’activer OpenCode après vérification ? Le client Rust ne lance pas encore ce composant."){return Err("Choix annulé.")}
                c.enable(on, guard)?;
            }
            "relais.harness.import" => {
                let path = match files::dialog(win, None, "", "OpenCode ZIP\0*.zip\0") {
                    Ok(p) => p,
                    Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                    Err(e) => return Err(e),
                };
                if !win.confirm("Importer OpenCode 2.4.2 depuis cette archive après vérification des deux empreintes ? L’activation restera désactivée."){return Ok(json!({"cancelled":true}))}
                c.import(&path, guard)?;
                return Ok(json!({"cancelled":false}));
            }
            "relais.harness.remove" => {
                if !win.confirm("Retirer la copie locale vérifiée d’OpenCode ou désactiver la copie fournie avec le pack ?"){return Err("Choix annulé.")}
                c.remove(guard)?;
            }
            _ => return Err(UNAVAILABLE),
        }
        c.status(false)
    }
}
