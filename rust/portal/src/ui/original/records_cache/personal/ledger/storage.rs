//! Private inventory, partitioned by configured installation. The sealed
//! index authenticates each compressed payload; an interrupted save cannot
//! expose a half-written snapshot or replace an earlier receipt.
use super::*;
use crate::{desk, workspace};
use flate2::{Compression, read::GzDecoder, write::GzEncoder};
use std::io::Read;
use std::path::{Path, PathBuf};
const MAX: usize = 16 * 1024 * 1024;
const EXPANDED: u64 = 256 * 1024 * 1024;
struct BoundedEncoder {
    writer: GzEncoder<Vec<u8>>,
    left: u64,
}
impl std::io::Write for BoundedEncoder {
    fn write(&mut self, chunk: &[u8]) -> std::io::Result<usize> {
        if self.left < chunk.len() as u64 || self.writer.get_ref().len() > MAX {
            return Err(std::io::Error::other(TOO_LARGE));
        }
        let count = self.writer.write(chunk)?;
        self.left -= count as u64;
        Ok(count)
    }
    fn flush(&mut self) -> std::io::Result<()> {
        self.writer.flush()
    }
}

#[derive(serde::Serialize, serde::Deserialize)]
struct Entry {
    meta: Value,
    checksum: String,
}
impl Entry {
    fn id(&self) -> Local<&str> {
        self.meta["id"]
            .as_str()
            .filter(|s| team::identifier(s))
            .ok_or(BROKEN)
    }
    fn stamp(&self) -> Local<Stamp> {
        instant(&self.meta["capturedAt"]).ok_or(BROKEN)
    }
}
#[derive(serde::Deserialize)]
pub(in super::super) struct Payload {
    pub headers: Vec<String>,
    pub rows: Vec<Vec<String>>,
    pub mapping: Value,
    #[serde(default)]
    pub dashboard: Option<Value>,
    #[serde(default)]
    pub queries: Option<Vec<Value>>,
}
#[derive(serde::Serialize)]
struct Export<'a> {
    headers: &'a [String],
    rows: &'a [Vec<String>],
    mapping: Value,
    dashboard: Value,
    queries: Option<&'a [Value]>,
}
pub(in super::super) struct Book<'a> {
    folder: PathBuf,
    site: String,
    _lock: std::fs::File,
    guard: &'a dyn Fn() -> Local<()>,
    entries: Vec<Entry>,
}
impl<'a> Book<'a> {
    pub(in super::super) fn open(
        base: &Path,
        home: &str,
        role: Role,
        guard: &'a dyn Fn() -> Local<()>,
    ) -> Local<Self> {
        if role == Role::User {
            return Err(DENIED);
        }
        guard()?;
        let site = crate::hash(format!("glpi-archive-v1|{home}"));
        let folder = base.join("history-sources").join(&site);
        team::make_local(&folder)?;
        team::directory(&folder)?;
        let lock = team::exclusive(&folder.join("archive.lock"))?;
        let path = folder.join("entries.bin");
        let entries = if path.try_exists().map_err(|_| BROKEN)? {
            let (owner, saved): (String, Vec<Entry>) = workspace::decode(&path)?;
            if owner != site || saved.len() > 5000 {
                return Err(BROKEN);
            }
            let mut ids = BTreeSet::new();
            for entry in &saved {
                entry.stamp()?;
                if !ids.insert(entry.id()?) || entry.checksum.len() != 64 {
                    return Err(BROKEN);
                }
            }
            saved
        } else {
            Vec::new()
        };
        guard()?;
        Ok(Self {
            folder,
            site,
            _lock: lock,
            guard,
            entries,
        })
    }
    fn persist(&self) -> Local<()> {
        if self.entries.len() > 5000 {
            return Err("La capacité de l’historique est atteinte.");
        }
        let bytes = workspace::sealed(&(&self.site, &self.entries))?;
        let path = self.folder.join("entries.bin");
        if bytes.len() > MAX {
            return Err(BROKEN);
        }
        team::write_checked(
            &path,
            &bytes,
            path.try_exists().map_err(|_| BROKEN)?,
            self.guard,
        )
    }
    pub(super) fn protect(&mut self, id: &str, value: bool) -> Local<()> {
        if !team::identifier(id) || id.bytes().all(|b| b == b'0') {
            return Err("Identifiant de relevé invalide.");
        }
        let entry = self
            .entries
            .iter_mut()
            .find(|r| r.meta["id"] == id)
            .ok_or("Relevé introuvable.")?;
        entry.meta["protected"] = json!(value);
        self.persist()
    }
    pub(in super::super) fn list(&self) -> impl Iterator<Item = &Value> {
        self.entries.iter().map(|e| &e.meta)
    }
    pub(in super::super) fn read(&self, meta: &Value) -> Local<Payload> {
        (self.guard)()?;
        let entry = self
            .entries
            .iter()
            .find(|e| e.meta["id"] == meta["id"])
            .ok_or(BROKEN)?;
        let bytes = team::read(&self.folder.join(format!("{}.bin", entry.id()?)), MAX)?;
        if crate::hash(&bytes) != entry.checksum {
            return Err(BROKEN);
        }
        let compressed = desk::protect(&bytes, false)?;
        let input = GzDecoder::new(compressed.as_slice()).take(EXPANDED + 1);
        let mut reader = std::io::BufReader::new(input);
        let doc: Payload = serde_json::from_reader(&mut reader).map_err(|_| BROKEN)?;
        if reader.get_ref().limit() == 0
            || doc.rows.len() > 1_000_000
            || doc.headers.len() > 16384
            || doc.rows.iter().any(|r| r.len() > doc.headers.len())
            || entry.meta["columns"] != doc.headers.len()
            || entry.meta["rows"] != doc.rows.len()
        {
            return Err(BROKEN);
        }
        (self.guard)()?;
        Ok(doc)
    }
    fn prune(&mut self, limits: &Value, now: Stamp) -> Local<Vec<String>> {
        let mut latest = BTreeSet::new();
        let mut comparable = BTreeSet::new();
        let mut retired = vec![];
        let mut bytes = 0;
        let mut num = 0;
        let window = chrono::Duration::days(
            limits["retentionDays"]
                .as_i64()
                .ok_or(BROKEN)?
                .clamp(7, 3650),
        );
        let limit = limits["maximumSnapshots"]
            .as_u64()
            .ok_or(BROKEN)?
            .clamp(2, 5000);
        let budget = limits["storageBudgetMb"]
            .as_u64()
            .ok_or(BROKEN)?
            .clamp(32, 32768)
            * 1024
            * 1024;
        for entry in &self.entries {
            let key = entry.meta["sourceKey"].as_str().ok_or(BROKEN)?;
            let good = entry.meta["state"] == "Comparable" && comparable.insert(key);
            let length = entry.meta["compressedBytes"].as_u64().ok_or(BROKEN)?;
            if latest.insert(key)
                || good
                || entry.meta["protected"] == true
                || (entry.stamp()? >= now - window && num < limit && bytes + length <= budget)
            {
                bytes += length;
                num += 1;
            } else {
                retired.push(entry.id()?.to_owned())
            }
        }
        let removed: BTreeSet<_> = retired.iter().map(String::as_str).collect();
        self.entries
            .retain(|e| e.id().is_ok_and(|id| !removed.contains(id)));
        Ok(retired)
    }
    pub(super) fn save(
        &mut self,
        mut meta: Value,
        work: &Work<'_>,
        limits: &Value,
        generate: impl FnOnce() -> Local<String>,
    ) -> Local<Value> {
        if let Some(prev) = self
            .list()
            .find(|m| m["runId"] == meta["runId"] && m["sourceKey"] == meta["sourceKey"])
        {
            return Ok(prev.clone());
        }
        let id = generate()?;
        if !team::identifier(&id) || id.bytes().all(|c| c == b'0') {
            return Err(BROKEN);
        }
        let file = work.file.ok_or(BROKEN)?;
        let now = work.now;
        let dash = &file.settings(work.settings)["dashboard"];
        let data = Export {
            dashboard: json!({"dueSoonHours":dash["dueSoonHours"],"priorityRules":dash["priorityRules"],"satisfactionScale":dash["satisfactionScale"]}),
            queries: file.queries.as_ref().map(|q| q.library()),
            headers: &file.table.headers,
            rows: file.table.rows(),
            mapping: file.mapping.interpretation(),
        };
        let mut encoder = BoundedEncoder {
            writer: GzEncoder::new(Vec::new(), Compression::fast()),
            left: EXPANDED,
        };
        serde_json::to_writer(&mut encoder, &data).map_err(|_| TOO_LARGE)?;
        let compressed = encoder.writer.finish().map_err(|_| BROKEN)?;
        if compressed.len() > MAX - 4096 {
            return Err(TOO_LARGE);
        }
        let bytes = desk::protect(&compressed, true)?;
        if bytes.len() > MAX {
            return Err(TOO_LARGE);
        }
        meta["compressedBytes"] = json!(compressed.len());
        meta["id"] = json!(id);
        let path = self.folder.join(format!("{id}.bin"));
        self.entries.push(Entry {
            meta: meta.clone(),
            checksum: crate::hash(&bytes),
        });
        self.entries
            .sort_by_key(|e| std::cmp::Reverse(e.stamp().ok()));
        let retired = self.prune(limits, now)?;
        if retired.contains(&id) {
            return Err("La date de ce relevé dépasse la période de conservation.");
        }
        team::write_checked(&path, &bytes, false, self.guard)?;
        if let Err(e) = self.persist() {
            let _ = std::fs::remove_file(path);
            return Err(e);
        }
        for old in retired {
            if (self.guard)().is_err() {
                break;
            }
            let _ = std::fs::remove_file(self.folder.join(format!("{old}.bin")));
        }
        Ok(meta)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn protected_and_latest_reliable_are_preserved_behind_an_incomplete_refresh() {
        let root =
            std::env::temp_dir().join(format!("glpi-archive-prune-{}", team::guid().unwrap()));
        std::fs::create_dir(&root).unwrap();
        let revoked = std::cell::Cell::new(false);
        let allowed = || if revoked.get() { Err(PROFILE) } else { Ok(()) };
        let home = "https://synthetic.invalid/";
        let mut book = Book::open(&root, home, Role::Tech, &allowed).unwrap();
        for n in (1..=5).rev() {
            book.entries.push(Entry{checksum:"a".repeat(64),meta:json!({"id":format!("{n:032x}"),
                "capturedAt":format!("2026-01-0{n}T15:00:00+01:00"),"sourceKey":if n==2{"second"}else{"first"},
                "compressedBytes":4000,"state":if n==5{"À vérifier"}else{"Comparable"},"protected":n==1})});
        }
        let limits = json!({"retentionDays":8,"maximumSnapshots":2,"storageBudgetMb":32});
        let now = DateTime::parse_from_rfc3339("2026-01-30T09:00:00+01:00").unwrap();
        assert_eq!(book.prune(&limits, now).unwrap(), [format!("{:032x}", 3)]);
        assert_eq!(book.list().count(), 4);
        book.persist().unwrap();
        revoked.set(true);
        assert!(book.protect(&format!("{:032x}", 1), false).is_err());
        drop(book);
        revoked.set(false);
        let book = Book::open(&root, home, Role::Admin, &allowed).unwrap();
        assert_eq!(book.list().last().unwrap()["protected"], true);
        drop(book);
        std::fs::remove_dir_all(&root).unwrap();
    }
}
