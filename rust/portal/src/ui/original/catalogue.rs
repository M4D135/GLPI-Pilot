//! Model catalogue and transfers for the embedded original interface.
//! Only private, receipted installs may be withdrawn. Never edit the bundle.
use super::*;
use crate::workspace::{
    self,
    model::{self, Choice},
};
use glpi_pilot::models::{self, local::CANCELLED, weights::Installation};
use serde::Deserialize;
use std::{
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, AtomicU64, Ordering},
    },
    thread::JoinHandle,
};
pub(crate) mod bge;
pub(crate) mod cuda;
mod description;
pub(super) mod download;
mod master;
mod store;

pub(super) const OPS: &[&str] = &[
    "relais.ranking.check",
    "relais.install.plan",
    "relais.agent.browser",
    "relais.agent.adopt",
    "relais.agent.select",
    "relais.agent.import",
    "relais.agent.master",
    "relais.agent.transfer.cancel",
    "relais.agent.install",
    "relais.agent.install.cancel",
    "relais.agent.install.status",
    "relais.model.removal.plan",
    "relais.model.remove",
    "relais.agent.remove",
];
const UNKNOWN: &str = "Modèle absent du catalogue.";
const CHANGED: &str = "Le profil ou le modèle a changé. Relisez le catalogue.";
const BUSY: &str = "Terminez ou interrompez le transfert en cours.";
const INVALID: &str = "Fichier incomplet ou empreinte SHA-256 incorrecte.";
const RANKING: &str = "bge-reranker-v2-m3";
const MEANING: &str = "bge-m3";
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Part {
    name: String,
    bytes: u64,
    sha256: String,
    download_url: String,
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Model {
    id: String,
    name: String,
    description: String,
    generation: String,
    download_bytes: u64,
    slow: bool,
    current: bool,
    trial: bool,
    legacy: bool,
    notice: String,
    source_url: String,
    quantization_url: String,
    files: Vec<Part>,
}
static CATALOGUE: LazyLock<Vec<Model>> = LazyLock::new(|| {
    let mut pinned: Vec<Model> =
        serde_json::from_str(include_str!("../../../../parity/model-library.json"))
            .expect("catalogue 6.3.1");
    // Two trials were introduced after the frozen release. Keep them out of its evidence.
    let trials: Vec<Model> =
        serde_json::from_str(include_str!("catalogue/granite.json")).expect("Granite 6.4");
    let pos = pinned.iter().position(|m| !m.current).expect("legacy");
    pinned.splice(pos..pos, trials);
    pinned
});
fn get(id: &str) -> Local<&'static Model> {
    CATALOGUE.iter().find(|m| m.id == id).ok_or(UNKNOWN)
}
fn browser_target(m: &Model, n: u64) -> Local<&str> {
    if !m.current {
        return Err(UNKNOWN);
    }
    let part = m
        .files
        .get(usize::try_from(n).map_err(|_| UNKNOWN)?)
        .ok_or(UNKNOWN)?;
    if !part.download_url.starts_with("https://huggingface.co/") {
        return Err(UNKNOWN);
    }
    Ok(&part.download_url)
}
fn inventory(base: &Path) -> Local<Installation> {
    model::inventory(base, crate::assistant::pack().ok().as_deref())
}
fn snapshot(base: &Path, inv: &Installation, engine: bool) -> Local<Value> {
    let choice = Choice::load(base)?;
    let id = choice.selected(inv).unwrap_or(&inv.selected_id);
    let selected = get(id)?;
    let mut rows = model::memory().catalogue();
    inv.apply_issues(&mut rows);
    let option = |m: &Model| {
        let installed = if m.current || m.legacy {
            inv.installed.contains(&m.id)
        } else {
            store::intact(base, m)
        };
        let mut row = json!({"id":m.id,"name":m.name,"downloadBytes":m.download_bytes,
     "engineInstalled":engine,"canAdopt":!installed && store::pair(base,m).is_some(),"installed":installed,"sourceUrl":m.source_url,"quantizationUrl":m.quantization_url,
     "description":m.description,"generation":m.generation,"slow":m.slow,"trial":m.trial,
     "memoryBytes":models::memory_need(&m.id).unwrap_or(0),"fileCount":m.files.len(),
     "removable":installed && (m.current || m.id==RANKING) && store::intact(base,m)});
        if let Some(advice) = rows.iter().find(|r| r.id == m.id) {
            row.as_object_mut().unwrap().extend(
                serde_json::to_value(advice)
                    .unwrap()
                    .as_object()
                    .unwrap()
                    .clone(),
            );
        }
        row
    };
    let models: Vec<_> = CATALOGUE.iter().filter(|m| m.current).map(option).collect();
    let old: Vec<_> = CATALOGUE
        .iter()
        .filter(|m| m.legacy && inv.installed.contains(&m.id))
        .map(|m| json!({"id":m.id,"name":m.name}))
        .collect();
    Ok(
        json!({"models":models,"modelShortlist":models::shortlist(&rows),"engineInstalled":engine,
   "modelId":id,"selectedId":id,"selectedModel":{"id":id,"name":selected.name,"installed":inv.installed.contains(&selected.id)},
   "legacyModels":old,"selectionNotice":selected.notice,"ranking":option(get(RANKING)?),"meaning":option(get(MEANING)?),
   "version":env!("CARGO_PKG_VERSION")}),
    )
}

#[derive(Clone, Copy, PartialEq, Eq)]
struct Owner {
    profile: Profile,
    revision: u64,
    epoch: i64,
}
impl Owner {
    fn valid(&self) -> bool {
        !policy::blocked()
            && policy::profile() == self.profile
            && self.profile.active() != Role::User
            && policy::generation() == self.epoch
    }
}
#[derive(Default)]
pub(super) struct Progress {
    stop: AtomicBool,
    bytes: AtomicU64,
}
impl Progress {
    pub(super) fn cancel(&self) {
        self.stop.store(true, Ordering::Release)
    }
    pub(super) fn count(&self) -> u64 {
        self.bytes.load(Ordering::Acquire)
    }
    pub(super) fn component(&self) -> Local<Vec<u8>> {
        use glpi_pilot::models::opencode::{ARCHIVE, BYTES};
        let url = download::component_url();
        let mut bytes = Vec::new();
        bytes.try_reserve_exact(BYTES).map_err(|_| team::IO)?;
        let expected = Part {
            name: "opencode.zip".into(),
            bytes: BYTES as u64,
            sha256: ARCHIVE.into(),
            download_url: url,
        };
        store::write_part(
            download::open(&expected.download_url, self)?,
            &mut bytes,
            &expected,
            self,
        )?;
        Ok(bytes)
    }
    pub(super) fn check(&self) -> Local<()> {
        if self.stop.load(Ordering::Acquire) {
            Err(CANCELLED)
        } else {
            Ok(())
        }
    }
}
struct Transfer {
    owner: Owner,
    model: &'static Model,
    import_id: Option<String>,
    progress: Arc<Progress>,
    worker: Option<JoinHandle<Local<store::Stage>>>,
    last: u64,
    choice: Choice,
    meaning: bool,
}
impl Drop for Transfer {
    fn drop(&mut self) {
        self.progress.stop.store(true, Ordering::Release)
    }
}
impl Transfer {
    fn view(&self, state: &str, message: &str) -> Value {
        json!({"modelId":self.model.id,"name":self.model.name,"state":state,
    "total":self.model.download_bytes,"received":self.progress.bytes.load(Ordering::Relaxed),"message":message})
    }
}
#[derive(Default)]
pub(super) struct Manager {
    rank: Option<bge::Diagnostic>,
    cuda: Option<cuda::Job>,
    cuda_message: &'static str,
    master: Option<master::Job>,
    transfer: Option<Transfer>,
    last: Value,
    review: Option<store::Review>,
}
impl Manager {
    // Consume a confirmation before any early return, including a failed
    // replacement plan and a transfer that became busy after preview.
    fn begin_review(&mut self, op: &str) -> Option<store::Review> {
        match op {
            "relais.model.remove" => self.review.take(),
            "relais.model.removal.plan" => {
                self.review = None;
                None
            }
            _ => None,
        }
    }
    fn removed(&mut self, id: &str) {
        if self.last["modelId"] == id {
            self.last = Value::Null;
        }
    }
    fn install(&self) -> Value {
        self.transfer
            .as_ref()
            .filter(|t| t.import_id.is_none())
            .map_or_else(|| self.last.clone(), |t| t.view("downloading", ""))
    }
    pub(super) fn pending(&self, id: &str) -> bool {
        self.transfer.as_ref().and_then(|t| t.import_id.as_deref()) == Some(id)
            || self.master.as_ref().is_some_and(|j| j.id == id)
            || self.rank.as_ref().is_some_and(|j| j.id == id)
    }
    pub(super) fn busy(&self) -> bool {
        self.transfer.is_some()
            || self.master.is_some()
            || self.cuda.is_some()
            || self.rank.is_some()
    }
    pub(super) fn cancel_extra(&self) {
        self.stop_rank();
        if let Some(j) = &self.cuda {
            j.stop()
        }
    }
    pub(super) fn cancel(&self, import: bool) {
        if import && let Some(j) = &self.master {
            j.progress.cancel()
        }
        if let Some(t) = &self.transfer
            && t.import_id.is_some() == import
        {
            t.progress.stop.store(true, Ordering::Release)
        }
    }
}
impl Host {
    fn owner(&self) -> Owner {
        Owner {
            profile: self.profile,
            revision: self.revision,
            epoch: policy::generation(),
        }
    }
    fn models_free(&self) -> bool {
        !self.assistant.busy() && self.pending.is_none() && !self.power.preparing() && !self.change
    }
    pub(super) fn model_status(&self, win: &Window, web: &Original) -> Local<Value> {
        let mut v = json!({"profile":self.profile,"available":false,"canConnect":false,"openCodeReady":false,
   "desktopAssistance":self.desktop_available(win,web),"sleeping":self.power.sleeping(),"installation":""});
        if self.profile.active() != Role::User && self.demo.is_none() {
            let base = crate::ui::model_base()?;
            let engine = crate::assistant::pack()
                .is_ok_and(|p| p.join("bin/llama-completion.exe").is_file());
            let data = snapshot(&base, &inventory(&base)?, engine)?;
            v.as_object_mut()
                .unwrap()
                .extend(data.as_object().unwrap().clone());
            v["install"] = self.catalogue.install();
            self.live_status(&mut v);
        }
        Ok(v)
    }
    pub(super) fn model_action(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
        if self.profile.active() == Role::User {
            return Err(PROFILE);
        }
        let review = self.catalogue.begin_review(op);
        let adopt = op == "relais.agent.adopt";
        let import = op == "relais.agent.import" || adopt;
        match op {
            "relais.agent.install.status" => {
                return Ok(json!({"install":self.catalogue.install()}));
            }
            "relais.agent.transfer.cancel" | "relais.agent.install.cancel" => {
                self.catalogue.cancel(op == "relais.agent.transfer.cancel");
                return Ok(json!({"cancelled":true}));
            }
            _ => {}
        }
        let owner = self.owner();
        let guard = || owner.valid() && web.local_source().is_some();
        if self.check || self.demo.is_some() || !guard() {
            return Err(PROFILE);
        }
        if self.catalogue.busy() || self.component.busy() || !self.models_free() {
            return Err(BUSY);
        }
        if op == "relais.ranking.check" {
            return self.catalogue.begin_rank(id, owner);
        }
        if op == "relais.agent.master" {
            return self.catalogue.begin_master(win, web, id, args, owner);
        }
        if op == "relais.agent.remove" {
            if args["modelId"] != RANKING {
                return Err("Seul le composant de reclassement peut être retiré ici.");
            }
            if args["confirmed"] != true {
                return Err("Confirmez le retrait du composant de reclassement.");
            }
        }
        let base = crate::ui::model_base()?;
        let role = owner.profile.active();
        let mut path = None;
        let m = if adopt {
            let m = get(args["modelId"].as_str().ok_or(UNKNOWN)?)?;
            path = Some(store::pair(&base, m).ok_or(UNKNOWN)?);
            m
        } else if import {
            let mut picked = None;
            if !web.confirming(id, || {
                picked = Some(files::dialog(
                    win,
                    None,
                    "",
                    "Modèle GGUF ou archive ZIP\0*.gguf;*.zip\0",
                ));
                true
            }) || !guard()
            {
                return Err(CANCELLED);
            }
            let source = match picked.ok_or(CANCELLED)? {
                Ok(p) => p,
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                Err(e) => return Err(e),
            };
            let found = store::identify(&source)?;
            path = Some(source);
            found
        } else {
            get(args["modelId"].as_str().ok_or(UNKNOWN)?)?
        };
        let choice = Choice::load(&base)?;
        let inv = inventory(&base)?;
        let meaning = !import
            && m.current
            && args["withMeaning"] == true
            && !store::intact(&base, get(MEANING)?);
        let confirm = |s: &str| web.confirming(id, || win.confirm(s)) && guard();
        match op {
            "relais.install.plan" => plan(m, meaning, capacity(&base)?, false),
            "relais.agent.browser" => {
                use windows_sys::Win32::UI::Shell::ShellExecuteW;
                let url = browser_target(
                    m,
                    args.get("part")
                        .map_or(Ok(0), |v| v.as_u64().ok_or(UNKNOWN))?,
                )?;
                if !confirm(&format!(
                    "Ouvrir le téléchargement public de {} sur huggingface.co dans le navigateur ?",
                    m.name
                )) {
                    return Ok(json!({"opened":false}));
                }
                let url = wide(url);
                // SAFETY: fixed catalogue HTTPS URL, terminated UTF-16, no command arguments.
                let result = unsafe {
                    ShellExecuteW(
                        win.hwnd,
                        w!("open"),
                        url.as_ptr(),
                        null(),
                        null(),
                        SW_SHOWNORMAL,
                    )
                };
                if result as isize <= 32 {
                    return Err("Ouverture du navigateur impossible.");
                }
                Ok(json!({"opened":true}))
            }
            "relais.agent.select" => {
                let (next, prompt) = choice.prepare(role, Some(&m.id), &inv)?;
                if !confirm(&prompt) {
                    return Err(CANCELLED);
                }
                let _lock = store::lock(&base)?;
                if !inventory(&base)?.installed.contains(&m.id) {
                    return Err(CHANGED);
                }
                choice.apply(&base, role, &next, guard)?;
                self.catalogue.review = None;
                Ok(json!({"selected":true}))
            }
            "relais.model.removal.plan" => {
                if !m.current {
                    return Err(UNKNOWN);
                }
                let p = store::Review::plan(&base, m, owner, choice, &inv)?;
                let v = p.view(m);
                self.catalogue.review = Some(p);
                Ok(v)
            }
            "relais.model.remove" | "relais.agent.remove" => {
                let review = if op == "relais.agent.remove" {
                    store::Review::plan(&base, m, owner, choice, &inv)?
                } else {
                    review.ok_or(CHANGED)?.authorize(owner, args)?
                };
                if !confirm(&format!(
                    "Supprimer définitivement les fichiers privés de {} ({} octets) ?",
                    m.name, m.download_bytes
                )) {
                    return Err(CANCELLED);
                }
                if owner != self.owner()
                    || self.catalogue.busy()
                    || self.component.busy()
                    || !self.models_free()
                    || !guard()
                {
                    return Err(CHANGED);
                }
                review.remove(&base, m, owner, guard)?;
                self.catalogue.removed(&m.id);
                Ok(json!({"removed":true,"modelId":m.id}))
            }
            "relais.agent.install" | "relais.agent.import" | "relais.agent.adopt" => {
                if m.legacy || store::intact(&base, m) || inv.installed.contains(&m.id) {
                    return Err("Modèle déjà présent ou ancien.");
                }
                let estimate = plan(m, meaning, capacity(&base)?, false)?;
                if estimate["enough"] != true {
                    return Err("Espace disque insuffisant.");
                }
                let action = if adopt {
                    "Copier les deux fichiers Qwen4 dans le catalogue privé, sans renommer ni supprimer les originaux"
                } else if import {
                    "Importer depuis le disque"
                } else {
                    "Télécharger depuis huggingface.co"
                };
                if !confirm(&format!(
                    "{action} • {} ({} octets) ?\nLes fichiers privés seront vérifiés avant installation.",
                    m.name, estimate["required"]
                )) {
                    return Err(CANCELLED);
                }
                self.catalogue.review = None;
                self.catalogue.transfer = Some(start(
                    base,
                    m,
                    owner,
                    choice,
                    import.then(|| id.to_string()),
                    path,
                    meaning,
                )?);
                Ok(json!({"started":true,"modelId":m.id}))
            }
            _ => Err(UNAVAILABLE),
        }
    }
    pub(super) fn model_tick(&mut self, web: &Original) -> Result<()> {
        if self.catalogue.cuda.is_some() {
            return self.cuda_tick(web);
        }
        let owner = self.owner();
        let free = self.models_free() && self.demo.is_none() && !self.check;
        if self.catalogue.rank.is_some() {
            return self.catalogue.tick_rank(web, owner, free);
        }
        if self.catalogue.master.is_some() {
            return self.catalogue.tick_master(web, owner, free);
        }
        let Some(t) = self.catalogue.transfer.as_mut() else {
            return Ok(());
        };
        let guard = || free && owner.valid() && web.local_source().is_some();
        if owner != t.owner || !guard() {
            t.progress.stop.store(true, Ordering::Release)
        }
        if !t.worker.as_ref().is_some_and(|j| j.is_finished()) {
            let n = t.progress.bytes.load(Ordering::Relaxed);
            if t.last != n && owner == t.owner && guard() {
                t.last = n;
                if t.import_id.is_some() {
                    event(web, "relais.agent.transfer.progress", json!({"bytes":n}))?
                } else {
                    event(
                        web,
                        "relais.agent.install.progress",
                        t.view("downloading", ""),
                    )?
                }
            }
            return Ok(());
        }
        let mut t = self.catalogue.transfer.take().unwrap();
        let outcome = t
            .worker
            .take()
            .unwrap()
            .join()
            .unwrap_or(Err(team::IO))
            .and_then(|stage| {
                t.progress.check()?;
                if owner != t.owner || !guard() {
                    return Err(CHANGED);
                }
                stage.publish(t.model, &t.choice, owner.profile.active(), guard)
            });
        if owner != t.owner || !owner.valid() {
            return Ok(());
        }
        if let Some(id) = &t.import_id {
            reply(web,id,outcome.map(|()|json!({"modelId":t.model.id,"imported":true,"bytes":t.model.download_bytes})))?;
        } else {
            let (state, msg) = match outcome {
                Ok(()) => ("installed", ""),
                Err(CANCELLED) => ("cancelled", CANCELLED),
                Err(e) => ("failed", e),
            };
            self.catalogue.last = t.view(state, msg);
            event(
                web,
                "relais.agent.install.progress",
                self.catalogue.last.clone(),
            )?;
            if t.meaning && outcome.is_ok() {
                let follow = || {
                    let base = crate::ui::model_base()?;
                    let choice = Choice::load(&base)?;
                    start(base, get(MEANING)?, owner, choice, None, None, false)
                };
                match follow() {
                    Ok(next) => self.catalogue.transfer = Some(next),
                    Err(message) => {
                        self.catalogue.last =
                            json!({"modelId":MEANING,"state":"failed","message":message});
                        event(
                            web,
                            "relais.agent.install.progress",
                            self.catalogue.last.clone(),
                        )?;
                    }
                }
            }
        }
        Ok(())
    }
}

fn planned(m: &Model, both: bool) -> Local<Vec<&Model>> {
    if m.legacy {
        return Err(UNKNOWN);
    }
    let mut items = vec![m];
    if both && m.current {
        items.push(get(MEANING)?)
    }
    Ok(items)
}
fn capacity(base: &Path) -> Local<u64> {
    use windows_sys::Win32::Storage::FileSystem::GetDiskFreeSpaceExW;
    let dir = base.ancestors().find(|p| p.is_dir()).ok_or(team::IO)?;
    team::directory(dir)?;
    let location = wide(dir.to_str().ok_or(team::IO)?);
    let mut free = 0u64;
    // SAFETY: NUL terminated directory, only the available-byte output is requested.
    if unsafe {
        GetDiskFreeSpaceExW(
            location.as_ptr(),
            &mut free,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
        )
    } == 0
    {
        return Err(team::IO);
    }
    Ok(free)
}
fn plan(m: &Model, both: bool, available: u64, skip_meaning: bool) -> Local<Value> {
    let mut files = vec![];
    let mut required = 0u64;
    for entry in planned(m, both)? {
        if entry.id == MEANING && m.current && skip_meaning {
            continue;
        }
        for p in &entry.files {
            // Do not infer verification from a file name, header or prior receipt.
            required = required.checked_add(p.bytes).ok_or(INVALID)?;
            files.push(json!({"name":p.name,"size":p.bytes,"remaining":p.bytes,"verified":false}));
        }
    }
    Ok(
        json!({"files":files,"required":required,"available":available,"enough":available>=required}),
    )
}
fn start(
    base: PathBuf,
    m: &'static Model,
    owner: Owner,
    choice: Choice,
    import_id: Option<String>,
    path: Option<PathBuf>,
    meaning: bool,
) -> Local<Transfer> {
    let progress = Arc::<Progress>::default();
    let observer = progress.clone();
    let worker = std::thread::Builder::new()
        .spawn(move || store::stage(&base, m, path.as_deref(), &observer))
        .map_err(|_| team::IO)?;
    Ok(Transfer {
        owner,
        model: m,
        import_id,
        worker: Some(worker),
        progress,
        last: u64::MAX,
        choice,
        meaning,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use glpi_pilot::models::weights;
    #[test]
    fn upload_and_download_cancellation_are_independent_and_idempotent() {
        let owner = Owner {
            profile: Profile::from_assignment(Some((Role::Admin, Role::Admin, false)), None),
            revision: 1,
            epoch: 0,
        };
        for import in [true, false] {
            let progress = Arc::new(Progress::default());
            let transfer = Transfer {
                owner,
                model: &CATALOGUE[0],
                import_id: import.then(|| "t".to_string()),
                progress: progress.clone(),
                worker: None,
                last: 0,
                choice: Choice::default(),
                meaning: false,
            };
            let mut mgr = Manager {
                transfer: Some(transfer),
                ..Default::default()
            };
            progress.bytes.store(72, Ordering::Release);
            assert_eq!(mgr.pending("t"), import);
            assert!(mgr.busy());
            if import {
                assert!(mgr.install().is_null())
            } else {
                let state = mgr.install();
                assert_eq!(state["received"], 72);
                assert_eq!(state["state"], "downloading");
                assert_eq!(state["total"], CATALOGUE[0].download_bytes)
            }
            mgr.cancel(!import);
            assert!(progress.check().is_ok());
            mgr.cancel(import);
            mgr.cancel(import);
            assert_eq!(progress.check(), Err(CANCELLED));
            mgr.transfer.take();
            assert!(!mgr.busy());
            mgr.cancel(import)
        }
    }

    #[test]
    fn metadata_downloads_and_sizes_match_independent_engine_catalogue() {
        let pinned: Value = serde_json::from_str(weights::CATALOGUE).unwrap();
        assert_eq!(CATALOGUE.len(), 21);
        for row in pinned.as_array().unwrap() {
            let m = get(row["id"].as_str().unwrap()).unwrap();
            assert_ne!(m.current, m.legacy);
            assert_eq!(row["files"].as_array().unwrap().len(), m.files.len());
            for (i, p) in m.files.iter().enumerate() {
                let original = &row["files"][i];
                assert_eq!(original["name"], p.name);
                assert_eq!(original["bytes"], p.bytes);
                assert!(
                    original["sha256"]
                        .as_str()
                        .unwrap()
                        .eq_ignore_ascii_case(&p.sha256)
                );
                assert_eq!(browser_target(m, i as u64).is_ok(), m.current);
                if m.current {
                    assert_eq!(browser_target(m, i as u64), Ok(p.download_url.as_str()))
                }
            }
            assert!(browser_target(m, m.files.len() as u64).is_err());
            assert_eq!(
                m.download_bytes,
                m.files.iter().map(|p| p.bytes).sum::<u64>()
            );
        }
        for key in ["../qwen3.5-2b", "", MEANING, RANKING] {
            assert!(get(key).and_then(|m| browser_target(m, 0)).is_err())
        }
    }
    #[test]
    fn plan_accounts_for_all_parts_and_optional_meaning_before_start() {
        for m in CATALOGUE.iter().filter(|m| m.current) {
            let total = m.download_bytes + get(MEANING).unwrap().download_bytes;
            let combined = plan(m, true, total, false).unwrap();
            assert_eq!(combined["required"], total);
            assert_eq!(combined["enough"], true);
            assert_eq!(
                combined["files"].as_array().unwrap().len(),
                m.files.len() + 1
            );
            assert_eq!(plan(m, true, total - 1, false).unwrap()["enough"], false);
            assert_eq!(
                plan(m, true, total, true).unwrap()["required"],
                m.download_bytes
            );
            assert_eq!(
                plan(m, false, total, false).unwrap()["required"],
                m.download_bytes
            );
        }
        assert!(plan(get("qwen3.5-2b").unwrap(), false, u64::MAX, false).is_err());
        assert!(capacity(&std::env::temp_dir()).unwrap() > 0)
    }
    #[test]
    fn original_model_card_preserves_bundled_legacy_and_reports_incomplete() {
        let base = std::env::temp_dir().join(team::guid().unwrap());
        let inv = Installation::from_inventory(
            vec!["qwen3.5-2b".into()],
            vec![CATALOGUE[0].id.clone()],
            None,
        );
        let data = snapshot(&base, &inv, true).unwrap();
        assert_eq!(data["models"].as_array().unwrap().len(), 13);
        assert_eq!(data["selectedModel"]["id"], "qwen3.5-2b");
        assert_eq!(data["legacyModels"].as_array().unwrap().len(), 1);
        assert_eq!(data["models"][0]["installed"], false);
        assert_eq!(data["models"][0]["removable"], false);
        assert!(!data["models"][0]["issue"].as_str().unwrap().is_empty());
        assert!(!base.exists());
    }
}
