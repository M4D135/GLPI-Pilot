//! Original WebView handlers for Administration (`admin.*`), local backups (`backup.*`),
//! diagnostic (`app.diagnostic`), operation acknowledgement (`operations.acknowledge`),
//! and settings folders/backups (`settings.folder`, `settings.backups`).
//! Strict enforcement:
//! - Every `admin.*` operation requires `Role::Admin` (refuses both `Role::User` and `Role::Tech`).
//! - Demo mode never mutates real backups or administers PostgreSQL.
//! - Administrative credentials are never logged, cached, or persisted.
use super::*;
use crate::{site::Site, workspace};
use std::{
    fs,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    time::{Duration, Instant},
};

pub(super) const OPS: &[&str] = &[
    "admin.local.preview",
    "admin.local.reset",
    "admin.postgres.prepare",
    "admin.sites.export",
    "backup.list",
    "backup.create",
    "backup.preview",
    "backup.restore",
    "backup.settings",
    "app.diagnostic",
    "operations.acknowledge",
    "settings.folder",
    "settings.backups",
];

const ERR_ADMIN_ONLY: &str = "Cette action nécessite le profil Administrateur.";
const ERR_DEMO_ADMIN: &str = "Fermez la démonstration avant d’administrer la base locale.";
const ERR_DEMO_PG: &str = "La démonstration ne peut pas administrer un serveur PostgreSQL réel.";
const ERR_DEMO_BACKUP: &str = "La démonstration ne touche pas aux sauvegardes du poste.";
const ERR_RESET_CONFIRM: &str =
    "Affichez le bilan de la base locale puis confirmez cette réinitialisation.";
const ERR_PG_MODE: &str = "Sélectionnez PostgreSQL avant de préparer la base distante.";
const ERR_PG_ADMIN: &str =
    "Indiquez le compte administrateur PostgreSQL, distinct du compte technique.";
const ERR_BACKUP_CONFIRM: &str =
    "Affichez ce que la sauvegarde contient, puis confirmez la reprise.";
const ERR_BACKUP_SETTINGS_CONFIRM: &str = "Confirmez la reprise des réglages.";
const ERR_BAD_OP_ID: &str = "Identifiant d’opération invalide.";
const RESET_TTL: Duration = Duration::from_secs(600);

struct ResetDraft {
    token: String,
    include_team: bool,
    revision: u64,
    created: Instant,
}

#[derive(Default)]
pub(super) struct State {
    reset_draft: Option<ResetDraft>,
    setup: Option<Setup>,
}

struct Setup {
    id: String,
    epoch: i64,
    cancel: Arc<AtomicBool>,
    worker: std::thread::JoinHandle<Local<Value>>,
}
impl Drop for State {
    fn drop(&mut self) {
        self.stop();
    }
}
impl State {
    pub(super) fn preparing(&self) -> bool {
        self.setup.is_some()
    }
    pub(super) fn pending(&self, id: &str) -> bool {
        self.setup.as_ref().is_some_and(|job| job.id == id)
    }
    pub(super) fn stop(&self) {
        if let Some(job) = &self.setup {
            job.cancel.store(true, Ordering::Release);
        }
    }
    pub(super) fn poll(&mut self, web: &Original, profile: Profile) -> Result<()> {
        let Some(job) = &self.setup else {
            return Ok(());
        };
        let valid = job.epoch == policy::generation()
            && !policy::blocked()
            && policy::profile() == profile
            && profile.active() == Role::Admin
            && web.local_source().is_some();
        if !valid {
            self.stop();
        }
        if !job.worker.is_finished() {
            return Ok(());
        }
        let Some(job) = self.setup.take() else {
            return Ok(());
        };
        let result = job.worker.join().unwrap_or(Err(ERR_PG_MODE));
        reply(web, &job.id, if valid { result } else { Err(PROFILE) })
    }
    fn begin(
        &mut self,
        id: &str,
        epoch: i64,
        request: crate::central::provision::Request,
    ) -> Local<Value> {
        if self.preparing() {
            return Err("Une préparation PostgreSQL est déjà en cours.");
        }
        let cancel = Arc::new(AtomicBool::new(false));
        let stop = cancel.clone();
        let worker = std::thread::Builder::new()
            .name("preparation-base".into())
            .spawn(move || {
                request.run(|| {
                    if stop.load(Ordering::Acquire) || policy::cap() != Role::Admin {
                        return Err(PROFILE);
                    }
                    Ok(())
                })
            })
            .map_err(|_| team::IO)?;
        self.setup = Some(Setup {
            id: id.to_owned(),
            epoch,
            cancel,
            worker,
        });
        Ok(Value::Null)
    }

    pub(super) fn create_reset_draft(&mut self, include_team: bool, revision: u64) -> Local<Value> {
        let token = team::guid()?;
        self.reset_draft = Some(ResetDraft {
            token: token.clone(),
            include_team,
            revision,
            created: Instant::now(),
        });
        Ok(json!({
            "token": token,
            "tickets": 0,
            "teamItems": 0,
            "pendingTickets": 0,
            "pendingTeam": 0,
            "includeTeam": include_team,
            "message": "Une sauvegarde SQLite vérifiée précède l’effacement. Elle conserve aussi les titres et fiches de l’index du chat qui seront supprimés de la base. Les données distantes, les notes personnelles et les fichiers de tournées restent conservés. La synchronisation automatique sera mise en pause."
        }))
    }

    pub(super) fn consume_reset_draft(&mut self, a: &Value, revision: u64) -> Local<bool> {
        if a["confirmed"] != true {
            return Err(ERR_RESET_CONFIRM);
        }
        let token = a["token"].as_str().unwrap_or("").trim();
        let Some(draft) = self.reset_draft.take() else {
            return Err(ERR_RESET_CONFIRM);
        };
        if token.is_empty()
            || token.len() > 40
            || draft.token != token
            || draft.revision != revision
            || draft.created.elapsed() > RESET_TTL
        {
            return Err(ERR_RESET_CONFIRM);
        }
        Ok(draft.include_team)
    }

    fn operation_id(a: &Value) -> Local<&str> {
        let id = a["id"].as_str().unwrap_or("").trim();
        if id.is_empty() || id.encode_utf16().count() > 80 || id.chars().any(char::is_control) {
            return Err(ERR_BAD_OP_ID);
        }
        Ok(id)
    }
}

pub(super) fn validate_postgres_prepare(a: &Value) -> Local<()> {
    let mode = a["syncMode"]
        .as_str()
        .or_else(|| a["settings"]["syncMode"].as_str())
        .unwrap_or("");
    if mode != "postgres" {
        return Err(ERR_PG_MODE);
    }
    let admin_user = a["adminUsername"].as_str().unwrap_or("").trim();
    if admin_user.is_empty() || admin_user.len() > 200 || admin_user.chars().any(char::is_control) {
        return Err(ERR_PG_ADMIN);
    }
    let tech_user = a["username"]
        .as_str()
        .or_else(|| a["settings"]["username"].as_str())
        .unwrap_or("")
        .trim();
    if !tech_user.is_empty() && tech_user.eq_ignore_ascii_case(admin_user) {
        return Err(ERR_PG_ADMIN);
    }
    Ok(())
}

pub(super) fn check_admin(role: Role) -> Local<()> {
    if role != Role::Admin {
        return Err(ERR_ADMIN_ONLY);
    }
    Ok(())
}

impl Host {
    fn operation_log(&self) -> Local<Option<workspace::operations::Log>> {
        let role = self.profile.active();
        if role == Role::User || policy::blocked() || policy::profile() != self.profile {
            return Err(PROFILE);
        }
        if self.check || self.demo.is_some() || self.archives.source.is_none() {
            return Ok(None);
        }
        let base = work::local(false)?;
        if archives::read(&base)? != self.archives.source {
            return Err(PROFILE);
        }
        let home = Site::parse(&archives::site(&self.settings.value)?).ok_or(PROFILE)?;
        workspace::operations::Log::open(&base, home.home(), role).map(Some)
    }
    pub(super) fn operations(&self, diagnostic: bool) -> Local<Value> {
        let entries = self
            .operation_log()?
            .map(|log| log.entries())
            .unwrap_or_default();
        if !diagnostic {
            return Ok(json!({"entries":entries,"log":[],"health":[]}));
        }
        let unread = entries
            .iter()
            .filter(|v| v["acknowledged"] == false)
            .count();
        let text = format!(
            "GLPI-Pilot {}\nRust · WebView2\nMode {}\nRévision {}\nCollectes locales · {} dont {} non lues",
            env!("CARGO_PKG_VERSION"),
            if self.demo.is_some() {
                "simulation"
            } else {
                "local"
            },
            self.revision,
            entries.len(),
            unread
        );
        Ok(
            json!({"text":text,"operations":entries,"version":env!("CARGO_PKG_VERSION"),"runtime":"Rust · WebView2",
            "engine":self.engine,"profile":self.profile,"revision":self.revision,"demo":self.demo.is_some(),"sleeping":self.power.sleeping(),"acknowledged":entries.len()-unread}),
        )
    }

    pub(super) fn admin_backup_action(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User {
            return Err(PROFILE);
        }
        if policy::blocked() {
            return Err(PROFILE);
        }

        if op.starts_with("admin.") {
            check_admin(role)?;
        }

        match op {
            "admin.local.preview" => {
                if self.demo.is_some() {
                    return Err(ERR_DEMO_ADMIN);
                }
                self.admin_backup
                    .create_reset_draft(a["includeTeam"] == true, self.revision)
            }
            "admin.local.reset" => {
                if self.demo.is_some() {
                    return Err(ERR_DEMO_ADMIN);
                }
                self.admin_backup.consume_reset_draft(a, self.revision)?;
                Err(UNAVAILABLE)
            }
            "admin.postgres.prepare" => {
                if self.demo.is_some() || self.check {
                    return Err(ERR_DEMO_PG);
                }
                if self.admin_backup.preparing() || self.archives.busy() {
                    return Err("Une opération sur la bibliothèque est en cours.");
                }
                let epoch = policy::generation();
                if policy::profile() != self.profile || web.local_source().is_none() {
                    return Err(PROFILE);
                }
                validate_postgres_prepare(a)?;
                let request = crate::central::provision::Request::parse(a)?;
                if !web.confirming(id, || win.confirm(&request.prompt())) {
                    return Err("Choix annulé.");
                }
                if policy::generation() != epoch
                    || policy::blocked()
                    || policy::profile() != self.profile
                    || web.local_source().is_none()
                {
                    return Err(PROFILE);
                }
                self.admin_backup.begin(id, epoch, request)
            }
            "admin.sites.export" => self.site_patch_action(win, web, id, op, a),
            "backup.list" | "backup.create" | "backup.preview" | "backup.restore"
            | "backup.settings" => {
                check_admin(role)?;
                if self.demo.is_some() || self.check {
                    return Err(ERR_DEMO_BACKUP);
                }
                let name = a["name"].as_str().unwrap_or("").trim();
                let code = a["code"].as_str().unwrap_or("").trim();
                let groups = a["categories"].as_str().unwrap_or("manquants").trim();
                if [name, code, groups]
                    .iter()
                    .any(|v| v.len() > 200 || v.contains(';') || v.chars().any(char::is_control))
                {
                    return Err(ERR_BACKUP_CONFIRM);
                }
                let (action, input) = match op {
                    "backup.list" => (37, String::new()),
                    "backup.create" => (38, String::new()),
                    "backup.preview" if !name.is_empty() => (39, name.to_owned()),
                    "backup.settings"
                        if a["confirmed"] == true && !name.is_empty() && !code.is_empty() =>
                    {
                        (41, format!("{name};{code}"))
                    }
                    "backup.settings" => return Err(ERR_BACKUP_SETTINGS_CONFIRM),
                    "backup.restore"
                        if a["confirmed"] == true && !name.is_empty() && !code.is_empty() =>
                    {
                        (40, format!("{name};{code};{groups}"))
                    }
                    _ => return Err(ERR_BACKUP_CONFIRM),
                };
                let epoch = policy::generation();
                let profile = self.profile;
                let guard = || {
                    !policy::blocked()
                        && policy::profile() == profile
                        && policy::generation() == epoch
                };
                let base = work::local(false)?;
                let site = Site::parse(&archives::site(&self.settings.value)?)
                    .map(|s| s.home().to_owned())
                    .ok_or("Configurez une installation GLPI valide.")?;
                let mut store = workspace::Store::open(&base, &site, role)?;
                let summary = store.recovery(
                    role,
                    action,
                    &input,
                    |msg| web.confirming(id, || win.confirm(msg)),
                    guard,
                )?;
                if !guard() {
                    return Err(PROFILE);
                }
                if action == 40 || action == 41 {
                    self.revision += 1;
                }
                Ok(json!({"summary":summary,"message":summary}))
            }
            "app.diagnostic" => self.operations(true),
            "operations.acknowledge" => {
                let key = State::operation_id(a)?;
                let mut log = self.operation_log()?.ok_or(ERR_BAD_OP_ID)?;
                if policy::blocked() || policy::profile() != self.profile {
                    return Err(PROFILE);
                }
                log.acknowledge(key)?;
                Ok(json!({"saved":true}))
            }
            "settings.folder" => {
                if self.check || self.demo.is_some() {
                    return Ok(json!({ "cancelled": true, "path": "" }));
                }
                let base = work::local(false)?;
                Ok(json!({
                    "cancelled": false,
                    "path": base.to_string_lossy()
                }))
            }
            "settings.backups" => {
                if self.check || self.demo.is_some() {
                    return Ok(json!({ "backups": [] }));
                }
                let base = work::local(false)?;
                let mut entries = Vec::new();
                if let Ok(dir) = fs::read_dir(&base) {
                    for entry in dir.flatten() {
                        let name = entry.file_name().to_string_lossy().into_owned();
                        if name.starts_with("settings-backup-") && name.ends_with(".json") {
                            entries.push(json!({ "name": name }));
                        }
                    }
                }
                entries.sort_by(|a, b| b["name"].as_str().cmp(&a["name"].as_str()));
                Ok(json!({ "backups": entries }))
            }
            _ => Err(UNAVAILABLE),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn admin_gate_rejects_user_and_tech_roles() {
        assert_eq!(check_admin(Role::User).unwrap_err(), ERR_ADMIN_ONLY);
        assert_eq!(check_admin(Role::Tech).unwrap_err(), ERR_ADMIN_ONLY);
        assert!(check_admin(Role::Admin).is_ok());
    }

    #[test]
    fn reset_draft_enforces_token_revision_and_single_use() {
        let mut s = State::default();
        let draft = s.create_reset_draft(true, 4).unwrap();
        let token = draft["token"].as_str().unwrap();

        // Missing confirmation
        assert_eq!(
            s.consume_reset_draft(&json!({"token": token, "confirmed": false}), 4)
                .unwrap_err(),
            ERR_RESET_CONFIRM
        );
        // Re-issue and verify stale revision fails
        let draft2 = s.create_reset_draft(false, 5).unwrap();
        let token2 = draft2["token"].as_str().unwrap();
        assert_eq!(
            s.consume_reset_draft(&json!({"token": token2, "confirmed": true}), 6)
                .unwrap_err(),
            ERR_RESET_CONFIRM
        );
        // Valid consumption succeeds once and cannot be replayed
        let draft3 = s.create_reset_draft(true, 7).unwrap();
        let token3 = draft3["token"].as_str().unwrap();
        assert!(
            s.consume_reset_draft(&json!({"token": token3, "confirmed": true}), 7)
                .unwrap()
        );
        assert_eq!(
            s.consume_reset_draft(&json!({"token": token3, "confirmed": true}), 7)
                .unwrap_err(),
            ERR_RESET_CONFIRM
        );
    }

    #[test]
    fn postgres_prepare_validation_enforces_mode_and_distinct_admin() {
        assert_eq!(
            validate_postgres_prepare(&json!({"syncMode": "folder"})).unwrap_err(),
            ERR_PG_MODE
        );
        assert_eq!(
            validate_postgres_prepare(&json!({"syncMode": "postgres", "adminUsername": ""}))
                .unwrap_err(),
            ERR_PG_ADMIN
        );
        assert_eq!(
            validate_postgres_prepare(&json!({
                "syncMode": "postgres",
                "username": "glpi_tech",
                "adminUsername": "GLPI_TECH"
            }))
            .unwrap_err(),
            ERR_PG_ADMIN
        );
        assert!(
            validate_postgres_prepare(&json!({
                "syncMode": "postgres",
                "username": "glpi_tech",
                "adminUsername": "pg_admin"
            }))
            .is_ok()
        );
    }

    #[test]
    fn operations_acknowledge_rejects_empty_and_control_chars() {
        assert!(State::operation_id(&json!({"id": ""})).is_err());
        assert!(State::operation_id(&json!({"id": "op\n1"})).is_err());
        assert_eq!(
            State::operation_id(&json!({"id":"op-42"})).unwrap(),
            "op-42"
        );
    }
}
