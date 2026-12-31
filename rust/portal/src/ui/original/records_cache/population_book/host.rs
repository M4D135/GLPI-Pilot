use super::*;

struct Windows<'a> {
    window: &'a Window,
    web: &'a Original,
    id: &'a str,
    generation: i64,
    profile: Profile,
    check: bool,
}
impl LocalIo for Windows<'_> {
    fn guard(&self) -> Local<()> {
        if self.profile.active() == Role::User
            || policy::profile() != self.profile
            || policy::generation() != self.generation
            || policy::blocked()
            || self.web.local_source().is_none()
        {
            Err(PROFILE)
        } else {
            Ok(())
        }
    }
    fn select(&mut self) -> Local<Option<Vec<u8>>> {
        self.guard()?;
        if self.check {
            return Ok(None);
        }
        let path = match files::dialog(self.window, None, "", "Inventaire JSON\0*.json\0") {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(None),
            Err(error) => return Err(error),
        };
        self.guard()?;
        let path = metrics::file_path(path.to_str().ok_or(team::IO)?, "json")?;
        if path.symlink_metadata().map_err(|_| team::IO)?.len() > MAX as u64 {
            return Err(LARGE);
        }
        team::read(path, MAX).map(Some)
    }
    fn export(&mut self, bytes: &[u8], count: usize) -> Local<Value> {
        self.guard()?;
        let cancelled = || json!({"cancelled":true});
        if self.check {
            return Ok(cancelled());
        }
        let path = match files::dialog(
            self.window,
            Some("json"),
            "GLPI-effectifs.json",
            "Inventaire JSON\0*.json\0",
        ) {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(cancelled()),
            Err(error) => return Err(error),
        };
        self.guard()?;
        let name = path.to_str().ok_or(team::IO)?;
        let target = metrics::file_path(name, "json")?;
        if !self.web.confirming(self.id,||self.window.confirm(&format!(
            "Créer un fichier JSON en clair contenant les {count} références d’effectifs de toutes les sources ?\n{name}"
        ))){return Ok(cancelled())}
        team::write_checked(target, bytes, false, || self.guard())?;
        Ok(json!({"path":name,"count":count}))
    }
}
impl Host {
    pub(in crate::ui::original) fn population_request(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User {
            return Err(personal::DENIED);
        }
        if self.demo.is_some()
            || self.change
            || self.archives.busy()
            || self.journal.active()
            || self.relais_live.busy()
        {
            return Err(PROFILE);
        }
        self.check_live_grid(web)?;
        let generation = policy::generation();
        let mut io = Windows {
            window: win,
            web,
            id,
            generation,
            profile: self.profile,
            check: self.check,
        };
        io.guard()?;
        let mut source = self.current();
        self.bind_verified_search(&mut source);
        let file = self.records_cache.file.as_ref();
        let (settings, exercise, base) = if self.records_cache.testing() {
            let file = file.ok_or(PROFILE)?;
            (
                file.settings(&self.settings.value),
                Some(file.loaded_at.as_str()),
                None,
            )
        } else {
            (&self.settings.value, None, Some(work::local(self.check)?))
        };
        let ctx = Context {
            role,
            generation,
            revision: self.revision,
            source: file.map(|_| &source),
            exercise,
            sites: settings["cities"]["sites"]
                .as_array()
                .map(Vec::as_slice)
                .unwrap_or_default(),
        };
        let result = self
            .population_book
            .request(&ctx, base.as_deref(), op, a, &mut io)?;
        io.guard()?;
        if let Some(payload) = result.event {
            if let Some(file) = self.records_cache.file.as_mut() {
                file.instance = None;
                file.boards = Default::default();
            }
            event(web, "populations.changed", payload).map_err(|_| FAILED)?;
        }
        Ok(result.value)
    }
}
