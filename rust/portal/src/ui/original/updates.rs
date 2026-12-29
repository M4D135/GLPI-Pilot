//! Inspect full distribution ZIPs without extracting a single file.
//! This client cannot install a legacy package or approve its publisher.
use super::*;
use crate::{update::Policy, workspace::Store};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, BTreeSet},
    fs::File,
    io::{Read, Seek},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Component, Path, Prefix},
};
pub(super) mod exercise;
pub(super) mod offline;
pub(super) mod shared;
const INVALID: &str = "Archive de mise à jour absente, incomplète ou incorrecte.";
const LIMIT: u64 = 4 * 1024 * 1024 * 1024;
const INVENTORY: &str = "wad/SHA256SUMS.txt";
const VERSION: &str = "wad/version.json";
const CLIENT: &str = "GLPI-Pilot.exe";
pub(super) const OPS: &[&str] = &[
    "update.state",
    "update.prepareRollback",
    "update.install",
    "update.shared.pick",
    "update.shared.save",
    "update.shared.find",
    "update.shared.prepare",
    "update.policy",
    "update.selectArchive",
    "update.prepareLocal",
];
pub(super) struct Selection {
    file: File,
    name: String,
    size: u64,
    site: String,
    epoch: i64,
}
fn select(path: &Path, site: &str, epoch: i64) -> Local<Selection> {
    let name = path.file_name().and_then(|s| s.to_str()).ok_or(INVALID)?;
    if !matches!(path.components().next(),Some(Component::Prefix(p)) if matches!(p.kind(), Prefix::Disk(_)|Prefix::VerbatimDisk(_)))
        || !name.to_ascii_lowercase().ends_with(".zip")
        || name.contains(':')
    {
        return Err(INVALID);
    }
    team::directory(path.parent().ok_or(INVALID)?)?;
    let file = File::options()
        .read(true)
        .share_mode(1)
        .custom_flags(0x00200000)
        .open(path)
        .map_err(|_| INVALID)?;
    let meta = file.metadata().map_err(|_| INVALID)?;
    if !meta.is_file() || meta.file_attributes() & 0x400 != 0 || !(1..=LIMIT).contains(&meta.len())
    {
        return Err(INVALID);
    }
    Ok(Selection {
        file,
        name: name.into(),
        size: meta.len(),
        site: site.into(),
        epoch,
    })
}
fn valid_name(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 1024
        && !s.contains(['\\', ':', '*', '?', '"', '<', '>', '|'])
        && !s.chars().any(char::is_control)
        && s.split('/')
            .all(|c| !c.is_empty() && !c.ends_with(['.', ' ']) && c.len() <= 255)
}
fn hex(s: &str, n: usize) -> bool {
    s.len() == n && s.bytes().all(|b| b.is_ascii_hexdigit())
}
fn digest(
    mut f: impl Read,
    size: u64,
    check: &impl Fn() -> Local<()>,
    capture: Option<usize>,
) -> Local<(String, Vec<u8>)> {
    let mut hash = Sha256::new();
    let mut bytes = vec![];
    let mut buf = vec![0; 128 * 1024];
    let mut left = size;
    loop {
        check()?;
        let n = f.read(&mut buf).map_err(|_| INVALID)?;
        if n == 0 {
            break;
        }
        left = left.checked_sub(n as u64).ok_or(INVALID)?;
        if let Some(limit) = capture {
            if bytes.len() + n > limit {
                return Err(INVALID);
            }
            bytes.extend_from_slice(&buf[..n])
        }
        hash.update(&buf[..n]);
    }
    if left != 0 {
        return Err(INVALID);
    }
    Ok((format!("{:x}", hash.finalize()), bytes))
}
impl Selection {
    fn view(&self) -> Value {
        json!({"name":self.name,"bytes":self.size})
    }
    pub(super) fn verify(mut self, args: &Value, check: impl Fn() -> Local<()>) -> Local<Value> {
        let expected = args["sha256"].as_str().unwrap_or("").trim();
        let commit = args["commit"].as_str().unwrap_or("").trim();
        if !hex(expected, 64) || !commit.is_empty() && !hex(commit, 40) {
            return Err("Vérifiez l’empreinte de publication et le commit.");
        }
        self.file.rewind().map_err(|_| INVALID)?;
        if !digest(&self.file, self.size, &check, None)?
            .0
            .eq_ignore_ascii_case(expected)
        {
            return Err("L’empreinte de publication ne correspond pas au ZIP.");
        }
        self.file.rewind().map_err(|_| INVALID)?;
        crate::library::bootstrap::bounded_directory(&mut self.file, 3, 55000)?;
        let mut zip = zip::ZipArchive::new(self.file).map_err(|_| INVALID)?;
        if !(3..=55000).contains(&zip.len()) {
            return Err(INVALID);
        }
        let mut paths = BTreeSet::new();
        let mut hashes = BTreeMap::new();
        let mut inventory = vec![];
        let mut version = vec![];
        let mut total = 0u64;
        for i in 0..zip.len() {
            let mut entry = zip.by_index(i).map_err(|_| INVALID)?;
            let path = entry.name().map_err(|_| INVALID)?;
            let name = path.strip_suffix('/').unwrap_or(&path).to_owned();
            if !valid_name(&name) || !paths.insert(name.to_lowercase()) || entry.is_symlink() {
                return Err(INVALID);
            }
            if entry.is_dir() {
                if name != "wad" && !name.starts_with("wad/") {
                    return Err(INVALID);
                }
                continue;
            }
            if !entry.is_file()
                || !(matches!(name.as_str(), CLIENT | "GLPI-Pilot-Admin.exe")
                    || name.starts_with("wad/"))
            {
                return Err(INVALID);
            }
            let len = entry.size();
            if len > 1024 * 1024 * 1024
                || len > 1024 * 1024 && len / entry.compressed_size().max(1) > 250
            {
                return Err(INVALID);
            }
            total += len;
            if total > 6 * 1024 * 1024 * 1024 {
                return Err(INVALID);
            }
            let limit = match name.as_str() {
                INVENTORY => Some(3 * 1024 * 1024),
                VERSION => Some(32768),
                _ => None,
            };
            let (hash, bytes) = digest(&mut entry, len, &check, limit)?;
            if name == INVENTORY {
                inventory = bytes;
                continue;
            }
            if name == VERSION {
                version = bytes
            }
            hashes.insert(name, hash);
            if hashes.len() >= 50000 {
                return Err(INVALID);
            }
        }
        let lines = std::str::from_utf8(&inventory).map_err(|_| INVALID)?;
        let mut declared = BTreeMap::new();
        for l in lines
            .trim_start_matches('\u{feff}')
            .lines()
            .filter(|l| !l.is_empty())
        {
            let (digest, name) = l.split_once("  ").ok_or(INVALID)?;
            if !hex(digest, 64)
                || !valid_name(name)
                || declared
                    .insert(name.to_owned(), digest.to_ascii_lowercase())
                    .is_some()
                || declared.len() > 50000
            {
                return Err(INVALID);
            }
        }
        if hashes != declared {
            return Err(
                "L’inventaire et les fichiers du ZIP diffèrent. Les correctifs différentiels nécessitent le pack d’origine.",
            );
        }
        let meta =
            bridge::configuration_document(std::str::from_utf8(&version).map_err(|_| INVALID)?)
                .ok_or(INVALID)?;
        let v = meta["version"].as_str().ok_or(INVALID)?;
        let source = meta["source_commit"].as_str().ok_or(INVALID)?;
        if meta["application"] != "GLPI Pilot"
            || meta["target"] != "win-x64"
            || meta["self_contained"] != true
            || !matches!(
                meta["distribution"].as_str(),
                Some("PROD" | "PROD-LIGHT" | "DEV")
            )
            || v.len() > 40
            || !(3..=4).contains(&v.split('.').count())
            || v.split('.').any(|p| p.parse::<u32>().is_err())
            || !hex(source, 40)
            || !commit.is_empty() && !source.eq_ignore_ascii_case(commit)
            || !meta["executable_sha256"].as_str().is_some_and(|s| {
                hashes
                    .get(CLIENT)
                    .is_some_and(|h| h.eq_ignore_ascii_case(s))
            })
        {
            return Err(INVALID);
        }
        check()?;
        // No install token. A successful integrity check is never an install decision.
        Ok(
            json!({"version":v,"edition":meta["distribution"],"commit":source,"files":hashes.len()+1,"reused":0,
    "isRollback":false,"originProven":false,"backup":"Aucune installation disponible",
    "signature":{"description":"Intégrité des fichiers contrôlée. Signature de l’éditeur non vérifiée. Installation désactivée.","certificateSha256":""}}),
        )
    }
}
pub(super) fn take(host: &mut Host, site: &str) -> Local<Selection> {
    let archive = host
        .update
        .take()
        .ok_or("Choisissez une archive depuis le sélecteur Windows.")?;
    if archive.site != site || archive.epoch != policy::generation() {
        return Err(INVALID);
    }
    Ok(archive)
}
impl Host {
    pub(super) fn update_settings(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
        site: &str,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let valid = || {
            !policy::blocked()
                && policy::profile() == self.profile
                && epoch == policy::generation()
                && web.local_source().is_some()
        };
        if self.profile.active() != Role::Admin || self.check || self.demo.is_some() || !valid() {
            return Err(PROFILE);
        }
        if op == "update.selectArchive" {
            let mut chosen = None;
            if !web.confirming(id, || {
                chosen = Some(files::dialog(
                    win,
                    None,
                    "",
                    "Correctif ou pack ZIP\0*.zip;*.zip.001;*.zip.002;*.zip.003\0",
                ));
                true
            }) || !valid()
            {
                return Ok(json!({"cancelled":true}));
            }
            let path = match chosen.ok_or(INVALID)? {
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                p => p?,
            };
            let archive = select(&path, site, epoch)?;
            let info = archive.view();
            self.update = Some(archive);
            return Ok(info);
        }
        let root = Site::parse(site).ok_or(INVALID)?;
        let base = work::local(false)?;
        let open = || Store::open(&base, root.home(), Role::Admin);
        let mut policy = open()?.update_policy(Role::Admin)?;
        if op == "update.policy" {
            let raw = &args["policy"];
            let value = Policy {
                require_signature: raw["requireSignature"].as_bool().ok_or(INVALID)?,
                trusted_publisher_sha256: raw["trustedPublisherSha256"]
                    .as_str()
                    .ok_or(INVALID)?
                    .into(),
            };
            value.validate()?;
            if value != policy {
                if !web.confirming(id, || {
                    win.confirm(&format!(
                        "Modifier la règle de signature de {site} ?\n{}",
                        value.description()
                    ))
                }) || !valid()
                {
                    return Err(PROFILE);
                }
                let db = open()?;
                if db.update_policy(Role::Admin)? != policy {
                    return Err("Politique modifiée. Actualisez l’écran.");
                }
                db.set_update_policy(Role::Admin, &value)?;
                policy = value;
                self.shared = None;
                self.update = None
            }
        }
        Ok(
            json!({"version":env!("CARGO_PKG_VERSION"),"windows":false,"administration":true,"installRoot":pack::root()?,
    "sharedFolder":open()?.distribution(Role::Admin)?,"installedEdition":"Client Rust","automatic":false,"policy":{"requireSignature":policy.require_signature,"trustedPublisherSha256":policy.trusted_publisher_sha256},
    "archive":self.update.as_ref().filter(|a|a.site==site).map(Selection::view),"prepared":null,"outcome":null}),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use zip::{ZipWriter, write::SimpleFileOptions};
    const SITE: &str = "https://fixture.example/glpi";
    #[test]
    fn published_archive_selector_and_policy_validation() {
        let data: Value =
            serde_json::from_str(include_str!("../../../../parity/navigation-updates.json"))
                .unwrap();
        assert_eq!(data["limit"], LIMIT);
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        fs::create_dir(&dir).unwrap();
        for sample in data["samples"].as_array().unwrap() {
            let name = sample["name"].as_str().unwrap();
            let path = dir.join(name);
            if name != "absent.zip" {
                fs::write(&path, if name == "vide.zip" { vec![] } else { vec![42] }).unwrap()
            }
            assert_eq!(sample["ok"], select(&path, SITE, 7).is_ok(), "{name}");
            if name != "absent.zip" {
                fs::remove_file(path).unwrap()
            }
        }
        fs::remove_dir(dir).unwrap();
        for row in data["policies"].as_array().unwrap() {
            let val = Policy {
                require_signature: row["sign"].as_bool().unwrap(),
                trusted_publisher_sha256: row["value"].as_str().unwrap().into(),
            };
            assert_eq!(row["ok"], val.validate().is_ok())
        }
    }
    #[test]
    fn verifies_every_byte_without_approving_installation() {
        let path = std::env::temp_dir().join(format!("{}.zip", team::guid().unwrap()));
        let sha = |b: &[u8]| format!("{:x}", Sha256::digest(b));
        let client = b"fixture, no executable";
        let revision = "a".repeat(40);
        let meta=serde_json::to_vec(&json!({"version":"6.3.1","source_commit":revision,"target":"win-x64","distribution":"DEV","application":"GLPI Pilot","executable_sha256":sha(client),"self_contained":true})).unwrap();
        let inventory = format!("{}  {CLIENT}\n{}  {VERSION}\n", sha(client), sha(&meta));
        for (name, data, valid) in [
            (CLIENT, client.as_slice(), true),
            (CLIENT, b"modified".as_slice(), false),
            ("wad/../x", client, false),
        ] {
            let mut zip = ZipWriter::new(File::create_new(&path).unwrap());
            for (f, b) in [
                (name, data),
                (VERSION, meta.as_slice()),
                (INVENTORY, inventory.as_bytes()),
            ] {
                zip.start_file(f, SimpleFileOptions::default()).unwrap();
                zip.write_all(b).unwrap()
            }
            drop(zip.finish().unwrap());
            let read = || select(&path, SITE, 7).unwrap();
            let args = json!({"sha256":sha(&fs::read(&path).unwrap()),"commit":revision});
            assert!(
                read()
                    .verify(&json!({"sha256":"0".repeat(64)}), || Ok(()))
                    .is_err()
            );
            assert_eq!(read().verify(&args, || Err("stop")), Err("stop"));
            let reply = read().verify(&args, || Ok(()));
            assert_eq!(reply.is_ok(), valid, "{reply:?}");
            if valid {
                let value = reply.unwrap();
                assert_eq!(value["files"], 3);
                assert!(value["token"].is_null());
                assert_eq!(value["originProven"], false);
            }
            fs::remove_file(&path).unwrap()
        }
    }
}
