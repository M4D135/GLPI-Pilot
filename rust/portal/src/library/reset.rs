//! Offline administration of the Rust replica. Never operate on a live
//! SQLite file, a network share or an open redb file copied byte for byte.
use super::*;
#[cfg(test)]
mod tests;
use crate::{site::Site, workspace::Store};
use glpi_pilot::collection::LibraryCollectionState;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    io::Read,
    os::windows::fs::OpenOptionsExt,
};

const STALE: &str = "La base a changé depuis le bilan. Vérifiez de nouveau avant de réinitialiser.";
const OPTIONS: &str = "collection/options";
type Check<'a> = &'a dyn Fn() -> Result<()>;

#[derive(Debug, PartialEq, Eq)]
#[cfg_attr(test, derive(Default))]
pub(crate) struct Preview {
    directory: std::path::PathBuf,
    records: [u8; 32],
    workspace: [u8; 32],
    tickets: usize,
    pending_tickets: usize,
    team_items: usize,
    pending_team: usize,
    pub(crate) include_team: bool,
}

fn digest(
    db: &Database,
    site: &str,
    check: Check<'_>,
    mut visit: impl FnMut(&str, &[u8]) -> Result<()>,
) -> Result<[u8; 32]> {
    let read = db.begin_read().map_err(|_| IO)?;
    let table = read.open_table(TABLE).map_err(|_| IO)?;
    let mut sha = Sha256::new();
    sha.update((site.len() as u64).to_le_bytes());
    sha.update(site);
    for (n, item) in table.iter().map_err(|_| IO)?.enumerate() {
        if n % 64 == 0 {
            check()?;
        }
        let (key, value) = item.map_err(|_| IO)?;
        let (k, v) = (key.value(), value.value());
        for bytes in [k.as_bytes(), v] {
            sha.update((bytes.len() as u64).to_le_bytes());
            sha.update(bytes);
        }
        visit(k, v)?;
    }
    check()?;
    Ok(sha.finalize().into())
}

fn file_hash(path: &Path, check: Check<'_>) -> Result<String> {
    let mut file = File::options()
        .read(true)
        .custom_flags(0x00200000)
        .share_mode(1)
        .open(path)
        .map_err(|_| IO)?;
    let meta = file.metadata().map_err(|_| IO)?;
    if !meta.is_file() || meta.file_attributes() & 0x400 != 0 || meta.len() == 0 {
        return Err(IO);
    }
    let mut sha = Sha256::new();
    let mut buf = [0; 65536];
    loop {
        check()?;
        let n = file.read(&mut buf).map_err(|_| IO)?;
        if n == 0 {
            break;
        }
        sha.update(&buf[..n]);
    }
    Ok(format!("{:x}", sha.finalize()))
}

impl Preview {
    #[cfg(test)]
    pub(crate) fn fixture(include_team: bool) -> Self {
        Self {
            include_team,
            ..Default::default()
        }
    }
    fn snapshot(
        lib: &Library,
        store: &Store,
        include_team: bool,
        check: Check<'_>,
    ) -> Result<Self> {
        let records = digest(&lib.db, &lib.state.site, check, |_, _| Ok(()))?;
        let (workspace, team_items, pending_team) = store.reset_snapshot()?;
        Ok(Self {
            directory: lib.directory.clone(),
            records,
            workspace,
            tickets: lib.local_ids()?.len(),
            pending_tickets: lib.keys("pending/")?.len(),
            team_items,
            pending_team,
            include_team,
        })
    }
    pub(crate) fn read(
        base: &Path,
        site: &str,
        role: Role,
        include_team: bool,
        check: Check<'_>,
    ) -> Result<Self> {
        require(role, true)?;
        check()?;
        let lib = Library::open(base, site, role)?;
        let store = Store::open(base, Site::parse(site).ok_or(IO)?.home(), role)?;
        Self::snapshot(&lib, &store, include_team, check)
    }
    pub(crate) fn report(&self, token: &str) -> Value {
        json!({"token":token,"tickets":self.tickets,"pendingTickets":self.pending_tickets,"teamItems":self.team_items,"pendingTeam":self.pending_team,"includeTeam":self.include_team,
        "message":"Une copie chiffrée sera vérifiée avant de vider les tickets, leurs index et les fiches de savoir associées sur ce poste. Les données distantes, les notes personnelles, les sites et les fichiers de tournées sont conservés. La collecte automatique sera arrêtée."})
    }
    pub(crate) fn prompt(&self, site: &str) -> String {
        let team = if self.include_team {
            format!(
                "Vider aussi le cache d’équipe et le calendrier ({} éléments, {} en attente).",
                self.team_items, self.pending_team
            )
        } else {
            "Conserver le cache d’équipe et le calendrier.".into()
        };
        format!(
            "Sauvegarder et réinitialiser la bibliothèque locale de {site} ?\n{} tickets, {} changements en attente. Les index et fiches issues des tickets seront retirés.\n{team}",
            self.tickets, self.pending_tickets
        )
    }

    pub(crate) fn apply(
        self,
        base: &Path,
        site: &str,
        role: Role,
        check: Check<'_>,
    ) -> Result<Value> {
        require(role, true)?;
        check()?;
        let lib = Library::open(base, site, role)?;
        let mut store = Store::open(base, Site::parse(site).ok_or(IO)?.home(), role)?;
        if self != Self::snapshot(&lib, &store, self.include_team, check)? {
            return Err(STALE);
        }
        let root = lib.directory.join("Backups");
        team::make_local(&root)?;
        let dir = root.join(team::guid()?);
        fs::create_dir(&dir).map_err(|_| IO)?;
        team::directory(&dir)?;
        let path = dir.join("tickets.redb");
        let file = File::options()
            .read(true)
            .write(true)
            .create_new(true)
            .open(&path)
            .map_err(|_| IO)?;
        {
            let backup = Database::builder().create_file(file).map_err(|_| IO)?;
            let write = backup.begin_write().map_err(|_| IO)?;
            {
                let mut table = write.open_table(TABLE).map_err(|_| IO)?;
                let sum = digest(&lib.db, site, check, |k, v| {
                    table.insert(k, v).map_err(|_| IO)?;
                    Ok(())
                })?;
                if sum != self.records {
                    return Err(STALE);
                }
            }
            write.commit().map_err(|_| IO)?;
        }
        // Reopen independently and decrypt every record, including outbox
        // changes and alternate versions. A matching row count is insufficient.
        {
            let restored = Database::open(&path).map_err(|_| IO)?;
            if self.records
                != digest(&restored, site, check, |k, v| {
                    decode::<serde::de::IgnoredAny>(k, v).map(|_| ())
                })?
            {
                return Err(IO);
            }
        }
        let sha = file_hash(&path, check)?;
        store.backup_for_reset(&dir)?;
        let team_sha = file_hash(&dir.join("workspace.v1"), check)?;
        let mut state = lib.state.clone();
        state.sequence = 0;
        state.anchor.clear();
        state.count = 0;
        state.conflicts = 0;
        state.cursor = 0;
        let settings = get::<LibraryCollectionState>(&lib.db, OPTIONS)?;
        let write = lib.db.begin_write().map_err(|_| IO)?;
        {
            let mut table = write.open_table(TABLE).map_err(|_| IO)?;
            table
                .retain(|key, _| key == "lexical/delay")
                .map_err(|_| IO)?;
            table
                .insert("state", encoded("state", &state)?.as_slice())
                .map_err(|_| IO)?;
            if let Some(old) = settings {
                let mut clean = LibraryCollectionState {
                    options: old.options,
                    revision: old.revision.checked_add(1).ok_or(IO)?,
                    ..Default::default()
                };
                clean.options.automatic = false;
                table
                    .insert(OPTIONS, encoded(OPTIONS, &clean)?.as_slice())
                    .map_err(|_| IO)?;
            }
        }
        if store.reset_snapshot()?.0 != self.workspace {
            return Err(STALE);
        }
        store.reset_with(role, self.include_team, check, || {
            write.commit().map_err(|_| IO)
        })?;
        Ok(
            json!({"backupPath":path,"backupSha256":sha,"teamBackupSha256":team_sha,"includeTeam":self.include_team,
            "message":"Base locale réinitialisée. La copie chiffrée de l’espace d’équipe (workspace.v1) accompagne les tickets. Les données distantes sont inchangées."}),
        )
    }
}
