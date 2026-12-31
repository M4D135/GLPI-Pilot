//! Single-use approval, cancellation and commit for an external tour provider.
//! The network worker owns immutable, derived requests. No WebView handles,
//! browser session, saved files, or locks travel to the worker.
use super::*;
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};
use url::Url;
const STOP: &str = "La demande au fournisseur a été interrompue.";
const BUSY: &str = "Une demande de tournée est déjà en cours.";
const CHANGE: &str = "Le relevé ou la tournée a changé. Relancez la demande.";
struct Task {
    plan: providers::Prepared,
    seal: String,
}
struct Outcome {
    tour: Value,
    provider: String,
    routing: bool,
    seal: String,
}
pub(super) struct Job {
    id: String,
    revision: u64,
    epoch: i64,
    version: u64,
    root: std::path::PathBuf,
    cancelled: Arc<AtomicBool>,
    handle: Option<JoinHandle<Local<Outcome>>>,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.cancelled.store(true, Ordering::Release)
    }
}
struct Connection<'a> {
    urls: BTreeSet<&'a str>,
    check: &'a dyn Fn() -> Local<()>,
}
impl providers::Get for Connection<'_> {
    fn get(&mut self, raw: &str, maximum: usize) -> Local<Vec<u8>> {
        if !self.urls.remove(raw) {
            return Err(STOP);
        }
        let url = Url::parse(raw).map_err(|_| STOP)?;
        catalogue::download::terrain(&url, maximum, self.check)
    }
}
impl Task {
    fn run(self, check: impl Fn() -> Local<()>) -> Local<Outcome> {
        check()?;
        let provider = self.plan.consent_endpoint().to_owned();
        let routing = self.plan.routing();
        let urls = self
            .plan
            .urls()
            .into_iter()
            .map(str::to_owned)
            .collect::<Vec<_>>();
        let mut transport = Connection {
            urls: urls.iter().map(String::as_str).collect(),
            check: &check,
        };
        let tour = providers::execute(self.plan, true, &provider, &mut transport, &check)?;
        check()?;
        Ok(Outcome {
            tour,
            provider,
            routing,
            seal: self.seal,
        })
    }
}
fn seal(ctx: &Context<'_>, src: &Source, tour: &Value, db: &journal::Register) -> Local<String> {
    let file = ctx.file.ok_or(source::MISSING)?;
    let bytes = serde_json::to_vec(&(
        ctx.revision,
        file.observation_id,
        ctx.effective,
        &src.rows,
        &src.info,
        src.stamp.as_str(),
        tour,
        db,
    ))
    .map_err(|_| team::IO)?;
    Ok(crate::hash(bytes))
}
fn current(ctx: &Context<'_>, root: &Path, key: &str) -> Local<Source> {
    Source::read(ctx, key, &overrides::Snapshot::open(root)?.load()?)
}
impl Book {
    pub(in crate::ui::original::records_cache::terrain_book) fn provider(
        &mut self,
        ctx: &Context<'_>,
        access: Access<'_>,
        request: (&str, &str),
        a: &Value,
        guard: impl Fn() -> Local<()>,
        confirm: impl FnOnce(&str) -> bool,
    ) -> Local<Value> {
        if ctx.role == Role::User {
            return Err(personal::DENIED);
        }
        guard()?;
        if self.tours.job.is_some() {
            return Err(BUSY);
        }
        let root = access.root.ok_or(PROFILE)?;
        revision(ctx, a)?;
        let mut next = self.tours.session.clone();
        let (id, op) = request;
        let epoch = policy::generation();
        let task = journal::transact(Some(root), &mut self.tours.exercise, &guard, |db| {
            db.restore(&mut next)?;
            let t = next.checked(a)?;
            let src = current(ctx, root, access.source)?;
            let plan = providers::prepare(&t, ctx, &src, a, op == "terrain.tours.route")?;
            Ok((
                Task {
                    plan,
                    seal: seal(ctx, &src, &t, db)?,
                },
                false,
            ))
        })?;
        guard()?;
        if !confirm(task.plan.dialog()) {
            return Ok(json!({"cancelled":true}));
        }
        guard()?;
        journal::transact(Some(root), &mut self.tours.exercise, &guard, |db| {
            let src = current(ctx, root, access.source)?;
            if seal(ctx, &src, &next.checked(a)?, db)? != task.seal {
                return Err(CHANGE);
            }
            Ok(((), false))
        })?;
        let cancelled = Arc::new(AtomicBool::new(false));
        let flag = cancelled.clone();
        let handle = thread::Builder::new()
            .name("GLPI-Pilot-terrain".into())
            .spawn(move || {
                let start = Instant::now();
                task.run(|| {
                    if flag.load(Ordering::Acquire)
                        || start.elapsed() >= Duration::from_secs(120)
                        || policy::blocked()
                        || policy::generation() != epoch
                    {
                        Err(STOP)
                    } else {
                        Ok(())
                    }
                })
            })
            .map_err(|_| team::IO)?;
        self.tours.job = Some(Job {
            id: id.to_owned(),
            revision: ctx.revision,
            epoch,
            version: next.version,
            root: root.to_owned(),
            cancelled,
            handle: Some(handle),
        });
        self.tours.session = next;
        Ok(Value::Null)
    }
    pub(in crate::ui::original) fn provider_pending(&self, id: &str) -> bool {
        self.tours.job.as_ref().is_some_and(|j| j.id == id)
    }
    pub(in crate::ui::original) fn provider_cancel(&mut self, id: &str) {
        if self.provider_pending(id) {
            self.tours.job = None
        }
    }
    fn accept_provider(
        &mut self,
        ctx: &Context<'_>,
        key: &str,
        job: &Job,
        mut output: Outcome,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        let mut next = self.tours.session.clone();
        let now = team::stamp();
        let result = journal::transact(Some(&job.root), &mut self.tours.exercise, guard, |db| {
            let original = next.draft.as_ref().ok_or(CHANGE)?;
            let src = current(ctx, &job.root, key)?;
            if job.version != next.version || seal(ctx, &src, original, db)? != output.seal {
                return Err(CHANGE);
            }
            if output.routing {
                document::edited(
                    &mut output.tour,
                    &now,
                    "Modification du planning après validation",
                )?;
            }
            let segments = rows(&output.tour, "roadLegs")?.len();
            let forecasts = rows(&output.tour, "weather")?.len();
            next.replace(Some(output.tour), true)?;
            db.keep(&mut next, &now)?;
            Ok((
                json!({"state":next.state(ctx),"segments":segments,"forecasts":forecasts,"provider":output.provider}),
                true,
            ))
        })?;
        self.tours.session = next;
        Ok(result)
    }
}
impl Host {
    pub(in crate::ui::original) fn provider_tick(&mut self, web: &Original) -> Result<()> {
        let Some(pending) = self.terrain_book.tours.job.as_ref() else {
            return Ok(());
        };
        let invalid = web.local_source().is_none()
            || self.revision != pending.revision
            || policy::generation() != pending.epoch
            || policy::blocked()
            || self.demo.is_some()
            || self.change
            || self.power.sleeping()
            || self.records_cache.testing()
            || pending.version != self.terrain_book.tours.session.version;
        if !invalid && !pending.handle.as_ref().is_some_and(JoinHandle::is_finished) {
            return Ok(());
        }
        let Some(mut job) = self.terrain_book.tours.job.take() else {
            return Ok(());
        };
        let result = (|| {
            if invalid {
                return Err(CHANGE);
            }
            let data = job.handle.take().ok_or(STOP)?.join().map_err(|_| STOP)??;
            self.check_live_grid(web)?;
            let file = self.records_cache.file.as_ref();
            let role = self.profile.active();
            let ctx = Context {
                role,
                revision: self.revision,
                saved: &self.settings.value["cities"],
                effective: super::super::host::observed_cities(file, &self.settings.value),
                file,
                historical: file.is_some_and(|f| f.cached),
            };
            let key = overrides::source(&self.current());
            let profile = self.profile;
            self.terrain_book
                .accept_provider(&ctx, &key, &job, data, || {
                    if policy::generation() != job.epoch
                        || policy::blocked()
                        || profile != policy::profile()
                        || role == Role::User
                        || web.local_source().is_none()
                    {
                        Err(PROFILE)
                    } else {
                        Ok(())
                    }
                })
        })();
        if web.local_source().is_some() {
            reply(web, &job.id, result)?;
        }
        Ok(())
    }
}
