//! Bind credentials and automatic exchange to a confirmed, current document.
//! The serialized settings never include a password or permission to send.
use super::*;
use crate::{
    library::sharing::{Outcome, Settings, Shown},
    ui::folders,
};
use std::time::Instant;
use zeroize::Zeroizing;
type Password = Option<Zeroizing<String>>;
pub(super) struct Session {
    site: String,
    role: Role,
    epoch: i64,
    settings: Settings,
    password: Password,
    next: Instant,
}
impl Session {
    pub(super) fn has_password(&self, site: &str, role: Role) -> bool {
        self.password.is_some() && self.matches(site, role, &self.settings)
    }
    fn matches(&self, site: &str, role: Role, settings: &Settings) -> bool {
        self.role == role
            && self.epoch == policy::generation()
            && self.site == site
            && &self.settings == settings
    }
    pub(super) fn deadline(&self, site: &str, role: Role) -> Option<(Settings, String)> {
        if !self.matches(site, role, &self.settings)
            || !self.settings.auto_sync
            || (self.settings.postgres() && self.password.is_none())
        {
            return None;
        }
        let due: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now()
            .checked_add(self.next.saturating_duration_since(Instant::now()))?
            .into();
        Some((
            self.settings.clone(),
            due.to_rfc3339_opts(chrono::SecondsFormat::Secs, true),
        ))
    }
    fn schedule(&mut self) {
        self.next =
            Instant::now() + Duration::from_secs(u64::from(self.settings.interval_minutes) * 60);
    }
}
/// The outcome belongs to one site, profile and destination. Changing any
/// of them hides it instead of describing another share.
#[derive(Clone)]
pub(super) struct Mark {
    site: String,
    role: Role,
    settings: Settings,
    outcome: Outcome,
    // Documents of the last success for this destination and when the last
    // exchange was tried. A later failure keeps the earlier counts.
    counts: (u64, u64),
    at: String,
}
impl Mark {
    fn matches(&self, site: &str, role: Role, settings: &Settings) -> bool {
        self.site == site && self.role == role && &self.settings == settings
    }
    pub(super) fn shown(&self, site: &str, role: Role, settings: &Settings) -> Option<Shown<'_>> {
        self.matches(site, role, settings).then_some(Shown {
            outcome: &self.outcome,
            counts: self.counts,
            at: &self.at,
        })
    }
}
impl Session {
    pub(super) fn mark(&self, outcome: Outcome, previous: Option<&Mark>) -> Mark {
        let counts = match &outcome {
            Outcome::Done { sent, received, .. } => (*sent, *received),
            _ => previous
                .filter(|m| m.matches(&self.site, self.role, &self.settings))
                .map_or((0, 0), |m| m.counts),
        };
        let at: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
        Mark {
            site: self.site.clone(),
            role: self.role,
            settings: self.settings.clone(),
            outcome,
            counts,
            at: at.to_rfc3339_opts(chrono::SecondsFormat::Secs, true),
        }
    }
}
pub(super) struct Request {
    settings: Settings,
    password: Password,
    test: bool,
}
impl Request {
    pub(super) fn execute(
        self,
        base: &Path,
        site: &str,
        role: Role,
        check: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        let active = || if check().is_ok() { role } else { Role::User };
        check()?;
        if self.test {
            return self.settings.test(self.password, active);
        }
        let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
        let _share = team::exclusive(&base.join(crate::hash(site)).join("sharing.lock"))?;
        check()?;
        self.settings.sync(base, site, role, self.password, active)
    }
}
const INVALID_INPUT: &str = "Vérifiez les réglages de partage.";
pub(in super::super) const OPS: &[&str] = &[
    "library.folder.pick",
    "library.sharedFolder.pick",
    "library.settings.save",
    "library.connection.test",
    "library.sync",
    "library.tick",
];

impl Host {
    pub(in super::super) fn calendar_timing(
        &self,
        base: &Path,
        site: &str,
        db: &workspace::Store,
        role: Role,
    ) -> Local<Value> {
        let prefs = Settings::load(base, site, role)?;
        let next = self
            .archives
            .session
            .as_ref()
            .and_then(|s| s.deadline(site, role))
            .filter(|(p, _)| p == &prefs)
            .map(|(_, due)| due);
        let mut view = prefs.timing(base, site, db, role, next);
        if view["state"] == "idle"
            && let Some(mark) = &self.archives.outcome
            && mark.matches(site, role, &prefs)
        {
            mark.outcome.show(prefs.postgres(), &mut view);
        }
        if self
            .archives
            .job
            .as_ref()
            .is_some_and(|job| job.synchronizing)
        {
            view["state"] = json!("running");
            view["label"] = json!("Synchronisation en cours");
        }
        Ok(view)
    }
    pub(in super::super) fn service_state(
        &self,
        base: &std::path::Path,
        site: &str,
        role: Role,
    ) -> Local<(&'static str, &'static str)> {
        let prefs = Settings::load(base, site, role)?;
        if prefs.public(false)?["sharingEnabled"] != true {
            return Ok(("off", "Aucun partage n’est activé sur ce poste."));
        }
        if !prefs.auto_sync {
            return Ok(("off", "Partage à lancer à la main."));
        }
        if self
            .archives
            .session
            .as_ref()
            .and_then(|s| s.deadline(site, role))
            .is_some_and(|(active, _)| active == prefs)
        {
            Ok(("active", "Échange programmé pour cette session."))
        } else {
            Ok((
                "attention",
                "Le partage automatique attend votre accord pour cette session.",
            ))
        }
    }

    pub(in super::super) fn due_sync(&self) -> bool {
        !self.check
            && self.demo.is_none()
            && !self.editing
            && self.pending.is_none()
            && !self.assistant.busy()
            && !self.archives.busy()
            && self.archives.page.is_none()
            && !self.admin_backup.preparing()
            && self.archives.session.as_ref().is_some_and(|s| {
                s.settings.auto_sync
                    && s.next <= Instant::now()
                    && s.role == self.profile.active()
                    && s.epoch == policy::generation()
            })
    }
    pub(super) fn sharing_request(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<std::result::Result<Request, Value>> {
        let role = self.profile.active();
        workspace::require(role, false)?;
        if self.check
            || self.demo.is_some()
            || self.archives.source.is_none()
            || self.admin_backup.preparing()
        {
            return Err(PROFILE);
        }
        let base = work::local(false)?;
        let root = site(&self.settings.value)?;
        let epoch = policy::generation();
        let profile = self.profile;
        let source = self.archives.source.clone();
        let valid = || {
            if policy::blocked()
                || epoch != policy::generation()
                || profile != policy::profile()
                || web.local_source().is_none()
                || read(&base)? != source
            {
                return Err(STALE);
            }
            Ok(())
        };
        valid()?;
        if op.ends_with(".pick") {
            let mut selected = None;
            if !web.confirming(id, || {
                selected = Some(folders::pick(
                    win,
                    false,
                    if op == "library.folder.pick" { 31 } else { 32 },
                ));
                true
            }) {
                return Err(CANCELLED);
            }
            valid()?;
            return match selected.ok_or(CANCELLED)? {
                Ok(p) => Ok(Err(json!({"cancelled":false,"folder":p,"path":p}))),
                Err("Choix annulé.") => Ok(Err(json!({"cancelled":true}))),
                Err(e) => Err(e),
            };
        }
        let current = Settings::load(&base, &root, role)?;
        if self
            .archives
            .session
            .as_ref()
            .is_some_and(|s| !s.matches(&root, role, &current))
        {
            self.archives.session = None;
        }
        let automatic = op == "library.tick";
        if automatic && !self.due_sync() {
            return Ok(Err(json!({"skipped":true})));
        }
        let save = op == "library.settings.save";
        let test = op == "library.connection.test";
        let settings = if save || test {
            Settings::parse(&args["settings"])?
        } else {
            current.clone()
        };
        let target = settings.target()?;
        let mut password = None;
        if settings.postgres() && args["forgetPassword"] != true {
            let value = if save || test {
                args["password"].as_str().unwrap_or("")
            } else {
                ""
            };
            if value.encode_utf16().count() > 1000 || value.contains('\0') {
                return Err(INVALID_INPUT);
            }
            if !value.is_empty() {
                password = Some(Zeroizing::new(value.into()))
            } else if current.postgres() && settings.endpoint()? == current.endpoint()? {
                password = self
                    .archives
                    .session
                    .as_ref()
                    .and_then(|s| s.password.clone());
            }
        }
        if save {
            if args["rememberPassword"] == true {
                return Err(
                    "Décochez la mémorisation. Le mot de passe reste disponible uniquement pendant cette session.",
                );
            }
            if self.archives.page.is_some() || self.pending.is_some() {
                return Err(
                    "Terminez la recherche ou l’indexation avant de modifier la bibliothèque.",
                );
            }
            let directory = settings.directory(&base, &root)?;
            let mode = if settings.auto_sync {
                format!(
                    "Envoi et réception automatiques des tickets et de l’équipe toutes les {} minutes pendant cette session.",
                    settings.interval_minutes
                )
            } else {
                "Aucun envoi automatique.".into()
            };
            if !web.confirming(id,||win.confirm(&format!("Enregistrer les réglages pour {root} ?\nCopie locale · {}\nL’ancienne copie reste sur place si le dossier change.\nDestination · {target}\n{mode}",directory.display()))){return Err(CANCELLED)}
            valid()?;
            let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            settings.save(&base, &root, role, &current, valid)?;
            let result = settings.public(password.is_some())?;
            let mut session = Session {
                site: root,
                role,
                epoch,
                settings,
                password,
                next: Instant::now(),
            };
            session.schedule();
            self.archives.after_reset();
            self.archives.session = Some(session);
            self.feedback = None;
            self.proposed = None;
            self.revision += 1;
            return Ok(Err(
                json!({"settings":result,"simulated":false,"copied":false}),
            ));
        }
        if !automatic {
            let text = if test {
                format!("Vérifier cette connexion sans envoyer de modifications ?\n{target}")
            } else {
                format!(
                    "Synchroniser les tickets, leurs suivis et les contributions d’équipe en attente pour {root} ?\nDestination · {target}"
                )
            };
            if !web.confirming(id, || win.confirm(&text)) {
                return Err(CANCELLED);
            }
        }
        valid()?;
        if settings.postgres() && password.is_none() {
            if automatic {
                self.archives.session = None;
                return Ok(Err(json!({"skipped":true})));
            }
            let ep = settings.endpoint()?;
            let mut entered = None;
            if !web.confirming(id, || {
                entered = Some(ep.prompt(win.hwnd));
                true
            }) {
                return Err(CANCELLED);
            }
            valid()?;
            password = Some(entered.ok_or(CANCELLED)??);
        }
        if !test && let Some(s) = self.archives.session.as_mut() {
            s.schedule();
        }
        Ok(Ok(Request {
            settings,
            password,
            test,
        }))
    }
}
