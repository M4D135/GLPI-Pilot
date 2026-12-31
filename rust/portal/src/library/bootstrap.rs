//! Internal library exchange, v1. The source is re-opened, locked and hashed
//! on apply. No plaintext staging copy. Imported data never advances the
//! central cursor, fills the outbox or replaces a server revision.
use super::*;
use crate::{
    document::{Merge, merge},
    site::Site,
};
use glpi_pilot::bridge::configuration_document;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeSet,
    fs::File,
    io::{Read, Seek, SeekFrom, Write},
    os::windows::fs::OpenOptionsExt,
    path::{Component, PathBuf, Prefix},
    time::{Duration, Instant},
};
use zip::{ZipArchive, ZipWriter, write::SimpleFileOptions};
const MAX_PAYLOAD: u64 = 2 * 1024 * 1024 * 1024;
const MAX_ARCHIVE: u64 = MAX_PAYLOAD + 16 * 1024 * 1024;
const MAX_RECORDS: u64 = 1_000_000;
const LIMIT: usize = 8 * 1024 * 1024;
const PROTOCOL: &str = "glpi-pilot-library-bootstrap";
const FORMAT: &str = "Paquet de bibliothèque invalide, incomplet ou modifié.";
const STALE: &str = "Aperçu expiré ou confirmation de transfert manquante. Aucun import effectué.";
const PRIVATE: &str = "Paquet interne non chiffré. Réservé aux destinataires habilités.";
#[derive(Serialize, Deserialize, PartialEq, Debug)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Manifest {
    protocol: String,
    version: u32,
    installation: String,
    exported_at: String,
    records: u64,
    payload_bytes: u64,
    payload_sha256: String,
    contains_private_data: bool,
}
#[derive(Serialize, PartialEq, Debug)]
#[serde(rename_all = "camelCase")]
struct Preview {
    manifest: Manifest,
    archive_sha256: String,
    complete: u64,
    confirmed: u64,
}
fn ensure_site(site: &str) -> Result<()> {
    if site.len() > 3000 || Site::parse(site).is_none_or(|s| s.home().trim_end_matches('/') != site)
    {
        return Err(FORMAT);
    }
    Ok(())
}
fn path_check(path: &Path) -> Result<()> {
    if !matches!(path.components().next(),Some(Component::Prefix(p)) if matches!(p.kind(), Prefix::Disk(_)|Prefix::VerbatimDisk(_)))
        || path.file_name().and_then(|s| s.to_str()).is_none_or(|s| {
            s.contains(':') || !s.to_ascii_lowercase().ends_with(".glpilibrary.zip")
        })
    {
        return Err(FORMAT);
    }
    team::directory(path.parent().ok_or(FORMAT)?)
}
fn input(path: &Path) -> Result<File> {
    path_check(path)?;
    let f = File::options()
        .read(true)
        .share_mode(1)
        .custom_flags(0x00200000)
        .open(path)
        .map_err(|_| IO)?;
    let meta = f.metadata().map_err(|_| IO)?;
    if !meta.is_file()
        || meta.file_attributes() & 0x400 != 0
        || !(22..=MAX_ARCHIVE).contains(&meta.len())
    {
        return Err(FORMAT);
    }
    Ok(f)
}
fn strict(data: &[u8]) -> Result<Value> {
    configuration_document(std::str::from_utf8(data).map_err(|_| FORMAT)?).ok_or(FORMAT)
}
// Check the central directory before allocating the ZIP library's name
// index. Even an alias hidden by duplicate-name handling must be rejected.
// ZIP64 is accepted only for the bounded model importer. The bounded comment is included in the file digest.
fn directory_bounds(f: &mut File) -> Result<()> {
    bounded_directory(f, 2, 2)
}
pub(crate) fn bounded_directory(f: &mut File, min: usize, max: usize) -> Result<()> {
    fn u16_at(b: &[u8], i: usize) -> usize {
        u16::from_le_bytes([b[i], b[i + 1]]) as usize
    }
    fn u32_at(b: &[u8], i: usize) -> u64 {
        u32::from_le_bytes([b[i], b[i + 1], b[i + 2], b[i + 3]]) as u64
    }
    let size = f.metadata().map_err(|_| IO)?.len();
    let n = size.min(65557) as usize;
    if n < 22 {
        return Err(FORMAT);
    }
    f.seek(SeekFrom::End(-(n as i64))).map_err(|_| FORMAT)?;
    let mut tail = vec![0; n];
    f.read_exact(&mut tail).map_err(|_| FORMAT)?;
    let pos = (0..=n - 22)
        .rev()
        .find(|&p| tail[p..].starts_with(b"PK\x05\x06") && p + 22 + u16_at(&tail, p + 20) == n)
        .ok_or(FORMAT)?;
    let footer = &tail[pos..];
    let mut count = u16_at(footer, 10);
    if footer[4..8] != [0; 4] || u16_at(footer, 8) != count {
        return Err(FORMAT);
    }
    let mut start = u32_at(footer, 16);
    let mut end = size - n as u64 + pos as u64;
    let mut length = u32_at(footer, 12);
    if max == 128 && end >= 76 {
        let mut locator = [0; 20];
        f.seek(SeekFrom::Start(end - 20)).map_err(|_| FORMAT)?;
        f.read_exact(&mut locator).map_err(|_| FORMAT)?;
        if locator.starts_with(b"PK\x06\x07") {
            let u64_at = |b: &[u8], i: usize| u64::from_le_bytes(b[i..i + 8].try_into().unwrap());
            let offset = u64_at(&locator, 8);
            if offset != end - 76 || u32_at(&locator, 4) != 0 || u32_at(&locator, 16) != 1 {
                return Err(FORMAT);
            }
            let mut record = [0; 56];
            f.seek(SeekFrom::Start(offset)).map_err(|_| FORMAT)?;
            f.read_exact(&mut record).map_err(|_| FORMAT)?;
            if !record.starts_with(b"PK\x06\x06")
                || u64_at(&record, 4) != 44
                || u64_at(&record, 16) != 0
                || u64_at(&record, 24) != u64_at(&record, 32)
            {
                return Err(FORMAT);
            }
            let actual = usize::try_from(u64_at(&record, 32)).map_err(|_| FORMAT)?;
            if count != 65535 && count != actual {
                return Err(FORMAT);
            }
            count = actual;
            length = u64_at(&record, 40);
            start = u64_at(&record, 48);
            end = offset;
        }
    }
    if !(min..=max).contains(&count)
        || (max == 128 && length > 128 * 1024)
        || start.checked_add(length) != Some(end)
    {
        return Err(FORMAT);
    }
    f.seek(SeekFrom::Start(start)).map_err(|_| FORMAT)?;
    let mut names = BTreeSet::new();
    for _ in 0..count {
        let mut h = [0; 46];
        f.read_exact(&mut h).map_err(|_| FORMAT)?;
        let k = u16_at(&h, 28);
        if &h[..4] != b"PK\x01\x02"
            || !matches!(u16_at(&h, 10), 0 | 8)
            || u16_at(&h, 8) & 1 != 0
            || u16_at(&h, 34) != 0
            || k > 1024
            || u32_at(&h, 42) >= start
        {
            return Err(FORMAT);
        }
        let mut name = vec![0; k];
        f.read_exact(&mut name).map_err(|_| FORMAT)?;
        if (max == 2 && !matches!(name.as_slice(), b"manifest.json" | b"tickets.jsonl"))
            || !names.insert(name)
        {
            return Err(FORMAT);
        }
        if f.seek(SeekFrom::Current((u16_at(&h, 30) + u16_at(&h, 32)) as i64))
            .map_err(|_| FORMAT)?
            > end
        {
            return Err(FORMAT);
        }
    }
    if f.stream_position().map_err(|_| IO)? != end {
        return Err(FORMAT);
    }
    Ok(())
}
fn archive_hash(f: &mut File, check: &impl Fn() -> Result<()>) -> Result<String> {
    directory_bounds(f)?;
    f.rewind().map_err(|_| IO)?;
    let mut h = Sha256::new();
    let mut buf = vec![0; 65536];
    loop {
        check()?;
        let n = f.read(&mut buf).map_err(|_| IO)?;
        if n == 0 {
            break;
        }
        h.update(&buf[..n]);
    }
    f.rewind().map_err(|_| IO)?;
    Ok(format!("{:x}", h.finalize()))
}
fn inspect(
    path: &Path,
    site: &str,
    expected: Option<&str>,
    check: &impl Fn() -> Result<()>,
    mut accept: impl FnMut(Doc) -> Result<()>,
) -> Result<Preview> {
    ensure_site(site)?;
    let mut file = input(path)?;
    let digest = archive_hash(&mut file, check)?;
    if expected.is_some_and(|s| s != digest) {
        return Err(STALE);
    }
    let mut zip = ZipArchive::new(file).map_err(|_| FORMAT)?;
    if zip.len() != 2 {
        return Err(FORMAT);
    }
    let manifest: Manifest = {
        let entry = zip.by_name("manifest.json").map_err(|_| FORMAT)?;
        let len = entry.size();
        if !(1..=65536).contains(&len) || !entry.is_file() {
            return Err(FORMAT);
        }
        let mut buf = vec![];
        entry
            .take(65537)
            .read_to_end(&mut buf)
            .map_err(|_| FORMAT)?;
        if buf.len() as u64 != len {
            return Err(FORMAT);
        }
        serde_json::from_value(strict(&buf)?).map_err(|_| FORMAT)?
    };
    if manifest.protocol != PROTOCOL
        || manifest.version != 1
        || !manifest.contains_private_data
        || manifest.installation != site
        || manifest.records > MAX_RECORDS
        || manifest.payload_bytes > MAX_PAYLOAD
        || manifest.payload_sha256.len() != 64
        || !manifest
            .payload_sha256
            .bytes()
            .all(|b| b.is_ascii_hexdigit())
        || chrono::DateTime::parse_from_rfc3339(&manifest.exported_at).is_err()
        || manifest.exported_at.starts_with("0001-01-01T00:00:00")
    {
        return Err(FORMAT);
    }
    let mut payload = zip.by_name("tickets.jsonl").map_err(|_| FORMAT)?;
    if !payload.is_file() || payload.size() != manifest.payload_bytes {
        return Err(FORMAT);
    }
    let mut buf = vec![0; 65536];
    let mut line = Vec::new();
    let mut keys = BTreeSet::new();
    let mut sha = Sha256::new();
    let (mut bytes, mut complete, mut confirmed) = (0u64, 0, 0);
    loop {
        check()?;
        let n = payload.read(&mut buf).map_err(|_| FORMAT)?;
        if n == 0 {
            break;
        }
        bytes += n as u64;
        if bytes > manifest.payload_bytes {
            return Err(FORMAT);
        }
        sha.update(&buf[..n]);
        for chunk in buf[..n].split_inclusive(|&b| b == b'\n') {
            let part = chunk.strip_suffix(b"\n").unwrap_or(chunk);
            if line.len() + part.len() > LIMIT {
                return Err(FORMAT);
            }
            line.extend_from_slice(part);
            if part.len() == chunk.len() {
                continue;
            }
            check()?;
            if line.is_empty() || keys.len() as u64 >= manifest.records {
                return Err(FORMAT);
            }
            let d: Doc = serde_json::from_value(strict(&line)?).map_err(|_| BAD)?;
            line.clear();
            d.validate(site)?;
            if !keys.insert(d.key.clone()) {
                return Err(FORMAT);
            }
            complete += u64::from(d.complete());
            confirmed += u64::from(d.confirmed());
            accept(d.portable()?)?;
        }
    }
    if !line.is_empty()
        || bytes != manifest.payload_bytes
        || keys.len() as u64 != manifest.records
        || !manifest
            .payload_sha256
            .eq_ignore_ascii_case(&format!("{:x}", sha.finalize()))
    {
        return Err(FORMAT);
    }
    check()?;
    Ok(Preview {
        manifest,
        archive_sha256: digest,
        complete,
        confirmed,
    })
}
pub(crate) struct Review {
    path: PathBuf,
    preview: Preview,
    created: Instant,
    code: String,
    active: Role,
    epoch: i64,
}
impl Review {
    pub(crate) fn read(
        path: PathBuf,
        site: &str,
        active: Role,
        epoch: i64,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Self> {
        require(active, false)?;
        let preview = inspect(&path, site, None, check, |_| Ok(()))?;
        Ok(Self {
            path,
            preview,
            active,
            epoch,
            created: Instant::now(),
            code: team::guid()?,
        })
    }
    pub(crate) fn notice(&self) -> String {
        format!(
            "{}\n{}\n{} fiches, dont {} complètes et {} confirmées.\nEmpreinte de l’archive • {}\nL’import reste local. Les versions concurrentes sont conservées.",
            PRIVATE,
            self.preview.manifest.installation,
            self.preview.manifest.records,
            self.preview.complete,
            self.preview.confirmed,
            self.preview.archive_sha256
        )
    }
    pub(crate) fn view(&self) -> Value {
        let now: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
        json!({"cancelled":false,"token":self.code,"preview":self.preview,"expiresAt":(now+chrono::Duration::minutes(15)).to_rfc3339(),"warning":PRIVATE})
    }
    pub(crate) fn authorize(&self, args: &Value) -> Result<()> {
        if args["confirmedAuthorized"] != true
            || args["confirmedMerge"] != true
            || args["token"].as_str() != Some(&self.code)
        {
            return Err(STALE);
        }
        Ok(())
    }
    pub(crate) fn apply(
        self,
        db: &Library,
        active: Role,
        epoch: i64,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Value> {
        require(active, false)?;
        let site = &db.state.site;
        if self.created.elapsed() >= Duration::from_secs(900)
            || active != self.active
            || epoch != self.epoch
            || self.preview.manifest.installation != *site
        {
            return Err(STALE);
        }
        check()?;
        let tx = db.db.begin_write().map_err(|_| IO)?;
        let (mut added, mut merged, mut identical, mut conflicts) = (0u64, 0u64, 0u64, 0u64);
        {
            let mut table = tx.open_table(TABLE).map_err(|_| IO)?;
            let seen = inspect(
                &self.path,
                site,
                Some(&self.preview.archive_sha256),
                check,
                |doc| {
                    let id = &doc.seed.ticket.id;
                    let key = format!("import/{id}");
                    let old = db.local_copy(id)?;
                    let known = old.is_some();
                    let Merge(winner, outcome, conflict) = merge(old, &doc)?;
                    if conflict {
                        let variant = format!("alternative/{id}/{}", doc.content_hash);
                        if get::<Doc>(&db.db, &variant)?.is_none() {
                            let value = encoded(&variant, &doc)?;
                            table
                                .insert(variant.as_str(), value.as_slice())
                                .map_err(|_| IO)?;
                            let receipt = format!("receipt/{variant}");
                            let blob = encoded(
                                &receipt,
                                &super::original::Receipt::new(&variant, outcome),
                            )?;
                            table
                                .insert(receipt.as_str(), blob.as_slice())
                                .map_err(|_| IO)?;
                            conflicts += 1;
                        } else {
                            identical += 1
                        }
                    } else if outcome == "identical" {
                        identical += 1
                    } else {
                        let value = encoded(&key, &winner.portable()?)?;
                        table
                            .insert(key.as_str(), value.as_slice())
                            .map_err(|_| IO)?;
                        if known { merged += 1 } else { added += 1 }
                    }
                    Ok(())
                },
            )?;
            if seen != self.preview {
                return Err(STALE);
            }
            if added + merged + conflicts > 0 {
                let key = history::IMPORT_EPOCH;
                table
                    .insert(key, encoded(key, &team::guid()?)?.as_slice())
                    .map_err(|_| IO)?;
            }
        }
        check()?;
        tx.commit().map_err(|_| IO)?;
        Ok(
            json!({"read":self.preview.manifest.records,"added":added,"merged":merged,"identical":identical,"conflicts":conflicts}),
        )
    }
}
impl Library {
    // Overlay private imports for local consultation only. A later central
    // revision remains authoritative and keeps its revision history.
    pub(super) fn local_copy(&self, id: &str) -> Result<Option<Doc>> {
        let existing = self.before_capture(id)?;
        let Some(local) = get::<Doc>(&self.db, &format!("capture-body/{id}"))? else {
            return Ok(existing);
        };
        local.validate(&self.state.site)?;
        if local.seed.ticket.id != id {
            return Err(BAD);
        }
        let Merge(mut winner, _, conflict) = merge(existing, &local)?;
        if conflict {
            winner.mark_disputed()
        }
        Ok(Some(winner))
    }
    fn before_capture(&self, id: &str) -> Result<Option<Doc>> {
        let remote = if get::<i64>(&self.db, &format!("ticket/{id}"))?.is_some() {
            Some(self.latest(id)?)
        } else {
            None
        };
        let Some(local) = get::<Doc>(&self.db, &format!("import/{id}"))? else {
            return Ok(remote);
        };
        local.validate(&self.state.site)?;
        if local.seed.ticket.id != id {
            return Err(BAD);
        }
        let Merge(winner, _, _) = merge(remote, &local)?;
        Ok(Some(winner))
    }
    pub(super) fn import_text(&self, id: &str) -> Result<String> {
        let mut text = String::new();
        let mut keys = self.keys(&format!("alternative/{id}/"))?;
        keys.insert(0, format!("import/{id}"));
        for key in keys {
            if let Some(doc) = get::<Doc>(&self.db, &key)? {
                doc.validate(&self.state.site)?;
                if doc.seed.ticket.id != id {
                    return Err(BAD);
                }
                text.push_str(if key.starts_with("import/") {
                    "Copie interne locale\r\n"
                } else {
                    "Version concurrente importée\r\n"
                });
                text.push_str(&doc.display());
                text.push_str("\r\n\r\n");
                if text.len() > 512 * 1024 {
                    text.truncate(text.floor_char_boundary(512 * 1024));
                    break;
                }
            }
        }
        Ok(text)
    }
    pub(super) fn local_ids(&self) -> Result<BTreeSet<String>> {
        let mut ids = BTreeSet::new();
        for prefix in ["ticket/", "import/", "capture-body/"] {
            for key in self.keys(prefix)? {
                ids.insert(key.strip_prefix(prefix).ok_or(IO)?.to_owned());
            }
        }
        Ok(ids)
    }
    pub(crate) fn export_archive(
        &self,
        path: &Path,
        active: Role,
        check: impl Fn() -> Result<()>,
    ) -> Result<String> {
        require(active, false)?;
        check()?;
        ensure_site(&self.state.site)?;
        path_check(path)?;
        let ids = self.local_ids()?;
        if ids.len() as u64 > MAX_RECORDS {
            return Err(FORMAT);
        }
        team::stream_checked(
            path,
            false,
            |f| {
                let mut archive = ZipWriter::new(f);
                let options = SimpleFileOptions::default()
                    .compression_method(zip::CompressionMethod::Deflated);
                archive
                    .start_file("tickets.jsonl", options)
                    .map_err(|_| IO)?;
                let mut sha = Sha256::new();
                let mut size = 0u64;
                for id in &ids {
                    check()?;
                    let mut doc = self.local_copy(id)?.ok_or(BAD)?;
                    if !self.keys(&format!("alternative/{id}/"))?.is_empty() {
                        doc.mark_disputed()
                    }
                    let mut line = doc.portable()?.encode()?.into_bytes();
                    if line.len() > LIMIT {
                        return Err(FORMAT);
                    }
                    line.push(b'\n');
                    size += line.len() as u64;
                    if size > MAX_PAYLOAD {
                        return Err(FORMAT);
                    }
                    sha.update(&line);
                    archive.write_all(&line).map_err(|_| IO)?;
                }
                let now: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
                let manifest = Manifest {
                    protocol: PROTOCOL.into(),
                    version: 1,
                    installation: self.state.site.clone(),
                    exported_at: now.to_rfc3339(),
                    records: ids.len() as u64,
                    payload_bytes: size,
                    payload_sha256: format!("{:x}", sha.finalize()),
                    contains_private_data: true,
                };
                archive
                    .start_file("manifest.json", options)
                    .map_err(|_| IO)?;
                serde_json::to_writer(&mut archive, &manifest).map_err(|_| IO)?;
                archive.finish().map_err(|_| IO)?;
                Ok(())
            },
            &check,
        )?;
        Ok(format!(
            "{} fiches exportées sans identifiants de connexion, préférences ni programmation. {PRIVATE}",
            ids.len()
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use base64::{Engine as _, engine::general_purpose::STANDARD};
    use std::fs;
    const SITE: &str = "https://fixture.example/glpi";
    struct Fixture {
        dir: PathBuf,
        path: PathBuf,
        expected: Value,
    }
    impl Fixture {
        fn new() -> Self {
            let dir = std::env::temp_dir().join(format!("glpi-archive-{}", team::guid().unwrap()));
            fs::create_dir(&dir).unwrap();
            let path = dir.join("internal.glpilibrary.zip");
            let v: Value =
                serde_json::from_str(include_str!("../../../parity/library-archive.json")).unwrap();
            fs::write(
                &path,
                STANDARD.decode(v["archive"].as_str().unwrap()).unwrap(),
            )
            .unwrap();
            Self {
                dir,
                path,
                expected: v["preview"].clone(),
            }
        }
        fn review(&self) -> Review {
            Review::read(self.path.clone(), SITE, Role::Tech, 8, &|| Ok(())).unwrap()
        }
    }
    impl Drop for Fixture {
        fn drop(&mut self) {
            fs::remove_dir_all(&self.dir).unwrap()
        }
    }
    #[test]
    fn published_archive_preview_and_merge_round_trip() {
        let f = Fixture::new();
        let review = f.review();
        assert_eq!(review.view()["preview"], f.expected);
        assert!(
            review
                .authorize(&json!({"confirmedAuthorized":true,"token":review.code}))
                .is_err()
        );
        assert!(
            review
                .authorize(
                    &json!({"confirmedAuthorized":true,"confirmedMerge":true,"token":"other"})
                )
                .is_err()
        );
        review
            .authorize(
                &json!({"confirmedAuthorized":true,"confirmedMerge":true,"token":review.code}),
            )
            .unwrap();
        let db = Library::open(&f.dir, SITE, Role::Tech).unwrap();
        assert_eq!(
            review.apply(&db, Role::Tech, 8, &|| Ok(())).unwrap()["added"],
            1
        );
        let id = crate::document::sample().seed.ticket.id.clone();
        assert!(
            db.show(&id, false)
                .unwrap()
                .contains("Copie interne locale")
        );
        assert!(db.latest(&id).is_err());
        let read = |op, args: Value| db.original_read(op, &args, Role::Tech, &|| Ok(())).unwrap();
        let data = read("library.get", json!({}));
        assert_eq!(data["administration"], false);
        assert_eq!(
            db.original_read("library.get", &json!({}), Role::Admin, &|| Ok(()))
                .unwrap()["administration"],
            true
        );
        assert!(
            db.original_read("library.get", &json!({}), Role::User, &|| Ok(()))
                .is_err()
        );
        assert_eq!(data["stats"]["ticketCount"], 1);
        let rows = read("library.search", json!({"text":format!("#{id}")}));
        assert_eq!(rows["total"], 1);
        let view = read("library.ticket", json!({"key":rows["rows"][0]["key"]}));
        assert_eq!(view["seed"]["ticket"]["id"], id);
        assert!(view["detail"]["sections"].is_array());
        let key = rows["rows"][0]["key"].clone();
        assert_eq!(
            read("library.open", json!({"key":key}))["number"].as_u64(),
            id.parse::<u64>().ok()
        );
        assert!(
            db.original_read(
                "library.open",
                &json!({"key":format!("elsewhere:{id}")}),
                Role::Tech,
                &|| Ok(())
            )
            .is_err()
        );
        assert_eq!(read("library.conflicts", json!({"key":key})), json!([]));
        let export = f.dir.join("internal.jsonl");
        db.export_corpus(&export, Role::Tech, &|| Role::Tech)
            .unwrap();
        assert!(
            fs::read_to_string(export)
                .unwrap()
                .lines()
                .nth(1)
                .unwrap()
                .contains(&crate::document::sample().content_hash)
        );
        assert!(db.keys("pending/").unwrap().is_empty());
        assert_eq!(db.state.cursor, 0);
        assert_eq!(
            f.review().apply(&db, Role::Tech, 8, &|| Ok(())).unwrap()["identical"],
            1
        );
        let out = f.dir.join("roundtrip.glpilibrary.zip");
        db.export_archive(&out, Role::Tech, || Ok(())).unwrap();
        if let Some(dir) = std::env::var_os("GLPI_RUST_ARCHIVE_PROOF") {
            let path = Path::new(&dir).join("fixture-rust.glpilibrary.zip");
            team::write(&path, &fs::read(&out).unwrap(), false).unwrap();
        }
        assert!(db.export_archive(&out, Role::Tech, || Ok(())).is_err());
        let p = inspect(&out, SITE, None, &|| Ok(()), |d| {
            assert!(!d.pending);
            assert_eq!((d.local_revision, d.central_revision), (0, 0));
            assert_eq!(d.content_hash, crate::document::sample().content_hash);
            Ok(())
        })
        .unwrap();
        assert_eq!((p.complete, p.confirmed, p.manifest.records), (1, 1, 1));
    }
    #[test]
    fn preview_owner_site_ttl_and_modified_archive_fail_closed() {
        let f = Fixture::new();
        let db = Library::open(&f.dir, SITE, Role::Tech).unwrap();
        assert!(Review::read(f.path.clone(), SITE, Role::User, 8, &|| Ok(())).is_err());
        assert!(
            Review::read(
                f.path.clone(),
                "https://other.invalid",
                Role::Tech,
                8,
                &|| Ok(())
            )
            .is_err()
        );
        assert!(f.review().apply(&db, Role::User, 8, &|| Ok(())).is_err());
        assert_eq!(f.review().apply(&db, Role::Tech, 9, &|| Ok(())), Err(STALE));
        let mut review = f.review();
        review.created -= Duration::from_secs(901);
        assert_eq!(review.apply(&db, Role::Tech, 8, &|| Ok(())), Err(STALE));
        let p = f.review();
        let mut bytes = fs::read(&f.path).unwrap();
        bytes[64] ^= 1;
        fs::write(&f.path, bytes).unwrap();
        assert_eq!(p.apply(&db, Role::Tech, 8, &|| Ok(())), Err(STALE));
        assert!(db.local_ids().unwrap().is_empty());
    }
    #[test]
    fn archive_cancellation_before_commit_rolls_back_every_record() {
        let f = Fixture::new();
        let db = Library::open(&f.dir, SITE, Role::Tech).unwrap();
        let count = std::cell::Cell::new(0);
        inspect(
            &f.path,
            SITE,
            None,
            &|| {
                count.set(count.get() + 1);
                Ok(())
            },
            |_| Ok(()),
        )
        .unwrap();
        let steps = count.get() + 2;
        let remaining = std::cell::Cell::new(steps);
        let outcome = f.review().apply(&db, Role::Tech, 8, &|| {
            remaining.set(remaining.get() - 1);
            if remaining.get() == 0 {
                Err("Interrompu")
            } else {
                Ok(())
            }
        });
        assert_eq!(outcome, Err("Interrompu"));
        assert!(db.local_ids().unwrap().is_empty());
        assert!(strict(br#"{"seed":{"a":1,"\u0061":2}}"#).is_err());
        assert!(strict(b"\xff").is_err());
    }
}

#[cfg(test)]
mod directory_tests {
    use super::*;
    #[test]
    fn misleading_zip_entry_count_and_unexpected_end_are_refused() {
        use base64::{Engine as _, engine::general_purpose::STANDARD};
        use std::fs;
        let data: Value =
            serde_json::from_str(include_str!("../../../parity/library-archive.json")).unwrap();
        let original = STANDARD.decode(data["archive"].as_str().unwrap()).unwrap();
        let path = std::env::temp_dir().join(format!("{}.glpilibrary.zip", team::guid().unwrap()));
        let site = "https://fixture.example/glpi";
        for at in [12, 14, 18] {
            let mut b = original.clone();
            let i = b.len() - at;
            b[i] ^= 1;
            fs::write(&path, b).unwrap();
            assert!(inspect(&path, site, None, &|| Ok(()), |_| Ok(())).is_err());
        }
        let mut commented = original;
        let i = commented.len() - 2;
        commented[i] = 1;
        commented.push(42);
        fs::write(&path, commented).unwrap();
        inspect(&path, site, None, &|| Ok(()), |_| Ok(())).unwrap();
        fs::remove_file(path).unwrap()
    }
}
