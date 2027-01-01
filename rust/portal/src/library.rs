//! Per-site transactional local projection. Each received revision, retained
//! candidate and cursor commits together. Outbox UUIDs survive acknowledgements lost in transit.
pub mod bootstrap;
pub(crate) mod capture;
mod corpus;
mod folder;
mod history;
pub mod index;
mod original;
#[cfg(windows)]
pub(crate) fn local_zone_id() -> String {
    original::local_id()
}
pub(crate) use original::{apply as apply_collection_settings, lookup};
pub(crate) mod package;
pub mod paper;
mod relais;
pub(crate) mod reset;
pub mod resolution;
pub(crate) mod sharing;
pub mod study;
use crate::{
    central::{self, Endpoint, Proposal},
    document::{BAD, Doc, hash},
    team::{self, Result},
    workspace::{self, require},
};
use glpi_pilot::permissions::Role;
use postgres::Client;
use redb::{Database, ReadableDatabase, ReadableTable, TableDefinition};
use serde::{Deserialize, Serialize, de::DeserializeOwned};
use std::{os::windows::fs::MetadataExt, path::Path};
const TABLE: TableDefinition<&str, &[u8]> = TableDefinition::new("replica_v1");
const IO: &str = "Bibliothèque locale occupée ou endommagée.";
const UNBOUND: &str = "Associez d’abord une bibliothèque PostgreSQL ou le dossier d’équipe.";
#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct State {
    #[serde(default)]
    folder: Option<std::path::PathBuf>,
    #[serde(default)]
    sequence: u64,
    #[serde(default)]
    anchor: String,
    site: String,
    endpoint: Option<Endpoint>,
    identity: String,
    cursor: i64,
    count: u64,
    conflicts: u64,
}
pub struct Library {
    directory: std::path::PathBuf,
    db: Database,
    state: State,
}
fn encoded<T: Serialize>(key: &str, value: &T) -> Result<Vec<u8>> {
    workspace::sealed(&(key, value))
}
fn decode<T: DeserializeOwned>(key: &str, bytes: &[u8]) -> Result<T> {
    let (record, data): (String, T) = workspace::unseal(bytes)?;
    if record != key {
        return Err(IO);
    }
    Ok(data)
}
fn get<T: DeserializeOwned>(db: &Database, key: &str) -> Result<Option<T>> {
    let reader = db.begin_read().map_err(|_| IO)?;
    let t = reader.open_table(TABLE).map_err(|_| IO)?;
    t.get(key)
        .map_err(|_| IO)?
        .map(|v| decode(key, v.value()))
        .transpose()
}
impl Library {
    pub fn open(base: &Path, site: &str, role: Role) -> Result<Self> {
        require(role, false)?;
        let dir = sharing::Settings::load(base, site, role)?.directory(base, site)?;
        team::make_local(&dir)?;
        let path = dir.join("tickets.redb");
        if let Ok(meta) = path.symlink_metadata()
            && (!meta.is_file() || meta.file_attributes() & 0x400 != 0)
        {
            return Err(IO);
        }
        let db = Database::create(&path).map_err(|_| IO)?;
        let tx = db.begin_write().map_err(|_| IO)?;
        {
            tx.open_table(TABLE).map_err(|_| IO)?;
        }
        tx.commit().map_err(|_| IO)?;
        Self::checked_local(dir, db, site)
    }
    // Opening the last observation must never initialize a library or
    // recreate a missing table, and must not run capture recovery.
    pub(crate) fn for_saved_source(base: &Path, site: &str, role: Role) -> Result<Option<Self>> {
        require(role, false)?;
        let dir = sharing::Settings::load(base, site, role)?.directory(base, site)?;
        let path = dir.join("tickets.redb");
        let meta = match path.symlink_metadata() {
            Ok(meta) => meta,
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => return Ok(None),
            Err(_) => return Err(IO),
        };
        team::directory(&dir)?;
        if !meta.is_file() || meta.file_attributes() & 0x400 != 0 {
            return Err(IO);
        }
        let db = Database::open(&path).map_err(|_| IO)?;
        Self::checked_local(dir, db, site).map(Some)
    }
    fn checked_local(dir: std::path::PathBuf, db: Database, site: &str) -> Result<Self> {
        let state: State = get(&db, "state")?.unwrap_or_else(|| State {
            site: site.into(),
            ..State::default()
        });
        if state.site != site || state.cursor < 0 {
            return Err(IO);
        }
        Ok(Self {
            directory: dir,
            db,
            state,
        })
    }
    fn commit(
        &self,
        items: &[(String, Vec<u8>)],
        remove: Option<&str>,
        role: impl Fn() -> Role,
    ) -> Result<()> {
        let tx = self.db.begin_write().map_err(|_| IO)?;
        {
            let mut t = tx.open_table(TABLE).map_err(|_| IO)?;
            for (key, value) in items {
                t.insert(key.as_str(), value.as_slice()).map_err(|_| IO)?;
            }
            if let Some(key) = remove {
                t.remove(key).map_err(|_| IO)?.ok_or(IO)?;
            }
            t.insert("state", encoded("state", &self.state)?.as_slice())
                .map_err(|_| IO)?;
        }
        require(role(), false)?;
        tx.commit().map_err(|_| IO)
    }
    pub fn destination(&self) -> Result<String> {
        if let Some(path) = &self.state.folder {
            return Ok(path.display().to_string());
        }
        Ok(self.endpoint()?.label())
    }
    pub fn matches_folder(&self, path: &Path, identity: &str) -> bool {
        self.state.folder.as_deref() == Some(path) && self.state.identity == identity
    }
    pub fn folder(&self) -> bool {
        self.state.folder.is_some()
    }
    pub fn endpoint(&self) -> Result<Endpoint> {
        self.state.endpoint.clone().ok_or(UNBOUND)
    }
    pub fn bind(
        &mut self,
        client: &mut Client,
        ep: Endpoint,
        create: bool,
        role: impl Fn() -> Role,
    ) -> Result<String> {
        require(role(), create)?;
        if self.state.folder.is_some() || self.state.endpoint.is_some() {
            return Err("Une base est déjà associée à ce site.");
        }
        let head = central::inspect(client, create, &role)?;
        require(role(), create)?;
        self.state.identity = head.identity;
        self.state.endpoint = Some(ep);
        self.commit(&[], None, role)?;
        Ok("Bibliothèque associée. Choisissez Recevoir pour la première synchronisation.".into())
    }
    pub fn stage(&self, doc: &Doc, role: impl Fn() -> Role) -> Result<String> {
        require(role(), false)?;
        self.destination()?;
        doc.validate(&self.state.site)?;
        let key = format!("pending/{}", doc.seed.ticket.id);
        if get::<Proposal>(&self.db, &key)?.is_some() {
            return Err("Ce ticket a déjà une proposition locale.");
        }
        let p = Proposal {
            id: team::guid()?,
            raw: doc.encode()?,
        };
        let bytes = encoded(&key, &p)?;
        self.commit(&[(key, bytes)], None, role)?;
        Ok("Proposition enregistrée sur ce poste. Aucun envoi.".into())
    }
    fn keys(&self, prefix: &str) -> Result<Vec<String>> {
        let reader = self.db.begin_read().map_err(|_| IO)?;
        let t = reader.open_table(TABLE).map_err(|_| IO)?;
        let mut keys = vec![];
        for pair in t.range(prefix..).map_err(|_| IO)? {
            let (k, _) = pair.map_err(|_| IO)?;
            if !k.value().starts_with(prefix) {
                break;
            }
            keys.push(k.value().into())
        }
        Ok(keys)
    }
    pub fn pending(&self, id: &str) -> Result<Proposal> {
        get(&self.db, &format!("pending/{id}"))?.ok_or("Proposition introuvable.")
    }
    pub fn discard(&self, id: &str, role: impl Fn() -> Role) -> Result<()> {
        self.pending(id)?;
        self.commit(&[], Some(&format!("pending/{id}")), role)
    }
    pub fn preview(&self, id: &str) -> Result<String> {
        let d = Doc::parse(&self.pending(id)?.raw, &self.state.site)?;
        let text = format!(
            "{}\r\n{}\r\n{}",
            self.state.site,
            self.destination()?,
            d.display()
        );
        if text
            .chars()
            .any(|c| matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
        {
            return Err("Aperçu ambigu. Vérifiez le sens du texte avant publication.");
        }
        Ok(text.replace("\r\n", "\n").replace(['\r', '\n'], "\r\n"))
    }
    pub fn overview(&self) -> Result<String> {
        let s = &self.state;
        let ids = self
            .local_ids()?
            .into_iter()
            .take(500)
            .collect::<Vec<_>>()
            .join(", ");
        let pending = self
            .keys("pending/")?
            .iter()
            .filter_map(|k| k.strip_prefix("pending/"))
            .collect::<Vec<_>>()
            .join(", ");
        Ok(format!(
            "{}\r\n{} tickets • {} conflits archivés • révision {}\r\nEn attente • {}\r\nTickets • {ids}\r\nCopies internes locales • {}",
            self.destination().unwrap_or_else(|_| UNBOUND.into()),
            s.count,
            s.conflicts,
            s.cursor,
            pending,
            self.keys("import/")?.len()
        ))
    }
    pub fn search(
        &self,
        mut query: crate::conversations::Query,
        role: impl Fn() -> Role,
    ) -> Result<String> {
        require(role(), false)?;
        // Read a single current revision per ticket. Neither old versions nor
        // alternative conflict payloads may inflate the results.
        for id in self.local_ids()? {
            require(role(), false)?;
            query.visit(&self.local_copy(&id)?.ok_or(IO)?.searchable()?);
        }
        require(role(), false)?;
        Ok(query.report())
    }
    pub(crate) fn has_ticket(&self, id: &str) -> Result<bool> {
        if id.is_empty() || id.len() > 9 || !id.bytes().all(|c| c.is_ascii_digit()) {
            return Err(IO);
        }
        if get::<i64>(&self.db, &format!("ticket/{id}"))?.is_none() {
            return Ok(false);
        }
        self.latest(id).map(|_| true)
    }
    pub fn latest(&self, id: &str) -> Result<Doc> {
        let rev = get::<i64>(&self.db, &format!("ticket/{id}"))?
            .ok_or("Ticket absent de la bibliothèque.")?;
        let (doc, _): (Doc, String) =
            get(&self.db, &format!("history/{id}/{rev:020}"))?.ok_or(IO)?;
        doc.validate(&self.state.site)?;
        if doc.seed.ticket.id != id
            || doc.central_revision != rev
            || rev < 1
            || rev > self.state.cursor
        {
            return Err(IO);
        }
        Ok(doc)
    }
    pub fn show(&self, id: &str, history: bool) -> Result<String> {
        let latest = format!("ticket/{id}");
        let copies = self.import_text(id)?;
        let Some(rev) = get::<i64>(&self.db, &latest)? else {
            return if copies.is_empty() {
                Err("Ticket absent de la bibliothèque.")
            } else {
                Ok(copies)
            };
        };
        let list = if history {
            self.keys(&format!("history/{id}/"))?
        } else {
            vec![format!("history/{id}/{rev:020}")]
        };
        let mut text = String::new();
        for key in list.into_iter().rev() {
            let (doc, reason): (Doc, String) = get(&self.db, &key)?.ok_or(IO)?;
            doc.validate(&self.state.site)?;
            text.push_str(&format!("{reason}\r\n{}\r\n\r\n", doc.display()));
            if let Some(other) =
                get::<Doc>(&self.db, &format!("conflict/{}", doc.central_revision))?
            {
                other.validate(&self.state.site)?;
                text.push_str(&format!(
                    "Version concurrente\r\n{}\r\n\r\n",
                    other.display()
                ));
            }
            if text.len() > 512 * 1024 {
                text.truncate(text.floor_char_boundary(512 * 1024));
                text.push_str("\r\nAffichage limité. Les fiches archivées restent intactes.");
                break;
            }
        }
        text.push_str(&copies);
        Ok(text)
    }
    fn revision_rows(
        state: &mut State,
        rev: i64,
        change: central::Change,
        first: bool,
    ) -> Result<Vec<(String, Vec<u8>)>> {
        let mut rows = vec![];
        let d = change.document;
        let latest = format!("ticket/{}", d.seed.ticket.id);
        let record = format!("history/{}/{rev:020}", d.seed.ticket.id);
        if first {
            state.count += 1
        }
        rows.push((latest.clone(), encoded(&latest, &rev)?));
        rows.push((record.clone(), encoded(&record, &(d, change.reason))?));
        if let Some(other) = change.incoming {
            let key = format!("conflict/{rev}");
            rows.push((key.clone(), encoded(&key, &other)?));
            state.conflicts += 1;
        }
        Ok(rows)
    }
    pub fn sync(
        &mut self,
        client: &mut Client,
        send: Option<&str>,
        role: impl Fn() -> Role,
    ) -> Result<String> {
        self.endpoint()?;
        let first = central::inspect(client, false, &role)?;
        if first.identity != self.state.identity || first.revision < self.state.cursor {
            return Err(BAD);
        }
        let mut status = String::new();
        if let Some(id) = send {
            let p = self.pending(id)?;
            let receipt = central::publish(client, &first.identity, &self.state.site, &p, &role)?;
            if receipt.document.seed.ticket.id != id {
                return Err(BAD);
            }
            let ack = format!("ack/{}", p.id);
            let value = encoded(
                &ack,
                &(receipt.revision, receipt.outcome.clone(), receipt.conflict),
            )?;
            self.commit(&[(ack, value)], Some(&format!("pending/{id}")), &role)?;
            status = format!("Envoi • {}. ", receipt.outcome);
        }
        let head = if send.is_some() {
            central::inspect(client, false, &role)?
        } else {
            first
        };
        if head.identity != self.state.identity || head.revision < self.state.cursor {
            return Err(BAD);
        }
        while self.state.cursor < head.revision {
            require(role(), false)?;
            let mut next = self.state.clone();
            let start = next.cursor + 1;
            next.cursor = head.revision.min(start.saturating_add(99));
            let tx = self.db.begin_write().map_err(|_| IO)?;
            {
                let mut table = tx.open_table(TABLE).map_err(|_| IO)?;
                central::read_page(
                    client,
                    &head.identity,
                    &self.state.site,
                    start,
                    next.cursor,
                    |rev, change| {
                        require(role(), false)?;
                        let key = format!("ticket/{}", change.document.seed.ticket.id);
                        let first = table.get(key.as_str()).map_err(|_| IO)?.is_none();
                        for (key, value) in Self::revision_rows(&mut next, rev, change, first)? {
                            table
                                .insert(key.as_str(), value.as_slice())
                                .map_err(|_| IO)?;
                        }
                        Ok(())
                    },
                )?;
                table
                    .insert("state", encoded("state", &next)?.as_slice())
                    .map_err(|_| IO)?;
            }
            require(role(), false)?;
            tx.commit().map_err(|_| IO)?;
            self.state = next;
        }
        Ok(format!(
            "{status}Synchronisation terminée • R{}",
            self.state.cursor
        ))
    }
}
