//! Build the native, offline Qwen package without copying any user directories.
//! Keep the payload list closed. A new packaging recipe requires new digests.
use super::*;
use crate::transfer::pin;
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeSet,
    fs::{self, File},
    io::Read,
};
const PRIVATE: &str =
    "Copie simple uniquement. Les réglages, les comptes et les tickets restent sur le poste.";
const MODEL: &str = "qwen3.5-2b-q4_k_m.gguf";
const RUNTIME: &str = include_str!("../../../../../../build-tools/relais/runtime.sha256");
const NOTICE: &[(&str, &str)] = &[
    (
        "WebView2Loader.dll",
        "86545B66CDB0603BC26B626FB9AD610CB6E71F28D468F5EA66DF23B03DDA96D5",
    ),
    (
        "NOTICE.txt",
        "4BF8F9ED0C451441D93ACB304E5BA07471640E32BC9E1E396BEE0A3CFDC8E543",
    ),
    (
        "Relais/licenses/llama.cpp-MIT.txt",
        "94F29BBED6A22C35B992C5C6EBF0E7C92F13B836B90F36F461C9CF2F0F1D010D",
    ),
    (
        "Relais/licenses/Qwen3.5-2B-Apache-2.0.txt",
        "BBEDC3FDA3305820B977265F01B8619D87570A6739DE3A5582C3464840F1E57A",
    ),
    (
        "Relais/licenses/SOURCES.txt",
        "9C1B5225DA86B92B5BEEDD4DD4E52794F15782CC685A1F9BCA1D7F8BB81118B3",
    ),
];

fn simple(args: &Value) -> Local<()> {
    let keys = args.as_object().ok_or(PRIVATE)?;
    if keys.is_empty() || (keys.len() == 1 && args["configured"] == false) {
        Ok(())
    } else {
        Err(PRIVATE)
    }
}

fn digest(mut f: File, progress: &Progress) -> Local<String> {
    let mut sha = Sha256::new();
    let mut buf = vec![0u8; 256 * 1024];
    loop {
        progress.check()?;
        let n = f.read(&mut buf).map_err(|_| team::IO)?;
        if n == 0 {
            break;
        }
        sha.update(&buf[..n]);
    }
    Ok(format!("{:x}", sha.finalize()))
}
struct Entry {
    file: File,
    part: Part,
}
fn gather(app: &Path, progress: &Progress) -> Local<Vec<Entry>> {
    let mut entries = Vec::new();
    let mut append = |name: &str, hash: &str, expected: Option<u64>| -> Local<()> {
        progress.check()?;
        let file = store::input(&app.join(name))?;
        let bytes = file.metadata().map_err(|_| team::IO)?.len();
        if bytes == 0 || expected.is_some_and(|size| size != bytes) {
            return Err(INVALID);
        }
        let part = Part {
            name: name.into(),
            sha256: hash.to_lowercase(),
            bytes,
            download_url: String::new(),
        };
        entries.push(Entry { file, part });
        Ok(())
    };
    let exe = "pilot-portal.exe";
    let hash = digest(store::input(&app.join(exe))?, progress)?;
    append(exe, &hash, None)?;
    for &(path, sha) in NOTICE {
        append(path, sha, None)?;
    }
    for line in RUNTIME.lines() {
        let (sha, name) = line.split_once("  ").ok_or(INVALID)?;
        if name.starts_with("bin/") && !name.starts_with("bin/llama-server") {
            append(&format!("Relais/{name}"), sha, None)?;
        }
    }
    let part = CATALOGUE
        .iter()
        .flat_map(|m| &m.files)
        .find(|p| p.name == MODEL)
        .ok_or(UNKNOWN)?;
    append(
        &format!("Relais/models/{MODEL}"),
        &part.sha256,
        Some(part.bytes),
    )?;
    Ok(entries)
}

struct Stage {
    path: PathBuf,
    name: String,
    bytes: u64,
    files: Vec<PathBuf>,
    directories: Vec<PathBuf>,
    locks: Vec<File>,
    parent: Vec<File>,
    published: bool,
}
impl Drop for Stage {
    fn drop(&mut self) {
        self.locks.clear();
        if !self.published {
            for p in &self.files {
                let _ = fs::remove_file(p);
            }
            for p in self.directories.iter().rev() {
                let _ = fs::remove_dir(p);
            }
            let _ = fs::remove_dir(&self.path);
        }
        self.parent.clear();
    }
}
impl Stage {
    fn create(parent: &Path, entries: Vec<Entry>, progress: &Progress) -> Local<Self> {
        let guards = pin(parent)?;
        let bytes = entries
            .iter()
            .try_fold(0u64, |sum, e| sum.checked_add(e.part.bytes).ok_or(INVALID))?;
        if capacity(parent)? < bytes.saturating_add(64 * 1024 * 1024) {
            return Err("Espace disque insuffisant pour la copie.");
        }
        let name = format!(
            "MasterPack-GLPI-{}-{}",
            team::stamp()
                .chars()
                .filter(char::is_ascii_digit)
                .take(14)
                .collect::<String>(),
            &team::guid()?[..6]
        );
        let path = parent.join(format!("{name}.part"));
        fs::create_dir(&path).map_err(|_| team::IO)?;
        let mut output = Self {
            path,
            name,
            bytes,
            files: vec![],
            directories: vec![],
            locks: vec![],
            parent: guards,
            published: false,
        };
        output.locks.extend(pin(&output.path)?);
        let mut sums = String::new();
        for dir in ["Relais", "Relais/bin", "Relais/licenses", "Relais/models"] {
            let full = output.path.join(dir);
            fs::create_dir(&full).map_err(|_| team::IO)?;
            output.directories.push(full.clone());
            output.locks.extend(pin(&full)?);
        }
        for Entry { file, part } in entries {
            progress.check()?;
            let path = output.path.join(&part.name);
            let mut dest = store::fresh(&path)?;
            output.files.push(path.clone());
            store::write_part(file, &mut dest, &part, progress)?;
            dest.sync_all().map_err(|_| team::IO)?;
            drop(dest);
            let locked = store::input(&path)?;
            if digest(locked.try_clone().map_err(|_| team::IO)?, progress)? != part.sha256 {
                return Err(INVALID);
            }
            output.locks.push(locked);
            sums.push_str(&format!("{}  {}\n", part.sha256, part.name));
        }
        let manifest = output.path.join("SHA256SUMS.txt");
        let mut file = store::fresh(&manifest)?;
        output.files.push(manifest.clone());
        std::io::Write::write_all(&mut file, sums.as_bytes()).map_err(|_| team::IO)?;
        file.sync_all().map_err(|_| team::IO)?;
        drop(file);
        output.bytes += sums.len() as u64;
        let locked = store::input(&manifest)?;
        if digest(locked.try_clone().map_err(|_| team::IO)?, progress)?
            != format!("{:x}", Sha256::digest(sums))
        {
            return Err(INVALID);
        }
        output.locks.push(locked);
        Ok(output)
    }
    fn finish(mut self, progress: &Progress) -> Local<Value> {
        progress.check()?;
        let mut expected: BTreeSet<_> = self
            .files
            .iter()
            .chain(&self.directories)
            .cloned()
            .collect();
        for dir in std::iter::once(&self.path).chain(&self.directories) {
            for entry in fs::read_dir(dir).map_err(|_| team::IO)? {
                if !expected.remove(&entry.map_err(|_| team::IO)?.path()) {
                    return Err(INVALID);
                }
            }
        }
        if !expected.is_empty() {
            return Err(INVALID);
        }
        let dest = self.path.with_file_name(&self.name);
        self.locks.clear();
        progress.check()?;
        // MoveFileW never replaces an existing destination.
        let from = wide(self.path.to_str().ok_or(INVALID)?);
        let to = wide(dest.to_str().ok_or(INVALID)?);
        // SAFETY: NUL terminated paths stay alive across this synchronous call.
        if unsafe { windows_sys::Win32::Storage::FileSystem::MoveFileW(from.as_ptr(), to.as_ptr()) }
            == 0
        {
            return Err(team::IO);
        }
        self.published = true;
        Ok(
            json!({"cancelled":false,"name":self.name,"modelCount":1,"bytes":self.bytes,"titleCount":0,"cacheCount":0,"passageCount":0}),
        )
    }
}

pub(super) struct Job {
    pub(super) id: String,
    owner: Owner,
    pub(super) progress: Arc<Progress>,
    last: u64,
    task: Option<JoinHandle<Local<Stage>>>,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.progress.cancel()
    }
}
impl Manager {
    pub(super) fn begin_master(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        args: &Value,
        owner: Owner,
    ) -> Local<Value> {
        simple(args)?;
        let app = std::env::current_exe().map_err(|_| INVALID)?;
        if app.file_name() != Some(std::ffi::OsStr::new("pilot-portal.exe")) {
            return Err(INVALID);
        }
        let source = app.parent().ok_or(INVALID)?.to_owned();
        let mut selected = None;
        if !web.confirming(id,||{
            if !win.confirm("Copier ce client et le seul modèle livré Qwen 3.5 2B sur un disque local ?\nAucun compte, autre modèle, réglage, ticket ou historique ne sera repris."){return false}
            selected=Some(folders::pick(win,false,35));true
        }){return Ok(json!({"cancelled":true}))}
        if !owner.valid() || web.local_source().is_none() {
            return Err(CHANGED);
        }
        let dest = match selected.ok_or(CANCELLED)? {
            Ok(folder) => folder,
            Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
            Err(e) => return Err(e),
        };
        let progress = Arc::new(Progress::default());
        let job = progress.clone();
        let task = std::thread::Builder::new()
            .spawn(move || {
                let entries = gather(&source, &job)?;
                Stage::create(&dest, entries, &job)
            })
            .map_err(|_| team::IO)?;
        self.master = Some(Job {
            id: id.to_owned(),
            owner,
            progress,
            last: 0,
            task: Some(task),
        });
        Ok(json!({"started":true}))
    }
    pub(super) fn tick_master(&mut self, web: &Original, owner: Owner, free: bool) -> Result<()> {
        let Some(m) = self.master.as_mut() else {
            return Ok(());
        };
        let same = owner == m.owner && owner.valid() && web.local_source().is_some();
        if !same || !free {
            m.progress.cancel()
        }
        if !m.task.as_ref().is_some_and(|t| t.is_finished()) {
            let n = m.progress.count();
            if n != m.last && same {
                m.last = n;
                event(web, "relais.agent.transfer.progress", json!({"bytes":n}))?
            }
            return Ok(());
        }
        let mut m = self.master.take().unwrap();
        let outcome = m
            .task
            .take()
            .unwrap()
            .join()
            .unwrap_or(Err(team::IO))
            .and_then(|stage| stage.finish(&m.progress));
        if same {
            reply(web, &m.id, outcome)?
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn master_scope_cancel_incomplete_unexpected_and_complete() {
        assert!(simple(&json!({})).is_ok());
        for v in [
            json!({"configured":true}),
            json!({"includeCache":true}),
            json!({"modelIds":[]}),
            json!({"configured":false,"includePortal":true}),
        ] {
            assert!(simple(&v).is_err())
        }
        let root = std::env::temp_dir().join(team::guid().unwrap());
        team::make_local(&root).unwrap();
        fs::write(root.join("test"), b"fiction").unwrap();
        fs::write(root.join("tickets"), b"private").unwrap();
        let entries = || {
            vec![Entry {
                file: store::input(&root.join("test")).unwrap(),
                part: Part {
                    name: "NOTICE.txt".into(),
                    bytes: 7,
                    sha256: format!("{:x}", Sha256::digest(b"fiction")),
                    download_url: String::new(),
                },
            }]
        };
        let progress = Progress::default();
        let mut bad = entries();
        bad[0].part.sha256.clear();
        assert!(Stage::create(&root, bad, &progress).is_err());
        let stage = Stage::create(&root, entries(), &progress).unwrap();
        let part = stage.path.clone();
        progress.cancel();
        assert_eq!(stage.finish(&progress), Err(CANCELLED));
        assert!(!part.exists());
        let progress = Progress::default();
        let stage = Stage::create(&root, entries(), &progress).unwrap();
        let other = stage.path.join("intrus");
        fs::write(&other, "unexpected").unwrap();
        assert_eq!(stage.finish(&progress), Err(INVALID));
        assert!(other.is_file());
        let stage = Stage::create(&root, entries(), &progress).unwrap();
        let dest = stage.path.with_file_name(&stage.name);
        let done = stage.finish(&progress).unwrap();
        assert_eq!(done["titleCount"], 0);
        assert!(dest.join("NOTICE.txt").exists());
        assert!(!dest.join("tickets").exists());
        assert!(dest.join("SHA256SUMS.txt").exists());
        fs::remove_dir_all(root).unwrap()
    }
    #[test]
    fn master_offline_fixture_when_available() {
        let Some(app) = std::env::var_os("GLPI_TEST_MASTER_APP") else {
            return;
        };
        let progress = Progress::default();
        let entries = gather(Path::new(&app), &progress).unwrap();
        assert_eq!(entries.len(), 31);
        let root = std::env::temp_dir().join(team::guid().unwrap());
        team::make_local(&root).unwrap();
        let stage = Stage::create(&root, entries, &progress).unwrap();
        let dest = stage.path.with_file_name(&stage.name);
        let result = stage.finish(&progress).unwrap();
        assert_eq!(result["modelCount"], 1);
        assert!(result["bytes"].as_u64().unwrap() > 1_280_000_000);
        assert_eq!(gather(&dest, &progress).unwrap().len(), 31);
        println!(
            "MASTER OK 31 verified files, {} bytes, 0 tickets, 0 settings",
            result["bytes"]
        );
        fs::remove_dir_all(root).unwrap()
    }
}
