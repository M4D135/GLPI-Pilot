//! The browser owns the collection binding. All command arguments received
//! from the local UI are untrusted, including run IDs and installation URLs.
use super::*;
use crate::library::capture::desktop::{Access, InventoryView};
use crate::library::sharing::Settings;

fn binding(
    c: &Connection,
    settings: &Value,
    prefs: &Settings,
    root: &str,
    rev: u64,
) -> Local<(Context, String)> {
    if c.revision != rev || !c.ticket_ready() || c.browser.site.home().trim_end_matches('/') != root
    {
        return Err(LOST);
    }
    let scope = c.reader.identity(&c.browser)?;
    let (zone, order) = prefs.collection_clock();
    Ok((
        Context {
            installation: root.into(),
            reader_signature: READER.into(),
            fingerprint: Selection::binding(settings, zone, order, &scope),
        },
        scope,
    ))
}
impl Host {
    // Capture only trusted proof and a projection. The library thread must not
    // use a "context" or "fingerprint" from the HTML request.
    pub(in crate::ui::original) fn collection_proof(
        &self,
        root: &str,
    ) -> Local<(Context, Value, u64)> {
        let c = self.relais_live.connection.as_ref().ok_or(LOST)?;
        let prefs = Settings::load(&work::local(false)?, root, self.profile.active())?;
        let (ctx, _) = binding(c, &self.settings.value, &prefs, root, self.revision)?;
        let activity = c.monitor.state(&ctx);
        Ok((ctx, activity, self.revision))
    }
    pub(in crate::ui::original) fn monitor_collection(
        &mut self,
        web: &Original,
        op: &str,
        a: &Value,
        available: bool,
        list: Option<&InventoryView>,
    ) -> Local<Value> {
        let role = self.profile.active();
        let revision = self.revision;
        if !available || self.relais_live.connection.is_none() {
            // Events stay readable from the local journal of the installation
            // named by the settings, without a live session.
            let owned = if op == "library.collection.events"
                && !self.check
                && self.archives.source.is_some()
            {
                let base = work::local(false)?;
                if archives::read(&base)? != self.archives.source {
                    return Err(PROFILE);
                }
                let home = archives::site(&self.settings.value)?;
                Library::for_saved_source(&base, &home, role)?
            } else {
                None
            };
            let epoch = policy::generation();
            let profile = self.profile;
            let check = || {
                if policy::blocked()
                    || policy::generation() != epoch
                    || policy::profile() != profile
                    || web.local_source().is_none()
                {
                    return Err(PROFILE);
                }
                Ok(())
            };
            let journal = owned
                .as_ref()
                .map(|db| db.journal(role, &check))
                .transpose()?;
            return Desk::default().request(
                &Access {
                    role,
                    revision,
                    available: false,
                    context: None,
                    journal: journal.as_ref(),
                    scope: None,
                    list,
                },
                op,
                a,
            );
        }
        let site = self.live_site()?;
        let root = site.home().trim_end_matches('/');
        let base = work::local(false)?;
        let epoch = policy::generation();
        let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
        let prefs = Settings::load(&base, root, role)?;
        let c = self.relais_live.connection.as_mut().ok_or(LOST)?;
        let (ctx, scope) = binding(c, &self.settings.value, &prefs, root, revision)?;
        let check = || {
            if policy::blocked()
                || policy::profile().active() != role
                || policy::generation() != epoch
                || web.local_source().is_none()
                || archives::read(&base)? != self.archives.source
                || !c.reader.valid()
                || c.active != c.browser.current()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        check()?;
        let owned = if c.capture.is_none()
            && matches!(
                op,
                "library.collection.events" | "library.collection.resumePreview"
            ) {
            Library::existing_local(&base, root, role)?
        } else {
            None
        };
        let db = c.capture.as_ref().map(|p| &p.db).or(owned.as_ref());
        let journal = db.map(|db| db.journal(role, &check)).transpose()?;
        let reply = c.monitor.request(
            &Access {
                role,
                revision,
                available,
                context: Some(&ctx),
                journal: journal.as_ref(),
                scope: Some(&scope),
                list,
            },
            op,
            a,
        )?;
        check()?;
        if c.reader.identity(&c.browser)? != scope {
            return Err(LOST);
        }
        if op == "library.collection.control"
            && reply["requested"] == true
            && let Some(data) = c.monitor.take_progress()
        {
            event(web, "library.collection.progress", data).map_err(|_| FAILED)?;
        }
        Ok(reply)
    }
}
