//! Backups for the original WebView. A distinct encrypted format keeps
//! the manual equipe-*.v1 recovery tool and its confirmation codes intact.
//! Neither a path, a register nor a file digest is accepted from the page.
use super::*;
use crate::transfer::pin;
use serde_json::{Value, json};
use std::os::windows::fs::MetadataExt;
use std::time::{Duration, Instant, SystemTime};

const BUILD: &str = env!("CARGO_PKG_VERSION");
const LIMIT: usize = 16 * 1024 * 1024;
const ABSENT: &str = "Cette sauvegarde n’existe plus.";
const CORRUPT: &str = "La sauvegarde n’a pas de catalogue.";
const BAD_NAME: &str = "Champ texte invalide : name";
const NO_PREFS: &str = "Cette sauvegarde ne contient aucun réglage.";
#[cfg(test)]
const ADMIN: Role = Role::Admin;
const CANCEL: &str = "Reprise annulée.";

#[derive(Clone, Default, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Preferences {
    // Only the validated Pilot projection, never the active connection.
    pub(crate) pilot: Option<Value>,
    // Ticket fingerprint -> personal note. No URLs, rows, receipts or sessions.
    pub(crate) notes: BTreeMap<String, String>,
}
impl Preferences {
    fn present(&self) -> bool {
        self.pilot.is_some() || !self.notes.is_empty()
    }
    fn valid(&self) -> bool {
        self.notes.len() <= 500
            && self
                .notes
                .iter()
                .all(|(k, n)| hex(k) && !n.contains('\0') && n.encode_utf16().count() <= 8000)
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Copy {
    format: u8,
    site: String,
    register: String,
    build: String,
    previous: String,
    created: String,
    context: String,
    items: Vec<Item>,
    preserved: Vec<Item>,
    settings: Preferences,
}
#[derive(Clone, Serialize, Deserialize, Default)]
#[serde(deny_unknown_fields)]
struct Index {
    format: u8,
    // Empty in existing admin indexes. Technical shelves require an exact
    // assigned/active profile and register binding, also checked on disk.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    audience: String,
    site: String,
    register: String,
    ready: String,
    refused: String,
    requested: Option<Request>,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    name: String,
    digest: String,
    context: String,
    baseline: String,
    build: String,
}
pub(crate) struct Review {
    key: String,
    created: Instant,
    epoch: i64,
    revision: u64,
    settings_only: bool,
}
pub(crate) struct Shelf {
    pub(crate) store: Store,
    _pinned: Vec<File>,
    role: Role,
    path: PathBuf,
    index: Index,
    original: Option<String>,
    context: String,
}
fn hex(s: &str) -> bool {
    s.len() == 64
        && s.bytes()
            .all(|b| b.is_ascii_digit() || matches!(b, b'a'..=b'f'))
}
fn desk_name(s: &str) -> bool {
    s.strip_prefix("bureau-")
        .and_then(|v| v.strip_suffix(".v2"))
        .is_some_and(hex)
}
fn digest(t: &impl Serialize) -> Result<String> {
    Ok(crate::hash(serde_json::to_vec(t).map_err(|_| INVALID)?))
}
fn stamp(t: SystemTime) -> String {
    let t: chrono::DateTime<chrono::Utc> = t.into();
    t.to_rfc3339_opts(chrono::SecondsFormat::Nanos, true)
}
fn index_path(store: &Store) -> PathBuf {
    store.root.join(format!(
        "reprises-{}.v1",
        &crate::hash(&store.data.cache.identity)[..24]
    ))
}
fn disk_state(path: &Path) -> Result<Option<String>> {
    if path.try_exists().map_err(|_| IO)? {
        Ok(Some(crate::hash(team::read(path, LIMIT)?)))
    } else {
        Ok(None)
    }
}
impl Copy {
    fn workspace(&self) -> bool {
        !self.items.is_empty() || !self.preserved.is_empty()
    }
    fn name(&self) -> Result<String> {
        let id = digest(&(
            &self.site,
            &self.register,
            &self.build,
            &self.context,
            &self.items,
            &self.preserved,
            &self.settings,
        ))?;
        Ok(format!("bureau-{id}.v2"))
    }
    fn details(&self, name: &str, bytes: u64) -> Value {
        json!({"name":name,"createdAt":self.created,"beforeVersion":self.build,"previousVersion":self.previous,
            "files":usize::from(self.workspace())+usize::from(self.settings.pilot.is_some())+usize::from(!self.settings.notes.is_empty()),
            "bytes":bytes,"hasWorkspace":self.workspace(),"readable":true})
    }
    fn plan(&self, cache: &Cache) -> Plan<'_> {
        let mut p = Plan {
            unknown: self.preserved.len(),
            ..Plan::default()
        };
        for saved in &self.items {
            let id = &saved.id;
            let current = cache.items.get(id);
            if !saved.writable() || saved.deleted || saved.validate().is_err() {
                p.unknown += 1;
            } else if cache.conflicts.contains_key(id) {
                p.blocked += 1;
            } else if let Some(staged) = cache.pending.get(id) {
                // A just-restored change is still pending. Never stage a
                // competing change, even if it is only a local deletion.
                if saved.same(&staged.item) {
                    p.same += 1
                } else {
                    p.blocked += 1
                }
            } else if let Some(row) = current {
                if !row.writable() || row.kind != saved.kind || row.validate().is_err() {
                    p.blocked += 1
                } else if row.deleted {
                    p.deleted.push(saved)
                } else if row.same(saved) {
                    p.same += 1
                } else {
                    p.changed.push(saved)
                }
            } else {
                p.missing.push(saved)
            }
        }
        p
    }
    fn report(&self, cache: &Cache) -> Value {
        let p = self.plan(cache);
        let rows = |members: &[&Item]| {
            members
                .iter()
                .take(50)
                .map(|row| json!({"id":row.id,"title":row.title,"kind":row.kind}))
                .collect::<Vec<_>>()
        };
        json!({"hasWorkspace":self.workspace(),"hasSettings":self.settings.present(),"missing":p.missing.len(),
        "deleted":p.deleted.len(),"changed":p.changed.len(),"same":p.same,"unknown":p.unknown,"newer":p.blocked,
        "missingRows":rows(&p.missing),"deletedRows":rows(&p.deleted),"changedRows":rows(&p.changed)})
    }
}
impl Shelf {
    pub(crate) fn open(store: Store, role: Role, context: String) -> Result<Self> {
        require(role, true)?;
        Self::bound(store, role, context)
    }
    /// Unlike manual administrative recovery, this path never reads a
    /// dossier, chat profile or index belonging to another audience.
    pub(crate) fn technician(
        store: Store,
        profile: glpi_pilot::permissions::Profile,
    ) -> Result<Self> {
        if profile.active() != Role::Tech {
            return Err(INVALID);
        }
        let context = digest(&(
            "backup.technician.v1",
            profile,
            &store.data.site,
            &store.data.cache.identity,
        ))?;
        Self::bound(store, profile.active(), context)
    }
    fn bound(store: Store, role: Role, context: String) -> Result<Self> {
        require(role, false)?;
        if !hex(&context) {
            return Err(INVALID);
        }
        let pinned = pin(&store.root)?;
        let (path, audience) = if role == Role::Tech {
            (
                store
                    .root
                    .join(format!("reprises-tech-{}.v1", &context[..32])),
                context.clone(),
            )
        } else {
            (index_path(&store), String::new())
        };
        let original = disk_state(&path)?;
        let index: Index = if original.is_some() {
            decode(&path)?
        } else {
            Index {
                format: 1,
                audience: audience.clone(),
                site: store.data.site.clone(),
                register: store.data.cache.identity.clone(),
                ..Index::default()
            }
        };
        if index.format != 1
            || index.audience != audience
            || index.site != store.data.site
            || index.register != store.data.cache.identity
            || (!index.refused.is_empty() && !desk_name(&index.refused))
            || index.requested.as_ref().is_some_and(|r| {
                !desk_name(&r.name) || !hex(&r.context) || !hex(&r.digest) || !hex(&r.baseline)
            })
            || original != disk_state(&path)?
        {
            return Err(STALE);
        }
        Ok(Self {
            store,
            index,
            original,
            context,
            _pinned: pinned,
            role,
            path,
        })
    }
    fn directory(&self) -> PathBuf {
        if self.role == Role::Tech {
            return self
                .store
                .root
                .join(format!("copies-tech-{}", &self.context[..32]));
        }
        self.store.root.join(format!(
            "copies-{}",
            &crate::hash(&self.index.register)[..24]
        ))
    }
    fn listed(&self) -> Result<Vec<(String, u64, SystemTime)>> {
        let dir = self.directory();
        if !dir.try_exists().map_err(|_| IO)? {
            return Ok(vec![]);
        }
        let _folder = pin(&dir)?;
        let mut files = vec![];
        for entry in fs::read_dir(dir).map_err(|_| IO)? {
            let entry = entry.map_err(|_| IO)?;
            if let Some(name) = entry.file_name().to_str().filter(|s| desk_name(s)) {
                let meta = entry.metadata().map_err(|_| IO)?;
                if !meta.is_file() || meta.file_attributes() & 0x400 != 0 {
                    return Err(INVALID);
                }
                files.push((
                    name.to_owned(),
                    meta.len(),
                    meta.modified().map_err(|_| IO)?,
                ));
            }
        }
        Ok(files)
    }
    fn point(&self, name: &str) -> Result<Copy> {
        if !desk_name(name) {
            return Err(ABSENT);
        }
        let dir = self.directory();
        if !dir.try_exists().map_err(|_| IO)? {
            return Err(ABSENT);
        }
        let _folder = pin(&dir)?;
        let path = dir.join(name);
        if !path.try_exists().map_err(|_| IO)? {
            return Err(ABSENT);
        }
        let point: Copy = decode(&path).map_err(|_| CORRUPT)?;
        let mut ids = BTreeSet::new();
        if point.format != 2
            || point.site != self.index.site
            || point.register != self.index.register
            || point.name()? != name
            || point.items.iter().any(|r| !ids.insert(&r.id))
            || point.context != self.context
            || point.preserved.iter().any(|r| !ids.insert(&r.id))
            || !point.settings.valid()
            || point.build.len() > 120
            || point.previous.len() > 120
            || chrono::DateTime::parse_from_rfc3339(&point.created).is_err()
        {
            return Err(CORRUPT);
        }
        Ok(point)
    }
    fn record(&self, current: &Preferences) -> Result<Copy> {
        if !current.valid() {
            return Err(INVALID);
        }
        let mut items = Vec::new();
        let mut preserved = vec![];
        for row in effective(&self.store.data.cache).into_values() {
            if row.deleted || matches!(row.kind.as_str(), "team-dataset" | "statistics") {
                continue;
            }
            // A batch or a calendar change must never be split up by a
            // single-row restore. Count it explicitly, without publishing it.
            if row.writable() && row.validate().is_ok() {
                items.push(row.clone())
            } else {
                preserved.push(row.clone())
            }
        }
        Ok(Copy {
            format: 2,
            site: self.index.site.clone(),
            register: self.index.register.clone(),
            build: BUILD.into(),
            previous: self.index.ready.clone(),
            created: stamp(SystemTime::now()),
            context: self.context.clone(),
            items,
            preserved,
            settings: current.clone(),
        })
    }
    fn stable(&self) -> Result<()> {
        if self.index.site != self.store.data.site
            || self.index.register != self.store.data.cache.identity
            || self.original != disk_state(&self.path)?
        {
            return Err(STALE);
        }
        Ok(())
    }
    fn commit(&mut self, index: Index, guard: &impl Fn() -> bool) -> Result<()> {
        let bytes = sealed(&index)?;
        team::write_checked(&self.path, &bytes, self.original.is_some(), || {
            if !guard() {
                return Err(STALE);
            }
            self.stable()
        })?;
        self.original = Some(crate::hash(&bytes));
        self.index = index;
        self.stable()
    }
    fn keep(&self, point: &Copy, guard: &impl Fn() -> bool) -> Result<bool> {
        if !guard() {
            return Err(STALE);
        }
        self.stable()?;
        let name = point.name()?;
        let dir = self.directory();
        team::make_local(&dir)?;
        let _folder = pin(&dir)?;
        let path = dir.join(&name);
        if path.try_exists().map_err(|_| IO)? {
            self.point(&name)?;
            return Ok(false);
        }
        let bytes = sealed(point)?;
        if bytes.len() > LIMIT {
            return Err(INVALID);
        }
        let files = self.listed()?;
        // Never silently remove a user's only copy or a pending recovery.
        if files.len() >= MAX
            || files
                .iter()
                .map(|(_, n, _)| *n)
                .fold(bytes.len() as u64, u64::saturating_add)
                > 256 * 1024 * 1024
        {
            return Err(
                "Douze sauvegardes ou 256 Mio atteints. Les copies existantes sont conservées.",
            );
        }
        team::write_checked(&path, &bytes, false, || {
            if !guard() {
                return Err(STALE);
            }
            self.stable()
        })?;
        if team::read(&path, LIMIT)? != bytes || self.point(&name)?.name()? != name {
            return Err(IO);
        }
        Ok(true)
    }
    // Same marker as backup.list, without opening personal backup contents.
    pub(crate) fn version_ready(&self) -> Result<bool> {
        self.stable()?;
        Ok(self.index.ready == BUILD)
    }
    fn state(&self) -> Result<Value> {
        self.stable()?;
        let mut copies = vec![];
        for (name, len, t) in self.listed()? {
            copies.push(match self.point(&name){
                Ok(saved)=>saved.details(&name,len),
                Err(_)=>json!({"name":name,"bytes":len,"createdAt":stamp(t),"beforeVersion":"","previousVersion":"",
                    "files":0,"hasWorkspace":false,"readable":false}),
            });
        }
        copies.sort_by(|a, b| {
            b["createdAt"]
                .as_str()
                .cmp(&a["createdAt"].as_str())
                .then_with(|| b["name"].as_str().cmp(&a["name"].as_str()))
        });
        let requested = self
            .index
            .requested
            .as_ref()
            .map(|r| r.name.as_str())
            .unwrap_or_default();
        Ok(
            json!({"copies":copies,"maximum":MAX,"requested":requested,"refused":self.index.refused,"upToDate":self.version_ready()?}),
        )
    }
    fn create(&mut self, current: &Preferences, guard: &impl Fn() -> bool) -> Result<Value> {
        let point = self.record(current)?;
        let message = if !point.workspace() && !point.settings.present() {
            "Premier lancement, aucune préférence existante à sauvegarder."
        } else if !self.keep(&point, guard)? {
            "Sauvegarde identique déjà vérifiée avant cette version."
        } else {
            "Travail et préférences sauvegardés, empreintes vérifiées."
        };
        self.commit(
            Index {
                ready: BUILD.into(),
                ..self.index.clone()
            },
            guard,
        )?;
        Ok(json!({"message":message,"state":self.state()?}))
    }
    fn review(&self, point: &Copy, current: &Preferences) -> Result<String> {
        digest(&(
            &self.context,
            &self.store.data.cache,
            self.store.data.revision,
            point,
            current,
            &self.index,
        ))
    }
    // Consume a queued restore once. Always mark it refused *before* opening
    // the archive or modifying a file. Corruption or a crash cannot cause a retry.
    pub(crate) fn take_request(
        &mut self,
        read: impl FnOnce(&Store) -> Result<(Preferences, Preferences)>,
        guard: &impl Fn() -> bool,
    ) -> Result<Option<Preferences>> {
        let Some(request) = self.index.requested.clone() else {
            return Ok(None);
        };
        self.commit(
            Index {
                refused: request.name.clone(),
                requested: None,
                ..self.index.clone()
            },
            guard,
        )?;
        if request.build != BUILD || self.context != request.context {
            return Err(STALE);
        }
        let (current, safety) = read(&self.store)?;
        if request.baseline != digest(&current)? {
            return Err(STALE);
        }
        let point = self.point(&request.name)?;
        if digest(&point)? != request.digest || !point.settings.present() {
            return Err(STALE);
        }
        let now = self.record(&safety)?;
        if !now.settings.present() {
            return Err(INVALID);
        }
        self.keep(&now, guard)?;
        Ok(Some(point.settings))
    }
    pub(crate) fn applied(&mut self, guard: &impl Fn() -> bool) -> Result<()> {
        self.commit(
            Index {
                refused: String::new(),
                ..self.index.clone()
            },
            guard,
        )
    }
    pub(crate) fn queued(&self) -> bool {
        self.index.requested.is_some()
    }
}

fn name(a: &Value) -> Result<&str> {
    match a.get("name") {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= 200 => Ok(s),
        _ => Err(BAD_NAME),
    }
}
fn flag(a: &Value, k: &str) -> Result<bool> {
    let error = match k {
        "missing" => "Choix invalide : missing",
        "deleted" => "Choix invalide : deleted",
        "changed" => "Choix invalide : changed",
        _ => "Choix invalide : confirmed",
    };
    match a.get(k) {
        None => Ok(k == "missing"),
        Some(v) => v.as_bool().ok_or(error),
    }
}
pub(crate) struct Session<'a> {
    pub(crate) review: &'a mut Option<Review>,
    pub(crate) epoch: i64,
    pub(crate) revision: u64,
    pub(crate) current: &'a Preferences,
}
impl Shelf {
    pub(crate) fn request(
        &mut self,
        session: Session<'_>,
        op: &str,
        a: &Value,
        confirm: impl FnOnce(&str) -> bool,
        guard: impl Fn() -> bool,
    ) -> Result<Value> {
        if !guard() {
            return Err(STALE);
        }
        self.stable()?;
        let Session {
            review,
            epoch,
            revision,
            current,
        } = session;
        if op == "backup.list" {
            return self.state();
        }
        if op == "backup.create" {
            *review = None;
            if !confirm(
                "Créer une sauvegarde locale chiffrée des notes privées, des réglages de pilotage et des contributions modifiables de ce registre ? Les copies de tickets, les profils de chat et les réglages de sécurité sont exclus.",
            ) {
                return Err("Sauvegarde annulée.");
            }
            return self.create(current, &guard);
        }
        let preview = op == "backup.preview";
        let settings = op == "backup.settings";
        if preview {
            *review = None;
        } else if !matches!(op, "backup.restore" | "backup.settings") {
            return Err(INVALID);
        } else if !flag(a, "confirmed")? {
            return Err(if settings {
                "Confirmez la reprise des réglages."
            } else {
                "Affichez ce que la sauvegarde contient, puis confirmez la reprise."
            });
        }
        let name = name(a)?;
        let point = self.point(name)?;
        let key = self.review(&point, current)?;
        if preview {
            let report = point.report(&self.store.data.cache);
            *review = Some(Review {
                key,
                created: Instant::now(),
                epoch,
                revision,
                settings_only: false,
            });
            return Ok(report);
        }
        let choices = if !settings {
            [
                flag(a, "missing")?,
                flag(a, "deleted")?,
                flag(a, "changed")?,
            ]
        } else {
            [false; 3]
        };
        let old = review.as_ref().ok_or(STALE)?;
        if (!settings && old.settings_only)
            || old.key != key
            || old.revision != revision
            || old.epoch != epoch
            || old.created.elapsed() > Duration::from_secs(600)
        {
            *review = None;
            return Err(STALE);
        }
        let directory = self.directory();
        let _folder = pin(&directory)?;
        let file = directory.join(name);
        let source = disk_state(&file)?.ok_or(ABSENT)?;
        let current_copy =
            || guard() && disk_state(&file).is_ok_and(|v| v.as_ref() == Some(&source));
        let check = || {
            if !current_copy()
                || old.created.elapsed() > Duration::from_secs(600)
                || self.review(&self.point(name)?, current)? != key
            {
                return Err(STALE);
            }
            self.stable()
        };
        if settings {
            if !point.settings.present() {
                return Err(NO_PREFS);
            }
            if !confirm(&format!(
                "Reprendre à la prochaine ouverture les réglages de pilotage et les notes privées de la copie du {} ? Une copie de sécurité précédera les changements. Aucun identifiant, profil de chat ou réglage de sécurité ne sera remplacé.",
                point.created
            )) {
                return Err(CANCEL);
            }
            check()?;
            let wanted = Request {
                name: name.to_string(),
                digest: digest(&point)?,
                context: self.context.clone(),
                baseline: digest(current)?,
                build: BUILD.into(),
            };
            *review = None;
            self.commit(
                Index {
                    requested: Some(wanted),
                    refused: String::new(),
                    ..self.index.clone()
                },
                &current_copy,
            )?;
            return self.state();
        }
        let plan = point.plan(&self.store.data.cache);
        let mut selected: Vec<&Item> = vec![];
        for ((_, members), enabled) in plan.groups().into_iter().zip(choices) {
            if enabled {
                selected.extend_from_slice(members)
            }
        }
        let n = selected.len();
        let next = revision.checked_add(u64::from(n > 0)).ok_or(INVALID)?;
        if n > 0 {
            if !confirm(&format!(
                "Préparer {n} contribution(s) de la copie du {} ? Absentes : {}. Retirées : {}. Modifiées : {}. Un point de sécurité sera créé. Aucun envoi maintenant. Une synchronisation pourra ensuite les publier.",
                point.created,
                usize::from(choices[0]) * plan.missing.len(),
                usize::from(choices[1]) * plan.deleted.len(),
                usize::from(choices[2]) * plan.changed.len()
            )) {
                return Err(CANCEL);
            }
            check()?;
            if self.role == Role::Tech {
                // Never invoke the admin archive path: it also reads chat
                // profiles. Keep a verified, usable rollback in this shelf,
                // subject to its normal space, count and version constraints.
                let safety = self.record(current)?;
                self.keep(&safety, &current_copy)?;
            } else {
                self.store.archive(self.role, &guard)?;
            }
            check()?;
            self.store.restore_items(&selected, &current_copy)?;
        }
        // The original dialog may immediately submit backup.settings for
        // this very same copy. Refresh its binding after our own write only.
        *review = Some(Review {
            key: self.review(&point, current)?,
            created: old.created,
            epoch,
            revision: next,
            settings_only: n > 0,
        });
        Ok(json!({"restored":n,"left":0}))
    }
}

#[cfg(test)]
mod tests;
