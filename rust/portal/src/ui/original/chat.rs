//! Dual chat configuration (`relais.chat.status`, `relais.chat.save`) and local
//! Windows OCR (`assistant.picture.read`) for the original WebView.
//! Enforces strict requester boundary: `Role::User` never receives the technical
//! chat profile or can mutate configuration. Never fabricates OCR text.
use super::*;
use crate::{ocr, site::Site, workspace};
#[cfg(test)]
use std::fs;
use std::time::{Duration, Instant};

pub(super) const OPS: &[&str] = &[
    "relais.chat.status",
    "relais.chat.save",
    "assistant.picture.read",
];

const CHAT_LOCKED: &str = "Déverrouillez le poste pour lire le contexte du chat.";
const CHAT_TECH_ONLY: &str =
    "La configuration des deux chats nécessite le profil Technicien ou Administrateur.";
const CHAT_MISSING: &str = "La configuration des chats est absente.";
const CHAT_DEMO_REFUSED: &str = "Fermez la simulation pour enregistrer la configuration des chats.";
const OCR_LOCKED: &str = "Déverrouillez le poste pour utiliser l’assistant.";
const OCR_BAD_IMAGE: &str = "Cette image n’a pas pu être lue.";
const OCR_TIMEOUT: &str = "La lecture de cette image a dépassé deux minutes.";
pub(super) struct Picture {
    pub(super) id: String,
    epoch: i64,
    began: Instant,
    worker: std::thread::JoinHandle<ocr::Output>,
}

fn chat_limits() -> Value {
    json!({
        "main": 4000,
        "context": 3000,
        "rules": 3000,
        "name": 80
    })
}

fn chat_status_payload(base: &std::path::Path, home: &str, role: Role, demo: bool) -> Local<Value> {
    let (active, configuration) = if demo {
        let chat = workspace::chat::defaults("");
        (
            chat.snapshot(role)?,
            if role == Role::User {
                Value::Null
            } else {
                serde_json::from_str(&chat.form()).map_err(|_| team::IO)?
            },
        )
    } else if role == Role::User {
        (workspace::chat::active(base, home, role)?, Value::Null)
    } else {
        let chat = workspace::Store::open(base, home, role)?.chat(role)?;
        (
            chat.snapshot(role)?,
            serde_json::from_str(&chat.form()).map_err(|_| team::IO)?,
        )
    };
    Ok(json!({
        "active": active,
        "canConfigure": role != Role::User && !demo,
        "configuration": configuration,
        "limits": chat_limits()
    }))
}

impl Host {
    pub(super) fn reading(&self, id: &str) -> bool {
        self.picture.as_ref().is_some_and(|job| job.id == id)
    }
    pub(super) fn picture_tick(&mut self, web: &Original) -> Result<()> {
        let Some(job) = self.picture.as_ref() else {
            return Ok(());
        };
        let expired = job.began.elapsed() >= Duration::from_secs(120);
        if !expired && !job.worker.is_finished() {
            return Ok(());
        }
        let Some(job) = self.picture.take() else {
            return Ok(());
        };
        let out = if policy::blocked()
            || policy::profile() != self.profile
            || policy::generation() != job.epoch
        {
            Err(OCR_LOCKED)
        } else if expired {
            Err(OCR_TIMEOUT)
        } else {
            job.worker
                .join()
                .unwrap_or(Err(OCR_BAD_IMAGE))
                .map(|text| json!({"text":text}))
        };
        reply(web, &job.id, out)
    }
    pub(super) fn chat_action(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if op == "assistant.picture.read" {
            if policy::blocked() {
                return Err(OCR_LOCKED);
            }
            if self.picture.is_some() {
                return Err("Une image est déjà en cours de lecture.");
            }
            let bytes = ocr::picture::decode(a["picture"].as_str().ok_or(OCR_BAD_IMAGE)?)?;
            let epoch = policy::generation();
            let worker = std::thread::Builder::new()
                .name("lecture-image".into())
                .spawn(move || ocr::picture::read(bytes))
                .map_err(|_| OCR_BAD_IMAGE)?;
            self.picture = Some(Picture {
                id: id.to_owned(),
                epoch,
                began: Instant::now(),
                worker,
            });
            return Ok(Value::Null);
        }

        if policy::blocked() {
            return Err(CHAT_LOCKED);
        }
        let site_home = if self.check || self.demo.is_some() {
            "https://simulation.glpi-pilot.invalid/".to_owned()
        } else {
            let raw = archives::site(&self.settings.value)?;
            Site::parse(&raw)
                .map(|s| s.home().to_owned())
                .ok_or(CHAT_LOCKED)?
        };
        let base = if self.check || self.demo.is_some() {
            std::path::PathBuf::new()
        } else {
            work::local(false)?
        };

        if op == "relais.chat.status" {
            return chat_status_payload(&base, &site_home, role, self.check || self.demo.is_some());
        }

        // relais.chat.save
        if role == Role::User {
            return Err(CHAT_TECH_ONLY);
        }
        if self.check || self.demo.is_some() {
            return Err(CHAT_DEMO_REFUSED);
        }
        if self.pending.is_some() || self.assistant.busy() {
            return Err("Une question est déjà en cours.");
        }
        let cfg_val = a
            .get("configuration")
            .filter(|v| v.is_object())
            .ok_or(CHAT_MISSING)?;
        let raw_json = serde_json::to_string(cfg_val).map_err(|_| CHAT_MISSING)?;
        let store = workspace::Store::open(&base, &site_home, role)?;
        let current = store.chat(role)?;
        let next = current.edit(&raw_json)?;

        let epoch = policy::generation();
        if !web.confirming(id, || {
            win.confirm("Enregistrer la nouvelle configuration des deux chats pour ce site ?")
        }) {
            return Err("Choix annulé.");
        }
        if policy::blocked() || policy::profile() != self.profile || policy::generation() != epoch {
            return Err(PROFILE);
        }
        store.save_chat(role, &current, &next)?;
        self.assistant = Assistant::default();
        self.conversation = None;
        self.revision += 1;
        let saved = serde_json::from_str::<Value>(&next.form()).map_err(|_| team::IO)?;
        let active = workspace::chat::active(&base, &site_home, role)?;
        Ok(json!({
            "configuration": saved,
            "active": active
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn requester_never_receives_technical_chat_configuration() {
        let root = std::env::temp_dir().join(format!("glpi-chat-orig-{}", team::guid().unwrap()));
        let home = "https://fictif.glpi-pilot.invalid/";
        let user_view = chat_status_payload(&root, home, Role::User, false).unwrap();
        assert_eq!(user_view["canConfigure"], false);
        assert!(user_view["configuration"].is_null());
        assert_eq!(user_view["active"]["audience"], "user");
        assert_eq!(user_view["limits"]["main"], 4000);

        let tech_view = chat_status_payload(&root, home, Role::Tech, false).unwrap();
        assert_eq!(tech_view["canConfigure"], true);
        assert!(tech_view["configuration"].is_object());
        assert_eq!(tech_view["active"]["audience"], "technical");

        let demo_view = chat_status_payload(&root, home, Role::Tech, true).unwrap();
        assert_eq!(demo_view["canConfigure"], false);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn chat_save_validates_secrets_and_persists_revision() {
        let root = std::env::temp_dir().join(format!("glpi-chat-save-{}", team::guid().unwrap()));
        let home = "https://fictif.glpi-pilot.invalid/";
        let store = workspace::Store::open(&root, home, Role::Tech).unwrap();
        let cur = store.chat(Role::Tech).unwrap();
        let mut cfg: Value = serde_json::from_str(&cur.form()).unwrap();
        cfg["mainContext"] = json!("Contexte fictif sans secret");
        let next = cur.edit(&cfg.to_string()).unwrap();
        store.save_chat(Role::Tech, &cur, &next).unwrap();

        let reloaded = store.chat(Role::Tech).unwrap();
        let form: Value = serde_json::from_str(&reloaded.form()).unwrap();
        assert_eq!(form["revision"], 2);
        assert_eq!(form["mainContext"], "Contexte fictif sans secret");

        // Secret rejection
        let mut bad = form.clone();
        bad["mainContext"] = json!("api_key=secret123");
        assert!(reloaded.edit(&bad.to_string()).is_err());

        // Stale revision rejection
        assert!(store.save_chat(Role::Tech, &cur, &next).is_err());
        drop(store);
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn simulated_chat_never_loads_the_real_configuration() {
        let base = std::env::temp_dir().join(format!("chat-isole-{}", team::guid().unwrap()));
        let site = "https://test.invalid/";
        let store = workspace::Store::open(&base, site, Role::Tech).unwrap();
        let initial = store.chat(Role::Tech).unwrap();
        let mut v: Value = serde_json::from_str(&initial.form()).unwrap();
        v["technical"]["context"] = json!("CONFIDENTIEL TECHNIQUE");
        v["user"]["context"] = json!("Aide locale");
        let saved = initial.edit(&v.to_string()).unwrap();
        store.save_chat(Role::Tech, &initial, &saved).unwrap();
        drop(store);
        let user = chat_status_payload(&base, site, Role::User, false).unwrap();
        assert_eq!(user["active"]["context"], "Aide locale");
        assert!(!user.to_string().contains("CONFIDENTIEL"));
        let demo = chat_status_payload(&base, site, Role::Admin, true).unwrap();
        assert!(!demo.to_string().contains("CONFIDENTIEL"));
        assert!(!demo.to_string().contains("Aide locale"));
        fs::remove_dir_all(&base).unwrap();
    }
}
