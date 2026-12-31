//! The native, original-UI dispatcher is single-threaded. Retain only the
//! identifiers of deferred bridge calls; the actual owners decide whether
//! the call is still waiting. Never count unrelated background workers.
use super::*;
use crate::workspace::operations::{
    Log, State as Outcome,
    desktop::{Source, Trace},
};
use std::collections::BTreeSet;

pub(super) fn access(role: Role, op: &str) -> Local<()> {
    if role == Role::User && matches!(op, "operations.list" | "operations.acknowledge") {
        return Err(records_cache::personal::DENIED);
    }
    Ok(())
}

#[derive(Default)]
struct Admissions(BTreeSet<String>);
impl Admissions {
    fn reconcile(&mut self, active: impl Fn(&str) -> bool) {
        self.0.retain(|id| active(id));
    }
    fn admit(&mut self, id: &str) {
        if !id.is_empty() {
            self.0.insert(id.to_owned());
        }
    }
    fn interrupt(&self, mut cancel: impl FnMut(&str) -> Local<()>) -> Local<Value> {
        let mut failure = None;
        for id in &self.0 {
            if let Err(error) = cancel(id) {
                failure.get_or_insert(error);
            }
        }
        if let Some(error) = failure {
            return Err(error);
        }
        Ok(json!({"cancelled":!self.0.is_empty(),"count":self.0.len()}))
    }
}
struct Current {
    id: String,
    home: String,
    profile: Profile,
    epoch: i64,
    log: Log,
    source: Source,
    selected: Option<crate::workspace::sources::health::Binding>,
}
#[derive(Default)]
pub(super) struct Desk {
    waiting: Admissions,
    active: Option<Current>,
    pub(super) trace: Trace,
}

impl Desk {
    pub(in crate::ui::original) fn begin(
        &mut self,
        id: &str,
        home: &str,
        profile: Profile,
        settings: &Value,
    ) -> Local<()> {
        if self.active.is_some()
            || id.is_empty()
            || profile.active() == Role::User
            || profile != policy::profile()
            || policy::blocked()
        {
            return Err(PROFILE);
        }
        let epoch = policy::generation();
        let root = work::local(false)?;
        let selected = crate::workspace::sources::health::Binding::read(
            &root,
            profile.active(),
            home,
            settings,
        )?;
        let source = Source::checked(home, selected.as_ref().map_or(settings, |b| &b.settings))?;
        let mut log = Log::open(&root, home, profile.active())?;
        if epoch != policy::generation() || profile != policy::profile() || policy::blocked() {
            return Err(PROFILE);
        }
        log.start_desktop(&source)?;
        self.trace.record(home, Outcome::Running);
        self.active = Some(Current {
            id: id.into(),
            home: home.into(),
            profile,
            epoch,
            log,
            source,
            selected,
        });
        Ok(())
    }
    pub(in crate::ui::original) fn finish(
        &mut self,
        id: &str,
        state: Outcome,
        count: Option<usize>,
    ) -> Local<()> {
        if self.active.as_ref().is_none_or(|job| job.id != id) {
            return Ok(());
        }
        let job = self.active.take().ok_or(PROFILE)?;
        if policy::blocked()
            || policy::generation() != job.epoch
            || policy::profile() != job.profile
        {
            // The on-disk running entry will be recovered under its own
            // installation lock. Never switch profiles to finish a write.
            return Err(PROFILE);
        }
        let _catalog = job
            .selected
            .as_ref()
            .map(|b| b.guard(&work::local(false)?, job.profile.active(), &job.home))
            .transpose()?;
        if policy::blocked()
            || policy::generation() != job.epoch
            || policy::profile() != job.profile
        {
            return Err(PROFILE);
        }
        job.log.finish_desktop(&job.source, state, count)?;
        self.trace.record(&job.home, state);
        Ok(())
    }
    pub(super) fn current(&self, home: &str) -> Option<&Log> {
        self.active
            .as_ref()
            .filter(|j| {
                j.log.matches_site(home)
                    && j.epoch == policy::generation()
                    && j.profile == policy::profile()
                    && j.selected.as_ref().is_none_or(|b| {
                        work::local(false)
                            .and_then(|root| b.verify(&root, j.profile.active(), &j.home))
                            .is_ok()
                    })
            })
            .map(|j| &j.log)
    }
    pub(super) fn current_mut(&mut self, home: &str) -> Option<&mut Log> {
        self.active
            .as_mut()
            .filter(|j| {
                j.log.matches_site(home)
                    && j.epoch == policy::generation()
                    && j.profile == policy::profile()
            })
            .map(|j| &mut j.log)
    }
}

pub(in crate::ui::original) fn received(session: &Value) -> Outcome {
    let quality = &session["quality"];
    if session["complete"] == true
        || (quality["receptionComplete"] == true
            && quality["scopeStable"] == true
            && quality["sampleIdentityVerified"] != false)
    {
        Outcome::Collected
    } else {
        Outcome::Review
    }
}

impl Host {
    pub(super) fn deferred(&self, id: &str) -> bool {
        self.reading(id)
            || self.personal.pending(id)
            || self.relais_live.pending(id)
            || self.admin_backup.pending(id)
            || self.journal.exam_pending(id)
            || self.terrain_book.provider_pending(id)
            || self.archives.pending(id)
            || self.catalogue.pending(id)
            || self.pending.as_deref() == Some(id)
    }
    fn waiting(&mut self) -> Admissions {
        let mut jobs = std::mem::take(&mut self.jobs.waiting);
        jobs.reconcile(|key| self.deferred(key));
        jobs
    }
    pub(super) fn admitted(&mut self, id: &str) {
        let mut jobs = self.waiting();
        jobs.admit(id);
        self.jobs.waiting = jobs;
    }
    pub(super) fn recover_job(&mut self) {
        if let Some(job) = self.jobs.active.as_ref()
            && !self.relais_live.pending(&job.id)
        {
            let id = job.id.clone();
            let _ = self.jobs.finish(&id, Outcome::Interrupted, None);
        }
    }

    /// The caller of a per-id cancellation has discarded its promise. A global
    /// control still owes a response to each request removed immediately.
    /// Do not anticipate the final outcome of a transaction already committing.
    pub(super) fn stop_job(&mut self, web: &Original, id: &str, notify: bool) -> Local<()> {
        self.startup.forget(id);
        let mut answered = false;
        if self.relais_live.pending(id) {
            answered = self
                .interrupt_queue(web, if notify { None } else { Some(id) })
                .map_err(|_| PROFILE)?;
            if !answered {
                self.relais_live.cancel(id);
            }
        } else if !notify {
            self.relais_live.cancel(id);
        }
        self.personal.stop_request(id);
        self.journal.cancel_exam(id);
        self.terrain_book.provider_cancel(id);
        if self.admin_backup.pending(id) {
            self.admin_backup.stop();
        }
        if self.reading(id) {
            self.picture = None;
        }
        if self.catalogue.pending(id) {
            self.catalogue.cancel_extra();
            self.catalogue.cancel(true);
        }
        if self.archives.pending(id) {
            self.archives.stop_request(id);
        }
        if self.pending.as_deref() == Some(id) {
            self.assistant.cancel();
            self.pending = None;
        }
        let saved = self.jobs.finish(id, Outcome::Cancelled, None);
        if notify && !answered && !self.deferred(id) {
            reply(web, id, Err(glpi_pilot::models::local::CANCELLED)).map_err(|_| PROFILE)?;
        }
        saved
    }
    pub(super) fn cancel_operations(&mut self, web: &Original) -> Local<Value> {
        let mut jobs = self.waiting();
        let result = jobs.interrupt(|id| self.stop_job(web, id, true));
        // A worker still unwinding remains admitted until its own reply.
        jobs.reconcile(|id| self.deferred(id));
        self.jobs.waiting = jobs;
        // Preserve the established stop signals for detached local activity.
        // None of these are counted as extra calls of the UI.
        self.guides_state.clear();
        self.admin_backup.stop();
        self.archives.cancel();
        self.component.cancel();
        self.catalogue.cancel_extra();
        self.catalogue.cancel(false);
        self.catalogue.cancel(true);
        self.assistant.cancel();
        result
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn jobsdesk_all_profiles_and_cancelled_counts_match_registered_commands() {
        let data: Value =
            serde_json::from_str(include_str!("../../../../parity/jobsdesk-session.json")).unwrap();
        let mut cancellations = 0;
        for call in data["calls"].as_array().unwrap() {
            let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
            let op = call["op"].as_str().unwrap();
            let check = access(role, op);
            if op != "operations.cancel" {
                assert_eq!(call["error"], check.err().unwrap_or_default());
                continue;
            }
            check.unwrap();
            let count = call["inFlight"].as_u64().unwrap() as usize;
            let ids: Vec<_> = (0..count).map(|i| format!("fixture-{i}")).collect();
            let mut active = Admissions::default();
            active.admit("");
            active.admit("completed");
            for id in &ids {
                active.admit(id);
                active.admit(id);
            }
            active.reconcile(|id| id != "completed");
            let mut seen = vec![];
            let answer = active
                .interrupt(|id| {
                    seen.push(id.to_owned());
                    Ok(())
                })
                .unwrap();
            assert_eq!(seen, ids);
            assert_eq!(answer, call["result"]);
            cancellations += 1;
        }
        assert_eq!(cancellations, 9);
    }
    #[test]
    fn jobsdesk_stops_remaining_requests_when_one_reply_failed_and_excludes_finished_jobs() {
        let mut active = Admissions::default();
        for id in ["queued", "active", "gone"] {
            active.admit(id);
        }
        active.reconcile(|id| id != "gone");
        let mut seen = vec![];
        assert_eq!(
            active.interrupt(|id| {
                seen.push(id.to_owned());
                if id == "active" { Err(PROFILE) } else { Ok(()) }
            }),
            Err(PROFILE)
        );
        assert_eq!(seen, ["active", "queued"]);
        active.reconcile(|id| id == "active");
        assert_eq!(
            active.interrupt(|_| Ok(())).unwrap(),
            json!({"cancelled":true,"count":1})
        );
        active.reconcile(|_| false);
        assert_eq!(
            active.interrupt(|_| panic!()).unwrap(),
            json!({"cancelled":false,"count":0})
        );
    }
    #[test]
    fn jobsdesk_recent_or_populated_partial_data_are_not_a_success_by_default() {
        for value in [
            json!({"complete":false,"rows":20}),
            json!({"quality":{"receptionComplete":true}}),
            json!({"quality":{"receptionComplete":true,"scopeStable":true,"sampleIdentityVerified":false}}),
        ] {
            assert!(received(&value) == Outcome::Review);
        }
        for value in [
            json!({"complete":true}),
            json!({"quality":{"receptionComplete":true,"scopeStable":true}}),
        ] {
            assert!(received(&value) == Outcome::Collected);
        }
    }
}
