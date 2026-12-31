//! An indexing run owns its redb handle until the last transaction completes.
//! A short lock protects only the counters and choice of next guide.
use super::*;
use std::sync::{
    Arc, Mutex,
    atomic::{AtomicBool, Ordering},
};
const NOT_WAITING: &str = "Ce guide n’est plus dans la file.";
const CANCELLED: &str = "Préparation arrêtée. Les passages et les lots terminés sont conservés ; vous pouvez reprendre.";

pub(crate) struct Progress {
    waiting: VecDeque<String>,
    total: usize,
    completed: usize,
    priority: String,
    current: String,
    issues: Vec<Value>,
    state: &'static str,
    message: String,
    importing: bool,
    phase: &'static str,
}
impl Progress {
    pub(crate) fn new(hub: &Hub, ids: &[String]) -> Result<Self> {
        if ids.iter().any(|id| hub.guide(id).is_err()) {
            return Err("Document introuvable.");
        }
        let mut queue =
            Queue::start(hub, "").map_err(|_| "Activez au moins un document à préparer.")?;
        if !ids.is_empty() {
            queue.waiting.retain(|id| ids.contains(id));
        }
        if queue.waiting.is_empty() {
            return Err("Activez au moins un document à préparer.");
        }
        Ok(Self {
            total: queue.waiting.len(),
            waiting: queue.waiting,
            completed: 0,
            priority: String::new(),
            current: String::new(),
            issues: vec![],
            state: "working",
            message: "Préparation de l’index lexical.".into(),
            importing: false,
            phase: "",
        })
    }
    pub(crate) fn priority(&mut self, id: &str) -> Result<Value> {
        if self.state != "working" || !self.waiting.iter().any(|key| key == id) {
            return Err(NOT_WAITING);
        }
        self.priority = id.into();
        Ok(json!({"queued":true}))
    }
    pub(crate) fn view(&self) -> Value {
        json!({"waiting":self.waiting,"priority":self.priority,"state":self.state,"phase":if !self.phase.is_empty(){self.phase}else if self.importing{"import"}else if self.current.is_empty(){""}else{"index"},
        "documentId":self.current,"completed":self.completed,"total":self.total,"message":self.message,"issues":self.issues})
    }
    pub(in crate::guides) fn claim(&mut self) -> Option<String> {
        if self.state != "working" || !self.current.is_empty() {
            return None;
        }
        let at = self
            .waiting
            .iter()
            .position(|k| k == &self.priority)
            .unwrap_or_default();
        self.priority.clear();
        let id = self.waiting.remove(at)?;
        self.current.clone_from(&id);
        Some(id)
    }
    fn finish(&mut self, state: &'static str, message: &'static str) {
        self.state = state;
        self.message = message.into();
        self.importing = false;
        self.phase = "";
        self.waiting.clear();
        self.priority.clear();
        self.current.clear();
    }
}

pub(crate) struct Job {
    state: Arc<Mutex<Progress>>,
    stop: Arc<AtomicBool>,
    worker: Option<std::thread::JoinHandle<()>>,
    pub(crate) snapshot: Value,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.stop();
    }
}
impl Hub {
    fn accept_file(&mut self, candidate: &Candidate, role: &impl Fn() -> Role) -> Result<()> {
        check_scope(role(), self.role)?;
        let bytes = local_read(&candidate.path, MAX_FILE)?;
        let mut guide = candidate.guide.clone();
        if bytes.len() != guide.size || hash(&bytes) != guide.hash {
            return Err(
                "Le fichier a changé depuis l’aperçu. Vérifiez le nouveau document avant import.",
            );
        }
        let mut catalog = self.catalog.clone();
        catalog.fits(&guide)?;
        guide.imported = team::stamp();
        let id = guide.id.clone();
        catalog.items.push(guide);
        self.save(
            catalog,
            &[Blob {
                id: &id,
                kind: "src",
                data: &bytes,
            }],
            &[],
            role,
        )
    }
}
impl Job {
    pub(crate) fn start(
        hub: Hub,
        ids: &[String],
        role: impl Fn() -> Role + Send + 'static,
    ) -> Result<Self> {
        let progress = Progress::new(&hub, ids)?;
        Self::run(hub, progress, vec![], role)
    }
    pub(crate) fn import(
        hub: Hub,
        batch: Selection,
        role: impl Fn() -> Role + Send + 'static,
    ) -> Result<Self> {
        if batch.bind != hub.bound()
            || batch.files.is_empty()
            || batch.created.elapsed() > Duration::from_secs(300)
        {
            return Err(EXPIRED);
        }
        let progress = Progress {
            waiting: VecDeque::new(),
            total: batch.files.len(),
            completed: 0,
            priority: String::new(),
            current: String::new(),
            issues: vec![],
            state: "working",
            message: String::new(),
            importing: true,
            phase: "",
        };
        Self::run(hub, progress, batch.files, role)
    }
    fn run(
        mut hub: Hub,
        initial: Progress,
        files: Vec<Candidate>,
        role: impl Fn() -> Role + Send + 'static,
    ) -> Result<Self> {
        let state = Arc::new(Mutex::new(initial));
        let snapshot = hub.original("relais.documents.status", &Value::Null, &role)?;
        let stop = Arc::new(AtomicBool::new(false));
        let progress = state.clone();
        let token = stop.clone();
        let worker = std::thread::Builder::new()
            .name("guides".into())
            .spawn(move || {
                let current = || {
                    if token.load(Ordering::Acquire) {
                        Role::User
                    } else {
                        role()
                    }
                };
                let lock = || progress.lock().unwrap_or_else(|e| e.into_inner());
                if !files.is_empty(){
                    // A rejected file does not discard another confirmed source.
                    // Publish each blob and its metadata in one transaction. Never
                    // interpret an empty accepted batch as "all enabled guides".
                    let mut accepted=VecDeque::new();
                    for (i,candidate) in files.iter().enumerate(){
                        if current()!=hub.role{
                            lock().finish("cancelled",CANCELLED);
                            return;
                        }
                        let name=&candidate.guide.name;
                        {
                            let mut p=lock();
                            p.message=format!("Lot {}/{} · Lecture de « {name} ».",i/40+1,files.len().div_ceil(40));
                            p.current.clear();
                            p.completed=i;
                        }
                        let result=hub.accept_file(candidate,&current);
                        if current()!=hub.role{
                            lock().finish("cancelled",CANCELLED);
                            return;
                        }
                        let mut p=lock();
                        match result{
                            Ok(())=>{
                                p.completed=i+1;
                                p.current.clone_from(&candidate.guide.id);
                                p.message="Texte original importé et disponible pour la recherche.".into();
                                accepted.push_back(candidate.guide.id.clone());
                            }
                            Err(message)=>p.issues.push(json!({"name":name,"message":message}))
                        }
                    }
                    let mut p=lock();
                    p.importing=false;
                    p.current.clear();
                    p.total=accepted.len();
                    p.completed=0;
                    p.waiting=accepted;
                    p.message="Préparation de l’index lexical.".into();
                }
                loop {
                    if current() != hub.role {
                        lock().finish("cancelled", CANCELLED);
                        break;
                    }
                    let id = lock().claim();
                    let Some(id) = id else {
                        let mut p = lock();
                        let message = if p.issues.is_empty() {
                            "Préparation terminée. Consultez l’état d’analyse et d’indexation de chaque document."
                        } else {
                            "Préparation terminée avec des éléments à vérifier ; les autres documents restent disponibles."
                        };
                        p.finish("done", message);
                        break;
                    };
                    let (completed,total)={let p=lock();(p.completed,p.total)};
                    let result=hub.prepare(&id,current).and_then(|_|{
                        hub.prepare_models(&id,current,|phase,count,size,message|{
                            let mut p=lock();
                            p.phase=phase;
                            p.total=size;
                            p.completed=count;
                            p.message=message;
                        })
                    });
                    if current() != hub.role {
                        lock().finish("cancelled", CANCELLED);
                        break;
                    }
                    let mut p = lock();
                    if let Err(message) = result {
                        let name = hub.guide(&id).map_or("Guide", |item| item.name.as_str());
                        p.issues.push(json!({"name":name,"message":message}));
                    }
                    p.current.clear();
                    p.phase="";
                    p.completed=completed+1;
                    p.total=total;
                    p.message="Préparation de l’index lexical.".into();
                }
            })
            .map_err(|_| IO)?;
        Ok(Self {
            state,
            stop,
            worker: Some(worker),
            snapshot,
        })
    }
    pub(crate) fn view(&self) -> Value {
        self.state.lock().unwrap_or_else(|e| e.into_inner()).view()
    }
    pub(crate) fn busy(&self) -> bool {
        self.worker.as_ref().is_some_and(|w| !w.is_finished())
    }
    pub(crate) fn priority(&self, id: &str) -> Result<Value> {
        self.state.lock().map_err(|_| IO)?.priority(id)
    }
    pub(crate) fn cancel(&mut self) -> Value {
        self.stop();
        json!({"cancelled":true})
    }
    pub(crate) fn stop(&mut self) {
        self.stop.store(true, Ordering::Release);
        if let Some(worker) = self.worker.take()
            && worker.join().is_err()
        {
            self.state
                .lock()
                .unwrap_or_else(|e| e.into_inner())
                .finish("failed", "La préparation a échoué. Les documents déjà importés restent conservés ; vous pouvez reprendre.");
        }
    }
}
