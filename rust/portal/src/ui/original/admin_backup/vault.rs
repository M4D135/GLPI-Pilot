//! GUI-only backup flow. Every single operation resolves the installation
//! again. The WebView never receives the review key, the private notes, a
//! file name usable as a path or a handle to the native confirmation.
use super::*;
use crate::{
    site::Page,
    workspace::recovery::shelf::{Preferences, Session, Shelf},
};
use records_cache::personal;
use std::{collections::BTreeMap, path::Path};

#[cfg(test)]
const ADMIN: Role = Role::Admin;
const CHANGED: &str = "Les réglages ou les notes ont changé. Recommencez l’aperçu.";
const SCOPE: &str = "Cette note ne correspond plus à une fiche de cette installation.";

fn access(role: Role, test: bool) -> Local<()> {
    if role == Role::User {
        return Err(personal::DENIED);
    }
    if test {
        return Err(ERR_DEMO_BACKUP);
    }
    Ok(())
}
fn active(profile: Profile, epoch: i64, base: &Path, source: &[u8]) -> bool {
    !policy::blocked()
        && policy::profile() == profile
        && policy::generation() == epoch
        && profile.active() != Role::User
        && policy::cap().choices().contains(&profile.active())
        && archives::read(base).is_ok_and(|s| s.as_deref() == Some(source))
}
fn open(base: &Path, site: &Site, profile: Profile) -> Local<Shelf> {
    access(profile.active(), false)?;
    let store = workspace::Store::open(base, site.home(), profile.active())?;
    if profile.active() == Role::Tech {
        return Shelf::technician(store, profile);
    }
    let key = crate::hash(serde_json::to_vec(&(profile, site.home())).map_err(|_| PROFILE)?);
    Shelf::open(store, profile.active(), key)
}
pub(in crate::ui::original) fn version_ready(
    base: &Path,
    site: &Site,
    profile: Profile,
) -> Local<bool> {
    open(base, site, profile)?.version_ready()
}
// Take only the validated business, dashboard and city projection that
// Pilot itself knows how to restore, never arbitrary application settings.
fn projection(settings: &Value) -> Local<Value> {
    let mut profile: Value = workspace::unseal(&pilot::snapshot(settings)?)?;
    if profile["settings"].get("sitePatchAppliedHash").is_none() {
        profile["settings"]["sitePatchAppliedHash"] = json!("");
    }
    Ok(profile)
}
fn notes(document: &Value, site: &Site) -> Local<BTreeMap<String, String>> {
    personal::valid(document)?;
    let mut notes = BTreeMap::new();
    for row in document["tickets"].as_array().ok_or(SCOPE)? {
        let note = demo::personal::clean(&row["notes"], 8000, true)?;
        if row.get("notes").is_some_and(|s| !s.is_null() && s != &note) {
            return Err(CHANGED);
        }
        let id = row["id"].as_str().ok_or(SCOPE)?;
        let url = row["url"].as_str().ok_or(SCOPE)?;
        if !matches!(site.classify(url),Some(Page::Ticket(n)) if n.to_string()==id) {
            if note.is_empty() {
                continue;
            }
            return Err(SCOPE);
        }
        // Keep empty values too: an undo must be able to put an empty note back.
        notes.insert(row["key"].as_str().ok_or(SCOPE)?.to_string(), note);
    }
    Ok(notes)
}
fn capture(
    store: &workspace::Store,
    role: Role,
    site: &Site,
    settings: &Value,
    persisted: bool,
) -> Local<Preferences> {
    let private = store.private_records(role, personal::fresh)?;
    Ok(Preferences {
        pilot: persisted.then(|| projection(settings)).transpose()?,
        notes: notes(&private.document, site)?,
    })
}
fn update_notes(document: &Value, site: &Site, values: &BTreeMap<String, String>) -> Local<Value> {
    let allowed = notes(document, site)?;
    // Never reconstruct a ticket from a backup or restore old user permissions.
    if values
        .iter()
        .any(|(key, n)| !n.is_empty() && !allowed.contains_key(key))
    {
        return Err(SCOPE);
    }
    let mut next = document.clone();
    for row in next["tickets"].as_array_mut().ok_or(SCOPE)? {
        let key = row["key"].as_str().ok_or(SCOPE)?;
        if let Some(value) = values.get(key).filter(|_| allowed.contains_key(key)) {
            row["notes"] = json!(value);
        }
    }
    notes(&next, site)?;
    Ok(next)
}
fn checked_profile(current: &Value, profile: &Value) -> Local<Value> {
    let next = pilot::restore(current, &workspace::sealed(profile)?)?;
    if projection(&next)? != *profile {
        return Err(CHANGED);
    }
    Ok(next)
}
// The caller has consumed a single request and verified a fresh rollback
// copy. No temporary file is ever written under a path chosen by the GUI.
fn apply(
    store: &workspace::Store,
    role: Role,
    site: &Site,
    settings: &Value,
    saved: Preferences,
    guard: &impl Fn() -> bool,
    write: impl FnOnce(&Value) -> Local<()>,
) -> Local<()> {
    let old = store.private_records(role, personal::fresh)?;
    let document = update_notes(&old.document, site, &saved.notes)?;
    let restored = saved
        .pilot
        .as_ref()
        .map(|p| checked_profile(settings, p))
        .transpose()?;
    let ensure = || if guard() { Ok(()) } else { Err(CHANGED) };
    ensure()?;
    let changed = document != old.document;
    if changed {
        store.save_private_records(role, &old, document.clone(), ensure)?;
    }
    if let Some(next) = restored
        && let Err(error) = ensure().and_then(|_| write(&next))
    {
        // Roll back only our own exact write. A subsequent change must not be
        // overwritten, even while handling an earlier error.
        if changed {
            let now = store.private_records(role, personal::fresh)?;
            if now.document != document {
                return Err(CHANGED);
            }
            store.save_private_records(role, &now, old.document, ensure)?;
        }
        return Err(error);
    }
    Ok(())
}

pub(in crate::ui::original) fn on_open(
    check: bool,
    profile: Profile,
    archives: &archives::Archives,
    pilot: &mut pilot::Pilot,
    settings: &mut Value,
) -> Local<()> {
    if check || profile.active() == Role::User || archives.source.is_none() {
        return Ok(());
    }
    let source = archives.source.as_deref().ok_or(PROFILE)?;
    let site = Site::parse(&archives::site(settings)?).ok_or(PROFILE)?;
    let base = work::local(false)?;
    let _source = team::exclusive(&base.join("source-bibliotheque.lock"))?;
    let epoch = policy::generation();
    let allowed = || active(profile, epoch, &base, source);
    if !allowed() {
        return Err(PROFILE);
    }
    // Ordinary starts without an existing site must not create one.
    if !base.join(crate::hash(site.home())).is_dir() {
        return Ok(());
    }
    let mut shelf = open(&base, &site, profile)?;
    if !shelf.queued() {
        return Ok(());
    }
    let guard = || allowed() && pilot.unchanged().is_ok();
    let saved = shelf.take_request(
        |store| {
            pilot.unchanged()?;
            let current = capture(
                store,
                profile.active(),
                &site,
                settings,
                pilot.backup_present(),
            )?;
            let mut safety = current.clone();
            if safety.pilot.is_none() {
                safety.pilot = Some(projection(settings)?);
            }
            Ok((current, safety))
        },
        &guard,
    )?;
    if let Some(saved) = saved {
        let mut updated = None;
        apply(
            &shelf.store,
            profile.active(),
            &site,
            settings,
            saved,
            &allowed,
            |next| {
                pilot.guarded(next, profile.active(), || {
                    if allowed() { Ok(()) } else { Err(PROFILE) }
                })?;
                updated = Some(next.clone());
                Ok(())
            },
        )?;
        if let Some(next) = updated {
            *settings = next;
        }
        shelf.applied(&allowed)?;
    }
    Ok(())
}
pub(super) fn notifications(n: u64) -> [(&'static str, Value); 2] {
    [
        ("calendar.changed", json!({"restored":n})),
        ("library.changed", json!({"restored":n})),
    ]
}
impl Host {
    pub(super) fn backups(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let profile = self.profile;
        access(
            profile.active(),
            self.demo.is_some() || self.check || self.records_cache.testing(),
        )?;
        if self.admin_backup.preparing()
            || self.archives.busy()
            || self.pending.is_some()
            || self.journal.active()
            || self.change
        {
            return Err("Une opération sur la bibliothèque est en cours.");
        }
        let epoch = policy::generation();
        let base = work::local(false)?;
        let _source = team::exclusive(&base.join("source-bibliotheque.lock"))?;
        let source = self
            .archives
            .source
            .as_deref()
            .ok_or("Configurez une installation GLPI valide.")?;
        let site = Site::parse(&archives::site(&self.settings.value)?).ok_or(PROFILE)?;
        let guard = || {
            web.local_source().is_some()
                && active(profile, epoch, &base, source)
                && self.pilot.unchanged().is_ok()
        };
        if !guard() {
            return Err(PROFILE);
        }
        let mut shelf = open(&base, &site, profile)?;
        let current = if op == "backup.list" {
            Preferences::default()
        } else {
            capture(
                &shelf.store,
                profile.active(),
                &site,
                &self.settings.value,
                self.pilot.backup_present(),
            )?
        };
        let session = Session {
            review: &mut self.admin_backup.review,
            epoch,
            revision: self.revision,
            current: &current,
        };
        let response = shelf.request(
            session,
            op,
            a,
            |msg| web.confirming(id, || win.confirm(msg)),
            guard,
        )?;
        if !guard() {
            return Err(PROFILE);
        }
        if let Some(restored) = response["restored"].as_u64() {
            if restored > 0 {
                self.revision = self.revision.checked_add(1).ok_or(PROFILE)?;
            }
            for (name, data) in notifications(restored) {
                let _ = event(web, name, data);
            }
        }
        Ok(response)
    }
}
#[cfg(test)]
mod tests;
