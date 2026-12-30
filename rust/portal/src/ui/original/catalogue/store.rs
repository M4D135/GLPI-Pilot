use super::*;
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File},
    io::{Read, Write},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Component, Prefix},
};
const RECEIPT: &str = "receipt.dat";
const EXISTS: &str = "Le dossier cible existe déjà. Aucun remplacement automatique.";
pub(super) fn lock(base: &Path) -> Local<File> {
    team::make_local(base)?;
    team::exclusive(&base.join("model-publication.lock"))
}
fn regular(file: &File) -> Local<fs::Metadata> {
    let meta = file.metadata().map_err(|_| team::IO)?;
    if !meta.is_file() || meta.file_attributes() & 0x400 != 0 {
        return Err(INVALID);
    }
    Ok(meta)
}
pub(super) fn input(path: &Path) -> Local<File> {
    if !matches!(path.components().next(),Some(Component::Prefix(p)) if matches!(p.kind(), Prefix::Disk(_)|Prefix::VerbatimDisk(_)))
        || path
            .file_name()
            .and_then(|v| v.to_str())
            .is_none_or(|s| s.contains(':'))
    {
        return Err(INVALID);
    }
    team::directory(path.parent().ok_or(INVALID)?)?;
    let file = File::options()
        .read(true)
        .share_mode(1)
        .custom_flags(0x00200000)
        .open(path)
        .map_err(|_| team::IO)?;
    regular(&file)?;
    Ok(file)
}

const QWEN: &str = "qwen4-35b-a3b";
fn local_path(selected: &Path, m: &Model, part: &Part) -> Local<PathBuf> {
    if m.files.len() == 1 {
        return Ok(selected.into());
    }
    let target = selected.with_file_name(&part.name);
    if m.id != QWEN || target.try_exists().map_err(|_| INVALID)? {
        return Ok(target);
    }
    let alias = part.download_url.rsplit('/').next().ok_or(INVALID)?;
    if !alias.to_ascii_lowercase().ends_with(".gguf") || alias.contains(['\\', ':']) {
        return Err(INVALID);
    }
    Ok(selected.with_file_name(alias))
}
// Only inspect the exact catalogue names in the private model inbox.
pub(super) fn pair(base: &Path, m: &Model) -> Option<PathBuf> {
    if m.id != QWEN || m.files.len() != 2 || intact(base, m) {
        return None;
    }
    let path = model::managed(base).join(&m.files[0].name);
    for part in &m.files {
        let f = input(&local_path(&path, m, part).ok()?).ok()?;
        if regular(&f).ok()?.len() != part.bytes {
            return None;
        }
    }
    Some(path)
}
fn zipped(path: &Path) -> bool {
    path.extension()
        .is_some_and(|s| s.eq_ignore_ascii_case("zip"))
}
fn archive(path: &Path) -> Local<zip::ZipArchive<File>> {
    let mut f = input(path)?;
    if regular(&f)?.len()
        > CATALOGUE
            .iter()
            .map(|m| m.download_bytes)
            .max()
            .ok_or(INVALID)?
            + 128 * 1024 * 1024
    {
        return Err(INVALID);
    }
    crate::library::bootstrap::bounded_directory(&mut f, 1, 128)?;
    let a = zip::ZipArchive::new(f).map_err(|_| INVALID)?;
    if a.is_empty() || a.len() > 128 {
        return Err(INVALID);
    }
    Ok(a)
}
fn contents(
    a: &mut zip::ZipArchive<File>,
) -> Local<std::collections::BTreeMap<String, (usize, u64)>> {
    let mut parts = std::collections::BTreeMap::new();
    for i in 0..a.len() {
        let f = a.by_index(i).map_err(|_| INVALID)?;
        let raw = f.name().map_err(|_| INVALID)?.to_ascii_lowercase();
        if f.is_symlink()
            || raw.contains(['\\', ':', '\0'])
            || raw.split('/').any(|p| matches!(p, "." | ".."))
        {
            return Err(INVALID);
        }
        if !raw.ends_with(".gguf") {
            continue;
        }
        let name = raw.strip_prefix("wad/relais/models/").unwrap_or(&raw);
        if !f.is_file()
            || name.contains('/')
            || parts.insert(name.to_string(), (i, f.size())).is_some()
        {
            return Err(INVALID);
        }
    }
    Ok(parts)
}
fn parts_in(a: &mut zip::ZipArchive<File>, m: &Model) -> Local<Vec<usize>> {
    let mut parts = contents(a)?;
    if parts.len() != m.files.len() {
        return Err(INVALID);
    }
    m.files
        .iter()
        .map(|p| {
            parts
                .remove(&p.name.to_ascii_lowercase())
                .filter(|(_, n)| *n == p.bytes)
                .map(|(i, _)| i)
                .ok_or(INVALID)
        })
        .collect()
}

pub(super) fn identify(path: &Path) -> Local<&'static Model> {
    let size = regular(&input(path)?)?.len();
    let entries = if zipped(path) {
        Some(contents(&mut archive(path)?)?)
    } else {
        None
    };
    let mut matches = CATALOGUE.iter().filter(|m| {
        !m.legacy
            && if let Some(parts) = &entries {
                parts.len() == m.files.len()
                    && m.files.iter().all(|p| {
                        parts
                            .get(&p.name.to_ascii_lowercase())
                            .is_some_and(|(_, n)| *n == p.bytes)
                    })
            } else {
                m.files.iter().any(|f| {
                    f.bytes == size
                        && (m.files.len() == 1
                            || local_path(path, m, f).is_ok_and(|p| {
                                p.to_str()
                                    .zip(path.to_str())
                                    .is_some_and(|(a, b)| a.eq_ignore_ascii_case(b))
                            }))
                })
            }
    });
    let m = matches.next().ok_or(UNKNOWN)?;
    if matches.next().is_some() {
        return Err(UNKNOWN);
    }
    Ok(m)
}
pub(super) fn write_part(
    mut reader: impl Read,
    mut out: impl Write,
    part: &Part,
    progress: &Progress,
) -> Local<()> {
    let mut hash = Sha256::new();
    let mut buf = vec![0; 256 * 1024];
    let mut left = part.bytes;
    loop {
        progress.check()?;
        let n = reader
            .read(&mut buf)
            .map_err(|_| "Lecture du modèle interrompue.")?;
        if n == 0 {
            break;
        }
        left = left.checked_sub(n as u64).ok_or(INVALID)?;
        hash.update(&buf[..n]);
        out.write_all(&buf[..n]).map_err(|_| team::IO)?;
        progress.bytes.fetch_add(n as u64, Ordering::Relaxed);
    }
    if left != 0 || !format!("{:x}", hash.finalize()).eq_ignore_ascii_case(&part.sha256) {
        return Err(INVALID);
    }
    Ok(())
}
pub(super) fn fresh(path: &Path) -> Local<File> {
    File::options()
        .create_new(true)
        .write(true)
        .share_mode(0)
        .open(path)
        .map_err(|_| team::IO)
}
fn fingerprint(root: &Path, m: &Model) -> Local<Vec<(u64, u64, u64)>> {
    let dir = root.join("models");
    team::directory(&dir)?;
    m.files
        .iter()
        .map(|p| {
            let meta = regular(&input(&dir.join(&p.name))?)?;
            if p.bytes != meta.len() {
                return Err(INVALID);
            }
            Ok((meta.len(), meta.creation_time(), meta.last_write_time()))
        })
        .collect()
}
pub(super) fn intact(base: &Path, m: &Model) -> bool {
    let root = model::managed(base).join(&m.id);
    model::receipt(&root, &m.id).is_ok() && fingerprint(&root, m).is_ok()
}
// Only names this transaction created. A foreign file always survives.
fn discard(root: &Path, names: &[String]) -> Local<()> {
    team::directory(root)?;
    let dir = root.join("models");
    if dir.try_exists().map_err(|_| team::IO)? {
        team::directory(&dir)?;
        for name in names {
            let path = dir.join(name);
            if path.try_exists().map_err(|_| team::IO)? {
                fs::remove_file(path).map_err(|_| team::IO)?
            }
        }
        fs::remove_dir(dir).map_err(|_| team::IO)?;
    }
    let path = root.join(RECEIPT);
    if path.try_exists().map_err(|_| team::IO)? {
        fs::remove_file(path).map_err(|_| team::IO)?
    }
    fs::remove_dir(root).map_err(|_| team::IO)
}
pub(super) struct Stage {
    base: PathBuf,
    root: PathBuf,
    names: Vec<String>,
    pending: bool,
}
impl Drop for Stage {
    fn drop(&mut self) {
        if self.pending {
            let _ = discard(&self.root, &self.names);
        }
    }
}
pub(super) fn stage(
    base: &Path,
    m: &Model,
    source: Option<&Path>,
    progress: &Progress,
) -> Local<Stage> {
    progress.check()?;
    let dir = model::managed(base);
    team::make_local(&dir)?;
    if dir.join(&m.id).try_exists().map_err(|_| team::IO)? {
        return Err(EXISTS);
    }
    let nonce = team::guid()?;
    let root = dir.join(format!("transfer-{nonce}"));
    fs::create_dir(&root).map_err(|_| team::IO)?;
    let mut job = Stage {
        base: base.into(),
        root,
        names: vec![],
        pending: true,
    };
    let mut bundle = source.filter(|s| zipped(s)).map(archive).transpose()?;
    let ids = bundle.as_mut().map(|a| parts_in(a, m)).transpose()?;
    let folder = job.root.join("models");
    fs::create_dir(&folder).map_err(|_| team::IO)?;
    for (idx, part) in m.files.iter().enumerate() {
        progress.check()?;
        team::directory(&folder)?;
        let mut file = fresh(&folder.join(&part.name))?;
        job.names.push(part.name.clone());
        if let (Some(zip), Some(list)) = (&mut bundle, &ids) {
            let from = zip.by_index(list[idx]).map_err(|_| INVALID)?;
            write_part(from, &mut file, part, progress)?;
        } else if let Some(selected) = source {
            let path = local_path(selected, m, part)?;
            let from = input(&path)?;
            if regular(&from)?.len() != part.bytes {
                return Err(INVALID);
            }
            write_part(from, &mut file, part, progress)?;
        } else {
            write_part(
                download::open(&part.download_url, progress)?,
                &mut file,
                part,
                progress,
            )?;
        }
        file.sync_all().map_err(|_| team::IO)?;
    }
    progress.check()?;
    let mut receipt = fresh(&job.root.join(RECEIPT))?;
    receipt
        .write_all(&workspace::sealed(&(&m.id, nonce))?)
        .and_then(|()| receipt.sync_all())
        .map_err(|_| team::IO)?;
    Ok(job)
}
impl Stage {
    pub(super) fn publish(
        mut self,
        m: &Model,
        choice: &Choice,
        role: Role,
        guard: impl Fn() -> bool,
    ) -> Local<()> {
        let _lock = lock(&self.base)?;
        let dest = model::managed(&self.base).join(&m.id);
        if !guard() || Choice::load(&self.base)? != *choice {
            return Err(CHANGED);
        }
        model::receipt(&self.root, &m.id)?;
        fingerprint(&self.root, m)?;
        if dest.try_exists().map_err(|_| team::IO)? {
            return Err(EXISTS);
        }
        fs::rename(&self.root, &dest).map_err(|_| team::IO)?;
        self.root = dest;
        if m.current {
            let inv = inventory(&self.base)?;
            let (next, _) = choice.prepare(role, Some(&m.id), &inv)?;
            choice.apply(&self.base, role, &next, guard)?;
        } else if !guard() {
            return Err(CHANGED);
        }
        self.pending = false;
        Ok(())
    }
}
pub(super) struct Review {
    code: String,
    owner: Owner,
    created: Instant,
    id: String,
    receipt: String,
    files: Vec<(u64, u64, u64)>,
    choice: Choice,
    selected: bool,
}
impl Review {
    pub(super) fn plan(
        base: &Path,
        m: &Model,
        owner: Owner,
        choice: Choice,
        inv: &Installation,
    ) -> Local<Self> {
        let _lock = lock(base)?;
        let root = model::managed(base).join(&m.id);
        let selected = choice.selected(inv) == Ok(m.id.as_str());
        let plan = Self {
            code: team::guid()?,
            owner,
            created: Instant::now(),
            id: m.id.clone(),
            receipt: model::receipt(&root, &m.id).map_err(|_| CHANGED)?,
            files: fingerprint(&root, m).map_err(|_| CHANGED)?,
            choice,
            selected,
        };
        plan.check(base, m, owner)?;
        Ok(plan)
    }
    pub(super) fn authorize(self, owner: Owner, args: &Value) -> Local<Self> {
        if self.owner != owner
            || self.created.elapsed() >= Duration::from_secs(300)
            || args["modelId"] != self.id
            || args["confirmed"] != true
            || args["confirmation"] != self.code
        {
            return Err(CHANGED);
        }
        Ok(self)
    }
    pub(super) fn view(&self, m: &Model) -> Value {
        json!({"modelId":m.id,"name":m.name,"bytes":m.download_bytes,"fileCount":m.files.len(),
    "selected":self.selected,"locations":["dossier privé du compte Windows"],"confirmation":self.code})
    }
    fn check(&self, base: &Path, m: &Model, owner: Owner) -> Local<()> {
        let root = model::managed(base).join(&m.id);
        if owner != self.owner
            || self.created.elapsed() >= Duration::from_secs(300)
            || m.id != self.id
            || self.choice != Choice::load(base)?
            || model::receipt(&root, &m.id)? != self.receipt
            || self.files != fingerprint(&root, m)?
        {
            return Err(CHANGED);
        }
        Self::shape(&root, m)
    }
    fn shape(root: &Path, m: &Model) -> Local<()> {
        // Do not move unknown neighbouring files, including partial downloads from other clients.
        for (dir, count) in [(root, 2), (&root.join("models"), m.files.len())] {
            if fs::read_dir(dir)
                .map_err(|_| team::IO)?
                .take(count + 1)
                .count()
                != count
            {
                return Err(CHANGED);
            }
        }
        Ok(())
    }
    pub(super) fn remove(
        self,
        base: &Path,
        m: &Model,
        owner: Owner,
        guard: impl Fn() -> bool,
    ) -> Local<()> {
        let _lock = lock(base)?;
        self.check(base, m, owner)?;
        let inv = inventory(base)?;
        if !guard() || self.selected != (self.choice.selected(&inv) == Ok(m.id.as_str())) {
            return Err(CHANGED);
        }
        let from = model::managed(base).join(&m.id);
        let tomb = from.with_file_name(format!("withdraw-{}", team::guid()?));
        fs::rename(&from, &tomb).map_err(|_| team::IO)?;
        let commit = || -> Local<()> {
            Self::shape(&tomb, m)?;
            if !guard()
                || self.receipt != model::receipt(&tomb, &m.id)?
                || self.files != fingerprint(&tomb, m)?
            {
                return Err(CHANGED);
            }
            if self.selected {
                let role = owner.profile.active();
                let (next, _) = self.choice.prepare(role, None, &inventory(base)?)?;
                self.choice.apply(base, role, &next, guard)?;
            } else if self.choice != Choice::load(base)? {
                return Err(CHANGED);
            }
            Ok(())
        };
        if let Err(e) = commit() {
            fs::rename(tomb, from).map_err(|_| team::IO)?;
            return Err(e);
        }
        discard(
            &tomb,
            &m.files.iter().map(|p| p.name.clone()).collect::<Vec<_>>(),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    struct Fixture(PathBuf);
    impl Fixture {
        fn new() -> Self {
            let base = std::env::temp_dir().join(format!("glpi-weights-{}", team::guid().unwrap()));
            fs::create_dir(&base).unwrap();
            Self(base)
        }
    }
    impl Drop for Fixture {
        fn drop(&mut self) {
            fs::remove_dir_all(&self.0).unwrap()
        }
    }
    fn sample(data: &[u8]) -> Model {
        let mut m: Model = serde_json::from_value(
            serde_json::from_str::<Value>(include_str!("../../../../../parity/model-library.json"))
                .unwrap()
                .as_array_mut()
                .unwrap()
                .pop()
                .unwrap(),
        )
        .unwrap();
        assert_eq!(m.id, RANKING);
        m.files[0].sha256 = format!("{:x}", Sha256::digest(data));
        m.files[0].bytes = data.len() as u64;
        m.download_bytes = data.len() as u64;
        m
    }
    fn owner() -> Owner {
        Owner {
            profile: Profile::from_assignment(Some((Role::Tech, Role::Tech, false)), None),
            revision: 11,
            epoch: 1,
        }
    }
    #[test]
    fn transfer_bounds_hash_stop_and_source_are_independent() {
        let m = sample(b"abc");
        let p = &m.files[0];
        for data in [b"ab".as_slice(), b"abcd", b"abd"] {
            assert_eq!(
                write_part(data, std::io::sink(), p, &Progress::default()),
                Err(INVALID)
            )
        }
        let f = Fixture::new();
        let path = f.0.join("private.gguf");
        fs::write(&path, "abd").unwrap();
        assert!(identify(&path).is_err());
        assert!(stage(&f.0, &m, Some(&path), &Progress::default()).is_err());
        assert_eq!(fs::read_dir(model::managed(&f.0)).unwrap().count(), 0);
        let progress = Progress::default();
        progress.stop.store(true, Ordering::Release);
        assert_eq!(
            stage(&f.0, &m, Some(&path), &progress).err(),
            Some(CANCELLED)
        );
        assert_eq!(fs::read(&path).unwrap(), b"abd");
    }

    #[test]
    fn zip_only_reads_expected_weights_and_keeps_source() {
        let f = Fixture::new();
        let path = f.0.join("weights.zip");
        let m = sample(b"abc");
        let name = m.files[0].name.clone();
        for (case, entry, data, valid) in [
            (0, format!("wad/relais/models/{name}"), "abc", true),
            (1, name.clone(), "abc", true),
            (2, format!("../{name}"), "abc", false),
            (3, name.clone(), "abd", false),
            (4, name.clone(), "abcd", false),
            (5, name, "abc", false),
        ] {
            let mut zip = zip::ZipWriter::new(File::create(&path).unwrap());
            let opts = zip::write::SimpleFileOptions::default().large_file(true);
            zip.start_file(entry, opts).unwrap();
            zip.write_all(data.as_bytes()).unwrap();
            if case == 5 {
                zip.start_file("extra.gguf", opts).unwrap();
                zip.write_all(b"abc").unwrap()
            }
            drop(zip.finish().unwrap());
            let result = stage(&f.0, &m, Some(&path), &Progress::default());
            assert_eq!(result.is_ok(), valid, "{case}");
            drop(result);
            assert!(path.exists());
            assert_eq!(fs::read_dir(model::managed(&f.0)).unwrap().count(), 0)
        }
    }
    #[test]
    fn pair_uses_only_exact_browser_names_and_pinned_hashes() {
        let f = Fixture::new();
        let dir = model::managed(&f.0);
        fs::create_dir(&dir).unwrap();
        let data: Vec<Model> =
            serde_json::from_str(include_str!("../../../../../parity/model-library.json")).unwrap();
        let mut m = data.into_iter().find(|m| m.id == QWEN).unwrap();
        for i in 0..m.files.len() {
            let p = &mut m.files[i];
            p.bytes = 3;
            p.sha256 = format!("{:x}", Sha256::digest(b"abc"));
            let name = p.download_url.rsplit('/').next().unwrap();
            fs::write(dir.join(name), b"abc").unwrap();
            if i == 0 {
                assert!(pair(&f.0, &m).is_none())
            }
        }
        let path = pair(&f.0, &m).unwrap();
        drop(stage(&f.0, &m, Some(&path), &Progress::default()).unwrap());
        assert!(pair(&f.0, &m).is_some());
        let alias = m.files[1].download_url.rsplit('/').next().unwrap();
        fs::write(dir.join(alias), b"abd").unwrap();
        assert!(stage(&f.0, &m, Some(&path), &Progress::default()).is_err());
        assert_eq!(fs::read_dir(dir).unwrap().count(), 2);
    }

    #[test]
    fn removal_refuses_wrong_id_consent_session_or_replay() {
        let f = Fixture::new();
        let base = &f.0;
        let m = sample(b"abc");
        let path = base.join("ranking.gguf");
        fs::write(&path, "abc").unwrap();
        stage(base, &m, Some(&path), &Progress::default())
            .unwrap()
            .publish(&m, &Choice::default(), Role::Tech, || true)
            .unwrap();
        let mut manager = Manager::default();
        for bad in [
            "modelId",
            "confirmed",
            "confirmation",
            "session",
            "expiry",
            "busy",
            "none",
        ] {
            let mut p = Review::plan(
                base,
                &m,
                owner(),
                Choice::default(),
                &inventory(base).unwrap(),
            )
            .unwrap();
            let mut args = p.view(&m);
            args["confirmed"] = json!(true);
            let mut who = owner();
            match bad {
                "session" => who.revision += 1,
                "expiry" => p.created -= Duration::from_secs(300),
                "busy" | "none" => (),
                field => args[field] = Value::Null,
            }
            manager.review = Some(p);
            let op = if bad == "busy" {
                "relais.model.removal.plan"
            } else {
                "relais.model.remove"
            };
            let p = manager.begin_review(op);
            assert!(manager.review.is_none());
            assert_eq!(
                p.is_some_and(|p| p.authorize(who, &args).is_ok()),
                bad == "none"
            );
            assert!(manager.begin_review("relais.model.remove").is_none());
        }
        manager.last = json!({"modelId":RANKING,"state":"installed"});
        manager.removed("another");
        assert_eq!(manager.install()["state"], "installed");
        manager.removed(RANKING);
        assert!(manager.install().is_null());
        assert!(intact(base, &m));
    }
    #[test]
    fn guarded_install_review_replay_and_unknown_neighbours() {
        let f = Fixture::new();
        let base = &f.0;
        let m = sample(b"abc");
        let path = base.join("ranking.gguf");
        fs::write(&path, "abc").unwrap();
        let prepare = || stage(base, &m, Some(&path), &Progress::default()).unwrap();
        let choice = Choice::default();
        assert_eq!(
            prepare().publish(&m, &choice, Role::Tech, || false),
            Err(CHANGED)
        );
        assert!(!intact(base, &m));
        prepare().publish(&m, &choice, Role::Tech, || true).unwrap();
        assert!(intact(base, &m));
        assert_eq!(
            stage(base, &m, Some(&path), &Progress::default()).err(),
            Some(EXISTS)
        );
        let plan = || {
            Review::plan(
                base,
                &m,
                owner(),
                Choice::default(),
                &inventory(base).unwrap(),
            )
            .unwrap()
        };
        let mut expired = plan();
        expired.created -= Duration::from_secs(300);
        assert_eq!(expired.remove(base, &m, owner(), || true), Err(CHANGED));
        assert_eq!(
            plan().remove(
                base,
                &m,
                Owner {
                    revision: 12,
                    ..owner()
                },
                || true
            ),
            Err(CHANGED)
        );
        assert_eq!(plan().remove(base, &m, owner(), || false), Err(CHANGED));
        let before = plan();
        let other = model::managed(base).join(&m.id).join("models/foreign.txt");
        fs::write(&other, "preserve").unwrap();
        assert_eq!(
            Review::plan(
                base,
                &m,
                owner(),
                Choice::default(),
                &inventory(base).unwrap()
            )
            .err(),
            Some(CHANGED)
        );
        assert_eq!(before.remove(base, &m, owner(), || true), Err(CHANGED));
        assert_eq!(fs::read(&other).unwrap(), b"preserve");
        fs::remove_file(other).unwrap();
        let held = lock(base).unwrap();
        assert!(
            Review::plan(
                base,
                &m,
                owner(),
                Choice::default(),
                &inventory(base).unwrap()
            )
            .is_err()
        );
        drop(held);
        let stale = plan();
        plan().remove(base, &m, owner(), || true).unwrap();
        assert!(!intact(base, &m));
        prepare().publish(&m, &choice, Role::Tech, || true).unwrap();
        assert_eq!(stale.remove(base, &m, owner(), || true), Err(CHANGED));
        assert_eq!(fs::read(&path).unwrap(), b"abc");
        let reviewed = plan();
        fs::write(
            model::managed(base)
                .join(&m.id)
                .join("models")
                .join(&m.files[0].name),
            "replaced",
        )
        .unwrap();
        assert!(reviewed.remove(base, &m, owner(), || true).is_err());
    }
}
