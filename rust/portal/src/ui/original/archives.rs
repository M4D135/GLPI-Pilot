//! Library actions from the original Data and Library screens. Portal addresses
//! establish the local scope. Exchanges require a separately approved destination.
mod profiles;
pub(super) mod recovery;
mod retention;
pub(super) mod sharing;
use super::*;
use crate::{
    library::{Library, bootstrap::Review},
    site::Site,
    workspace,
};
use std::{
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread::JoinHandle,
};
pub(super) const OPS: &[&str] = &[
    "components.install",
    "relais.memory.list",
    "relais.documents.status",
    "relais.documents.read",
    "relais.documents.enable",
    "library.history.get",
    "library.index.embed",
    "library.index.get",
    "library.index.start",
    "library.index.settings",
    "library.index.search",
    "library.index.open",
    "library.index.resume",
    "library.index.pause",
    "library.history.pause",
    "library.history.resume",
    "settings.save",
    "library.bootstrap.export",
    "library.bootstrap.preview",
    "library.bootstrap.apply",
    "library.bootstrap.cancel",
    "library.collection.get",
    "library.collection.settings",
    "library.export",
    "library.relais.export",
    "library.conflicts",
];
pub(super) const READ: &[&str] = &[
    "library.get",
    "library.search",
    "library.open",
    "library.ticket",
    "library.reference",
    "library.capture.latest",
    "library.capture.entries",
    "library.resolution",
    "library.loadRecords",
];
const CONNECTION: &str = "source-bibliotheque.v1";
const FIELDS: [&str; 4] = [
    "portalUrl",
    "autoMode",
    "browserChannel",
    "columnPreparationMode",
];
const STALE: &str = "Source ou profil modifié. Rouvrez la bibliothèque.";
const INVALID: &str =
    "Indiquez la racine HTTPS de GLPI ou sa page front/ticket.php, sans identifiant ni paramètres.";
const CANCELLED: &str = "Transfert interne interrompu.";
pub(super) fn site(s: &Value) -> Local<String> {
    let raw = s["portalUrl"].as_str().ok_or(INVALID)?;
    let root = raw.strip_suffix("/front/ticket.php").unwrap_or(raw);
    if root.len() > 2048
        || root.contains(['?', '#', '@', '\\'])
        || root.to_ascii_lowercase().split('/').any(|p| {
            matches!(p, "front" | "ajax" | "auth" | "login" | "oauth") || p.ends_with(".php")
        })
    {
        return Err(INVALID);
    }
    Ok(Site::parse(root)
        .ok_or(INVALID)?
        .home()
        .trim_end_matches('/')
        .into())
}
fn connection(s: &Value) -> Local<Value> {
    site(s)?;
    if !matches!(s["autoMode"].as_str(), Some("native" | "pagination"))
        || !matches!(
            s["browserChannel"].as_str(),
            Some("msedge" | "chrome" | "chromium")
        )
        || !matches!(
            s["columnPreparationMode"].as_str(),
            Some("supervision" | "current" | "all")
        )
    {
        return Err(INVALID);
    }
    let mut selected = json!({});
    for k in FIELDS {
        selected[k] = s[k].clone()
    }
    Ok(selected)
}
pub(super) fn prepare_settings(
    current: &Value,
    args: &Value,
    revision: u64,
) -> Local<(Value, Value)> {
    if args["revision"].as_u64() != Some(revision) {
        return Err("Le relevé a changé. Actualisez cet écran avant de poursuivre.");
    }
    let new = &args["settings"];
    let mut updated = current.clone();
    launch::limits(new, &mut updated, false)?;
    let mut info = connection(new)?;
    launch::limits(new, &mut info, false)?;
    for k in FIELDS {
        updated[k] = info[k].clone()
    }
    let mut submitted = new.clone();
    if let Some(h) = new.get("history") {
        let history = retention::read(h)?;
        submitted["history"] = history.clone();
        updated["history"] = history.clone();
        info["history"] = history;
    }
    if updated != submitted {
        return Err(
            "Seuls la connexion, les limites de collecte et la conservation des archives peuvent être modifiés ici.",
        );
    }
    if current["portalUrl"] != updated["portalUrl"] && current.get("activeSourceId").is_some() {
        updated["activeSourceId"] = json!("");
        updated["expectedTotal"] = Value::Null;
    }
    profiles::project(&updated, &mut info)?;
    Ok((info, updated))
}
pub(super) fn read(base: &Path) -> Local<Option<Vec<u8>>> {
    let p = base.join(CONNECTION);
    if p.try_exists().map_err(|_| team::IO)? {
        Ok(Some(team::read(&p, profiles::MAX_BYTES)?))
    } else {
        Ok(None)
    }
}
type Outcome = Local<(Value, Option<Review>)>;
struct Job {
    collection_proof: Option<String>,
    update_copy: Arc<AtomicBool>,
    synchronizing: bool,
    query: Option<super::memory::Query>,
    trial: Option<super::journal::Capture>,
    maintenance: bool,
    history: bool,
    history_changed: bool,
    index_changed: bool,
    index_controls: bool,
    automatic: bool,
    index_page: bool,
    index_running: bool,
    id: String,
    revision: u64,
    epoch: i64,
    active: Role,
    preview: bool,
    apply: bool,
    open: bool,
    load_records: bool,
    stop: Arc<AtomicBool>,
    worker: Option<JoinHandle<Outcome>>,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release)
    }
}
struct Waiting {
    id: String,
    op: String,
    args: Value,
    epoch: i64,
    revision: u64,
}
struct NextPage {
    at: std::time::Instant,
    epoch: i64,
    revision: u64,
    run: String,
    automatic: bool,
}
#[derive(Default)]
pub(super) struct Archives {
    session: Option<sharing::Session>,
    page: Option<NextPage>,
    queue: std::collections::VecDeque<Waiting>,
    due: Option<std::time::Instant>,
    automatic: Option<(std::time::Instant, i64)>,
    pub(super) source: Option<Vec<u8>>,
    review: Option<Review>,
    job: Option<Job>,
    outcome: Option<sharing::Mark>,
}
impl Archives {
    pub(super) fn busy(&self) -> bool {
        self.job.is_some()
    }
    pub(super) fn load(s: &mut Value, check: bool, role: Role) -> Local<Self> {
        let mut state = Self::default();
        if role != Role::User && !check {
            let base = work::local(false)?;
            if let Ok(folder) = folders::load(&base, role) {
                s["exportFolder"] = json!(folder);
            }
            state.source = read(&base)?;
            if let Some(raw) = state.source.as_deref() {
                let saved: Value = workspace::unseal(raw)?;
                let info = connection(&saved)?;
                launch::limits(&saved, s, true)?;
                retention::load(&saved, s)?;
                profiles::project(&saved, s)?;
                for k in FIELDS {
                    s[k] = info[k].clone()
                }
                // Restore an existing local timer after restart. Never start a
                // portal, collect live pages or invoke a model from this path.
                state.automatic = Some((
                    std::time::Instant::now() + Duration::from_secs(8),
                    policy::generation(),
                ));
            }
        }
        Ok(state)
    }
    pub(super) fn pending(&self, id: &str) -> bool {
        self.job.as_ref().is_some_and(|j| j.id == id) || self.queue.iter().any(|q| q.id == id)
    }
    pub(super) fn stop_request(&mut self, id: &str) {
        if self.job.as_ref().is_some_and(|j| j.id == id) {
            self.cancel()
        }
        self.queue.retain(|q| q.id != id)
    }
    pub(super) fn after_reset(&mut self) {
        self.session = None;
        self.cancel();
        self.due = None;
    }
    pub(super) fn cancel(&mut self) {
        self.page = None;
        self.automatic = None;
        if let Some(j) = &self.job {
            j.stop.store(true, Ordering::Release)
        }
        self.review = None
    }
}
enum Action {
    Share(Box<sharing::Request>),
    Offline(updates::offline::Component),
    Verify(updates::Selection, Value),
    Shared(Box<updates::shared::Shared>),
    Corpus(PathBuf),
    Relay(PathBuf),
    Read(String, Value),
    Export(PathBuf),
    Preview(PathBuf),
    Apply(Box<Review>),
}
impl Host {
    pub(super) fn archive_action(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        let scoped = !self.check && self.demo.is_none() && self.archives.source.is_some();
        if op == "relais.memory.list" && (role == Role::User || !scoped) {
            let reason = if role == Role::User {
                "La mémoire personnelle nécessite une identité GLPI vérifiée."
            } else {
                "La mémoire du poste reste fermée sans source locale active."
            };
            return Ok(
                json!({"available":false,"damaged":false,"reason":reason,"locked":"","items":[],"pending":[],"total":0,"limit":500,"unreadable":0}),
            );
        }
        if role == Role::User {
            return Err(PROFILE);
        }
        if op == "relais.documents.status" && !scoped {
            return Ok(crate::guides::original::inactive(
                "Guides privés fermés sans source locale active.",
            ));
        }
        if op.starts_with("relais.documents.") && !scoped {
            return Err(PROFILE);
        }
        let title_source = scoped
            && site(&self.settings.value).is_ok_and(|root| self.records_cache.title_source(&root));
        if op == "library.index.get" && !title_source {
            return Ok(
                json!({"available":false,"message":"Sélectionnez une source GLPI pour préparer son index de recherche."}),
            );
        }
        if (op.starts_with("library.index.") || matches!(op, "advance_index" | "refresh_index"))
            && !title_source
            && !(op == "library.index.pause" && scoped)
        {
            return Err("L’index nécessite une source GLPI et sa session active.");
        }
        if (op.starts_with("library.history.") || op == "advance") && !title_source {
            if op == "library.history.get" {
                return Ok(json!({"available":false}));
            }
            return Err("L’index nécessite une source GLPI et sa session active.");
        }
        if op == "library.index.pause" {
            self.archives.automatic = None;
            self.archives.page = None;
            if let Some(job) = &self.archives.job
                && job.index_running
            {
                job.stop.store(true, Ordering::Release)
            }
        }
        if op.starts_with("library.index.") {
            crate::library::index::original_access(
                role,
                op,
                self.archives.page.is_some()
                    || self
                        .archives
                        .job
                        .as_ref()
                        .is_some_and(|job| job.index_running),
            )?;
        }
        if op == "library.history.get"
            && (self.demo.is_some() || self.check || site(&self.settings.value).is_err())
        {
            return Ok(json!({"available":false}));
        }
        if op == "library.bootstrap.cancel" {
            if self.archives.job.as_ref().is_some_and(|j| j.preview) {
                self.archives.cancel()
            } else {
                self.archives.review = None
            }
            return Ok(json!({"cancelled":true}));
        }
        if self.demo.is_some() || self.check {
            return Err("Transfert de données réelles désactivé dans la simulation.");
        }
        if (READ.contains(&op) || op == "library.conflicts") && self.records_cache.testing() {
            return Err("Transfert de données réelles désactivé dans la simulation.");
        }
        if op == "library.loadRecords" {
            self.shelf_available()?
        }
        if self.archives.job.is_some() {
            if self.archives.queue.len() < 12
                && (op.starts_with("library.history.")
                    || matches!(
                        op,
                        "library.index.get" | "library.index.pause" | "library.index.search"
                    )
                    || op == "relais.memory.list"
                    || op.starts_with("relais.documents.")
                    || matches!(
                        op,
                        "library.collection.get"
                            | "library.get"
                            | "library.search"
                            | "library.ticket"
                            | "library.conflicts"
                            | "library.capture.latest"
                            | "library.capture.entries"
                            | "library.reference"
                            | "library.resolution"
                    ))
            {
                self.archives.queue.push_back(Waiting {
                    id: id.into(),
                    op: op.into(),
                    args: args.clone(),
                    epoch: policy::generation(),
                    revision: self.revision,
                });
                return Ok(Value::Null);
            }
            return Err("Une opération de bibliothèque est en cours.");
        }
        let base = work::local(false)?;
        let epoch = policy::generation();
        let valid = || {
            !policy::blocked()
                && epoch == policy::generation()
                && policy::profile() == self.profile
                && web.local_source().is_some()
        };
        if !valid() {
            return Err(PROFILE);
        }
        if op == "settings.save" {
            let (info, mut updated) = prepare_settings(&self.settings.value, args, self.revision)?;
            let root = site(&info)?;
            if self.archives.source.is_some() && self.settings.value == updated {
                if read(&base)? != self.archives.source || !valid() {
                    return Err(STALE);
                }
                return Ok(
                    json!({"revision":self.revision,"settings":self.settings.value,"session":self.current()}),
                );
            }
            if site(&self.settings.value).ok().as_ref() != Some(&root) {
                records_cache::interpretation::load_active(&mut updated, self.check, role)?;
                records_cache::people::hydrate(&mut updated, self.check, role)?;
            }
            if !web.confirming(id, || {
                win.confirm(&retention::confirmation(
                    &root,
                    &self.settings.value,
                    &updated,
                ))
            }) || !valid()
            {
                return Err(CANCELLED);
            }
            team::make_local(&base)?;
            let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            let bytes = profiles::seal(&info)?;
            team::write_checked(
                &base.join(CONNECTION),
                &bytes,
                self.archives.source.is_some(),
                || {
                    if !valid() || read(&base)? != self.archives.source {
                        return Err(STALE);
                    }
                    Ok(())
                },
            )?;
            self.archives.due = None;
            self.archives.page = None;
            self.archives.automatic =
                Some((std::time::Instant::now() + Duration::from_secs(8), epoch));
            self.archives.session = None;
            self.update = None;
            self.shared = None;
            self.weather_sites = Default::default();
            self.settings.value = updated;
            self.archives.source = Some(bytes);
            if self.records_cache.forget_history() {
                self.relais_live.clear();
                self.feedback = None;
                self.proposed = None;
                self.memory_review = None;
            }
            self.archives.review = None;
            self.revision += 1;
            return Ok(
                json!({"revision":self.revision,"settings":self.settings.value,"session":self.current()}),
            );
        }
        let root = if op == "components.install" {
            String::new()
        } else {
            site(&self.settings.value)?
        };
        let source = self.archives.source.clone();
        if read(&base)? != source {
            return Err(STALE);
        }
        if matches!(
            op,
            "update.shared.pick" | "update.shared.find" | "update.shared.save"
        ) {
            return self.shared_settings(win, web, id, op, args, &root);
        }
        if updates::OPS.contains(&op)
            && !matches!(op, "update.prepareLocal" | "update.shared.prepare")
        {
            return self.update_settings(win, web, id, op, args, &root);
        }
        if op=="library.index.embed" && (!scoped || !web.confirming(id,||win.confirm("Préparer les titres et catégories de l’index de cette bibliothèque avec BGE sur ce poste ?")) || !valid()){return Err(CANCELLED)}
        let next_exchange = self
            .archives
            .session
            .as_ref()
            .filter(|_| op == "library.get")
            .and_then(|s| s.deadline(&root, role));
        let exchange = self
            .archives
            .outcome
            .clone()
            .filter(|_| op == "library.get");
        let remembered = self
            .archives
            .session
            .as_ref()
            .is_some_and(|s| s.has_password(&root, role));
        let action = match op {
            op if sharing::OPS.contains(&op) => {
                match self.sharing_request(win, web, id, op, args)? {
                    Ok(r) => Action::Share(Box::new(r)),
                    Err(value) => return Ok(value),
                }
            }
            "components.install" => {
                if role != Role::Admin {
                    return Err(PROFILE);
                }
                let selected = updates::offline::Component::pick(args, epoch, |message| {
                    web.confirming(id, || win.confirm(message))
                })?;
                if !valid() {
                    return Err(PROFILE);
                }
                Action::Offline(selected)
            }
            "update.shared.prepare" => {
                if role != Role::Admin {
                    return Err(PROFILE);
                }
                let offer = updates::shared::Shared::take(&mut self.shared, args, &root, epoch)?;
                Action::Shared(offer)
            }
            "update.prepareLocal" => {
                if role != Role::Admin {
                    return Err(PROFILE);
                }
                let selected = updates::take(&mut self.update, &root, epoch, args, |message| {
                    event(web, "update.progress", json!({"message":message})).map_err(|_| CANCELLED)
                })?;
                if !valid() {
                    return Err(PROFILE);
                }
                Action::Verify(selected, args.clone())
            }
            "library.relais.export" => {
                let mut selected = None;
                if !web.confirming(id,||{
                    if !win.confirm(&format!("Exporter les fiches complètes, confirmées et sans conflit de {root} ? Ce fichier non chiffré peut contenir des échanges privés. Réservez-le aux personnes ayant les mêmes droits.")){return false}
                    selected=Some(files::dialog(win,Some("relais"),"fiches.relais","Connaissances Relais\0*.relais\0"));true
                })||!valid(){return Ok(json!({"cancelled":true}))}
                match selected.ok_or(CANCELLED)? {
                    Ok(path) => {
                        metrics::file_path(path.to_str().ok_or(INVALID)?, "relais")?;
                        Action::Relay(path)
                    }
                    Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                    Err(e) => return Err(e),
                }
            }
            "library.export" => {
                let mut chosen = None;
                if !web.confirming(id,||{
       if !win.confirm(&format!("Exporter en clair les tickets et extraits privés de {root} dans un nouveau fichier JSONL ?")){return false}
       chosen=Some(files::dialog(win,Some("jsonl"),"bibliotheque.jsonl","Corpus JSONL\0*.jsonl\0"));true
      }) || !valid(){return Ok(json!({"cancelled":true}))}
                match chosen.ok_or(CANCELLED)? {
                    Ok(path) => Action::Corpus(path),
                    Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                    Err(e) => return Err(e),
                }
            }
            "library.bootstrap.preview" | "library.bootstrap.export" => {
                let export = op == "library.bootstrap.export";
                if export && args["confirmedInternalUse"] != true {
                    return Err("Confirmez l’usage interne.");
                }
                if !export {
                    self.archives.review = None
                }
                let mut chosen = None;
                if !web.confirming(id,||{
       if export && !win.confirm(&format!("Exporter en clair les tickets et suivis privés de {root} pour des destinataires habilités ?")){return false}
       chosen=Some(files::dialog(win,export.then_some("zip"),if export{"bibliotheque.glpilibrary.zip"}else{""},"Bibliothèque interne\0*.glpilibrary.zip\0"));true
      }) || !valid(){return Ok(json!({"cancelled":true}))}
                match chosen.ok_or(CANCELLED)? {
                    Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                    Err(e) => return Err(e),
                    Ok(p) if export => Action::Export(p),
                    Ok(p) => Action::Preview(p),
                }
            }
            "library.bootstrap.apply" => {
                let p = self.archives.review.take().ok_or(STALE)?;
                p.authorize(args)?;
                if !web.confirming(id, || {
                    win.confirm(&format!(
                        "{}\nConfirmer l’habilitation et la fusion locale ?",
                        p.notice()
                    ))
                }) || !valid()
                {
                    return Err(CANCELLED);
                }
                Action::Apply(Box::new(p))
            }
            _ => Action::Read(op.to_string(), args.clone()),
        };
        let collection = if matches!(
            op,
            "library.collection.get" | "library.collection.reception"
        ) && self.records_cache.live()
            && !self.relais_live.busy()
        {
            let (ctx, activity, revision) = self.collection_proof(&root)?;
            let scope = if op == "library.collection.get" {
                self.private_workplace(win, web, id, "library.collection.scope", &json!({}))?
            } else {
                Value::Null
            };
            Some((ctx, activity, revision, scope))
        } else {
            None
        };
        let limits = (op == "library.collection.get")
            .then(|| recovery::Limits::read(&self.settings.value, &base));
        let collection_proof = collection
            .as_ref()
            .map(|(ctx, _, _, _)| ctx.fingerprint.clone());
        let stop = Arc::<AtomicBool>::default();
        let cancelled = stop.clone();
        let update_copy = Arc::<AtomicBool>::default();
        let copying = update_copy.clone();
        let worker = std::thread::Builder::new()
            .spawn(move || {
                let check = || {
                    if cancelled.load(Ordering::Acquire) || !policy::cap().choices().contains(&role)
                    {
                        return Err(CANCELLED);
                    }
                    Ok(())
                };
                let publish = || {
                    check()?;
                    if read(&base)? != source {
                        return Err(STALE);
                    }
                    Ok(())
                };
                publish()?;
                let run = || Library::open(&base, &root, role);
                match action {
                    Action::Share(request) => {
                        Ok((request.execute(&base, &root, role, publish)?, None))
                    }
                    Action::Offline(component) => Ok((
                        component.install(&base, || {
                            publish()?;
                            if role != Role::Admin
                                || policy::generation() != epoch
                                || policy::blocked()
                            {
                                return Err(STALE);
                            }
                            Ok(())
                        })?,
                        None,
                    )),
                    Action::Shared(offer) => Ok((offer.prepare(&base, &pack::root()?, publish,||copying.store(true,Ordering::Release))?, None)),
                    Action::Verify(archive, options) => {
                        Ok((archive.prepare(&base,&options,publish)?,None))
                    }
                    Action::Preview(path) => {
                        let review = Review::read(path, &root, role, epoch, &check)?;
                        Ok((review.view(), Some(review)))
                    }
                    Action::Relay(path) => {
                        let db = run()?;
                        let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
                        publish()?;
                        let body = db.export_relais(&path, role, || {
                            check()?;
                            if policy::generation() != epoch || policy::blocked() {
                                return Err(STALE);
                            }
                            Ok(())
                        })?;
                        Ok((body, None))
                    }
                    Action::Corpus(path) => {
                        let db = run()?;
                        let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
                        publish()?;
                        let message = db.export_corpus(&path, role, &|| {
                            if check().is_ok() { role } else { Role::User }
                        })?;
                        Ok((
                            json!({"cancelled":false,"path":path,"message":message}),
                            None,
                        ))
                    }
                    Action::Export(path) => {
                        let db = run()?;
                        let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
                        publish()?;
                        let message = db.export_archive(&path, role, check)?;
                        Ok((
                            json!({"cancelled":false,"path":path,"message":message}),
                            None,
                        ))
                    }
                    Action::Apply(p) => {
                        let db = run()?;
                        // Serialize the short publication boundary with a source update.
                        let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
                        publish()?;
                        Ok((p.apply(&db, role, epoch, &check)?, None))
                    }
                    Action::Read(name, args)
                        if matches!(name.as_str(),"advance_index"|"refresh_index") || name.starts_with("library.index.") =>
                    {
                        let db=if name=="refresh_index" {
                            let Some(db)=Library::existing_local(&base,&root,role)? else{return Ok((json!({"idle":true}),None));};
                            db
                        }else{run()?};
                        let active = || {
                            if !policy::blocked()
                                && policy::generation() == epoch
                                && policy::profile().active() == role
                                && publish().is_ok()
                            {
                                role
                            } else {
                                Role::User
                            }
                        };
                        let mut v=db.original_index(&name,&args,active)?;
                        if (matches!(name.as_str(),"library.index.start"|"library.index.resume") || name=="advance_index"&&args["scheduled"]!=true) &&
                            v["state"]["complete"]==true && v["state"]["indexed"].as_u64().unwrap_or(0)>0 && bge::available() {
                            db.index_command(39,"",active)?;
                            v["state"]=db.original_index("library.index.get",&Value::Null,active)?["state"].take();
                        }
                        if v["suspended"]!=true && matches!(name.as_str(),"advance_index"|"refresh_index"|"library.index.start"|"library.index.resume"|"library.index.pause"){
                            v["_schedule"]=db.title_schedule(role)?;
                        }
                        if name == "library.index.get" {
                            v["meaningAvailable"] = json!(bge::available());
                        }
                        publish()?;
                        Ok((v, None))
                    }
                    Action::Read(name,args) if collection.is_some()=>{
                        use crate::library::capture::desktop::{Desk,Access};
                        let(ctx,activity,revision,scope)=collection.ok_or(STALE)?;
                        let checked=||{
                            if policy::blocked()||policy::profile().active()!=role||policy::generation()!=epoch{return Err(STALE)}
                            check()
                        };
                        if name=="library.collection.reception"{
                            let db=Library::existing_local(&base,&root,role)?;
                            let journal=db.as_ref().map(|db|db.journal(role,&checked)).transpose()?;
                            let result=Desk::default().request(&Access{role,revision,available:true,
                                journal:journal.as_ref(),context:Some(&ctx),scope:None,entities:&[]},&name,&args)?;
                            publish()?;
                            return Ok((result,None))
                        }
                        let db=run()?;
                        let mut model=db.original_read(&name,&args,role,&checked)?;
                        db.journal(role,&checked)?.overview(&ctx,activity,scope,&mut model)?;
                        limits.as_ref().ok_or(STALE)?.project(&mut model);
                        publish()?;
                        Ok((model,None))
                    }
                    Action::Read(name, args) if name == "library.relais.ask" => {
                        let db = run()?;
                        Ok((
                            db.local_answer(
                                args["question"].as_str().ok_or(INVALID)?,
                                role,
                                publish,
                            )?,
                            None,
                        ))
                    }
                    Action::Read(name, _) if name == "relais.memory.list" => {
                        let site = Site::parse(&root).ok_or(INVALID)?;
                        let items = workspace::Store::open(&base, site.home(), role)?
                            .vocabulary(role)?
                            .original_list(role)?;
                        publish()?;
                        Ok((items, None))
                    }
                    Action::Read(name, args) if name.starts_with("relais.documents.") => {
                        let site = Site::parse(&root).ok_or(INVALID)?;
                        let mut hub = crate::guides::Hub::open(&base, site.home(), role)?.desktop();
                        let result = hub.original(&name, &args, || {
                            if publish().is_ok() { role } else { Role::User }
                        })?;
                        publish()?;
                        Ok((result, None))
                    }
                    Action::Read(name, args) => {
                        let db = run()?;
                        let checked=||{
                            if (name.starts_with("library.history.")||name=="advance")&&(policy::blocked()||policy::generation()!=epoch||policy::profile().active()!=role){
                                return Err(STALE);
                            }
                            publish()
                        };
                        let mut result = db.original_read(&name, &args, role, &checked)?;
                        if name == "library.collection.get" {
                            db.journal(role, &checked)?.saved_summary(&mut result)?;
                            limits.as_ref().ok_or(STALE)?.project(&mut result);
                        }
                        if name == "library.get" {
                            let prefs =
                                crate::library::sharing::Settings::load(&base, &root, role)?;
                            result["settings"] = prefs.public(remembered)?;
                            let mut store = workspace::Store::open(
                                &base,
                                Site::parse(&root).ok_or(INVALID)?.home(),
                                role,
                            )?;
                            let next=next_exchange.filter(|(p,_)|p==&prefs).map(|(_,due)|due);
                            let timing=prefs.timing(&base,&root,&store,role,next);
                            result["stats"]["lastSyncAt"]=timing["lastSuccess"].clone();
                            let shown=exchange.as_ref().and_then(|m|m.shown(&root,role,&prefs));
                            let tickets=result["stats"]["pendingCount"].as_u64().unwrap_or(0);
                            let team=store.cache().map_or(0,|cache|cache.pending.len() as u64);
                            result["sync"]=prefs.exchange_state(&timing,shown,tickets,team);
                            if let Ok(cache)=store.cache(){
                                result["team"]=json!({"items":cache.items.len(),"pending":cache.pending.len(),"conflicts":cache.conflicts.len()});
                            }
                            publish()?;
                        }
                        Ok((result, None))
                    }
                }
            })
            .map_err(|_| team::IO)?;
        self.archives.job = Some(Job {
            collection_proof,
            update_copy,
            synchronizing: matches!(op, "library.sync" | "library.tick"),
            trial: self.journal.capture(op, args),
            query: (op == "library.relais.ask")
                .then(|| super::memory::Query::new(role, self.revision, args)),
            history: op.starts_with("library.history."),
            history_changed: matches!(op, "library.history.pause" | "library.history.resume"),
            automatic: op == "refresh_index" || op == "advance_index" && args["scheduled"] == true,
            index_controls: op.starts_with("library.index.")
                || matches!(op, "advance_index" | "refresh_index"),
            index_changed: matches!(
                op,
                "library.index.pause" | "library.index.settings" | "library.index.embed"
            ),
            index_page: matches!(
                op,
                "library.index.start" | "library.index.resume" | "advance_index" | "refresh_index"
            ),
            index_running: matches!(
                op,
                "library.index.start"
                    | "library.index.resume"
                    | "advance_index"
                    | "refresh_index"
                    | "library.index.embed"
            ),
            maintenance: op == "advance",
            id: id.into(),
            revision: self.revision,
            epoch,
            active: role,
            preview: op == "library.bootstrap.preview",
            apply: op == "library.bootstrap.apply",
            open: matches!(op, "library.open" | "library.index.open"),
            load_records: op == "library.loadRecords",
            stop,
            worker: Some(worker),
        });
        Ok(Value::Null)
    }
    pub(super) fn archive_tick(&mut self, win: &Window, web: &Original) -> Result<()> {
        if self.admin_backup.maintaining() {
            return Ok(());
        }
        let Some(j) = self.archives.job.as_ref() else {
            if let Some(q) = self.archives.queue.pop_front() {
                let result = if q.epoch == policy::generation() && q.revision == self.revision {
                    self.call(win, web, &q.id, &q.op, &q.args, &mut None)
                } else {
                    Err(STALE)
                };
                if !self.archives.pending(&q.id) {
                    reply(web, &q.id, result)?
                }
            } else if self
                .archives
                .page
                .as_ref()
                .is_some_and(|p| p.at <= std::time::Instant::now())
            {
                if let Some(p) = self.archives.page.take()
                    && p.revision == self.revision
                    && p.epoch == policy::generation()
                    && !self.change
                    && !policy::blocked()
                    && policy::profile() == self.profile
                    && web.local_source().is_some()
                    && self
                        .archive_action(
                            win,
                            web,
                            "",
                            "advance_index",
                            &json!({"runId":p.run,"scheduled":p.automatic}),
                        )
                        .is_err()
                {
                    event(web, "library.index.progress", json!({"state":"attention"}))?;
                }
            } else if self.archives.page.is_none()
                && self
                    .archives
                    .automatic
                    .is_some_and(|(at, _)| at <= std::time::Instant::now())
                && !self.change
                && !policy::blocked()
                && policy::profile() == self.profile
                && self.demo.is_none()
                && !self.check
                && web.local_source().is_some()
                && self.pending.is_none()
                && !self.assistant.busy()
                && !self.admin_backup.maintaining()
                && site(&self.settings.value)
                    .is_ok_and(|root| self.records_cache.title_source(&root))
            {
                if let Some((_, epoch)) = self.archives.automatic.take()
                    && epoch == policy::generation()
                    && self
                        .archive_action(win, web, "", "refresh_index", &Value::Null)
                        .is_err()
                {
                    event(web, "library.index.progress", json!({"state":"attention"}))?;
                }
            } else if self
                .archives
                .due
                .is_some_and(|t| t <= std::time::Instant::now())
            {
                self.archives.due = None;
                if !self.change
                    && !policy::blocked()
                    && policy::profile() == self.profile
                    && self
                        .archive_action(win, web, "", "advance", &Value::Null)
                        .is_err()
                {
                    event(web, "library.history.progress", json!({}))?;
                }
            }
            return Ok(());
        };
        let valid = j.revision == self.revision
            && j.epoch == policy::generation()
            && j.active == self.profile.active()
            && self.demo.is_none()
            && !self.change
            && !policy::blocked()
            && policy::profile() == self.profile
            && web.local_source().is_some();
        if !valid {
            j.stop.store(true, Ordering::Release)
        }
        let finished = j.worker.as_ref().is_some_and(|w| w.is_finished());
        if valid && !j.stop.load(Ordering::Acquire) && j.update_copy.swap(false, Ordering::Acquire)
        {
            event(
                web,
                "update.progress",
                json!({"message":updates::shared::PROGRESS}),
            )?;
        }
        if !finished {
            return Ok(());
        }
        let mut job = self.archives.job.take().unwrap();
        let mut result = job.worker.take().unwrap().join().unwrap_or(Err(team::IO));
        if job.synchronizing {
            use crate::library::sharing::Outcome;
            let outcome = if !valid || job.stop.load(Ordering::Acquire) {
                Outcome::Interrupted
            } else {
                Outcome::of(result.as_ref().map(|(v, _)| v).map_err(|e| *e))
            };
            let previous = self.archives.outcome.take();
            self.archives.outcome = match &self.archives.session {
                Some(session) => Some(session.mark(outcome, previous.as_ref())),
                None => previous,
            };
        }
        if !valid || job.stop.load(Ordering::Acquire) {
            if job.maintenance || (job.index_page && job.id.is_empty()) {
                return Ok(());
            }
            return reply(web, &job.id, Err(CANCELLED));
        }
        if let Some(expected) = &job.collection_proof
            && !site(&self.settings.value)
                .and_then(|root| self.collection_proof(&root))
                .is_ok_and(|(ctx, _, _)| ctx.fingerprint == *expected)
        {
            return reply(web, &job.id, Err(STALE));
        }
        if job.synchronizing && result.is_err() {
            // An error may mean a changed remote identity or lost access.
            // No unattended retries until a person re-enables exchange.
            self.archives.session = None;
        }
        if job.synchronizing && result.is_ok() {
            self.feedback = None;
            self.proposed = None;
            event(web, "library.changed", json!({"simulated":false}))?;
            event(web, "calendar.changed", json!({}))?;
        }
        if job.history_changed && result.is_ok() {
            event(web, "library.history.progress", json!({}))?;
        }
        if job.index_changed && result.is_ok() {
            event(web, "library.index.progress", json!({}))?;
        }
        if job.index_controls
            && let Ok((v, _)) = &mut result
        {
            let private = v.as_object_mut().and_then(|o| o.remove("_schedule"));
            if let Some(s) = private.as_ref().or_else(|| v.get("schedule"))
                && s.get("delayMilliseconds").is_some()
            {
                self.archives.automatic = s["nextAt"]
                    .as_str()
                    .and_then(|d| chrono::DateTime::parse_from_rfc3339(d).ok())
                    .and_then(|d| {
                        if s["automatic"] != true || s["held"] == true {
                            return None;
                        }
                        let seconds = (d.timestamp() - workspace::automation::now()).max(1) as u64;
                        std::time::Instant::now()
                            .checked_add(Duration::from_secs(seconds))
                            .map(|at| (at, job.epoch))
                    });
            }
            if job.index_page && job.id.is_empty() && v["idle"] == true {
                return Ok(());
            }
        }
        if job.history || job.maintenance {
            let running = result.as_ref().is_ok_and(|(v, _)| v["running"] == true);
            self.archives.due = running.then(|| std::time::Instant::now() + Duration::from_secs(2));
            if job.maintenance {
                if result.is_ok() {
                    event(web, "library.history.progress", json!({}))?
                }
                return Ok(());
            }
        }
        if job.index_page {
            let mut phase = "attention";
            if let Ok((v, _)) = &result {
                phase = "completed";
                if v["state"]["complete"] == false
                    && let Some(run) = v["state"]["runId"].as_str()
                {
                    phase = "running";
                    self.archives.page = Some(NextPage {
                        epoch: job.epoch,
                        revision: job.revision,
                        run: run.into(),
                        automatic: job.automatic,
                        at: std::time::Instant::now()
                            + Duration::from_millis(v["delay"].as_u64().unwrap_or(3000)),
                    });
                }
            }
            event(web, "library.index.progress", json!({"state":phase}))?;
            if job.id.is_empty() {
                return Ok(());
            }
        }
        let mut answer = result.map(|(mut v, review)| {
            if job.index_page {
                crate::library::index::original_admission(&mut v);
            }
            self.guides_state.status(&mut v);
            if v.get("meaningAvailable").is_some()
                && self.archives.page.as_ref().is_some_and(|p| {
                    v["state"]["runId"] == p.run
                        && p.epoch == job.epoch
                        && p.revision == job.revision
                })
            {
                crate::library::index::original_running(&mut v);
            }
            if review.is_some() {
                self.archives.review = review
            }
            v
        });
        if job.load_records {
            let result =
                answer.and_then(|data| self.accept_shelf(web, data, job.epoch, job.revision));
            return reply(web, &job.id, result);
        }
        if let Ok(v) = &mut answer {
            self.journal_answer(web, job.trial.take(), v)?;
        }
        if let Some(q) = job.query.take()
            && let Ok(v) = &answer
        {
            self.feedback = Some(q.cited(v));
        }
        if job.open
            && let Ok(v) = &answer
        {
            let opened = (|| {
                use windows_sys::Win32::UI::Shell::ShellExecuteW;
                let root = site(&self.settings.value)?;
                let url = Site::parse(&root)
                    .ok_or(INVALID)?
                    .ticket(v["number"].as_u64().ok_or(INVALID)?);
                if !web.confirming(&job.id, || {
                    win.confirm(&format!(
                        "Ouvrir cette fiche dans le navigateur par défaut ?\n{url}"
                    ))
                }) {
                    return Ok(json!({"opened":false}));
                }
                if policy::profile() != self.profile
                    || policy::blocked()
                    || job.epoch != policy::generation()
                    || web.local_source().is_none()
                    || read(&work::local(false)?)? != self.archives.source
                {
                    return Err(STALE);
                }
                let url = wide(&url);
                // SAFETY: constructed from the configured HTTPS site and verified numeric ticket only.
                let ret = unsafe {
                    ShellExecuteW(
                        win.hwnd,
                        w!("open"),
                        url.as_ptr(),
                        null(),
                        null(),
                        SW_SHOWNORMAL,
                    )
                };
                if ret as isize <= 32 {
                    return Err("Ouverture de la fiche impossible.");
                }
                Ok(json!({"opened":true}))
            })();
            return reply(web, &job.id, opened);
        }
        if job.apply && answer.is_ok() {
            event(web, "library.changed", json!({"imported":true}))?;
            event(web, "library.history.progress", json!({}))?
        }
        reply(web, &job.id, answer)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn connection_is_only_an_offline_scope_and_rejects_sensitive_or_ambiguous_urls() {
        let mut s = preferences::defaults();
        for bad in [
            "http://fixture.invalid",
            "https://user@fixture.invalid",
            "https://fixture.invalid/front/login.php",
            "https://fixture.invalid/?x=y",
            "https://fixture.invalid/a/../b",
        ] {
            s["portalUrl"] = json!(bad);
            assert!(connection(&s).is_err())
        }
        s["portalUrl"] = json!("https://fixture.invalid/glpi/front/ticket.php");
        assert_eq!(
            site(&connection(&s).unwrap()).unwrap(),
            "https://fixture.invalid/glpi"
        );
        assert_eq!(connection(&s).unwrap().as_object().unwrap().len(), 4);
    }
}
