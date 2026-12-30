//! File session for the original WebView. Paths are obtained only from Windows dialogs.
use super::*;
use crate::files::{Owner, Session};
pub(super) const OPS: &[&str] = &[
    "relais.files.load",
    "relais.files.preview",
    "relais.files.save",
    "relais.files.clear",
];
const LOST: &str = "La sélection a changé. Rechargez le document.";
pub(super) struct Work {
    id: String,
    rev: u64,
    data: Session,
}
impl Host {
    pub(super) fn copy_owner(&self) -> Local<Owner> {
        if self.demo.is_some() || self.power.sleeping() || policy::profile() != self.profile {
            return Err(PROFILE);
        }
        let site = if self.check {
            "https://simulation.glpi-pilot.invalid".to_owned()
        } else {
            archives::site(&self.settings.value)?
        };
        let mut active = Owner::new(&site, self.profile.active(), policy::blocked(), false)?;
        active.generation = Some(policy::generation() as u64);
        Ok(active)
    }
    pub(super) fn copies(&mut self, win: &Window, op: &str, a: &Value) -> Local<Value> {
        let current = self.copy_owner()?;
        if op == "relais.files.load" {
            let (session, name) = match a["source"].as_str() {
                Some("text") => (
                    Session::paste(current, a["text"].as_str().ok_or(LOST)?)?,
                    "Texte saisi".to_owned(),
                ),
                Some("pick") => {
                    if self.check {
                        return Ok(json!({"cancelled":true}));
                    }
                    let path = match files::file_dialog(win, None) {
                        Ok(p) => p,
                        Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                        Err(e) => return Err(e),
                    };
                    if self.copy_owner()? != current {
                        return Err(PROFILE);
                    }
                    let file = path
                        .file_name()
                        .and_then(|name| name.to_str())
                        .ok_or(LOST)?
                        .to_owned();
                    (Session::load(current, &path)?, file)
                }
                _ => {
                    return Err("Choisissez un fichier ou collez le texte dans la zone de saisie.");
                }
            };
            let id = team::guid()?;
            session.check(&self.copy_owner()?)?;
            let result = session.original_info(&id, &name)?;
            self.fichier = Some(Work {
                id,
                rev: self.revision,
                data: session,
            });
            return Ok(result);
        }
        if op == "relais.files.clear" {
            let found = self.fichier.as_ref().is_some_and(|f| a["id"] == f.id);
            if found {
                self.fichier = None
            }
            return Ok(json!({"cleared":found}));
        }
        let rev = self.revision;
        let work = self.fichier.as_mut().filter(|f| f.rev == rev).ok_or(LOST)?;
        work.data.check(&current)?;
        if op == "relais.files.preview" {
            if a["id"] != work.id {
                return Err(LOST);
            }
            return work.data.original_preview(&current, a);
        }
        if op != "relais.files.save" || a["confirmed"] != true {
            return Err("Confirmez l’aperçu avant de créer une copie.");
        }
        let token = a["token"].as_str().ok_or(LOST)?;
        let fmt = work.data.format(token)?.to_owned();
        if self.check {
            work.data.invalidate();
            return Ok(json!({"cancelled":true,"saved":false}));
        }
        let path = match files::file_dialog(win, Some(&fmt)) {
            Ok(p) => p,
            Err("Choix annulé.") => {
                work.data.invalidate();
                return Ok(json!({"cancelled":true,"saved":false}));
            }
            Err(e) => return Err(e),
        };
        let name = path
            .file_name()
            .and_then(|x| x.to_str())
            .ok_or(LOST)?
            .to_owned();
        let profile = self.profile;
        work.data.save(&path, token, true, || {
            if policy::blocked()
                || policy::profile() != profile
                || current.generation != Some(policy::generation() as u64)
            {
                return Err(PROFILE);
            }
            Ok(current.clone())
        })?;
        Ok(json!({"saved":true,"cancelled":false,"name":name}))
    }
}
