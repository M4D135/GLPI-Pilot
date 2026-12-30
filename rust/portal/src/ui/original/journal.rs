//! Explicit, site-scoped trials. Only the operator's question, timing and
//! optional judgement are private. The original interface gets a redacted report.
use super::*;
use crate::{
    site::Site,
    workspace::{self, trial::recording::Recorder},
};
use std::path::PathBuf;

pub(super) const OPS: &[&str] = &[
    "relais.journal.status",
    "relais.journal.start",
    "relais.journal.mark",
    "relais.journal.stop",
    "relais.journal.review",
    "relais.journal.save",
    "relais.journal.replay",
    "relais.journal.delete",
];
const CLOSED: &str = "Déverrouillez le poste, fermez la simulation et sélectionnez une source pour tenir un journal d’essai.";
const STOPPED: &str = "L’essai s’est arrêté. Cette question n’a pas pu être enregistrée. Les questions déjà validées restent sur le poste.";
const CANCELLED: &str = "Choix annulé.";
fn now() -> u64 {
    workspace::automation::now().max(0) as u64
}

#[derive(PartialEq)]
struct Scope {
    home: String,
    role: Role,
    epoch: i64,
    source: Vec<u8>,
    base: PathBuf,
}
impl Scope {
    fn check(&self) -> Local<()> {
        if policy::blocked()
            || policy::generation() != self.epoch
            || policy::profile().active() != self.role
            || self.role == Role::User
            || archives::read(&self.base)?.as_deref() != Some(&self.source)
        {
            return Err(PROFILE);
        }
        Ok(())
    }
}
pub(super) struct Capture {
    trial: String,
    question: String,
    started: Instant,
}
#[derive(Default)]
pub(super) struct State {
    scope: Option<Scope>,
    recorder: Recorder,
    status: Value,
    bank: demo::banc::State,
}
impl State {
    pub(super) fn active(&self) -> bool {
        self.recorder.active_id().is_some()
    }
    pub(super) fn view(&self) -> Value {
        // An expired or externally replaced recording may still have a cached
        // active view. Never publish that view after consent has been lost.
        if self.status.is_null() || (self.status["recording"] == true && !self.active()) {
            json!({"recording":false,"unavailable":true})
        } else {
            self.status.clone()
        }
    }
    pub(super) fn capture(&self, op: &str, a: &Value) -> Option<Capture> {
        if !matches!(op, "library.relais.ask" | "relais.agent.ask") {
            return None;
        }
        let trial = self.recorder.active_id()?.to_owned();
        Some(Capture {
            trial,
            question: a["question"].as_str()?.to_owned(),
            started: Instant::now(),
        })
    }
    fn save(&mut self, turn: Capture, v: &mut Value) -> Local<()> {
        if self.recorder.active_id() != Some(turn.trial.as_str())
            || !v.is_object()
            || v["mode"] == "memory"
        {
            return Ok(());
        }
        let scope = self.scope.as_ref().ok_or(CLOSED)?;
        scope.check()?;
        let db = workspace::Store::open(&scope.base, &scope.home, scope.role)?;
        let (number, status) = db.recording(
            &mut self.recorder,
            || scope.check(),
            |r, j| {
                let n = r.answered(
                    j,
                    &turn.trial,
                    &turn.question,
                    turn.started.elapsed().as_millis() as u64,
                    v,
                    now(),
                )?;
                Ok((n, r.status(j)?))
            },
        )?;
        self.status = status;
        v["journal"] = json!(number);
        v["essai"] = json!(turn.trial);
        Ok(())
    }
    fn bind(&mut self, scope: Scope) -> Local<()> {
        scope.check()?;
        if self.scope.as_ref() != Some(&scope) {
            *self = Self {
                scope: Some(scope),
                ..Default::default()
            };
        }
        Ok(())
    }
}
fn permitted(role: Role, blocked: bool, demo: bool) -> bool {
    role != Role::User && !blocked && !demo
}
impl Host {
    fn journal_scope(&self) -> Local<Scope> {
        let role = self.profile.active();
        if !permitted(role, policy::blocked(), self.demo.is_some())
            || self.check
            || self.change
            || policy::profile() != self.profile
        {
            return Err(CLOSED);
        }
        let source = self.archives.source.as_ref().ok_or(CLOSED)?;
        let home = Site::parse(&archives::site(&self.settings.value)?)
            .ok_or(CLOSED)?
            .home()
            .to_owned();
        Ok(Scope {
            home,
            role,
            epoch: policy::generation(),
            source: source.clone(),
            base: work::local(false)?,
        })
    }
    fn invalidate_journal(&mut self, web: &Original) -> Result<()> {
        self.journal = State::default();
        if web.local_source().is_some() {
            event(web, "relais.journal.changed", self.journal.view())?;
        }
        Ok(())
    }
    pub(super) fn journal_tick(&mut self, web: &Original) -> Result<()> {
        let Some(scope) = self.journal.scope.as_ref() else {
            return Ok(());
        };
        if policy::blocked()
            || self.change
            || self.demo.is_some()
            || policy::generation() != scope.epoch
            || self.profile.active() != scope.role
            || self.archives.source.as_ref() != Some(&scope.source)
            || web.local_source().is_none()
        {
            return self.invalidate_journal(web);
        } else if self.journal.recorder.expire(now()) {
            if self
                .journal_update("relais.journal.status", &Value::Null)
                .is_err()
            {
                self.journal = State::default();
            }
            event(web, "relais.journal.changed", self.journal.view())?;
        }
        Ok(())
    }
    pub(super) fn journal_answer(
        &mut self,
        web: &Original,
        turn: Option<Capture>,
        v: &mut Value,
    ) -> Result<()> {
        let Some(turn) = turn else { return Ok(()) };
        if self.journal.recorder.active_id() != Some(turn.trial.as_str()) {
            return Ok(());
        }
        if web.local_source().is_none()
            || self.journal_scope().ok().as_ref() != self.journal.scope.as_ref()
        {
            return self.invalidate_journal(web);
        }
        if self.journal.save(turn, v).is_err() {
            self.journal = State {
                status: json!({"recording":false,"notice":STOPPED}),
                ..Default::default()
            };
        }
        event(web, "relais.journal.changed", self.journal.view())
    }
    fn journal_update(&mut self, op: &str, a: &Value) -> Local<Value> {
        let scope = self.journal.scope.as_ref().ok_or(CLOSED)?;
        let store = workspace::Store::open(&scope.base, &scope.home, scope.role)?;
        let at = now();
        self.journal.recorder.expire(at);
        let (result, status) = store.recording(
            &mut self.journal.recorder,
            || scope.check(),
            |r, j| {
                let value = match op {
                    "relais.journal.status" => r.status(j)?,
                    "relais.journal.start" => r.start(j, a, at)?,
                    "relais.journal.mark" => r.mark(j, a, at, |id| {
                        scope.check()?;
                        crate::library::Library::open(
                            &scope.base,
                            scope.home.trim_end_matches('/'),
                            scope.role,
                        )?
                        .has_ticket(id)
                    })?,
                    "relais.journal.stop" => r.stop(j, at)?,
                    "relais.journal.review" | "relais.journal.save" => r.review(j, a)?,
                    "relais.journal.replay" => r.replay(j, a)?,
                    "relais.journal.delete" => r.delete(j, a)?,
                    _ => return Err(UNAVAILABLE),
                };
                Ok((value, r.status(j)?))
            },
        )?;
        self.journal.status = status;
        Ok(result)
    }
    pub(super) fn journal_action(&mut self, win: &Window, op: &str, a: &Value) -> Local<Value> {
        if let Err(e) = self
            .journal_scope()
            .and_then(|scope| self.journal.bind(scope))
        {
            self.journal = State::default();
            if op == "relais.journal.status" {
                return Ok(self.journal.view());
            }
            return Err(e);
        }
        let mut value = self.journal_update(op, a)?;
        match op {
            "relais.journal.status" if a["bench"] == true => {
                let scope = self.journal.scope.as_ref().ok_or(CLOSED)?;
                if let Some(set) =
                    self.journal
                        .bank
                        .replay_view(&scope.home, scope.role, self.revision)
                {
                    value["benchSet"] = set;
                }
                Ok(value)
            }
            "relais.journal.replay" => {
                let scope = self.journal.scope.as_ref().ok_or(CLOSED)?;
                self.journal.bank.load(
                    &scope.home,
                    scope.role,
                    self.revision,
                    &crate::analytics::bytes(&value, 1024 * 1024)?,
                    "Journal d’essai",
                )
            }
            "relais.journal.delete" => {
                self.journal.bank = Default::default();
                Ok(value)
            }
            "relais.journal.save" => {
                self.journal_export(win, value["report"].as_str().ok_or(team::IO)?.as_bytes())
            }
            _ => Ok(value),
        }
    }
    fn journal_export(&self, win: &Window, bytes: &[u8]) -> Local<Value> {
        let scope = self.journal.scope.as_ref().ok_or(CLOSED)?;
        scope.check()?;
        let path = match files::dialog(
            win,
            Some("json"),
            "rapport-essai.json",
            "Rapport sans texte privé (*.json)\0*.json\0",
        ) {
            Ok(p) => p,
            Err(CANCELLED) => return Ok(json!({"cancelled":true,"path":""})),
            Err(e) => return Err(e),
        };
        let file = path.to_str().ok_or(team::IO)?;
        let target = metrics::file_path(file, "json")?;
        if !win.confirm(&format!(
            "Enregistrer le rapport sans texte privé ?\n{file}"
        )) {
            return Ok(json!({"cancelled":true,"path":""}));
        }
        team::write_checked(target, bytes, false, || scope.check())?;
        Ok(json!({"cancelled":false,"path":file}))
    }
    pub(super) fn local_bench(&mut self, win: &Window, op: &str, args: &Value) -> Local<Value> {
        self.journal.bind(self.journal_scope()?)?;
        let scope = self.journal.scope.as_ref().ok_or(CLOSED)?;
        let (role, rev) = (scope.role, self.revision);
        let bank = &mut self.journal.bank;
        match op {
            "relais.bench.save" => {
                let report = bank.report(&scope.home, rev, role)?;
                self.journal_export(win, &report)
            }
            "relais.bench.template" => self.journal_export(win, bench::template().as_bytes()),
            "relais.bench.starter" => bank.load(
                &scope.home,
                role,
                rev,
                bench::template().as_bytes(),
                "Questions de démarrage",
            ),
            "relais.bench.load" => {
                let path = match files::dialog(win, None, "", "Questions JSON\0*.json\0") {
                    Ok(path) => path,
                    Err(CANCELLED) => return Ok(json!({"cancelled":true})),
                    Err(e) => return Err(e),
                };
                scope.check()?;
                let path = metrics::file_path(path.to_str().ok_or(team::IO)?, "json")?;
                let data = team::read(path, 1024 * 1024)?;
                scope.check()?;
                bank.load(&scope.home, role, rev, &data, "Questions JSON")
            }
            "relais.bench.start"
            | "relais.bench.next"
            | "relais.bench.finish"
            | "relais.bench.generate"
            | "relais.bench.exam" => {
                let db = (bank.uses_library()
                    || matches!(op, "relais.bench.generate" | "relais.bench.exam"))
                .then(|| {
                    crate::library::Library::open(
                        &scope.base,
                        scope.home.trim_end_matches('/'),
                        role,
                    )
                })
                .transpose()?;
                let current = || {
                    if policy::blocked() || policy::generation() != scope.epoch {
                        Role::User
                    } else {
                        policy::profile().active()
                    }
                };
                let source = db.as_ref().map(|db| (db, &current as &dyn Fn() -> Role));
                let value = bank.step(&scope.home, role, rev, op, args, source)?;
                scope.check()?;
                Ok(value)
            }
            _ => Err(UNAVAILABLE),
        }
    }
}

#[cfg(test)]
mod tests;
