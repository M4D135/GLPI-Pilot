//! Explicit management actions on the original settings screen. The client
//! never starts the component. Re-check the active profile after each dialog.
use super::*;
use crate::harness::component::Component;
pub(super) const OPS: &[&str] = &[
    "relais.harness.status",
    "relais.harness.install",
    "relais.harness.install.cancel",
    "relais.harness.import",
    "relais.harness.enable",
    "relais.harness.remove",
];
impl Host {
    pub(super) fn opencode(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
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
        if policy::blocked() || self.profile.active() == Role::User {
            return Err(PROFILE);
        }
        let c = Component::system()?;
        if op == "relais.harness.status" {
            let mut s = c.status(self.check || self.demo.is_some())?;
            if !self.check && self.demo.is_none() {
                s["install"] = self.component.view()
            }
            return Ok(s);
        }
        if op == "relais.harness.install.cancel" {
            self.component.cancel();
            return Ok(json!({"cancelled":true}));
        }
        guard()?;
        if self.component.busy() || self.catalogue.busy() {
            return Err("Un transfert est déjà en cours.");
        }
        match op {
            "relais.harness.install" => {
                let epoch = policy::generation();
                let active = self.profile.active();
                if !cfg!(target_arch = "x86_64") || c.status(false)?["installed"] == true {
                    return Err("Composant indisponible ou déjà installé.");
                }
                if !web.confirming(id,||win.confirm("Télécharger OpenCode depuis la version officielle GitHub et l’installer après vérification des deux empreintes ? Il restera désactivé.")){return Err("Choix annulé.")}
                guard()?;
                if epoch != policy::generation() || web.local_source().is_none() {
                    return Err(PROFILE);
                }
                let progress = Arc::<Progress>::default();
                let copy = progress.clone();
                let worker = std::thread::Builder::new()
                    .spawn(move || {
                        let check = || {
                            copy.check()?;
                            if !policy::cap().choices().contains(&active) {
                                return Err(PROFILE);
                            }
                            Ok(())
                        };
                        check()?;
                        let data = copy.component()?;
                        check()?;
                        c.install_bytes(&data, check)
                    })
                    .map_err(|_| team::IO)?;
                self.component.active = Some(Job {
                    revision: self.revision,
                    epoch,
                    progress,
                    last: u64::MAX,
                    worker: Some(worker),
                });
                return Ok(json!({"started":true}));
            }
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

use super::catalogue::Progress;
use std::{sync::Arc, thread::JoinHandle};
#[derive(Default)]
pub(super) struct Install {
    active: Option<Job>,
    last: Value,
}
struct Job {
    revision: u64,
    epoch: i64,
    progress: Arc<Progress>,
    last: u64,
    worker: Option<JoinHandle<Local<()>>>,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.progress.cancel()
    }
}
impl Install {
    pub(super) fn busy(&self) -> bool {
        self.active.is_some()
    }
    pub(super) fn cancel(&self) {
        if let Some(job) = &self.active {
            job.progress.cancel()
        }
    }
    fn view(&self) -> Value {
        self.active
            .as_ref()
            .map_or_else(|| self.last.clone(), |j| j.view("downloading", ""))
    }
}
impl Job {
    fn view(&self, state: &str, message: &str) -> Value {
        json!({"received":self.progress.count(),"total":glpi_pilot::models::opencode::BYTES,"state":state,"message":message})
    }
}
impl Host {
    pub(super) fn component_tick(&mut self, web: &Original) -> Result<()> {
        let Some(job) = self.component.active.as_mut() else {
            return Ok(());
        };
        let valid = policy::generation() == job.epoch
            && self.revision == job.revision
            && !policy::blocked()
            && self.profile == policy::profile()
            && self.demo.is_none()
            && !self.change
            && web.local_source().is_some();
        if !valid {
            job.progress.cancel()
        }
        if !job.worker.as_ref().is_some_and(|j| j.is_finished()) {
            let n = job.progress.count();
            if valid && n != job.last {
                job.last = n;
                event(web, "relais.harness.progress", job.view("downloading", ""))?
            }
            return Ok(());
        }
        let mut job = self.component.active.take().unwrap();
        let done = job.worker.take().unwrap().join().unwrap_or(Err(team::IO));
        if valid {
            let (state, msg) = match done {
                Ok(()) => ("installed", ""),
                Err(glpi_pilot::models::local::CANCELLED) => {
                    ("cancelled", "Téléchargement interrompu.")
                }
                Err(e) => ("failed", e),
            };
            self.component.last = job.view(state, msg);
            event(web, "relais.harness.progress", self.component.last.clone())?;
        }
        Ok(())
    }
}
