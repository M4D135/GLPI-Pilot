//! Explicit inspection only. No package is executable or installable here.
use super::*;
use crate::atlas::draft::patch::{self, Offer};
use std::io::Write;
use std::path::PathBuf;
use windows_sys::Win32::Storage::FileSystem::FILE_FLAG_DELETE_ON_CLOSE;
const STALE: &str = "La publication ou les réglages ont changé. Recherchez de nouveau le pack.";
const EDITION: &str = "PROD";

pub(in super::super) struct Shared {
    folder: PathBuf,
    offer: Offer,
    token: String,
    site: String,
    epoch: i64,
    policy: Policy,
}
fn version(s: &str) -> Local<Vec<u32>> {
    s.split('.')
        .map(|v| v.parse().map_err(|_| INVALID))
        .collect()
}
impl Shared {
    fn newer(&self) -> Local<bool> {
        Ok(version(&self.offer.version)? > version(env!("CARGO_PKG_VERSION"))?)
    }
    fn available(&self) -> Local<Value> {
        Ok(
            json!({"token":self.token,"version":self.offer.version,"archiveName":self.offer.name,"archiveSha256":self.offer.hash,"bytes":self.offer.bytes,"newer":self.newer()?}),
        )
    }
    fn approve(&self, args: &Value, site: &str, epoch: i64) -> Local<()> {
        if args["consent"] != true
            || args["token"] != self.token
            || self.site != site
            || self.epoch != epoch
            || !self.newer()?
        {
            return Err(STALE);
        }
        Ok(())
    }
    pub(in super::super) fn take(host: &mut Host, args: &Value, site: &str) -> Local<Box<Self>> {
        let selected = host.shared.take().ok_or(STALE)?;
        selected.approve(args, site, policy::generation())?;
        Ok(selected)
    }
    fn matches(&self, base: &Path) -> Local<()> {
        let root = Site::parse(&self.site).ok_or(STALE)?;
        let store = Store::open(base, root.home(), Role::Admin)?;
        if store.distribution(Role::Admin)? != self.folder
            || store.update_policy(Role::Admin)? != self.policy
        {
            return Err(STALE);
        }
        Ok(())
    }
    pub(in super::super) fn verify(
        self,
        base: &Path,
        check: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        let valid = || {
            check()?;
            self.matches(base)?;
            if patch::find(&self.folder, EDITION)? != self.offer {
                return Err(STALE);
            }
            Ok(())
        };
        valid()?;
        let source = self.folder.join(&self.offer.name);
        let mut file = File::options()
            .read(true)
            .share_mode(1)
            .custom_flags(0x00200000)
            .open(source)
            .map_err(|_| INVALID)?;
        let meta = file.metadata().map_err(|_| INVALID)?;
        if !meta.is_file() || meta.len() != self.offer.bytes || meta.file_attributes() & 0x400 != 0
        {
            return Err(STALE);
        }
        team::directory(base)?;
        let mut out = File::options()
            .create_new(true)
            .read(true)
            .write(true)
            .share_mode(0)
            .custom_flags(FILE_FLAG_DELETE_ON_CLOSE)
            .open(base.join(format!("{}.partial", team::guid()?)))
            .map_err(|_| team::IO)?;
        let mut buf = vec![0u8; 256 * 1024];
        let mut size = 0;
        loop {
            check()?;
            let n = file.read(&mut buf).map_err(|_| INVALID)?;
            if n == 0 {
                break;
            }
            size += n as u64;
            if size > self.offer.bytes {
                return Err(STALE);
            }
            out.write_all(&buf[..n]).map_err(|_| team::IO)?;
        }
        if size != self.offer.bytes {
            return Err(STALE);
        }
        out.sync_all().map_err(|_| team::IO)?;
        valid()?;
        let selection = Selection {
            file: out,
            name: self.offer.name.clone(),
            size,
            site: self.site.clone(),
            epoch: self.epoch,
        };
        let result = selection.verify(&json!({"sha256":self.offer.hash}), &check)?;
        if result["version"] != self.offer.version || result["edition"] != EDITION {
            return Err(STALE);
        }
        valid()?;
        Ok(result)
    }
}

fn source(input: &str) -> Local<PathBuf> {
    let folder = folders::checked(input, true)?;
    patch::valid_source(&folder)?;
    Ok(folder)
}
fn normalize(input: &str) -> Local<PathBuf> {
    let s = input.trim();
    if s.is_empty() {
        return Ok(PathBuf::new());
    }
    source(s)
}
fn picked(value: Local<PathBuf>) -> Local<Value> {
    match value {
        Ok(path) => Ok(json!({"folder":source(path.to_str().ok_or(INVALID)?)?,"cancelled":false})),
        Err("Choix annulé.") => Ok(json!({"cancelled":true,"folder":""})),
        Err(e) => Err(e),
    }
}
impl Host {
    pub(in super::super) fn shared_settings(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
        site: &str,
    ) -> Local<Value> {
        if self.check || self.demo.is_some() || self.profile.active() != Role::Admin {
            return Err(PROFILE);
        }
        let epoch = policy::generation();
        let valid = || {
            if policy::profile() != self.profile
                || policy::blocked()
                || epoch != policy::generation()
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        valid()?;
        self.shared = None;
        if op == "update.shared.pick" {
            let mut selected = None;
            if !web.confirming(id, || {
                selected = Some(folders::pick(win, false, 34));
                true
            }) {
                return Ok(json!({"cancelled":true}));
            }
            valid()?;
            return picked(selected.ok_or(STALE)?);
        }
        let root = Site::parse(site).ok_or(INVALID)?;
        let base = work::local(false)?;
        let open = || Store::open(&base, root.home(), Role::Admin);
        let folder = open()?.distribution(Role::Admin)?;
        if op == "update.shared.save" {
            let selected = normalize(args["folder"].as_str().ok_or(INVALID)?)?;
            if !selected.as_os_str().is_empty() {
                patch::valid_source(&selected)?;
            }
            if !web.confirming(id, || {
                win.confirm(&format!(
                    "Changer le dossier de diffusion de {site} ?\n{}\nAucun accès automatique.",
                    selected.display()
                ))
            }) {
                return Err("Choix annulé.");
            }
            valid()?;
            let store = open()?;
            if store.distribution(Role::Admin)? != folder {
                return Err(STALE);
            }
            store.set_distribution(Role::Admin, &selected)?;
            self.update = None;
            return Ok(json!({"folder":selected}));
        }
        if op != "update.shared.find" || args["consent"] != true || folder.as_os_str().is_empty() {
            return Err(STALE);
        }
        if !web.confirming(id, || {
            win.confirm(&format!(
                "Lire le manifeste de l’édition PROD Windows x64 ?\n{}",
                folder.display()
            ))
        }) {
            return Err("Recherche annulée.");
        }
        valid()?;
        let store = open()?;
        if store.distribution(Role::Admin)? != folder {
            return Err(STALE);
        }
        let selected = Shared {
            offer: patch::find(&folder, EDITION)?,
            token: team::guid()?,
            folder,
            policy: store.update_policy(Role::Admin)?,
            epoch,
            site: site.into(),
        };
        valid()?;
        let view = selected.available()?;
        self.shared = Some(Box::new(selected));
        Ok(view)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    use zip::{ZipWriter, write::SimpleFileOptions};
    #[test]
    fn reference_folders_do_not_contact_shares() {
        let sample: Value =
            serde_json::from_str(include_str!("../../../../../parity/shared-folder.json")).unwrap();
        for row in sample.as_array().unwrap() {
            let input = row["path"].as_str();
            let selection = input.map(PathBuf::from).ok_or("Choix annulé.");
            assert_eq!(
                picked(selection).ok().unwrap_or(Value::Null),
                row["pick"],
                "{input:?}"
            );
            let saved = normalize(input.unwrap_or("")).map(|folder| json!({"folder":folder}));
            assert_eq!(saved.unwrap_or(Value::Null), row["save"], "{input:?}");
        }
        assert!(picked(Err("Sélecteur inaccessible")).is_err());
        for name in [r"\\.\pipe\bad", r"C:\temp:ads", "C:\\dir\u{202e}dir"] {
            assert!(normalize(name).is_err())
        }
    }
    #[test]
    fn package_recheck_no_install_no_local_residue() {
        let root = std::env::temp_dir().join(team::guid().unwrap());
        let base = root.join("local");
        let folder = root.join("common");
        team::make_local(&folder).unwrap();
        let site = "https://fixture.example/glpi/";
        let admin = Role::Admin;
        let store = Store::open(&base, site, admin).unwrap();
        assert!(store.set_distribution(Role::Tech, &folder).is_err());
        store.set_distribution(admin, &folder).unwrap();
        drop(store);
        let name = "GLPI-Pilot_9.0.0_PROD_Windows-x64.zip";
        let path = folder.join(name);
        let sha = |v: &[u8]| format!("{:x}", Sha256::digest(v));
        let client = b"fake app";
        let meta=json!({"version":"9.0.0","self_contained":true,"application":"GLPI Pilot","executable_sha256":sha(client),"distribution":"PROD","target":"win-x64","source_commit":"a".repeat(40)}).to_string();
        let list = format!(
            "{}  {CLIENT}\n{}  {VERSION}\n",
            sha(client),
            sha(meta.as_bytes())
        );
        let mut zip = ZipWriter::new(File::create_new(&path).unwrap());
        for (name, data) in [
            (CLIENT, client.as_slice()),
            (VERSION, meta.as_bytes()),
            (INVENTORY, list.as_bytes()),
        ] {
            zip.start_file(name, SimpleFileOptions::default()).unwrap();
            zip.write_all(data).unwrap()
        }
        drop(zip.finish().unwrap());
        let mut bytes = fs::read(&path).unwrap();
        let sums = folder.join("SHA256SUMS.txt");
        fs::write(&sums, format!("{}  {name}\n", sha(&bytes))).unwrap();
        let offer = || Shared {
            folder: folder.clone(),
            offer: patch::find(&folder, EDITION).unwrap(),
            token: "case".into(),
            site: site.into(),
            epoch: 11,
            policy: Policy::default(),
        };
        let args = json!({"consent":true,"token":"case"});
        assert!(offer().approve(&args, site, 11).is_ok());
        assert!(offer().approve(&args, site, 10).is_err());
        assert!(offer().approve(&json!({"token":"case"}), site, 11).is_err());
        assert!(offer().approve(&args, "https://other.invalid", 11).is_err());
        let review = offer().verify(&base, || Ok(())).unwrap();
        assert_eq!(review["originProven"], false);
        assert_eq!(review["version"], "9.0.0");
        assert!(review.get("token").is_none());
        let n = std::cell::Cell::new(0);
        assert!(
            offer()
                .verify(&base, || {
                    n.set(n.get() + 1);
                    if n.get() >= 3 { Err("cancel") } else { Ok(()) }
                })
                .is_err()
        );
        let selected = offer();
        bytes[1] ^= 1;
        fs::write(&path, bytes).unwrap();
        assert!(selected.verify(&base, || Ok(())).is_err());
        let selected = offer();
        fs::write(&sums, format!("{}  {name}\n", "b".repeat(64))).unwrap();
        assert_eq!(selected.verify(&base, || Ok(())), Err(STALE));
        assert!(fs::read_dir(&base).unwrap().all(|e| {
            !e.unwrap()
                .file_name()
                .to_string_lossy()
                .ends_with(".partial")
        }));
        let stored = Store::open(&base, site, admin).unwrap();
        assert_eq!(stored.distribution(admin).unwrap(), folder);
        assert!(stored.distribution(Role::User).is_err());
        stored.set_distribution(admin, Path::new("")).unwrap();
        drop(stored);
        assert_eq!(
            Store::open(&base, site, admin)
                .unwrap()
                .distribution(admin)
                .unwrap(),
            PathBuf::new()
        );
        fs::remove_dir_all(root).unwrap()
    }
}
