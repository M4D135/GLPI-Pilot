//! CUDA is opt-in. The private root is separate from the C# installation.
//! Neither the bridge nor the network supplies a filename or a digest.
use super::*;
use crate::transfer::pin;
use std::{
    fs::{self, File},
    io::{self, Read, Write},
    os::windows::process::CommandExt,
    process::{Command, Stdio},
    time::{Duration, Instant},
};
const NAME: &str = "cuda-b13077";
const CURRENT: &str = "installation";
const DEVICE: &str = "CUDA0";
const READY: &str = "Fichiers CUDA vérifiés. Activez le moteur pour l’essayer.";
const CPU: &str = "Processeur sélectionné.";
const DRIVER: &str = "CUDA0 indisponible. Vérifiez le pilote NVIDIA et le runtime Visual C++ x64.";
const BAD: &str = "Composant CUDA incomplet ou modifié.";
const OWNED: &str = "pilot-generation";
#[derive(Deserialize)]
struct Release {
    #[serde(flatten)]
    archive: Part,
    entries: Vec<Member>,
}
#[derive(Deserialize)]
struct Member {
    name: String,
    bytes: u64,
    sha256: String,
}
impl Member {
    fn part(&self) -> Part {
        Part {
            name: self.name.clone(),
            bytes: self.bytes,
            sha256: self.sha256.clone(),
            download_url: String::new(),
        }
    }
}
static RELEASE: LazyLock<[Release; 2]> =
    LazyLock::new(|| serde_json::from_str(include_str!("cuda.json")).expect("catalogue CUDA"));
pub(super) fn allowed(url: &str) -> bool {
    RELEASE.iter().any(|r| r.archive.download_url == url)
}
fn private(base: &Path) -> PathBuf {
    base.join("Relais").join(NAME)
}
fn included(app: &Path) -> PathBuf {
    app.join("wad/offline").join(NAME)
}
fn pointer(root: &Path) -> Option<String> {
    let id = String::from_utf8(team::read(&root.join(CURRENT), 32).ok()?).ok()?;
    team::identifier(&id).then_some(id)
}
fn bundled(app: &Path) -> bool {
    team::directory(&included(app).join("bin")).is_ok()
}
fn selected(root: &Path, app: &Path) -> Local<PathBuf> {
    if bundled(app) {
        return Ok(included(app));
    }
    Ok(root.join(pointer(root).ok_or(BAD)?))
}
fn enabled(root: &Path) -> bool {
    team::directory(root).is_ok() && team::read(&root.join(DEVICE), 5).as_deref() == Ok(b"CUDA0")
}
fn status(root: &Path, app: &Path, downloading: bool, message: &str) -> Value {
    let installed = selected(root, app).is_ok_and(|p| team::directory(&p.join("bin")).is_ok());
    let removable = team::directory(root).is_ok()
        && fs::read_dir(root).is_ok_and(|mut it| {
            it.any(|v| v.is_ok_and(|f| !f.file_name().to_string_lossy().ends_with(".lock")))
        });
    json!({"available":cfg!(target_arch="x86_64"),"installed":installed,"bundled":bundled(app),"enabled":enabled(root),"removable":removable,
        "downloading":downloading,"message":message,"last":if enabled(root){"La sélection ne confirme pas une exécution GPU."}else{CPU}})
}
fn lock(root: &Path) -> Local<Vec<File>> {
    team::make_local(root)?;
    let mut handles = pin(root)?;
    handles.push(team::exclusive(&root.join("cuda.lock"))?);
    Ok(handles)
}
fn audit(
    dir: &Path,
    parts: &[Release],
    progress: &Progress,
    stop: &dyn Fn() -> bool,
) -> Local<Vec<File>> {
    let bin = dir.join("bin");
    let mut files = pin(&bin)?;
    let mut names = fs::read_dir(&bin)
        .map_err(|_| BAD)?
        .map(|e| e.map(|f| f.file_name()))
        .collect::<io::Result<std::collections::BTreeSet<_>>>()
        .map_err(|_| BAD)?;
    for item in parts.iter().flat_map(|r| &r.entries) {
        if stop() {
            return Err(CANCELLED);
        }
        if !names.remove(std::ffi::OsStr::new(&item.name)) {
            return Err(BAD);
        }
        let file = store::input(&bin.join(&item.name))?;
        if file.metadata().map_err(|_| BAD)?.len() != item.bytes {
            return Err(BAD);
        }
        store::write_part(&file, io::sink(), &item.part(), progress)?;
        files.push(file)
    }
    if !names.is_empty() {
        return Err(BAD);
    }
    Ok(files)
}
// Remove only named files in a generation carrying our receipt. Unknown siblings survive.
fn discard(dir: &Path, parts: &[Release]) -> Local<()> {
    let id = dir
        .file_name()
        .and_then(|s| s.to_str())
        .filter(|s| team::identifier(s))
        .ok_or(BAD)?;
    let receipt = dir.join(OWNED);
    let hold = pin(dir)?;
    if team::read(&receipt, 32)?.as_slice() != id.as_bytes() {
        return Err(BAD);
    }
    let bin = dir.join("bin");
    if bin.try_exists().map_err(|_| team::IO)? {
        let pin_bin = pin(&bin)?;
        for entry in parts.iter().flat_map(|r| &r.entries) {
            unlink(&bin.join(&entry.name))?
        }
        drop(pin_bin);
        fs::remove_dir(&bin).map_err(|_| team::IO)?;
    }
    for r in parts {
        unlink(&dir.join(&r.archive.name))?
    }
    unlink(&receipt)?;
    drop(hold);
    fs::remove_dir(dir).map_err(|_| team::IO)
}
fn unlink(path: &Path) -> Local<()> {
    if path.try_exists().map_err(|_| team::IO)? {
        drop(store::input(path)?);
        fs::remove_file(path).map_err(|_| team::IO)?
    }
    Ok(())
}
fn clean(root: &Path, keep: Option<&str>, parts: &[Release]) -> Local<()> {
    for f in fs::read_dir(root).map_err(|_| team::IO)? {
        let dir = f.map_err(|_| team::IO)?.path();
        if let Some(id) = dir.file_name().and_then(|s| s.to_str())
            && team::identifier(id)
            && Some(id) != keep
            && team::directory(&dir).is_ok()
            && team::read(&dir.join(OWNED), 32).as_deref() == Ok(id.as_bytes())
        {
            discard(&dir, parts)?
        }
    }
    Ok(())
}
fn remove(root: &Path, parts: &[Release], check: impl FnOnce() -> Local<()>) -> Local<()> {
    let _hold = lock(root)?;
    check()?;
    unlink(&root.join(DEVICE))?;
    unlink(&root.join(CURRENT))?;
    clean(root, None, parts)
}
struct Stage {
    root: PathBuf,
    id: String,
    previous: Option<String>,
    hold: Vec<File>,
    committed: bool,
    parts: &'static [Release],
}
impl Drop for Stage {
    fn drop(&mut self) {
        if !self.committed {
            self.hold.clear();
            let _ = discard(&self.root.join(&self.id), self.parts);
        }
    }
}
impl Stage {
    fn prepare<R: Read>(
        root: &Path,
        parts: &'static [Release],
        progress: &Progress,
        mut open: impl FnMut(&str) -> Local<R>,
    ) -> Local<Self> {
        progress.check()?;
        let hold = lock(root)?;
        let needed = parts
            .iter()
            .map(|r| r.archive.bytes + r.entries.iter().map(|m| m.bytes).sum::<u64>())
            .sum::<u64>();
        if capacity(root)? < needed {
            return Err("Espace disque insuffisant pour le moteur CUDA.");
        }
        let id = team::guid()?;
        let dir = root.join(&id);
        fs::create_dir(&dir).map_err(|_| team::IO)?;
        if let Err(e) = team::write(&dir.join(OWNED), id.as_bytes(), false) {
            let _ = fs::remove_dir(&dir);
            return Err(e);
        }
        let mut stage = Self {
            root: root.to_owned(),
            id,
            hold,
            previous: pointer(root),
            committed: false,
            parts,
        };
        let bin = dir.join("bin");
        fs::create_dir(&bin).map_err(|_| team::IO)?;
        stage.hold.extend(pin(&bin)?);
        for release in parts {
            progress.check()?;
            let a = &release.archive;
            let path = dir.join(&a.name);
            let mut out = store::fresh(&path)?;
            store::write_part(open(&a.download_url)?, &mut out, a, progress)?;
            out.flush().map_err(|_| team::IO)?;
            drop(out);
            let file = store::input(&path)?;
            store::write_part(&file, io::sink(), a, progress)?;
            let mut zip = zip::ZipArchive::new(file).map_err(|_| BAD)?;
            for item in &release.entries {
                progress.check()?;
                let member = zip.by_name(&item.name).map_err(|_| BAD)?;
                if member.name().map_err(|_| BAD)? != item.name
                    || member.size() != item.bytes
                    || !member.is_file()
                    || member.is_symlink()
                {
                    return Err(BAD);
                }
                let mut out = store::fresh(&bin.join(&item.name))?;
                store::write_part(member, &mut out, &item.part(), progress)?;
                out.sync_all().map_err(|_| team::IO)?;
            }
            drop(zip);
            unlink(&path)?;
        }
        stage.hold.extend(audit(&dir, parts, progress, &|| false)?);
        Ok(stage)
    }
    fn finish(mut self, check: impl FnOnce() -> Local<()>) -> Local<&'static str> {
        let path = self.root.join(CURRENT);
        team::write_checked(&path, self.id.as_bytes(), self.previous.is_some(), || {
            check()?;
            if self.previous != pointer(&self.root) {
                return Err(CHANGED);
            }
            Ok(())
        })?;
        self.committed = true;
        Ok(if clean(&self.root, Some(&self.id), self.parts).is_err() {
            "Composant vérifié. Des fichiers de l’ancienne génération restent à retirer."
        } else {
            READY
        })
    }
}

fn compatible(text: &str) -> bool {
    static DEVICE_LINE: LazyLock<regex::Regex> = LazyLock::new(|| {
        regex::Regex::new(r"^ +CUDA0: [^\r\n]+ \([0-9]+ MiB, [0-9]+ MiB free\)$").unwrap()
    });
    text.lines().any(|l| l == "Available devices:") && text.lines().any(|l| DEVICE_LINE.is_match(l))
}
fn probe(bin: &Path, progress: &Progress) -> Local<()> {
    let mut cmd = Command::new(bin.join("llama-completion.exe"));
    crate::process::isolate_cuda(&mut cmd)?;
    let mut child = cmd
        .current_dir(bin)
        .creation_flags(0x08000000)
        .arg("--list-devices")
        .stdin(Stdio::null())
        .stderr(Stdio::null())
        .stdout(Stdio::piped())
        .spawn()
        .map_err(|_| DRIVER)?;
    let pipe = child.stdout.take().ok_or(DRIVER)?;
    let drain = std::thread::spawn(move || {
        let mut bytes = Vec::new();
        pipe.take(32769)
            .read_to_end(&mut bytes)
            .map_err(|_| DRIVER)?;
        if bytes.len() > 32768 {
            return Err(DRIVER);
        }
        String::from_utf8(bytes).map_err(|_| DRIVER)
    });
    let start = Instant::now();
    let result = loop {
        if progress.check().is_err() {
            break Err(CANCELLED);
        }
        if start.elapsed() >= Duration::from_secs(30) {
            break Err("Délai de détection NVIDIA dépassé.");
        }
        match child.try_wait() {
            Ok(Some(s)) if s.success() => break Ok(()),
            Ok(None) => std::thread::sleep(Duration::from_millis(30)),
            _ => break Err(DRIVER),
        }
    };
    if result.is_err() {
        let _ = child.kill();
    }
    let _ = child.wait();
    let output = drain.join().map_err(|_| DRIVER)?;
    result?;
    compatible(&output?).then_some(()).ok_or(DRIVER)
}
struct Activation(Vec<File>);
impl Activation {
    fn prepare(root: &Path, app: &Path, progress: &Progress) -> Local<Self> {
        let mut hold = lock(root)?;
        let dir = selected(root, app)?;
        hold.extend(audit(&dir, &*RELEASE, progress, &|| false)?);
        probe(&dir.join("bin"), progress)?;
        Ok(Self(hold))
    }
    fn finish(self, root: &Path, check: impl FnOnce() -> Local<()>) -> Local<&'static str> {
        team::write_checked(&root.join(DEVICE), DEVICE.as_bytes(), true, check)?;
        drop(self.0);
        Ok("CUDA0 détecté. En attente du premier calcul.")
    }
}
const FIT: [&str; 6] = ["--fit", "on", "--fit-target", "1024", "--flash-attn", "off"];
fn configure(args: &mut Vec<String>) -> Local<()> {
    let pos = args
        .windows(2)
        .position(|w| w == ["-ngl", "0"])
        .ok_or(BAD)?;
    args[pos + 1] = "auto".into();
    args.extend(
        ["--device", DEVICE]
            .into_iter()
            .chain(FIT)
            .map(String::from),
    );
    Ok(())
}
pub(crate) fn requested() -> bool {
    crate::ui::model_base().is_ok_and(|base| enabled(&private(&base)))
}
fn runtime(stop: &dyn Fn() -> bool) -> Local<(PathBuf, Vec<File>)> {
    let root = private(&crate::ui::model_base()?);
    if !cfg!(target_arch = "x86_64") || !enabled(&root) {
        return Err(CPU);
    }
    let mut hold = lock(&root)?;
    if !enabled(&root) {
        return Err(CPU);
    }
    let dir = selected(&root, &pack::root()?)?;
    hold.extend(audit(&dir, &*RELEASE, &Progress::default(), stop)?);
    Ok((dir.join("bin/llama-completion.exe"), hold))
}
pub(crate) fn generate<S>(
    started: &AtomicBool,
    cancelled: impl Fn() -> bool,
    prepare: impl Fn(&str, &dyn Fn() -> bool) -> Local<glpi_pilot::models::local::Prepared<S>>,
) -> Local<(String, String, glpi_pilot::models::engine::Measurement, S)> {
    if let Ok((exe, _lease)) = runtime(&cancelled) {
        let answer = crate::process::generate(started, &cancelled, |name, check| {
            let mut r = prepare(name, check)?;
            configure(&mut r.args)?;
            r.executable = exe;
            Ok(r)
        });
        if answer.is_ok() || cancelled() {
            return answer;
        }
    }
    crate::process::generate(started, cancelled, prepare)
}
enum Prepared {
    Install(Stage),
    Enable(Activation),
}
pub(super) struct Job {
    owner: Owner,
    progress: Arc<Progress>,
    worker: Option<JoinHandle<Local<Prepared>>>,
}
impl Job {
    pub(super) fn stop(&self) {
        self.progress.cancel()
    }
}
impl Drop for Job {
    fn drop(&mut self) {
        self.stop();
    }
}
impl Manager {
    fn cancel_cuda(&self) {
        if let Some(j) = &self.cuda {
            j.stop()
        }
    }
}
impl Host {
    fn cuda_state(&self) -> Local<Value> {
        Ok(status(
            &private(&crate::ui::model_base()?),
            &pack::root()?,
            self.catalogue.cuda.is_some(),
            self.catalogue.cuda_message,
        ))
    }
    pub(in crate::ui::original) fn cuda_action(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
        let owner = self.owner();
        let guard = || {
            if owner.valid() && web.local_source().is_some() {
                Ok(())
            } else {
                Err(PROFILE)
            }
        };
        if self.check || self.demo.is_some() || !cfg!(target_arch = "x86_64") {
            return Err(PROFILE);
        }
        guard()?;
        if op == "relais.cuda.status" {
            return self.cuda_state();
        }
        if op == "relais.cuda.cancel" {
            self.catalogue.cancel_cuda();
            return self.cuda_state();
        }
        if self.catalogue.busy() || self.component.busy() || !self.models_free() {
            return Err(BUSY);
        }
        let root = private(&crate::ui::model_base()?);
        let app = pack::root()?;
        let install = op == "relais.cuda.install";
        if bundled(&app) && (install || op == "relais.cuda.remove") {
            return Err("Le moteur inclus reste dans le paquet.");
        }
        let question = match op {
            "relais.cuda.install" => {
                "Télécharger les deux archives officielles CUDA de llama.cpp (662 Mo) depuis GitHub et vérifier leur contenu ? Licence NVIDIA applicable."
            }
            "relais.cuda.remove" => {
                "Retirer le composant NVIDIA du client Rust et revenir au processeur ?"
            }
            "relais.cuda.enable" if args["on"] == true => {
                "Vérifier le moteur NVIDIA et essayer CUDA0 sur ce poste ?"
            }
            "relais.cuda.enable" if args["on"] == false => {
                "Utiliser le processeur pour les prochaines réponses ?"
            }
            _ => return Err(INVALID),
        };
        if !web.confirming(id, || win.confirm(question)) {
            return self.cuda_state();
        }
        guard()?;
        if self.owner() != owner || !self.models_free() {
            return Err(CHANGED);
        }
        if op == "relais.cuda.remove" {
            remove(&root, &*RELEASE, guard)?;
            self.catalogue.cuda_message = "Composant privé retiré.";
        } else if !install && args["on"] == false {
            let _hold = lock(&root)?;
            guard()?;
            unlink(&root.join(DEVICE))?;
            self.catalogue.cuda_message = "";
        } else {
            let progress = Arc::<Progress>::default();
            let p = progress.clone();
            let worker = std::thread::Builder::new()
                .spawn(move || {
                    if install {
                        Stage::prepare(&root, &*RELEASE, &p, |url| download::open(url, &p))
                            .map(Prepared::Install)
                    } else {
                        Activation::prepare(&root, &app, &p).map(Prepared::Enable)
                    }
                })
                .map_err(|_| team::IO)?;
            self.catalogue.cuda_message = if install {
                ""
            } else {
                "Détection de CUDA0…"
            };
            self.catalogue.cuda = Some(Job {
                owner,
                progress,
                worker: Some(worker),
            });
        }
        self.cuda_state()
    }
    pub(super) fn cuda_tick(&mut self, web: &Original) -> Result<()> {
        let Some(job) = self.catalogue.cuda.as_ref() else {
            return Ok(());
        };
        let valid = self.owner() == job.owner
            && job.owner.valid()
            && web.local_source().is_some()
            && self.models_free()
            && !self.check
            && self.demo.is_none();
        if !valid {
            job.stop()
        }
        if !job.worker.as_ref().is_some_and(|j| j.is_finished()) {
            return Ok(());
        }
        let mut job = self.catalogue.cuda.take().unwrap();
        let prepared = job.worker.take().unwrap().join().unwrap_or(Err(BAD));
        if !valid {
            self.catalogue.cuda_message = "";
            return Ok(());
        }
        let check = || {
            job.progress.check()?;
            if !job.owner.valid() || web.local_source().is_none() {
                return Err(CHANGED);
            }
            Ok(())
        };
        self.catalogue.cuda_message = prepared
            .and_then(|action| match action {
                Prepared::Install(s) => s.finish(check),
                Prepared::Enable(a) => a.finish(&private(&crate::ui::model_base()?), check),
            })
            .unwrap_or_else(|e| e);
        if let Ok(state) = self.cuda_state() {
            event(web, "relais.cuda.changed", state)?
        }
        Ok(())
    }
}
#[cfg(test)]
mod tests;
