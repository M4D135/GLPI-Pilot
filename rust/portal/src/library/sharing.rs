//! Connection settings are isolated by user and GLPI installation. The
//! approved session password never belongs to the serialized projection.
use super::*;
mod recent;
#[cfg(test)]
pub(crate) use recent::exchange_clock;
pub(crate) use recent::{Outcome, Shown};
#[cfg(test)]
mod tests;
use crate::{site::Site, ui::folders};
use serde_json::{Value, json};
use std::path::PathBuf;
use zeroize::Zeroizing;
const INVALID: &str = "Vérifiez les réglages de la bibliothèque.";
const OTHER: &str = "Une autre réplique est déjà associée à ce site. Vérifiez le registre et les changements en attente avant de changer de destination.";
const CHANGED: &str = "Réglages modifiés. Rechargez la bibliothèque.";
const NEED: &str = "Renseignez le mot de passe PostgreSQL pour cette session.";
#[derive(Serialize, Deserialize, Clone, PartialEq, Eq)]
#[serde(default, rename_all = "camelCase")]
pub(crate) struct Settings {
    local_folder: String,
    shared_folder: String,
    source_time_zone: String,
    source_date_order: String,
    display_name: String,
    host: String,
    port: u16,
    username: String,
    database: String,
    tls_mode: String,
    sync_mode: String,
    pub(crate) auto_sync: bool,
    pub(crate) interval_minutes: u16,
    max_age_days: u16,
}
impl Default for Settings {
    fn default() -> Self {
        Self {
            local_folder: String::new(),
            shared_folder: String::new(),
            source_time_zone: String::new(),
            source_date_order: String::new(),
            display_name: "Technicien".into(),
            host: String::new(),
            port: 5432,
            username: String::new(),
            database: String::new(),
            tls_mode: "VerifyFull".into(),
            sync_mode: "local".into(),
            auto_sync: false,
            interval_minutes: 5,
            max_age_days: 7,
        }
    }
}
fn path(base: &Path, site: &str) -> PathBuf {
    base.join(hash(site)).join("sharing.v1")
}
impl Settings {
    pub(crate) fn parse(value: &Value) -> Result<Self> {
        if !value.is_object() || value.get("syncMode").is_none() {
            return Err(INVALID);
        }
        let mut s: Self = serde_json::from_value(value.clone()).map_err(|_| INVALID)?;
        for (field, limit) in [
            (&mut s.local_folder, 1500),
            (&mut s.shared_folder, 3000),
            (&mut s.host, 250),
            (&mut s.username, 150),
            (&mut s.database, 150),
            (&mut s.display_name, 120),
            (&mut s.source_time_zone, 150),
        ] {
            if field.encode_utf16().count() > limit
                || field.chars().any(|c| {
                    c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')
                })
            {
                return Err(INVALID);
            }
            *field = field.trim().to_owned();
        }
        if s.port == 0
            || !(1..=1440).contains(&s.interval_minutes)
            || !(1..=365).contains(&s.max_age_days)
            || !matches!(s.source_date_order.as_str(), "" | "dmy" | "mdy" | "ymd")
            || !matches!(s.tls_mode.as_str(), "VerifyFull" | "Require" | "Disable")
        {
            return Err(INVALID);
        }
        if !s.source_time_zone.is_empty()
            && s.source_time_zone.parse::<chrono_tz::Tz>().is_err()
            && !matches!(
                s.source_time_zone.as_str(),
                "Romance Standard Time" | "W. Europe Standard Time"
            )
        {
            return Err(INVALID);
        }
        if s.display_name.is_empty() {
            s.display_name = "Technicien".into();
        }
        match s.sync_mode.as_str() {
            "local" => s.auto_sync = false,
            "folder" => {
                s.shared_folder = s.folder()?.to_string_lossy().into_owned();
            }
            "postgres" => {
                s.endpoint()?;
            }
            _ => return Err(INVALID),
        }
        Ok(s)
    }
    fn folder(&self) -> Result<PathBuf> {
        if self.sync_mode != "folder" {
            return Err(INVALID);
        }
        folders::checked(&self.shared_folder, true)
    }
    pub(crate) fn postgres(&self) -> bool {
        self.sync_mode == "postgres"
    }
    pub(crate) fn endpoint(&self) -> Result<Endpoint> {
        if !self.postgres() || self.tls_mode != "VerifyFull" {
            return Err("Choisissez TLS avec vérification du certificat et du nom du serveur.");
        }
        Endpoint::parse(&format!(
            "{};{};{};{}",
            self.host, self.port, self.database, self.username
        ))
    }
    pub(crate) fn directory(&self, base: &Path, site: &str) -> Result<PathBuf> {
        if self.local_folder.is_empty() {
            return Ok(base.join(hash(site)));
        }
        Ok(folders::checked(&self.local_folder, false)?
            .join("GLPI-Pilot-Rust")
            .join(hash(site)))
    }
    pub(crate) fn target(&self) -> Result<String> {
        match self.sync_mode.as_str() {
            "folder" => Ok(self.folder()?.display().to_string()),
            "postgres" => Ok(self.endpoint()?.label()),
            "local" => Ok("Ce poste uniquement".into()),
            _ => Err(INVALID),
        }
    }
    pub(crate) fn calendar_author(&self, store: &workspace::Store) -> Result<&str> {
        let (cache, mode) = store.calendar_cache();
        let same = match (self.sync_mode.as_str(), mode) {
            ("local", "local") => cache.identity.is_empty(),
            ("folder", "folder") => {
                !cache.identity.is_empty()
                    && store.server().is_none()
                    && store.folder() == self.folder()?
            }
            ("postgres", "postgresql") => {
                !cache.identity.is_empty()
                    && store.folder().as_os_str().is_empty()
                    && store.server() == Some(self.endpoint()?)
            }
            _ => false,
        };
        if !same {
            return Err(OTHER);
        }
        Ok(&self.display_name)
    }
    pub(crate) fn collection_clock(&self) -> (&str, &str) {
        (&self.source_time_zone, &self.source_date_order)
    }
    pub(crate) fn load(base: &Path, site: &str, role: Role) -> Result<Self> {
        require(role, false)?;
        let p = path(base, site);
        if !p.try_exists().map_err(|_| IO)? {
            return Ok(Self::default());
        }
        team::directory(p.parent().ok_or(IO)?)?;
        let (version, binding, settings): (u32, String, Value) =
            workspace::unseal(&team::read(&p, 65536)?)?;
        if version != 1 || binding != site {
            return Err(INVALID);
        }
        Self::parse(&settings)
    }
    pub(crate) fn save(
        &self,
        base: &Path,
        site: &str,
        role: Role,
        before: &Self,
        check: impl Fn() -> Result<()>,
    ) -> Result<()> {
        require(role, false)?;
        check()?;
        let p = path(base, site);
        let dir = p.parent().ok_or(INVALID)?;
        team::make_local(dir)?;
        let _lock = team::exclusive(&dir.join("sharing.lock"))?;
        let target = self.directory(base, site)?;
        team::make_local(&target)?;
        if self.sync_mode == "folder" {
            let folder = self.folder()?;
            if folder.starts_with(&target) || target.starts_with(&folder) {
                return Err(INVALID);
            }
        }
        team::write_checked(&p, &workspace::sealed(&(1u32, site, self))?, true, || {
            if &Self::load(base, site, role)? != before {
                return Err(CHANGED);
            }
            check()
        })
    }
    pub(crate) fn public(&self, has_password: bool) -> Result<Value> {
        let mut v = serde_json::to_value(self).map_err(|_| INVALID)?;
        v["postgresEnabled"] = json!(self.postgres());
        v["sharingEnabled"] = json!(self.sync_mode != "local");
        v["hasPassword"] = json!(self.postgres() && has_password);
        Ok(v)
    }
    pub(crate) fn test(
        &self,
        password: Option<Zeroizing<String>>,
        active: impl Fn() -> Role,
    ) -> Result<Value> {
        require(active(), false)?;
        match self.sync_mode.as_str() {
            "postgres" => {
                let mut client = self.endpoint()?.connect(password.ok_or(NEED)?)?;
                central::inspect(&mut client, false, &active)?;
                team::Cache::default().server(&mut client, false, false, &active)?;
            }
            "folder" => {
                team::inspect_folder(&self.folder()?)?;
            }
            _ => return Err(INVALID),
        }
        require(active(), false)?;
        Ok(json!({"success":true,"message":"Connexion vérifiée. Aucune modification envoyée."}))
    }
}

impl Settings {
    pub(crate) fn sync(
        &self,
        base: &Path,
        site: &str,
        role: Role,
        password: Option<Zeroizing<String>>,
        active: impl Fn() -> Role,
    ) -> Result<Value> {
        require(role, false)?;
        require(active(), false)?;
        if Self::load(base, site, role)? != *self {
            return Err(CHANGED);
        }
        let mut lib = Library::open(base, site, role)?;
        let mut store =
            workspace::Store::open(base, Site::parse(site).ok_or(INVALID)?.home(), role)?;
        let pending = lib.keys("pending/")?;
        let send_team = store.cache().is_ok_and(|cache| !cache.pending.is_empty());
        // Counted on this workstation only: what left its two queues and how
        // far both registers advanced, its own documents included as in 6.4.
        let team_marks = |store: &mut workspace::Store| {
            store.cache().map_or((0, 0), |cache| {
                let read = cache.items.values().map(|item| item.central_revision);
                (cache.pending.len() as u64, read.max().unwrap_or(0))
            })
        };
        let (queued, read) = team_marks(&mut store);
        let (sequence, cursor) = (lib.state.sequence, lib.state.cursor);
        // Before publishing either queue, compare both persisted bindings and
        // refresh the journals. A retry reuses each outstanding mutation id.
        let (library, team) = match self.sync_mode.as_str() {
            "folder" => {
                let folder = self.folder()?;
                if store.server().is_some()
                    || !store.folder().as_os_str().is_empty() && store.folder() != folder
                    || lib.state.endpoint.is_some()
                {
                    return Err(OTHER);
                }
                let identity = team::inspect_folder(&folder)?;
                if lib.folder() && !lib.matches_folder(&folder, &identity) {
                    return Err(OTHER);
                }
                if store.folder().as_os_str().is_empty() {
                    store.attach(&folder, false, &active)?;
                } else {
                    store.sync(false, &active)?;
                }
                if store.cache()?.identity != identity {
                    return Err(OTHER);
                }
                if !lib.folder() {
                    lib.bind_folder(folder, &identity, &active)?;
                }
                let mut status = lib.sync_folder(None, &active)?;
                store.save(active(), false)?;
                for key in &pending {
                    status = lib
                        .sync_folder(Some(key.strip_prefix("pending/").ok_or(INVALID)?), &active)?;
                }
                let message = if send_team {
                    let t = store.sync(true, &active)?;
                    store.save(active(), false)?;
                    t
                } else {
                    "Registre d’équipe reçu.".into()
                };
                (status, message)
            }
            "postgres" => {
                let endpoint = self.endpoint()?;
                if !store.folder().as_os_str().is_empty()
                    || store.server().is_some_and(|s| s != endpoint)
                    || lib.folder()
                    || lib.state.endpoint.as_ref().is_some_and(|e| e != &endpoint)
                {
                    return Err(OTHER);
                }
                let mut client = endpoint.connect(password.ok_or(NEED)?)?;
                let head = central::inspect(&mut client, false, &active)?;
                if lib.state.endpoint.is_some()
                    && (head.identity != lib.state.identity || head.revision < lib.state.cursor)
                {
                    return Err(OTHER);
                }
                let mut message =
                    store.sync_server(&mut client, endpoint.clone(), false, &active)?;
                if lib.state.endpoint.is_none() {
                    lib.bind(&mut client, endpoint.clone(), false, &active)?;
                }
                let mut status = lib.sync(&mut client, None, &active)?;
                for key in &pending {
                    status = lib.sync(
                        &mut client,
                        Some(key.strip_prefix("pending/").ok_or(INVALID)?),
                        &active,
                    )?;
                }
                if send_team {
                    message = store.sync_server(&mut client, endpoint, true, &active)?;
                }
                (status, message)
            }
            _ => return Err("Choisissez une destination de partage."),
        };
        require(active(), false)?;
        // Both replicas are committed. A failed local receipt must never
        // turn this success into a retry of the exchange.
        let _ = self.completed(base, site, &store, role, &active);
        let (left, now) = team_marks(&mut store);
        let sent = pending.len() as u64 + queued.saturating_sub(left);
        // The folder journal and the central cursor describe the same
        // ticket entries. Never add one to the other.
        let tickets = lib
            .state
            .sequence
            .saturating_sub(sequence)
            .max(u64::try_from(lib.state.cursor.saturating_sub(cursor)).unwrap_or(0));
        let received = tickets + now.saturating_sub(read);
        Ok(
            json!({"success":true,"simulated":false,"exchanged":{"sent":sent,"received":received},"sent":pending.len(),"message":format!("{library} • {team}"),"pendingTickets":lib.keys("pending/")?.len(),"pendingTeam":store.cache()?.pending.len()}),
        )
    }
}
