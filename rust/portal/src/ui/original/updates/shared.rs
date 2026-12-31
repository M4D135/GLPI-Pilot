//! Explicit inspection only. No package is executable or installable here.
use super::*;
use crate::atlas::draft::patch::{self, Offer};
use std::io::Write;
use std::path::PathBuf;
use windows_sys::Win32::Storage::FileSystem::FILE_FLAG_DELETE_ON_CLOSE;

use desktop::Edition;
pub(in super::super) const PROGRESS: &str = desktop::COPY;
const CHOOSE: &str = "Recherchez le pack sur le partage puis confirmez sa copie locale.";
const STALE: &str =
    "La publication du partage a changé. Actualisez son bilan avant de préparer le pack.";
const FOLDER: &str = r"Choisissez un dossier absolu ou un partage réseau Windows accessible, par exemple \\serveur\diffusion\GLPI-Pilot.";
#[cfg(test)]
const EDITION: &str = "PROD";

pub(in super::super) struct Shared {
    folder: PathBuf,
    offer: Offer,
    token: String,
    site: String,
    epoch: i64,
    policy: Policy,
    edition: Edition,
}

fn empty(edition: &str) -> &'static str {
    match edition {
        "PROD-LIGHT" => {
            "Le partage ne contient aucun pack PROD-LIGHT Windows x64 déclaré dans SHA256SUMS.txt. Le correctif public ne met à jour que le pack public complet."
        }
        "correctif" => {
            "Le partage ne contient aucun correctif déclaré dans SHA256SUMS.txt. Le pack complet en trois parties s’installe à la main, dans un nouveau dossier. Déposez aussi le correctif de la même publication, nommé GLPI-Pilot_…-vers-…_Windows-x64.zip."
        }
        _ => {
            "Le partage ne contient aucun pack PROD Windows x64 déclaré dans SHA256SUMS.txt. Le correctif public ne met à jour que le pack public complet."
        }
    }
}

// One bounded manifest for all candidates. On ties prefer the workstation's
// original edition (and a public patch over enterprise archives for public packs).
fn newest(folder: &Path, edition: Edition) -> Local<Offer> {
    let entries = patch::publications(folder)?;
    let mut best: Option<(Vec<u32>, Offer)> = None;
    let mut first = None;
    for &kind in edition.candidates() {
        match patch::for_edition(folder, kind, &entries) {
            Ok(offer) => {
                let v = package::version(&offer.version)?;
                if best.as_ref().is_none_or(|(current, _)| v > *current) {
                    best = Some((v, offer));
                }
            }
            Err(error) => {
                first.get_or_insert(if error == "Aucune publication pour cette édition." {
                    empty(kind)
                } else {
                    error
                });
            }
        }
    }
    best.map(|(_, offer)| offer).ok_or(first.unwrap_or(INVALID))
}

pub(super) fn find_args(args: &Value, folder: &Path) -> Local<()> {
    if !desktop::flag(args, "consent")? {
        return Err("Lancez explicitement la recherche sur le partage.");
    }
    if folder.as_os_str().is_empty() {
        return Err(FOLDER);
    }
    Ok(())
}
pub(super) fn save_arg(args: &Value) -> Local<PathBuf> {
    normalize(desktop::field(args, "folder", 3000)?).map_err(|_| FOLDER)
}
pub(super) fn save(
    db: &Store,
    previous: &Path,
    next: &Path,
    guard: impl FnOnce() -> Local<()>,
) -> Local<Value> {
    if db.distribution(Role::Admin)? != previous {
        return Err(STALE);
    }
    db.set_distribution_checked(Role::Admin, next, guard)?;
    Ok(json!({"folder":next}))
}

impl Shared {
    pub(super) fn find(
        db: &Store,
        dir: &Path,
        folder: PathBuf,
        site: &str,
        epoch: i64,
    ) -> Local<Self> {
        if db.distribution(Role::Admin)? != folder {
            return Err(STALE);
        }
        let edition = Edition::read(dir)?;
        Ok(Self {
            offer: newest(&folder, edition)?,
            token: team::guid()?,
            folder,
            policy: db.update_policy(Role::Admin)?,
            epoch,
            site: site.into(),
            edition,
        })
    }
    fn newer(&self) -> Local<bool> {
        Ok(package::version(&self.offer.version)? > package::version(env!("CARGO_PKG_VERSION"))?)
    }
    pub(super) fn available(&self) -> Local<Value> {
        Ok(
            json!({"token":self.token,"version":self.offer.version,"archiveName":self.offer.name,"archiveSha256":self.offer.hash,"bytes":self.offer.bytes,"newer":self.newer()?}),
        )
    }
    fn approve(&self, args: &Value, site: &str, epoch: i64) -> Local<()> {
        if self.site != site
            || self.epoch != epoch
            || desktop::field(args, "token", 40)? != self.token
            || !desktop::flag(args, "consent")?
            || !self.newer()?
        {
            return Err(CHOOSE);
        }
        Ok(())
    }
    pub(in super::super) fn take(
        slot: &mut Option<Box<Self>>,
        args: &Value,
        site: &str,
        epoch: i64,
    ) -> Local<Box<Self>> {
        let selected = slot.as_ref().ok_or(CHOOSE)?;
        if selected.site != site || selected.epoch != epoch {
            *slot = None;
            return Err(CHOOSE);
        }
        selected.approve(args, site, epoch)?;
        slot.take().ok_or(CHOOSE)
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

    fn inspect(
        &self,
        base: &Path,
        check: impl Fn() -> Local<()>,
        copying: impl FnOnce(),
    ) -> Local<package::Audit> {
        let valid = || {
            check()?;
            self.matches(base)?;
            if newest(&self.folder, self.edition)? != self.offer {
                return Err(STALE);
            }
            check()
        };
        valid()?;
        copying();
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

        let result = selection.audit(
            &json!({"sha256":self.offer.hash}),
            Some(&self.offer),
            &check,
        )?;
        valid()?;
        Ok(result)
    }
    pub(in super::super) fn prepare(
        self,
        base: &Path,
        dir: &Path,
        check: impl Fn() -> Local<()>,
        copying: impl FnOnce(),
    ) -> Local<Value> {
        let active = || {
            check()?;
            if Edition::read(dir)? != self.edition {
                return Err(STALE);
            }
            Ok(())
        };
        active()?;
        let report = self.inspect(base, &check, copying)?;
        active()?;
        report.refusal("", &self.policy)
    }
    #[cfg(test)]
    fn verify(self, base: &Path, check: impl Fn() -> Local<()>) -> Local<Value> {
        self.inspect(base, check, || {})?.integrity_only("")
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
pub(super) fn picked(value: Local<PathBuf>) -> Local<Value> {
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
        if self.check || self.demo.is_some() {
            return Err(PROFILE);
        }
        desktop::profile(self.profile.active())?;
        let epoch = policy::generation();
        let base = work::local(false)?;
        let valid = || {
            if policy::profile() != self.profile
                || policy::blocked()
                || epoch != policy::generation()
                || web.local_source().is_none()
                || archives::read(&base)? != self.archives.source
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        valid()?;
        if op == "update.shared.pick" {
            let mut selected = None;
            if !web.confirming(id, || {
                selected = Some(folders::pick(win, false, 34));
                true
            }) {
                return picked(Err("Choix annulé."));
            }
            valid()?;
            return picked(selected.ok_or(STALE)?);
        }
        let root = Site::parse(site).ok_or(INVALID)?;
        let open = || Store::open(&base, root.home(), Role::Admin);
        let folder = open()?.distribution(Role::Admin)?;
        if op == "update.shared.save" {
            let selected = save_arg(args)?;
            if !web.confirming(id, || {
                win.confirm(&format!(
                    "Changer le dossier de diffusion de {site} ?\n{}\nAucun accès automatique.",
                    selected.display()
                ))
            }) {
                return Err("Choix annulé.");
            }
            valid()?;
            let reply = save(&open()?, &folder, &selected, valid)?;
            self.shared = None;
            self.weather_sites = Default::default();
            self.update = None;
            return Ok(reply);
        }
        if op != "update.shared.find" {
            return Err(STALE);
        }
        find_args(args, &folder)?;
        self.shared = None;
        if !web.confirming(id, || {
            win.confirm(&format!(
                "Lire le manifeste Windows x64 pour l’édition de ce poste ?\n{}",
                folder.display()
            ))
        }) {
            return Err("Recherche annulée.");
        }
        valid()?;
        let selected = Shared::find(&open()?, &pack::root()?, folder, site, epoch)?;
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
            edition: Edition::Full,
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
