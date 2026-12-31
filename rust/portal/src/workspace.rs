//! Per-site, per-Windows-user local store. Only pending public changes may
//! cross the shared-folder boundary. Admin backups do not rewind the journal.
mod appointments;
pub mod assessment;
pub mod automation;
pub mod chat;
mod clashes;
pub(crate) mod contributions;
pub mod enrichment;
pub mod field;
pub mod model;
pub mod objects;
pub mod operations;
pub(crate) mod personal;
pub(crate) mod preparations;
pub mod providers;
pub(crate) mod ratings;
pub mod reading;
pub mod recovery;
mod reset;
mod roster;
pub mod sources;
pub mod trial;
use crate::{
    atlas::Atlas,
    desk,
    team::{self, Cache, INVALID, IO, Item, Result},
};
use glpi_pilot::permissions::Role;
pub(crate) use roster::People;
pub use roster::Roster;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    path::{Path, PathBuf},
};

#[derive(Default, Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Data {
    version: u32,
    revision: u64,
    site: String,
    folder: PathBuf,
    #[serde(default)]
    server: Option<crate::central::Endpoint>,
    cache: Cache,
    atlas: Atlas,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Backup {
    version: u32,
    site: String,
    atlas: Atlas,
}
impl Data {
    // Refuse to replace a readable workspace with one too big to reopen.
    // In particular a resolution retains both versions until acknowledgement.
    fn protected(&self) -> Result<Vec<u8>> {
        let bytes = sealed(self)?;
        if bytes.len() > 16 * 1024 * 1024 {
            return Err(INVALID);
        }
        Ok(bytes)
    }
}
pub struct Store {
    _lock: File,
    root: PathBuf,
    data: Data,
}
// DPAPI provides user isolation. The outer checksum detects accidental
// changes to the complete file, including the DPAPI metadata.
pub(crate) fn sealed<T: Serialize>(v: &T) -> Result<Vec<u8>> {
    let bytes = desk::protect(&serde_json::to_vec(v).map_err(|_| INVALID)?, true)?;
    let mut result = Sha256::digest(&bytes).to_vec();
    result.extend(bytes);
    Ok(result)
}
pub(crate) fn decode<T: serde::de::DeserializeOwned>(p: &Path) -> Result<T> {
    let bytes = team::read(p, 16 * 1024 * 1024)?;
    unseal(&bytes)
}
pub(crate) fn unseal<T: serde::de::DeserializeOwned>(bytes: &[u8]) -> Result<T> {
    let (expected, payload) = bytes.split_at_checked(32).ok_or(INVALID)?;
    if expected != &Sha256::digest(payload)[..] {
        return Err(INVALID);
    }
    serde_json::from_slice(&desk::protect(payload, false)?).map_err(|_| INVALID)
}
pub fn require(actual: Role, admin: bool) -> Result<()> {
    if actual == Role::User || admin && actual != Role::Admin {
        return Err("Profil insuffisant pour cette opération.");
    }
    Ok(())
}
/// An operator can read the single approved sites manifest and its CSV
/// without receiving the path or a handle to the software distribution.
#[derive(PartialEq, Eq)]
pub(crate) struct SitePatchSource(PathBuf);
impl SitePatchSource {
    pub(crate) fn read(&self, expected: Option<(&str, usize)>) -> Result<(String, Vec<u8>)> {
        crate::atlas::draft::patch::sites::read(&self.0, expected)
    }
}
impl Store {
    pub fn open(base: &Path, installation: &str, role: Role) -> Result<Self> {
        require(role, false)?;
        let site = format!("{:x}", Sha256::digest(installation));
        let root = base.join(&site);
        team::make_local(&root)?;
        team::directory(&root)?;
        let lock = team::exclusive(&root.join("local.lock"))?;
        let path = root.join("workspace.v1");
        let data = if path.try_exists().map_err(|_| IO)? {
            decode::<Data>(&path)?
        } else {
            Data {
                version: 1,
                site: site.clone(),
                ..Data::default()
            }
        };
        if data.version != 1 || data.site != site {
            return Err(INVALID);
        }
        data.atlas.validate()?;
        Ok(Self {
            root,
            data,
            _lock: lock,
        })
    }
    pub fn tours(&self, role: Role, key: &str) -> Result<crate::harvest::tours::Book> {
        require(role, false)?;
        if key.len() != 64 || !key.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(INVALID);
        }
        let path = self.root.join(format!("tours-{key}.v1"));
        let book = if path.try_exists().map_err(|_| IO)? {
            decode(&path)?
        } else {
            crate::harvest::tours::Book::new(key)
        };
        book.validate(key)?;
        Ok(book)
    }
    pub fn save_tours(
        &self,
        role: Role,
        before: &crate::harvest::tours::Book,
        mut next: crate::harvest::tours::Book,
    ) -> Result<()> {
        if self.tours(role, &before.key)? != *before || next.revision != before.revision {
            return Err(crate::analytics::STALE);
        }
        next.revision = before.revision.checked_add(1).ok_or(INVALID)?;
        next.validate(&before.key)?;
        team::write(
            &self.root.join(format!("tours-{}.v1", before.key)),
            &sealed(&next)?,
            before.revision != 0,
        )
    }
    pub fn dispatch(&self, role: Role, key: &str) -> Result<crate::harvest::dispatch::Book> {
        require(role, false)?;
        if key.len() != 64 || !key.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(INVALID);
        }
        let path = self.root.join(format!("dispatch-{key}.v1"));
        let book = if path.try_exists().map_err(|_| IO)? {
            decode(&path)?
        } else {
            crate::harvest::dispatch::Book::new(key)
        };
        book.check(key)?;
        Ok(book)
    }
    pub fn save_dispatch(
        &self,
        role: Role,
        before: &crate::harvest::dispatch::Book,
        next: crate::harvest::dispatch::Book,
    ) -> Result<()> {
        self.save_dispatch_checked(role, before, next, || Ok(()))
    }
    pub(crate) fn save_dispatch_checked(
        &self,
        role: Role,
        before: &crate::harvest::dispatch::Book,
        mut next: crate::harvest::dispatch::Book,
        guard: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        if self.dispatch(role, &before.key)? != *before || next.revision != before.revision {
            return Err(crate::analytics::STALE);
        }
        next.revision = before.revision.checked_add(1).ok_or(INVALID)?;
        next.check(&before.key)?;
        let bytes = sealed(&next)?;
        if bytes.len() > 16 * 1024 * 1024 {
            return Err(INVALID);
        }
        team::write_checked(
            &self.root.join(format!("dispatch-{}.v1", before.key)),
            &bytes,
            before.revision != 0,
            guard,
        )
    }
    pub fn records(&self, role: Role, key: &str) -> Result<crate::harvest::records::Settings> {
        require(role, false)?;
        if key.len() != 64 || !key.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(INVALID);
        }
        let path = self.root.join(format!("records-{key}.v1"));
        let prefs = if path.try_exists().map_err(|_| IO)? {
            decode(&path)?
        } else {
            crate::harvest::records::Settings::new(key)
        };
        prefs.validate(key)?;
        Ok(prefs)
    }
    pub fn save_records(
        &self,
        role: Role,
        before: &crate::harvest::records::Settings,
        mut next: crate::harvest::records::Settings,
    ) -> Result<()> {
        if self.records(role, &before.key)? != *before || next.revision != before.revision {
            return Err(crate::analytics::STALE);
        }
        next.revision = before.revision.checked_add(1).ok_or(INVALID)?;
        next.validate(&before.key)?;
        team::write(
            &self.root.join(format!("records-{}.v1", before.key)),
            &sealed(&next)?,
            before.revision != 0,
        )
    }
    pub fn analytics(&self, role: Role, key: &str) -> Result<crate::analytics::Book> {
        require(role, false)?;
        if key.len() != 64 || !key.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err(INVALID);
        }
        let path = self.root.join(format!("analytics-{key}.v1"));
        let book = if path.try_exists().map_err(|_| IO)? {
            decode(&path)?
        } else {
            crate::analytics::Book::new(key)
        };
        book.validate(key)?;
        Ok(book)
    }
    pub fn save_analytics(
        &self,
        role: Role,
        previous: &crate::analytics::Book,
        mut next: crate::analytics::Book,
    ) -> Result<()> {
        if self.analytics(role, &previous.key)? != *previous || previous.revision != next.revision {
            return Err(crate::analytics::STALE);
        }
        next.validate(&previous.key)?;
        next.revision = previous.revision.checked_add(1).ok_or(INVALID)?;
        let path = self.root.join(format!("analytics-{}.v1", previous.key));
        team::write(&path, &sealed(&next)?, previous.revision != 0)
    }
    pub fn vocabulary(&self, role: Role) -> Result<crate::vocabulary::Vocabulary> {
        require(role, false)?;
        let p = self.root.join("vocabulary.v1");
        let v = if p.try_exists().map_err(|_| IO)? {
            unseal(&team::read(&p, 1024 * 1024)?)?
        } else {
            crate::vocabulary::Vocabulary::new(&self.data.site)
        };
        v.check(role, &self.data.site)?;
        Ok(v)
    }
    pub fn keep_vocabulary(&self, role: Role, words: &crate::vocabulary::Vocabulary) -> Result<()> {
        self.keep_vocabulary_checked(role, words, || Ok(()))
    }
    pub(crate) fn keep_vocabulary_checked(
        &self,
        role: Role,
        words: &crate::vocabulary::Vocabulary,
        guard: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        require(role, false)?;
        words.check(role, &self.data.site)?;
        let bytes = sealed(words)?;
        if bytes.len() > 1024 * 1024 {
            return Err("La mémoire chiffrée dépasse la capacité de lecture.");
        }
        team::write_checked(&self.root.join("vocabulary.v1"), &bytes, true, guard)
    }
    // Separate from the shared journal, its backups, and the original updater.
    pub fn distribution(&self, role: Role) -> Result<PathBuf> {
        require(role, true)?;
        self.configured_distribution()
    }
    pub(crate) fn site_patch_source(&self, role: Role) -> Result<SitePatchSource> {
        require(role, false)?;
        self.configured_distribution().map(SitePatchSource)
    }
    fn configured_distribution(&self) -> Result<PathBuf> {
        let file = self.root.join("distribution.v1");
        if !file.try_exists().map_err(|_| IO)? {
            return Ok(PathBuf::new());
        }
        let (site, path): (String, PathBuf) = unseal(&team::read(&file, 32768)?)?;
        if site != self.data.site {
            return Err(INVALID);
        }
        if !path.as_os_str().is_empty() {
            crate::atlas::draft::patch::valid_source(&path)?;
        }
        Ok(path)
    }
    pub fn set_distribution(&self, role: Role, path: &Path) -> Result<()> {
        self.set_distribution_checked(role, path, || Ok(()))
    }
    pub(crate) fn set_distribution_checked(
        &self,
        role: Role,
        path: &Path,
        check: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        require(role, true)?;
        if !path.as_os_str().is_empty() {
            crate::atlas::draft::patch::valid_source(path)?;
        }
        team::write_checked(
            &self.root.join("distribution.v1"),
            &sealed(&(&self.data.site, path))?,
            true,
            check,
        )
    }
    pub fn update_policy(&self, role: Role) -> Result<crate::update::Policy> {
        require(role, true)?;
        let p = self.root.join("update-policy.v1");
        if !p.try_exists().map_err(|_| IO)? {
            return Ok(crate::update::Policy::default());
        }
        let policy: crate::update::Policy = unseal(&team::read(&p, 8192)?)?;
        policy.validate()?;
        Ok(policy)
    }
    pub fn set_update_policy(&self, role: Role, policy: &crate::update::Policy) -> Result<()> {
        self.set_update_policy_checked(role, policy, || Ok(()))
    }
    pub(crate) fn set_update_policy_checked(
        &self,
        role: Role,
        policy: &crate::update::Policy,
        check: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        require(role, true)?;
        policy.validate()?;
        team::write_checked(
            &self.root.join("update-policy.v1"),
            &sealed(policy)?,
            true,
            check,
        )
    }
    pub fn save(&mut self, role: Role, admin: bool) -> Result<()> {
        require(role, admin)?;
        self.data.atlas.validate()?;
        let old = self.data.revision;
        self.data.revision = old.checked_add(1).ok_or(INVALID)?;
        let result = self
            .data
            .protected()
            .and_then(|bytes| team::write(&self.root.join("workspace.v1"), &bytes, true));
        if result.is_err() {
            self.data.revision = old;
        }
        result
    }
    pub fn attach(&mut self, path: &Path, create: bool, role: impl Fn() -> Role) -> Result<()> {
        require(role(), create)?;
        if !self.data.cache.identity.is_empty() {
            return Err("Un registre est déjà associé. Détachez-le avant de changer de dossier.");
        }
        self.data.cache.exchange(path, create, false, role)?;
        self.data.folder = path.to_owned();
        Ok(())
    }
    pub fn detach(&mut self, role: Role) -> Result<()> {
        require(role, false)?;
        if !self.data.cache.pending.is_empty() || !self.data.cache.conflicts.is_empty() {
            return Err("Traitez les contributions en attente et les conflits avant de détacher.");
        }
        self.data.folder.clear();
        self.data.server = None;
        self.data.cache = Cache::default();
        Ok(())
    }
    pub fn server(&self) -> Option<crate::central::Endpoint> {
        self.data.server.clone()
    }
    pub fn destination(&self) -> String {
        self.data
            .server
            .as_ref()
            .map(crate::central::Endpoint::label)
            .unwrap_or_else(|| self.folder().display().to_string())
    }
    pub(crate) fn sync_server(
        &mut self,
        client: &mut postgres::Client,
        endpoint: crate::central::Endpoint,
        send: bool,
        role: impl Fn() -> Role,
    ) -> Result<String> {
        require(role(), false)?;
        if !self.data.folder.as_os_str().is_empty()
            || self.data.server.as_ref().is_some_and(|e| e != &endpoint)
            || (self.data.server.is_none() && (send || !self.data.cache.identity.is_empty()))
        {
            return Err(INVALID);
        }
        let result = self.data.cache.server(client, false, send, &role)?;
        self.data.server = Some(endpoint);
        self.save(role(), false)?;
        Ok(result)
    }
    pub fn exchange_server(
        &mut self,
        endpoint: crate::central::Endpoint,
        password: zeroize::Zeroizing<String>,
        operation: usize,
        role: impl Fn() -> Role,
    ) -> Result<String> {
        require(role(), operation == 20)?;
        if operation >= 19 {
            if !self.data.cache.identity.is_empty() {
                return Err("Détachez d’abord le registre actuel.");
            }
        } else if self.data.server.as_ref() != Some(&endpoint) {
            return Err(INVALID);
        }
        let mut client = endpoint.connect(password)?;
        let result =
            self.data
                .cache
                .server(&mut client, operation == 20, operation == 10, &role)?;
        self.data.server = Some(endpoint);
        self.save(role(), operation == 20)?;
        Ok(result)
    }
    pub fn folder(&self) -> &Path {
        &self.data.folder
    }
    pub(crate) fn calendar_cache(&self) -> (&Cache, &'static str) {
        let mode = if self.data.server.is_some() {
            "postgresql"
        } else if !self.data.folder.as_os_str().is_empty() {
            "folder"
        } else {
            "local"
        };
        (&self.data.cache, mode)
    }
    pub fn cache(&mut self) -> Result<&mut Cache> {
        if self.data.cache.identity.is_empty() {
            Err("Associez un dossier d’équipe.")
        } else {
            Ok(&mut self.data.cache)
        }
    }
    pub fn sync(&mut self, send: bool, role: impl Fn() -> Role) -> Result<String> {
        if self.data.folder.as_os_str().is_empty() {
            return Err("Associez un registre partagé.");
        }
        self.data
            .cache
            .exchange(&self.data.folder, false, send, role)
    }
    pub fn scope(&self) -> &str {
        &self.data.site
    }
    pub fn atlas(&self) -> &Atlas {
        &self.data.atlas
    }
    pub fn edit(&mut self) -> &mut Atlas {
        &mut self.data.atlas
    }
    pub fn revision(&self) -> u64 {
        self.data.revision
    }
    pub fn changes(&self) -> Vec<String> {
        self.data
            .cache
            .pending
            .values()
            .map(|c| item_text(&c.item))
            .collect()
    }
    pub fn appointments(&self) -> String {
        let mut entries: Vec<_> = self
            .data
            .cache
            .items
            .values()
            .filter_map(Item::appointment)
            .collect();
        entries.sort();
        format!(
            "Calendrier partagé • {} intervention(s)\r\n{}",
            entries.len(),
            entries.join("\r\n")
        )
    }
    pub fn overview(&self) -> String {
        let c = &self.data.cache;
        let mut lines = vec![format!(
            "Équipe • {} à publier • {} conflit(s)\r\n{}",
            c.pending.len(),
            c.conflicts.len(),
            if c.identity.is_empty() {
                "Aucun registre associé.".into()
            } else {
                self.destination()
            }
        )];
        for item in c.items.values().filter(|x| !x.deleted && x.writable()) {
            lines.push(format!("R{} • {}", item.central_revision, item_text(item)));
        }
        for x in c
            .items
            .values()
            .filter(|x| !x.deleted && x.kind == "tour")
            .take(50)
        {
            if let Ok(steps) = x.tour_summary() {
                lines.push(format!(
                    "R{} • {}\r\n{}",
                    x.central_revision,
                    item_text(x),
                    steps
                ))
            }
        }
        let other = c
            .items
            .values()
            .filter(|x| !x.deleted && !x.writable())
            .count();
        if other > 0 {
            lines.push(format!(
                "{other} documents spécialisés conservés en lecture seule."
            ))
        }
        for change in c.pending.values() {
            lines.push(format!("En attente • {}", item_text(&change.item)));
        }
        for (id, mine) in &c.conflicts {
            if let Some(other) = c.items.get(id) {
                lines.push(format!(
                    "Conflit\r\nVotre version\r\n{}\r\nVersion de l’équipe\r\n{}",
                    item_text(mine),
                    item_text(other)
                ))
            }
        }
        lines.join("\r\n\r\n")
    }
    pub fn backup(&self, role: Role) -> Result<String> {
        require(role, true)?;
        let name = format!("atlas-{}.bak", team::guid()?);
        let backup = Backup {
            version: 1,
            site: self.data.site.clone(),
            atlas: self.data.atlas.clone(),
        };
        let path = self.root.join(&name);
        team::write(&path, &sealed(&backup)?, false)?;
        let verified: Backup = decode(&path)?;
        if verified.site != backup.site
            || verified.version != backup.version
            || verified.atlas != backup.atlas
        {
            return Err(INVALID);
        }
        Ok(name)
    }
    pub(crate) fn verified_backup_path(&self, role: Role) -> Result<PathBuf> {
        self.backup(role).map(|name| self.root.join(name))
    }
    pub fn backups(&self, role: Role) -> Result<Vec<String>> {
        require(role, true)?;
        let mut names = vec![];
        for entry in fs::read_dir(&self.root).map_err(|_| IO)? {
            let entry = entry.map_err(|_| IO)?;
            if let Some(name) = entry.file_name().to_str()
                && valid_name(name)
                && entry.file_type().map_err(|_| IO)?.is_file()
            {
                names.push(name.to_owned())
            }
        }
        names.sort();
        Ok(names)
    }
    pub fn restore(&mut self, role: Role, name: &str) -> Result<()> {
        require(role, true)?;
        if !valid_name(name) {
            return Err(INVALID);
        }
        let backup: Backup = decode(&self.root.join(name))?;
        if backup.version != 1 || backup.site != self.data.site {
            return Err(INVALID);
        }
        backup.atlas.validate()?;
        self.data.atlas = backup.atlas;
        Ok(())
    }
}
fn valid_name(s: &str) -> bool {
    s.strip_prefix("atlas-")
        .and_then(|v| v.strip_suffix(".bak"))
        .is_some_and(|id| id.len() == 32 && id.bytes().all(|c| c.is_ascii_hexdigit()))
}
pub fn item_text(x: &Item) -> String {
    if let Some(label) = x.appointment() {
        return format!(
            "{label}\r\n{}{}\r\n{}",
            x.meeting_form().unwrap_or_default(),
            x.exception_summary().unwrap_or_default(),
            x.id
        );
    }
    format!(
        "{} • {} • {} {}\r\nAuteur • {}\r\n{}\r\n{}\r\n{}",
        x.kind,
        if x.deleted { "retiré" } else { &x.status },
        x.ticket_key,
        x.assignee,
        x.author,
        x.title,
        x.body,
        x.id
    )
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn encrypted_dispatch_enforces_role_scope_revision_and_restart() {
        let root = std::env::temp_dir().join(format!("glpi-dispatch-{}", team::guid().unwrap()));
        let k = "a".repeat(64);
        let other = "b".repeat(64);
        let store = Store::open(&root, "fixture", Role::Tech).unwrap();
        let before = store.dispatch(Role::Tech, &k).unwrap();
        let mut next = before.clone();
        let mut r = crate::harvest::Run::default();
        r.titles_only();
        for _ in 0..2 {
            r.page(
                &["ID".into(), "Titre".into(), "Technicien".into()],
                &[vec!["42".into(), "Exemple".into(), "Alice".into()]],
                Some(1),
                false,
            )
            .unwrap()
        }
        next.command(&r, 3, "0;Alice\n{\"notes\":\"SECRET_FICTIF\"}")
            .unwrap();
        assert!(store.dispatch(Role::User, &k).is_err());
        assert!(
            store
                .save_dispatch(Role::User, &before, next.clone())
                .is_err()
        );
        store
            .save_dispatch(Role::Tech, &before, next.clone())
            .unwrap();
        assert!(
            store
                .save_dispatch(Role::Tech, &before, next.clone())
                .is_err()
        );
        drop(store);
        let store = Store::open(&root, "fixture", Role::Tech).unwrap();
        next.revision = 1;
        assert_eq!(next, store.dispatch(Role::Tech, &k).unwrap());
        let raw = fs::read(store.root.join(format!("dispatch-{k}.v1"))).unwrap();
        assert!(!String::from_utf8_lossy(&raw).contains("SECRET_FICTIF"));
        fs::write(store.root.join(format!("dispatch-{other}.v1")), raw).unwrap();
        assert!(store.dispatch(Role::Tech, &other).is_err());
        drop(store);
        fs::remove_dir_all(root).unwrap()
    }
    #[test]
    fn encrypted_records_refuse_other_scope_and_stale_view() {
        let root = std::env::temp_dir().join(format!("glpi-rows-{}", team::guid().unwrap()));
        let k = "a".repeat(64);
        let store = Store::open(&root, "fixture", Role::Tech).unwrap();
        let before = store.records(Role::Tech, &k).unwrap();
        let mut next = before.clone();
        let mut run = crate::harvest::Run::default();
        run.titles_only();
        for _ in 0..2 {
            run.page(
                &["ID".into(), "Titre".into()],
                &[vec!["24".into(), "Donnée fictive".into()]],
                Some(1),
                false,
            )
            .unwrap();
        }
        run.records(&mut next, 70, "Fictif;imprimante").unwrap();
        assert!(
            store
                .save_records(Role::User, &before, next.clone())
                .is_err()
        );
        assert!(store.records(Role::Tech, "../other").is_err());
        store.save_records(Role::Tech, &before, next).unwrap();
        assert!(
            store
                .save_records(Role::Tech, &before, before.clone())
                .is_err()
        );
        drop(store);
        let store = Store::open(&root, "fixture", Role::Tech).unwrap();
        let mut loaded = store.records(Role::Tech, &k).unwrap();
        assert!(
            run.records(&mut loaded, 71, "")
                .unwrap()
                .output
                .contains("Fictif")
        );
        let raw = fs::read(store.root.join(format!("records-{k}.v1"))).unwrap();
        assert!(!String::from_utf8_lossy(&raw).contains("imprimante"));
        let other = "b".repeat(64);
        fs::write(store.root.join(format!("records-{other}.v1")), raw).unwrap();
        assert!(store.records(Role::Tech, &other).is_err());
        drop(store);
        fs::remove_dir_all(root).unwrap()
    }
    #[test]
    fn analytics_reject_concurrent_commit_and_other_profile() {
        let root = std::env::temp_dir().join(format!("glpi-analytics-{}", team::guid().unwrap()));
        let store = Store::open(&root, "fixture", Role::Tech).unwrap();
        let k = "a".repeat(64);
        assert!(store.analytics(Role::User, &k).is_err());
        assert!(store.analytics(Role::Tech, "../other").is_err());
        let before = store.analytics(Role::Tech, &k).unwrap();
        let mut next = before.clone();
        next.journal.current.active().unwrap().name = "Tableau fictif".into();
        assert!(
            store
                .save_analytics(Role::User, &before, next.clone())
                .is_err()
        );
        store
            .save_analytics(Role::Tech, &before, next.clone())
            .unwrap();
        drop(store);
        let store = Store::open(&root, "fixture", Role::Tech).unwrap();
        assert!(
            store
                .save_analytics(Role::Tech, &before, before.clone())
                .is_err()
        );
        next.revision = 1;
        assert_eq!(store.analytics(Role::Tech, &k).unwrap(), next);
        let raw = fs::read(store.root.join(format!("analytics-{k}.v1"))).unwrap();
        assert!(!String::from_utf8_lossy(&raw).contains("fictif"));
        let other = "b".repeat(64);
        fs::write(store.root.join(format!("analytics-{other}.v1")), raw).unwrap();
        assert!(store.analytics(Role::Tech, &other).is_err());
        drop(store);
        fs::remove_dir_all(root).unwrap()
    }
    #[test]
    fn encrypted_admin_backups_are_scoped_and_locked() {
        let root = std::env::temp_dir().join(format!("glpi-admin-{}", team::guid().unwrap()));
        let mut store = Store::open(&root, "https://a.invalid/", Role::Tech).unwrap();
        assert!(Store::open(&root, "https://a.invalid/", Role::Admin).is_err());
        assert!(Store::open(&root, "https://b.invalid/", Role::User).is_err());
        store.edit().enter("un;Référence fictive;48.9;2.3").unwrap();
        assert!(store.backup(Role::Tech).is_err());
        assert!(store.save(Role::Tech, true).is_err());
        let name = store.backup(Role::Admin).unwrap();
        let path = store.root.join(&name);
        let mut data = fs::read(&path).unwrap();
        assert!(!String::from_utf8_lossy(&data).contains("fictive"));
        *store.edit() = Atlas::default();
        assert!(store.restore(Role::Admin, "../atlas-1.bak").is_err());
        store.restore(Role::Admin, &name).unwrap();
        assert_eq!(store.atlas().places.len(), 1);
        store.save(Role::Admin, true).unwrap();
        data[8] ^= 1;
        fs::write(&path, data).unwrap();
        assert!(store.restore(Role::Admin, &name).is_err());
        drop(store);
        let loaded = Store::open(&root, "https://a.invalid/", Role::Tech).unwrap();
        assert_eq!(loaded.atlas().places.len(), 1);
        drop(loaded);
        fs::remove_dir_all(root).unwrap()
    }

    #[test]
    fn offline_contribution_survives_restart_and_never_contains_local_map() {
        let dir = std::env::temp_dir().join(format!("glpi-offline-{}", team::guid().unwrap()));
        let share = dir.join("common");
        team::make_local(&share).unwrap();
        let base = dir.join("A");
        let site = "https://a.invalid/";
        let tech = || Role::Tech;
        let mut a = Store::open(&base, site, Role::Admin).unwrap();
        a.attach(&share, true, || Role::Admin).unwrap();
        a.edit().enter("HQ;Lieu confidentiel;49;2").unwrap();
        a.save(Role::Admin, true).unwrap();
        let mut b = Store::open(&dir.join("B"), site, Role::Tech).unwrap();
        b.attach(&share, false, tech).unwrap();
        let public = Item::new("knowledge", "VPN", "Procédure publique", "", "").unwrap();
        let id = public.id.clone();
        let absent = dir.join("offline");
        fs::rename(&share, &absent).unwrap();
        a.cache().unwrap().stage(public.change().unwrap()).unwrap();
        assert!(a.sync(true, tech).is_err());
        assert!(a.detach(Role::Tech).is_err());
        a.save(Role::Tech, false).unwrap();
        drop(a);
        fs::rename(absent, &share).unwrap();
        let mut a = Store::open(&base, site, Role::Tech).unwrap();
        assert_eq!(a.changes().len(), 1);
        assert!(a.sync(true, || Role::User).is_err());
        assert!(!b.sync(false, tech).unwrap().is_empty());
        assert!(b.cache().unwrap().items.is_empty());
        a.sync(true, tech).unwrap();
        // Simulate exit after central commit but before the new cursor is durable.
        drop(a);
        let mut a = Store::open(&base, site, Role::Tech).unwrap();
        a.sync(true, tech).unwrap();
        assert!(a.changes().is_empty());
        b.sync(false, tech).unwrap();
        assert_eq!(b.cache().unwrap().items[&id].central_revision, 1);
        assert!(b.overview().contains("Procédure publique"));
        assert!(!b.overview().contains("confidentiel"));
        let log = share.join("GLPI-Pilot-Shared").join("team");
        let text = fs::read_to_string(log.join("00000000000000000001.json")).unwrap();
        for local in ["confidentiel", "HQ", "https://a.invalid/", "places", "tour"] {
            assert!(!text.contains(local))
        }
        assert!(!log.join("00000000000000000002.json").exists());
        a.detach(Role::Tech).unwrap();
        assert_eq!(a.atlas().places.len(), 1);
        assert!(a.cache().is_err());
        drop((a, b));
        fs::remove_dir_all(dir).unwrap()
    }
}
