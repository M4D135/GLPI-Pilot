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
pub(super) fn access(role: Role) -> Local<()> {
    if role == Role::User {
        Err("Cette opération nécessite le profil Technicien ou Administrateur.")
    } else {
        Ok(())
    }
}
pub(super) const LOCKED: &str =
    "Déverrouillez le poste et fermez la simulation pour gérer les modèles.";
const CHOICE: &str = "Choix annulé.";
const DOWNLOADING: &str = "Le composant est déjà en cours de téléchargement.";
const WAIT: &str = "Attendez la fin du téléchargement, ou interrompez-le.";

struct Panel<'a> {
    component: &'a Component,
    transfer: &'a mut Install,
    role: Role,
    isolated: bool,
    occupied: bool,
}

impl Panel<'_> {
    fn status(&self) -> Local<Value> {
        let mut state = self.component.status(self.isolated)?;
        if !self.isolated {
            state["install"] = self.transfer.view();
        }
        Ok(state)
    }
    fn request(
        &mut self,
        op: &str,
        args: &Value,
        guard: impl Fn() -> Local<()>,
        pick: impl FnOnce() -> Local<Option<std::path::PathBuf>>,
        confirm: impl FnOnce(&str) -> bool,
        start: impl FnOnce() -> Local<Job>,
    ) -> Local<Value> {
        access(self.role)?;
        guard()?;
        if op == "relais.harness.status" {
            return self.status();
        }
        if self.isolated {
            return Err(LOCKED);
        }
        if op == "relais.harness.install.cancel" {
            self.transfer.cancel();
            return Ok(json!({"cancelled":true}));
        }
        if self.transfer.busy() {
            return Err(match op {
                "relais.harness.install" => DOWNLOADING,
                "relais.harness.remove" => WAIT,
                _ => "Un transfert est déjà en cours.",
            });
        }
        if self.occupied {
            return Err("Un transfert est déjà en cours.");
        }
        match op {
            "relais.harness.install" => {
                let state = self.status()?;
                if state["available"] != true {
                    return Err("Ce composant n’est pas disponible sur ce poste.");
                }
                if state["installed"] == true {
                    return Err("Composant indisponible ou déjà installé.");
                }
                if !confirm(
                    "Télécharger OpenCode depuis la version officielle GitHub et l’installer après vérification des deux empreintes ? Il restera désactivé.",
                ) {
                    return Err(CHOICE);
                }
                guard()?;
                self.transfer.active = Some(start()?);
                self.transfer.last = Value::Null;
                return Ok(json!({"started":true}));
            }
            "relais.harness.enable" => {
                let on = match args.get("on") {
                    None => false,
                    Some(v) => v.as_bool().ok_or("Choix invalide : on")?,
                };
                if on {
                    if self.status()?["installed"] != true {
                        return Err("Installez d’abord le composant.");
                    }
                    if !confirm(
                        "Enregistrer votre choix d’activer OpenCode après vérification ? Le client Rust ne lance pas encore ce composant.",
                    ) {
                        return Err(CHOICE);
                    }
                }
                self.component.enable(on, guard)?;
            }
            "relais.harness.import" => {
                let Some(path) = pick()? else {
                    return Ok(json!({"cancelled":true}));
                };
                guard()?;
                if !confirm(
                    "Importer OpenCode 2.4.2 depuis cette archive après vérification des deux empreintes ? L’activation restera désactivée.",
                ) {
                    return Ok(json!({"cancelled":true}));
                }
                self.component.import(&path, guard)?;
                return Ok(json!({"cancelled":false}));
            }
            "relais.harness.remove" => {
                if !confirm(
                    "Retirer la copie locale vérifiée d’OpenCode ou désactiver la copie fournie avec le pack ?",
                ) {
                    return Err(CHOICE);
                }
                self.component.remove(guard)?;
            }
            _ => return Err(UNAVAILABLE),
        }
        self.status()
    }
}
impl Host {
    pub(super) fn opencode(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let role = self.profile.active();
        access(role)?;
        let isolated = self.check || self.demo.is_some() || self.records_cache.testing();
        let revision = self.revision;
        let guard = || {
            if policy::blocked()
                || policy::profile() != self.profile
                || policy::generation() != epoch
                || self.change
                || web.local_source().is_none()
            {
                Err(PROFILE)
            } else {
                Ok(())
            }
        };
        guard()?;
        let c = Component::system()?;
        Panel {
            component: &c,
            transfer: &mut self.component,
            role,
            isolated,
            occupied: self.catalogue.busy() || self.assistant.busy() || self.pending.is_some(),
        }
        .request(
            op,
            args,
            guard,
            || {
                let mut picked = Err(CHOICE);
                if !web.confirming(id, || {
                    picked = files::dialog(win, None, "", "OpenCode ZIP\0*.zip\0");
                    true
                }) {
                    return Ok(None);
                }
                match picked {
                    Ok(path) => Ok(Some(path)),
                    Err(CHOICE) => Ok(None),
                    Err(e) => Err(e),
                }
            },
            |text| web.confirming(id, || win.confirm(text)),
            || Job::spawn(c.clone(), epoch, revision, role),
        )
    }
}

#[cfg(test)]
mod tests;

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
    fn spawn(c: Component, epoch: i64, revision: u64, role: Role) -> Local<Self> {
        let progress = Arc::<Progress>::default();
        let copy = progress.clone();
        let worker = std::thread::Builder::new()
            .spawn(move || {
                let check = || {
                    copy.check()?;
                    if !policy::cap().choices().contains(&role) {
                        return Err(PROFILE);
                    }
                    Ok(())
                };
                check()?;
                copy.component(&c, check)
            })
            .map_err(|_| team::IO)?;
        Ok(Self {
            revision,
            epoch,
            progress,
            last: u64::MAX,
            worker: Some(worker),
        })
    }
    fn outcome(&self, done: Local<()>) -> Value {
        let (state, msg) = match done {
            Ok(()) => ("installed", ""),
            Err(glpi_pilot::models::local::CANCELLED) => (
                "cancelled",
                "Téléchargement interrompu. Il reprendra où il s’est arrêté.",
            ),
            Err(e) => ("failed", e),
        };
        self.view(state, msg)
    }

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
            && !self.check
            && !self.records_cache.testing()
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
            self.component.last = job.outcome(done);
            event(web, "relais.harness.progress", self.component.last.clone())?;
        }
        Ok(())
    }
}
