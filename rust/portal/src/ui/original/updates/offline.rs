//! Separate, offline component store. The native browser never starts or
//! searches this directory. Installation cannot select a browser or driver.
use super::*;
use crate::transfer::pin;
use std::{fs, io::Write, path::PathBuf};
const BAD: &str = "Composant incomplet ou empreinte incorrecte. Aucune installation.";
const EXISTS: &str = "Ce dossier de composant existe déjà. Aucun remplacement automatique.";
const MANIFEST: &str = "component.json";
const SUMS: &str = "SHA256SUMS.txt";

fn marker(dir: &Path, id: &str) -> bool {
    match id {
        "webview2-fixed" => pack::regular(dir, "runtime/webview2/msedgewebview2.exe"),
        "playwright-driver" => {
            pack::regular(dir, ".playwright/node/win32_x64/node.exe")
                && pack::regular(dir, ".playwright/package/cli.js")
        }
        "firefox" => pack::firefox(dir),
        _ => false,
    }
}
pub(in super::super) fn list(dir: &Path, base: Option<&Path>) -> Value {
    let mut result = pack::components(dir);
    if let Some(base) = base {
        let root = base.join("Components");
        result["folder"] = json!(root);
        for row in result["known"].as_array_mut().unwrap() {
            let id = row["id"].as_str().unwrap();
            let folder = root.join(id);
            if !marker(&folder, id) {
                continue;
            }
            let Ok(bytes) = team::read(&folder.join(MANIFEST), 4096) else {
                continue;
            };
            let Ok(data) = serde_json::from_slice::<Value>(&bytes) else {
                continue;
            };
            if data["id"] != id
                || !data["sha256"].as_str().is_some_and(|s| hex(s, 64))
                || !data["version"].is_string()
            {
                continue;
            }
            row["installed"] = json!(true);
            row["available"] = json!(true);
            row["optional"] = json!(false);
            row["status"] = json!("Installé séparément");
            row["component"] = data;
        }
    }
    result
}
fn valid_name(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 1024
        && !s.contains(['\\', ':', '*', '?', '"', '<', '>', '|'])
        && !s.chars().any(char::is_control)
        && s.split('/')
            .all(|c| !c.is_empty() && !c.ends_with(['.', ' ']) && c.len() <= 255)
}
fn safe(name: &str) -> bool {
    valid_name(name)
        && name.split('/').all(|part| {
            let first = part
                .split('.')
                .next()
                .unwrap_or("")
                .trim_end()
                .to_ascii_uppercase();
            !matches!(
                first.as_str(),
                "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
            ) && !first
                .strip_prefix("COM")
                .or_else(|| first.strip_prefix("LPT"))
                .is_some_and(|end| end.chars().count() == 1 && end.chars().all(|c| c.is_numeric()))
        })
}
struct Pending {
    path: PathBuf,
    files: Vec<PathBuf>,
    dirs: Vec<PathBuf>,
    done: bool,
}
impl Drop for Pending {
    fn drop(&mut self) {
        if self.done {
            return;
        }
        for path in self.files.iter().rev() {
            if path.parent().is_some_and(|p| team::directory(p).is_ok()) {
                let _ = fs::remove_file(path);
            }
        }
        for path in self.dirs.iter().rev() {
            if team::directory(path).is_ok() {
                let _ = fs::remove_dir(path);
            }
        }
        let _ = fs::remove_dir(&self.path);
    }
}
impl Pending {
    fn new(root: &Path) -> Local<Self> {
        let path = root.join(format!(".stage-{}", team::guid()?));
        fs::create_dir(&path).map_err(|_| team::IO)?;
        Ok(Self {
            path,
            files: vec![],
            dirs: vec![],
            done: false,
        })
    }
    fn create(&mut self, name: &str) -> Local<File> {
        if !safe(name) {
            return Err(BAD);
        }
        let mut dir = self.path.clone();
        let mut parts = name.split('/').peekable();
        while let Some(part) = parts.next() {
            if parts.peek().is_none() {
                break;
            }
            dir.push(part);
            if !dir.try_exists().map_err(|_| BAD)? {
                fs::create_dir(&dir).map_err(|_| team::IO)?;
                self.dirs.push(dir.clone());
            }
            team::directory(&dir)?;
        }
        let path = self.path.join(name);
        let file = File::options()
            .write(true)
            .create_new(true)
            .share_mode(0)
            .open(&path)
            .map_err(|_| BAD)?;
        self.files.push(path);
        Ok(file)
    }
}
pub(in super::super) struct Component {
    selected: Selection,
    hash: String,
}
impl Component {
    pub(in super::super) fn pick(
        args: &Value,
        epoch: i64,
        confirm: impl FnOnce(&str) -> bool,
    ) -> Local<Self> {
        let hash = args["sha256"]
            .as_str()
            .ok_or(BAD)?
            .trim()
            .to_ascii_uppercase();
        if !hex(&hash, 64) {
            return Err(BAD);
        }
        let raw = args["archive"].as_str().ok_or(BAD)?;
        let path = {
            let path = Path::new(raw);
            folders::checked(path.parent().and_then(Path::to_str).ok_or(BAD)?, false)?;
            if raw.chars().any(|c| {
                c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')
            }) {
                return Err(BAD);
            }
            path.to_owned()
        };
        let selected = select(&path, "", epoch)?;
        if !confirm(&format!(
            "Installer ce composant dans le dossier privé du poste ?\n{}\nSHA-256 • {hash}\nVérifiez l’empreinte auprès de l’administrateur. Aucun lancement automatique.",
            path.display()
        )) {
            return Err("Installation annulée.");
        }
        Ok(Self { selected, hash })
    }
    pub(in super::super) fn install(
        self,
        base: &Path,
        check: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        let Self { selected, hash } = self;
        let mut input = selected.file;
        if !digest(&mut input, selected.size, &check, None)?
            .0
            .eq_ignore_ascii_case(&hash)
        {
            return Err(BAD);
        }
        crate::library::bootstrap::bounded_directory(&mut input, 3, 20000)?;
        let mut zip = zip::ZipArchive::new(input).map_err(|_| BAD)?;
        let mut raw = |name: &str, max: usize| -> Local<Vec<u8>> {
            let e = zip.by_name(name).map_err(|_| BAD)?;
            let n = e.size();
            Ok(digest(e, n, &check, Some(max))?.1)
        };
        let manifest = raw(MANIFEST, 8192)?;
        let sums = raw(SUMS, 4 * 1024 * 1024)?;
        let info: Value = serde_json::from_slice(&manifest).map_err(|_| BAD)?;
        let id = info["id"].as_str().ok_or(BAD)?;
        if !matches!(id, "webview2-fixed" | "firefox" | "playwright-driver") {
            return Err(BAD);
        }
        let version = info["version"]
            .as_str()
            .filter(|v| !v.is_empty() && v.len() <= 128 && !v.chars().any(char::is_control))
            .ok_or(BAD)?;
        let bytes = info["bytes"].as_u64().ok_or(BAD)?;
        let mut expected = BTreeMap::new();
        for line in std::str::from_utf8(&sums)
            .map_err(|_| BAD)?
            .trim_start_matches('\u{feff}')
            .lines()
            .filter(|s| !s.trim().is_empty())
        {
            let (sha, name) = line.split_once("  ").ok_or(BAD)?;
            let name = name.trim().replace('\\', "/");
            if !hex(sha, 64)
                || !safe(&name)
                || name == SUMS
                || expected.insert(name, sha.to_ascii_lowercase()).is_some()
            {
                return Err(BAD);
            }
        }
        if let Some(sha) = expected.remove(MANIFEST)
            && sha != format!("{:x}", Sha256::digest(&manifest))
        {
            return Err(BAD);
        }
        if expected.is_empty() {
            return Err(BAD);
        }
        let root = base.join("Components");
        check()?;
        team::make_local(&root)?;
        let _guard = pin(&root)?;
        let dest = root.join(id);
        if dest.try_exists().map_err(|_| BAD)? {
            return Err(EXISTS);
        }
        let mut pending = Pending::new(&root)?;
        let lock = pin(&pending.path)?;
        let mut seen = BTreeSet::new();
        let mut total = 0u64;
        for i in 0..zip.len() {
            check()?;
            let mut item = zip.by_index(i).map_err(|_| BAD)?;
            let path = item.name().map_err(|_| BAD)?;
            let name = path.strip_suffix('/').unwrap_or(&path).to_owned();
            if !safe(&name) || !seen.insert(name.to_lowercase()) || item.is_symlink() {
                return Err(BAD);
            }
            if item.is_dir() {
                continue;
            }
            if !item.is_file() {
                return Err(BAD);
            }
            if name == MANIFEST || name == SUMS {
                continue;
            }
            let sha = expected.remove(&name).ok_or(BAD)?;
            let size = item.size();
            total = total.checked_add(size).ok_or(BAD)?;
            if size > 1024 * 1024 * 1024
                || total > LIMIT
                || size > 1024 * 1024 && size / item.compressed_size().max(1) > 250
            {
                return Err(BAD);
            }
            let mut file = pending.create(&name)?;
            let mut left = size;
            let mut buf = vec![0; 128 * 1024];
            let mut digest = Sha256::new();
            loop {
                check()?;
                let n = item.read(&mut buf).map_err(|_| BAD)?;
                if n == 0 {
                    break;
                }
                left = left.checked_sub(n as u64).ok_or(BAD)?;
                digest.update(&buf[..n]);
                file.write_all(&buf[..n]).map_err(|_| team::IO)?;
            }
            if left != 0 || format!("{:x}", digest.finalize()) != sha {
                return Err(BAD);
            }
            file.sync_all().map_err(|_| team::IO)?;
        }
        if !expected.is_empty() || !marker(&pending.path, id) {
            return Err(BAD);
        }
        let receipt = json!({"id":id,"version":version,"sha256":hash,"bytes":bytes,"installedAt":team::stamp()});
        for (name, data) in [
            (SUMS, sums),
            (MANIFEST, serde_json::to_vec(&receipt).map_err(|_| BAD)?),
        ] {
            let mut f = pending.create(name)?;
            f.write_all(&data)
                .and_then(|_| f.sync_all())
                .map_err(|_| team::IO)?;
        }
        check()?;
        drop(lock);
        let a = wide(pending.path.to_str().ok_or(BAD)?);
        let b = wide(dest.to_str().ok_or(BAD)?);
        // SAFETY: local NUL-terminated paths. No replacement flag exists for MoveFileW.
        if unsafe { windows_sys::Win32::Storage::FileSystem::MoveFileW(a.as_ptr(), b.as_ptr()) }
            == 0
        {
            return Err(EXISTS);
        }
        pending.done = true;
        Ok(
            json!({"installed":receipt,"message":"Composant installé séparément. Le client conserve son navigateur Windows actuel."}),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use base64::{Engine as _, engine::general_purpose::STANDARD};
    #[test]
    fn offline_packages_with_631_payloads() {
        let fixtures: Value =
            serde_json::from_str(include_str!("../../../../../parity/offline-component.json"))
                .unwrap();
        let base = std::env::temp_dir().join(team::guid().unwrap());
        team::make_local(&base).unwrap();
        for row in fixtures.as_array().unwrap() {
            let id = row["id"].as_str().unwrap();
            let zip = base.join(format!("{id}.zip"));
            let data = STANDARD.decode(row["archive"].as_str().unwrap()).unwrap();
            fs::write(&zip, &data).unwrap();
            let pick = |sha: &Value, allow| {
                Component::pick(&json!({"archive":zip,"sha256":sha}), 4, |_| allow)
            };
            let hash = &row["hash"];
            assert_eq!(json!(pick(&json!(""), true).is_err()), row["absent"]);
            assert!(pick(hash, false).is_err());
            assert_eq!(
                json!(
                    pick(&json!("f".repeat(64)), true)
                        .unwrap()
                        .install(&base, || Ok(()))
                        .is_err()
                ),
                row["wrong"]
            );
            let n = std::cell::Cell::new(0);
            let stop = || {
                n.set(n.get() + 1);
                if n.get() >= 10 { Err("stop") } else { Ok(()) }
            };
            assert_eq!(pick(hash, true).unwrap().install(&base, stop), Err("stop"));
            assert!(!base.join("Components").join(id).exists());
            assert!(fs::read_dir(base.join("Components")).unwrap().all(|e| {
                !e.unwrap()
                    .file_name()
                    .to_string_lossy()
                    .starts_with(".stage-")
            }));
            let result = pick(hash, true).unwrap().install(&base, || Ok(())).unwrap();
            let registry = list(&base, Some(&base));
            let registered = registry["known"]
                .as_array()
                .unwrap()
                .iter()
                .find(|r| r["id"] == id)
                .unwrap();
            assert_eq!(registered["component"], result["installed"]);
            for key in ["id", "bytes", "version"] {
                assert_eq!(row[key], result["installed"][key])
            }
            for key in ["status", "available", "optional", "installed"] {
                assert_eq!(row[key], registered[key])
            }
            assert_eq!(
                pick(hash, true).unwrap().install(&base, || Ok(())),
                Err(EXISTS)
            );
        }
        for path in [
            "../bad",
            "bad:x",
            "C:/temp/file",
            "dir/CON.txt",
            "nul",
            "COM1",
            "a/b.",
            "a//b",
            "a\\b",
            "LPT²",
        ] {
            assert!(!safe(path), "{path}")
        }
        fs::remove_dir_all(base).unwrap()
    }
}
