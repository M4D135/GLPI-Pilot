//! Fixed dialog boundaries. The page supplies choices and the active run id,
//! never a source path, installation, answer, mark, or export payload.
use super::*;
use std::path::Path;
use std::thread::{self, JoinHandle};

pub(super) struct Job {
    request: String,
    stop: Arc<AtomicBool>,
    worker: Option<JoinHandle<Local<Output>>>,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
    }
}
impl super::super::State {
    pub(in crate::ui::original) fn exam_pending(&self, id: &str) -> bool {
        self.exam
            .pending
            .as_ref()
            .is_some_and(|job| job.request == id)
    }
    pub(in crate::ui::original) fn cancel_exam(&mut self, id: &str) {
        if self.exam_pending(id) {
            self.exam.pending = None;
        }
    }
}

impl super::State {
    pub(super) fn open_file(
        &mut self,
        path: Option<&Path>,
        check: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        let Some(path) = path else {
            return Ok(json!({"cancelled":true}));
        };
        check()?;
        let name = path.file_name().and_then(|n| n.to_str()).ok_or(MISSING)?;
        let zip = name.to_ascii_lowercase().ends_with(".zip");
        let p = metrics::file_path(
            path.to_str().ok_or(MISSING)?,
            if zip { "zip" } else { "json" },
        )?;
        team::directory(p.parent().ok_or(MISSING)?)?;
        let bytes =
            team::read(p, if zip { 32 * 1024 * 1024 } else { 1024 * 1024 }).map_err(|_| MISSING)?;
        check()?;
        self.load(name, &bytes, false)
    }
    fn enqueue(&mut self, id: &str, scope: &Scope, rev: u64, a: &Value) -> Local<Value> {
        let Some(turn) = self.prepare(a, scope.role, rev)? else {
            return self.done(a);
        };
        let scope = scope.clone();
        let stop = Arc::new(AtomicBool::new(false));
        let flag = stop.clone();
        let worker = thread::Builder::new()
            .name("Relais-banc".into())
            .spawn(move || {
                let check = || {
                    if flag.load(Ordering::Acquire) {
                        Err(STOP)
                    } else {
                        scope.check()
                    }
                };
                turn.run(&scope, check)
            })
            .map_err(|_| team::IO)?;
        self.pending = Some(Job {
            request: id.to_owned(),
            stop,
            worker: Some(worker),
        });
        Ok(Value::Null)
    }
}

pub(super) fn save(raw: &[u8], path: Option<&Path>, check: impl Fn() -> Local<()>) -> Local<Value> {
    let Some(path) = path else {
        return Ok(json!({"cancelled":true,"path":""}));
    };
    let file = path.to_str().ok_or(team::IO)?;
    let target = metrics::file_path(file, "json")?;
    check()?;
    team::write_checked(target, raw, false, check)?;
    Ok(json!({"cancelled":false,"path":file}))
}
fn export(scope: &Scope, win: &Window, raw: &[u8], template: bool) -> Local<Value> {
    scope.check()?;
    let (name, label) = if template {
        (
            "banc-questions.json",
            "Questions du banc (*.json)\0*.json\0",
        )
    } else {
        (
            "rapport-a-transmettre.json",
            "Rapport du banc (*.json)\0*.json\0",
        )
    };
    let path = match files::dialog(win, Some("json"), name, label) {
        Ok(path) => {
            scope.check()?;
            win.confirm(&format!(
                "Enregistrer ce fichier JSON sur le poste ?\n{}",
                path.display()
            ))
            .then_some(path)
        }
        Err(CANCELLED) => None,
        Err(e) => return Err(e),
    };
    save(raw, path.as_deref(), || scope.check())
}
impl Host {
    pub(in crate::ui::original) fn local_bench(
        &mut self,
        win: &Window,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        allowed(self.profile.active())?;
        self.journal.bind(self.journal_scope()?)?;
        let scope = self.journal.scope.as_ref().ok_or(CLOSED)?;
        let state = &mut self.journal.exam;
        let rev = self.revision;
        let check = || scope.check();
        let v = match op {
            "relais.bench.save" => return export(scope, win, state.report(rev)?, false),
            "relais.bench.template" => {
                return export(scope, win, bench::template().as_bytes(), true);
            }
            "relais.bench.load" => {
                let path = match files::dialog(
                    win,
                    None,
                    "",
                    "Questions du banc (*.json) ou exercices fictifs (*.zip)\0*.json;*.zip\0",
                ) {
                    Ok(path) => Some(path),
                    Err(CANCELLED) => None,
                    Err(e) => return Err(e),
                };
                state.open_file(path.as_deref(), check)?
            }
            "relais.bench.starter" => state.load(
                "Questions de démarrage",
                bench::template().as_bytes(),
                false,
            )?,
            "relais.bench.generate" | "relais.bench.exam" => {
                let db = Sources::open(scope, false)?;
                state.generate(&db.db, op == "relais.bench.exam", a, || {
                    if policy::blocked() || policy::generation() != scope.epoch {
                        Role::User
                    } else {
                        policy::profile().active()
                    }
                })?
            }
            "relais.bench.start" => return state.start(scope, rev, a, check),
            "relais.bench.next" => return state.enqueue(id, scope, rev, a),
            "relais.bench.finish" => return state.finish(scope, rev, a, check),
            _ => return Err(UNAVAILABLE),
        };
        check()?;
        if v["cancelled"] == false {
            self.journal.bank = Default::default();
        }
        Ok(v)
    }
    pub(in crate::ui::original) fn exam_tick(&mut self, web: &Original) -> Result<()> {
        if !self
            .journal
            .exam
            .pending
            .as_ref()
            .and_then(|j| j.worker.as_ref())
            .is_some_and(JoinHandle::is_finished)
        {
            return Ok(());
        }
        let Some(mut job) = self.journal.exam.pending.take() else {
            return Ok(());
        };
        let Some(worker) = job.worker.take() else {
            return Ok(());
        };
        let value = worker.join().unwrap_or(Err(team::IO)).and_then(|out| {
            let scope = self.journal_scope()?;
            if self.journal.scope.as_ref() != Some(&scope) || web.local_source().is_none() {
                return Err(CHANGED);
            }
            self.journal
                .exam
                .commit(out, self.revision, || scope.check())
        });
        if web.local_source().is_some() {
            reply(web, &job.request, value)?;
        }
        Ok(())
    }
}
