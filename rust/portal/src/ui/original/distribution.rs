//! Import only the advertised display settings. Never echo another
//! workstation's routes, sources, credentials or update policy to the page.
use super::*;
use crate::{document::hash, workspace};
use std::path::{Path, PathBuf};
mod contract;
mod export;
use contract::{appearance, decode};
#[cfg(test)]
mod tests;
pub(super) const OPS: [&str; 8] = [
    "deployment.export",
    "deployment.default.save",
    "deployment.preview",
    "deployment.seed.preview",
    "deployment.apply",
    "deployment.decline",
    "deployment.state",
    "deployment.parts",
];
const STALE: &str = "La configuration, le profil ou le fichier a changé. Rouvrez l’aperçu.";
const INVALID: &str = "Ce fichier ne contient pas une configuration prise en charge.";
const LIMIT: usize = 8 * 1024 * 1024;
const REASON: &str = "Ce client Rust importe uniquement la présentation. Les autres paramètres, les droits et la collecte au démarrage restent inchangés.";
const PRODUCT: &str = env!("CARGO_PKG_VERSION");
const RECEIPT: &str = "presentation-refusee-v1.bin";
fn guard(profile: Profile, epoch: i64) -> Local<()> {
    if profile.active() == Role::User
        || policy::profile() != profile
        || policy::generation() != epoch
        || policy::blocked()
    {
        Err(PROFILE)
    } else {
        Ok(())
    }
}
fn read(path: &Path) -> Local<Vec<u8>> {
    let ext = if path
        .extension()
        .is_some_and(|s| s.eq_ignore_ascii_case("bin"))
    {
        "bin"
    } else {
        "json"
    };
    metrics::file_path(path.to_str().ok_or(INVALID)?, ext)?;
    team::directory(path.parent().ok_or(INVALID)?)?;
    team::read(path, if ext == "bin" { 131072 } else { LIMIT })
}
fn digest(bytes: &[u8]) -> String {
    hash(bytes).to_ascii_uppercase()
}
fn restore(path: &Path, bytes: &[u8], current: &Value) -> Local<Value> {
    let mut next = current.clone();
    let data = if path
        .extension()
        .is_some_and(|s| s.eq_ignore_ascii_case("bin"))
    {
        let backup: Value = workspace::unseal(bytes)?;
        if backup["format"] != "glpi-pilot.appearance.backup.v1" {
            return Err(INVALID);
        }
        backup["appearance"].clone()
    } else {
        decode(bytes)?
    };
    preferences::apply(&mut next, &data)?;
    if appearance(&next) != data {
        return Err(INVALID);
    }
    Ok(data)
}
fn backup(dir: &Path, current: &Value) -> Local<PathBuf> {
    team::make_local(dir)?;
    let path = dir.join(format!("presentation-{}.bin", team::guid()?));
    let data = workspace::sealed(
        &json!({"format":"glpi-pilot.appearance.backup.v1","appearance":appearance(current)}),
    )?;
    team::write(&path, &data, false)?;
    if restore(&path, &read(&path)?, current)? != appearance(current) {
        return Err(INVALID);
    }
    Ok(path)
}
pub(super) struct Draft {
    path: PathBuf,
    seed: bool,
    sha: String,
    token: String,
    revision: u64,
    started: Instant,
    before: Value,
    after: Value,
}
impl Draft {
    fn prepare(path: PathBuf, seed: bool, current: &Value, revision: u64) -> Local<Self> {
        let raw = read(&path)?;
        let after = restore(&path, &raw, current)?;
        Ok(Self {
            path,
            seed,
            sha: digest(&raw),
            token: team::guid()?,
            revision,
            started: Instant::now(),
            before: appearance(current),
            after,
        })
    }
    fn review(&self) -> Value {
        json!({"cancelled":false,"token":self.token,"fileName":self.path.file_name().and_then(|s|s.to_str()),"sha256":self.sha,
 "warnings":[REASON,"Sauvegarde chiffrée sur ce poste. Pour revenir en arrière, ouvrez le fichier .bin avec le même compte."],
 "sections":[{"key":"Settings","title":"Présentation du profil","before":self.before,"after":self.after,"changed":self.before!=self.after}]})
    }
    fn valid(
        &self,
        args: &Value,
        current: &Value,
        revision: u64,
        seed: Option<&Path>,
    ) -> Local<()> {
        if self.started.elapsed() >= Duration::from_secs(600)
            || self.revision != revision
            || args["token"] != self.token
            || args["confirmed"] != true
            || self.before != appearance(current)
            || self.seed && seed != Some(&self.path)
            || digest(&read(&self.path)?) != self.sha
        {
            return Err(STALE);
        }
        Ok(())
    }
}
fn seed_path(state: &Value) -> Local<PathBuf> {
    state["seedPath"].as_str().map(PathBuf::from).ok_or(INVALID)
}
fn receipt(sha: &str) -> Value {
    json!({"product":PRODUCT,"sha256":sha})
}
fn offer(state: &mut Value, local: &Path, current: &Value, revision: u64) -> Local<()> {
    if state["seedStatus"] == "absent" {
        return Ok(());
    }
    let path = seed_path(state)?;
    let draft = Draft::prepare(path, true, current, revision)?;
    let declined = team::directory(local).is_ok()
        && team::read(&local.join(RECEIPT), 8192)
            .and_then(|r| workspace::unseal::<Value>(&r))
            .is_ok_and(|r| r == receipt(&draft.sha));
    let same = draft.after == draft.before;
    state["seedStatus"] = json!(if same {
        "identical"
    } else if declined {
        "declined"
    } else {
        "pending"
    });
    state["seedMessage"] = json!(if same {
        "Présentation identique."
    } else if declined {
        "Présentation du pack refusée pour cette version."
    } else {
        REASON
    });
    state["offer"] =
        json!({"available":!declined&&!same,"version":PRODUCT,"sha256":draft.sha,"reason":REASON});
    Ok(())
}
impl Host {
    pub(super) fn distribution_state(&self) -> Local<Value> {
        if self.check || self.demo.is_some() {
            return Ok(
                json!({"simulation":true,"offer":{"available":false},"seedStatus":"simulation","seedMessage":"Configuration locale indisponible pendant l’exercice."}),
            );
        }
        let mut state = pack::deployment(&pack::root()?)?;
        if offer(
            &mut state,
            &work::local(false)?,
            &self.settings.value,
            self.revision,
        )
        .is_err()
        {
            state["seedStatus"] = json!("error");
            state["seedMessage"] = json!(INVALID);
        }
        Ok(state)
    }
    pub(super) fn distribution(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
        if op == "deployment.state" {
            return self.distribution_state();
        }
        if self.check
            || self.demo.is_some()
            || self.editing
            || self.assistant.busy()
            || self.pending.is_some()
        {
            return Err(PROFILE);
        }
        let epoch = policy::generation();
        let profile = self.profile;
        guard(profile, epoch)?;
        let local = work::local(false)?;
        match op {
            "deployment.export" | "deployment.default.save" => {
                self.write_deployment(win, web, id, args, op == "deployment.default.save")
            }
            "deployment.parts" => Ok(contract::parts(&self.settings.value)),
            "deployment.decline" => {
                let state = self.distribution_state()?;
                let sha = state["offer"]["sha256"].as_str().ok_or(STALE)?;
                if state["offer"]["available"] != true || args["sha256"] != sha {
                    return Err(STALE);
                }
                let source = seed_path(&state)?;
                team::make_local(&local)?;
                let path = local.join(RECEIPT);
                team::write_checked(
                    &path,
                    &workspace::sealed(&receipt(sha))?,
                    path.try_exists().map_err(|_| team::IO)?,
                    || {
                        guard(profile, epoch)?;
                        if digest(&read(&source)?) != sha
                            || source != seed_path(&pack::deployment(&pack::root()?)?)?
                        {
                            return Err(STALE);
                        }
                        Ok(())
                    },
                )?;
                self.distribution_draft = None;
                self.distribution_state()
            }
            "deployment.preview" | "deployment.seed.preview" => {
                self.distribution_draft = None;
                let seed = op == "deployment.seed.preview";
                let path = if seed {
                    seed_path(&pack::deployment(&pack::root()?)?)?
                } else {
                    match files::dialog(
                        win,
                        None,
                        "",
                        "Présentation du profil ou sauvegarde locale\0*.json;*.bin\0",
                    ) {
                        Ok(path) => path,
                        Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                        Err(e) => return Err(e),
                    }
                };
                guard(profile, epoch)?;
                let draft = Draft::prepare(path, seed, &self.settings.value, self.revision)?;
                let preview = draft.review();
                self.distribution_draft = Some(draft);
                Ok(preview)
            }
            "deployment.apply" => {
                let draft = self.distribution_draft.take().ok_or(STALE)?;
                let check = || {
                    guard(profile, epoch)?;
                    let path = if draft.seed {
                        Some(seed_path(&pack::deployment(&pack::root()?)?)?)
                    } else {
                        None
                    };
                    draft.valid(args, &self.settings.value, self.revision, path.as_deref())
                };
                check()?;
                if !web.confirming(id, || {
                    win.confirm(&format!(
                        "{REASON}\n\nSauvegarder et remplacer la présentation du profil ?"
                    ))
                }) {
                    return Err("Choix annulé.");
                }
                check()?;
                let path = backup(&local.join("sauvegardes"), &self.settings.value)?;
                check()?;
                self.settings.change(&draft.after, profile.active())?;
                self.revision += 1;
                Ok(
                    json!({"settings":self.settings.value,"session":self.current(),"backupPath":path,"sha256":draft.sha}),
                )
            }
            _ => Err(UNAVAILABLE),
        }
    }
}
