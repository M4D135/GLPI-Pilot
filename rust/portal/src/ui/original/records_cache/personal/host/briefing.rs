//! Look up confirmed follow-up evidence off the WebView message pump.
//! Only the pending handover may consume it, after rechecking the context.
use super::*;
use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
    mpsc,
};

const COMMAND: &str = "workplace.day.handover";
#[derive(Default)]
pub(super) struct Lookup {
    job: Option<Job>,
    ready: Option<(String, Value)>,
}
struct Job {
    id: String,
    args: Value,
    revision: u64,
    epoch: i64,
    site: String,
    signature: String,
    stop: Arc<AtomicBool>,
    incoming: mpsc::Receiver<Value>,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release);
    }
}
fn combine(actions: &mut Value, cached: &Value) {
    for (key, row) in cached.as_object().into_iter().flatten() {
        if let Some(at) = instant(&row["read"])
            && instant(&actions[key]["read"]).is_none_or(|old| at >= old)
        {
            actions[key] = row.clone();
        }
    }
}

pub(super) struct Day<'a> {
    pub previous: &'a Value,
    pub bodies: &'a opening::Bodies,
    pub lookup: &'a mut Lookup,
    pub id: &'a str,
    pub check: bool,
}
impl Day<'_> {
    /// False defers the response. A missing or unreadable cache leaves the
    /// personal evidence intact, including manual corrections.
    pub(super) fn collect(
        &mut self,
        work: &Work<'_>,
        ctx: &workload::Context<'_>,
        doc: &Value,
        args: &Value,
        actions: &mut Value,
    ) -> Local<bool> {
        if self.check
            || ctx.historical
            || args.get("waitingFor").is_some()
            || args["revision"] != ctx.revision
            || work
                .file
                .is_none_or(|f| f.browser.is_none() || f.cached || f.test_mode)
        {
            return Ok(true);
        }
        if self.lookup.job.is_some() {
            return Err("Une relève est déjà en cours.");
        }
        let Ok(site) = archives::site(work.settings) else {
            return Ok(true);
        };
        let rows = day::candidates(ctx, doc)?;
        let signature = crate::hash(serde_json::to_vec(&rows).map_err(|_| BAD)?);
        if let Some((expected, cache)) = self.lookup.ready.take() {
            if signature != expected {
                return Err(crate::analytics::STALE);
            }
            combine(actions, &cache);
            return Ok(true);
        }
        if rows.is_empty() {
            return Ok(true);
        }
        let base = work::local(false)?;
        let epoch = policy::generation();
        let role = work.role;
        let root = site.clone();
        let stop = Arc::new(AtomicBool::new(false));
        let flag = stop.clone();
        let (send, incoming) = mpsc::channel();
        std::thread::Builder::new()
            .name("glpi-briefing".into())
            .spawn(move || {
                let check = || {
                    if !flag.load(Ordering::Acquire)
                        && !policy::blocked()
                        && epoch == policy::generation()
                        && role == policy::profile().active()
                    {
                        Ok(())
                    } else {
                        Err(PROFILE)
                    }
                };
                let mut found = json!({});
                if check().is_ok()
                    && let Ok(Some(db)) =
                        crate::library::Library::existing_local(&base, &root, role)
                {
                    for row in rows {
                        if check().is_err() {
                            return;
                        }
                        if let Some(key) = row["key"].as_str()
                            && let Ok(Some(detail)) = db.waiting_copy(&row, &check)
                        {
                            found[key] =
                                json!({"read":detail["readAt"],"action":waiting::latest(&detail)});
                        }
                    }
                }
                let _ = send.send(found);
            })
            .map_err(|_| BAD)?;
        self.lookup.job = Some(Job {
            id: self.id.into(),
            args: args.clone(),
            site,
            revision: work.revision,
            epoch,
            signature,
            stop,
            incoming,
        });
        Ok(false)
    }
}
impl Session {
    pub(in crate::ui::original) fn reading_brief(&self) -> bool {
        self.lookup.job.is_some()
    }
    pub(in crate::ui::original) fn pending(&self, id: &str) -> bool {
        self.lookup.job.as_ref().is_some_and(|j| j.id == id)
    }
    pub(in crate::ui::original) fn stop_request(&mut self, id: &str) {
        if self.pending(id) {
            self.lookup.job = None
        }
    }
}
impl Host {
    pub(in crate::ui::original) fn briefing_tick(
        &mut self,
        win: &Window,
        web: &Original,
    ) -> Result<()> {
        let Some(job) = self.personal.lookup.job.as_ref() else {
            return Ok(());
        };
        let answer = if job.revision != self.revision
            || job.epoch != policy::generation()
            || self.profile != policy::profile()
            || policy::blocked()
            || self.profile.active() == Role::User
            || !self.records_cache.live()
            || self.demo.is_some()
            || archives::site(&self.settings.value).ok().as_ref() != Some(&job.site)
        {
            None
        } else {
            match job.incoming.try_recv() {
                Ok(value) => Some(value),
                Err(mpsc::TryRecvError::Empty) => return Ok(()),
                Err(mpsc::TryRecvError::Disconnected) => None,
            }
        };
        let Some(job) = self.personal.lookup.job.take() else {
            return Ok(());
        };
        let result = if let Some(value) = answer {
            self.personal.lookup.ready = Some((job.signature.clone(), value));
            let result = self.private_workplace(win, web, &job.id, COMMAND, &job.args);
            self.personal.lookup.ready = None;
            result
        } else {
            Err(crate::analytics::STALE)
        };
        reply(web, &job.id, result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn prefer_newest_confirmed_action_including_absence_and_overlapping_offsets() {
        let mut actions =
            json!({"1":{"read":"2026-10-25T02:25:00+01:00","action":{"role":"team"}}});
        let previous = actions.clone();
        for old in ["2026-10-25T02:55:00+02:00", "not-a-date"] {
            combine(&mut actions, &json!({"1":{"read":old,"action":null}}));
            assert_eq!(actions, previous);
        }
        combine(
            &mut actions,
            &json!({"1":{"read":"2026-10-25T01:25:00Z","action":null}}),
        );
        assert!(actions["1"]["action"].is_null());
        combine(
            &mut actions,
            &json!({"1":{"read":"2026-10-25T12:00:00Z","action":{"role":"supplier"}}}),
        );
        assert_eq!(actions["1"]["action"]["role"], "supplier");
    }
}
