use super::*;
use crate::ui::{Window, files, metrics};
use glpi_pilot::permissions::Profile;

struct Windows<'a> {
    window: &'a Window,
    web: &'a Original,
    id: &'a str,
    profile: Profile,
    epoch: i64,
    check: bool,
    registry: std::path::PathBuf,
}
pub(super) fn separate(path: &str, db: &str) -> Local<()> {
    if ["", "-wal", "-shm", "-journal"]
        .iter()
        .any(|tail| path.eq_ignore_ascii_case(&format!("{db}{tail}")))
    {
        return Err(CANNOT_EXPORT);
    }
    Ok(())
}
impl LocalIo for Windows<'_> {
    fn guard(&self) -> Local<()> {
        if self.profile.active() == Role::User
            || policy::profile() != self.profile
            || policy::blocked()
            || policy::generation() != self.epoch
            || self.web.local_source().is_none()
        {
            Err(PROFILE)
        } else {
            Ok(())
        }
    }
    fn export(&mut self, doc: &Value) -> Local<Value> {
        self.guard()?;
        let cancel = || json!({"cancelled":true});
        if self.check {
            return Ok(cancel());
        }
        let path = match files::dialog(
            self.window,
            Some("json"),
            "GLPI-Pilot-versions-planning.json",
            "Versions du planning JSON\0*.json\0",
        ) {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(cancel()),
            Err(e) => return Err(e),
        };
        self.guard()?;
        let name = path.to_str().ok_or(team::IO)?;
        separate(name, self.registry.to_str().ok_or(team::IO)?)?;
        let target = metrics::file_path(name, "json")?;
        let bytes = team::wire(doc, false)?;
        if !self.web.confirming(self.id,||self.window.confirm(&format!(
            "Créer un fichier en clair contenant les versions complètes du planning, y compris les notes et les participants ?\n{name}"
        ))){return Ok(cancel())}
        team::write_checked(target, &bytes, false, || self.guard())?;
        Ok(json!({"cancelled":false,"path":name}))
    }
}
impl Host {
    pub(in crate::ui::original) fn calendar_clashes(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        slots::access(role)?;
        if self.demo.is_some() || self.records_cache.testing() {
            return Err(PROFILE);
        }
        if self.archives.busy()
            || self.pending.is_some()
            || self.relais_live.busy()
            || self.journal.active()
        {
            return Err(CHANGED);
        }
        let base = work::local(self.check)?;
        let mut state = std::mem::take(&mut self.calendar_reviews);
        let result = self.agenda_transaction(web, |view, local| {
            let (store, cache) = local.ok_or(CHANGED)?;
            let site = if self.settings.value["portalUrl"] == "" {
                "original:private-local".to_owned()
            } else {
                archives::site(&self.settings.value)?
            };
            let prefs = crate::library::sharing::Settings::load(&base, &site, role)?;
            let author = prefs.calendar_author(store)?;
            let registry = store.clash_storage_path();
            let mut io = Windows {
                window: win,
                web,
                id,
                profile,
                epoch,
                check: self.check,
                registry,
            };
            io.guard()?;
            state.bind(crate::hash(
                json!([
                    site,
                    author,
                    epoch,
                    role,
                    cache.identity,
                    store.destination(),
                    io.registry
                ])
                .to_string(),
            ));
            let tx = Transaction {
                view,
                store,
                cache,
                author,
                role,
            };
            state.request(&tx, op, a, &mut io)
        });
        self.calendar_reviews = state;
        let response = result?;
        if response["resolved"] == true {
            self.calendar_reminders = None;
            for (name, data) in events() {
                let _ = event(web, name, data);
            }
        }
        Ok(response)
    }
}
