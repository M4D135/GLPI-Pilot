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
mod desktop;
pub(super) mod exercise;
mod package;
pub(super) fn access(role: Role) -> Local<()> {
    desktop::profile(role)
}
pub(super) fn denied(op: &str, args: &Value) -> Local<Value> {
    desktop::denied(op, args)
}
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
const COMPLETE_PACK: &str = "C’est le pack complet, avec ses modèles. Il s’installe à la main, dans un nouveau dossier, avec Assembler.cmd. Pour mettre à jour ce poste, choisissez le correctif de la même publication, nommé GLPI-Pilot_…-vers-…_Windows-x64.zip.";
fn select(path: &Path, site: &str, epoch: i64) -> Local<Selection> {
    const EMPTY: &str = "Choisissez une archive existante et non vide.";
    let name = path.file_name().and_then(|s| s.to_str()).ok_or(INVALID)?;
    if !matches!(path.components().next(),Some(Component::Prefix(p)) if matches!(p.kind(), Prefix::Disk(_)|Prefix::VerbatimDisk(_)))
        || !path.is_absolute()
        || name.contains(':')
    {
        return Err(INVALID);
    }
    let lower = name.to_ascii_lowercase();
    let split = lower
        .rsplit_once(".zip.")
        .is_some_and(|(_, part)| part.len() == 3 && part.bytes().all(|b| b.is_ascii_digit()));
    if !lower.ends_with(".zip") && !split {
        return Err(INVALID);
    }
    crate::atlas::draft::patch::relative(name)?;
    let dir = path.parent().ok_or(INVALID)?;
    // Reject a mapped drive as well as UNC paths. The controlled sharing
    // workflow has its own explicit consent and manifest checks.
    let folder = dir.to_str().ok_or(INVALID)?;
    folders::checked(folder.strip_prefix(r"\\?\").unwrap_or(folder), false)?;
    team::directory(dir)?;
    let file = File::options()
        .read(true)
        .share_mode(1)
        .custom_flags(0x00200000)
        .open(path)
        .map_err(|e| {
            if e.kind() == std::io::ErrorKind::NotFound {
                EMPTY
            } else {
                INVALID
            }
        })?;
    let meta = file.metadata().map_err(|_| INVALID)?;
    if !meta.is_file() || meta.file_attributes() & 0x400 != 0 {
        return Err(INVALID);
    }
    if meta.len() == 0 {
        return Err(EMPTY);
    }
    if split || meta.len() > LIMIT {
        return Err(COMPLETE_PACK);
    }
    Ok(Selection {
        file,
        name: name.into(),
        size: meta.len(),
        site: site.into(),
        epoch,
    })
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

    pub(super) fn prepare(
        self,
        base: &Path,
        args: &Value,
        check: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        let root = Site::parse(&self.site).ok_or(INVALID)?;
        let load = || Store::open(base, root.home(), Role::Admin)?.update_policy(Role::Admin);
        check()?;
        let policy = load()?;
        let result = self.audit(args, None, &check)?;
        check()?;
        if load()? != policy {
            return Err(desktop::CHANGED);
        }
        result.refusal(desktop::refs(args)?.1, &policy)
    }
}
fn selected(
    slot: &mut Option<Selection>,
    pick: Option<&Path>,
    site: &str,
    epoch: i64,
) -> Local<Value> {
    let Some(path) = pick else {
        return Ok(json!({"cancelled":true}));
    };
    let archive = select(path, site, epoch)?;
    let info = archive.view();
    *slot = Some(archive);
    Ok(info)
}
pub(super) fn take(
    slot: &mut Option<Selection>,
    site: &str,
    epoch: i64,
    args: &Value,
    progress: impl FnOnce(&str) -> Local<()>,
) -> Local<Selection> {
    let archive = slot.as_ref().ok_or(desktop::MISSING)?;
    if archive.site != site || archive.epoch != epoch {
        *slot = None;
        return Err(INVALID);
    }
    let (sha, commit) = desktop::refs(args)?;
    progress(desktop::PROGRESS)?;
    if !hex(sha, 64) || !commit.is_empty() && !hex(commit, 40) {
        return Err(desktop::FAILED_REF);
    }
    // Correcting a typo does not need another picker. Only a validated
    // request can transfer the locked file handle to the verification worker.
    slot.take().ok_or(desktop::MISSING)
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
        let profile = self.profile;
        desktop::profile(profile.active())?;
        if self.check || self.demo.is_some() {
            return Err(PROFILE);
        }
        let base = work::local(false)?;
        let valid = || {
            if policy::blocked()
                || policy::profile() != profile
                || epoch != policy::generation()
                || web.local_source().is_none()
                || archives::read(&base)? != self.archives.source
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        valid()?;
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
            }) {
                return Ok(json!({"cancelled":true}));
            }
            valid()?;
            let path = match chosen.ok_or(INVALID)? {
                Err("Choix annulé.") => None,
                p => Some(p?),
            };
            return selected(&mut self.update, path.as_deref(), site, epoch);
        }
        let root = Site::parse(site).ok_or(INVALID)?;
        let open = || Store::open(&base, root.home(), Role::Admin);
        let dir = pack::root()?;
        if op == "update.policy" {
            let value = desktop::policy_arg(args)?;
            let policy = open()?.update_policy(Role::Admin)?;
            if value != policy {
                if !web.confirming(id, || {
                    win.confirm(&format!(
                        "Modifier la règle de signature de {site} ?\n{}",
                        value.description()
                    ))
                }) {
                    return Err("Choix annulé.");
                }
                valid()?;
                let db = open()?;
                desktop::set_policy(&db, &policy, &value, valid)?;
                self.shared = None;
            }
        } else if op != "update.state" {
            return Err(INVALID);
        }
        let state = desktop::state(&open()?, &dir, self.update.as_ref(), site, epoch)?;
        valid()?;
        Ok(state)
    }
}
#[cfg(test)]
mod session;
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
