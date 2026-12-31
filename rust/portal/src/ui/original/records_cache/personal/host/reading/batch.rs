//! Only one private ticket WebView is active. Each result reopens the
//! encrypted journal and advances the queue under the current version.
use super::*;
use enrichment::{Batch, PROGRESS, ReadingQueue};

impl ReadTarget {
    pub(in crate::ui::original) fn is_batch(&self) -> bool {
        self.batch.is_some()
    }
    pub(in crate::ui::original::records_cache::personal::host) fn first(
        batch: Batch,
        before: &Personal,
        epoch: i64,
        rev: u64,
    ) -> Local<Self> {
        let row = batch.next()?.ok_or(BAD)?;
        let mut target = Self::new(&row, before, epoch, rev)?;
        target.batch = Some(Box::new(batch));
        Ok(target)
    }
}
impl Host {
    pub(in crate::ui::original) fn finish_queue_read(
        &mut self,
        web: &Original,
        id: &str,
        mut target: ReadTarget,
        reply: Option<Local<Value>>,
    ) -> Local<Option<Value>> {
        let mut batch = target.batch.take().ok_or(BAD)?;
        let profile = self.profile;
        let role = profile.active();
        let base = work::local(self.check)?;
        let epoch = target.epoch;
        let guard = || {
            if role == Role::User
                || policy::blocked()
                || policy::generation() != epoch
                || policy::profile() != profile
                || web.local_source().is_none()
                || archives::read(&base)? != self.archives.source
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        guard()?;
        if self.check
            || self.demo.is_some()
            || self.change
            || self.archives.busy()
            || self.journal.active()
            || self.records_cache.testing()
            || self.revision != target.revision
        {
            return Err(PROFILE);
        }
        let current = self.current();
        let settings = &self.settings.value;
        let file = self
            .records_cache
            .file
            .as_ref()
            .filter(|f| !f.cached && f.browser.is_some() && !f.test_mode)
            .ok_or(PROFILE)?;
        let lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
        let store = people::active_store(settings, false, role)?;
        let before = store.private_records(role, fresh)?;
        if target.stamp != receipt(&before)? {
            return Err(crate::analytics::STALE);
        }
        let mut doc = before.document.clone();
        let mut registry = before.registry.clone();
        let mut queue = ReadingQueue::load(&registry, settings)?;
        let row = batch.next()?.ok_or(BAD)?;
        if row["key"] != target.key || row["url"] != target.url {
            return Err(PROFILE);
        }
        opening::verified(settings, &row)?;
        let mut accepted = None;
        let stopped = reply.is_none();
        let progress = if let Some(result) = reply {
            let input = Work {
                role,
                revision: self.revision,
                settings,
                file: Some(file),
                identity: file.calendar_person(settings),
                now: local_now()?,
                auto_read: settings["ticketDetails"]["autoLoadOnSelection"] != false
                    && current["provenance"]["method"] != "ticket-library",
            };
            let item = batch.advance(&mut queue, result, |body| {
                let (changes, offline) = target.ingest(&input, &row, &mut doc, &body)?;
                accepted = Some((body, changes, offline));
                Ok(())
            })?;
            if accepted.is_none() {
                doc = before.document.clone();
            }
            vec![item]
        } else {
            batch.interrupt(&mut queue)?
        };
        queue.save(&mut registry, settings)?;
        let copied = accepted
            .as_ref()
            .filter(|(_, _, offline)| *offline)
            .map(|(body, _, _)| (target.key.as_str(), body));
        store.commit_private(role, &before, doc, copied, Some(registry), guard)?;
        if let Some((body, changes, _)) = accepted {
            let cache = &mut self.personal.bodies;
            cache.bind(before.scope(), epoch);
            cache.insert(&target.key, body, Value::Null);
            cache.changes[&target.key] = changes;
            event(web, "workplace.changed", json!({"revision":self.revision})).map_err(|_| BAD)?;
        }
        for item in progress {
            event(web, PROGRESS, item).map_err(|_| BAD)?
        }
        if stopped || batch.next()?.is_none() {
            return batch.finish(&queue, self.revision, stopped).map(Some);
        }
        guard()?;
        let after = store.private_records(role, fresh)?;
        let next = ReadTarget::first(*batch, &after, epoch, self.revision)?;
        drop(store);
        drop(lock);
        self.start_ticket_read(web, id, next)?;
        Ok(None)
    }
}
impl ReadTarget {
    fn ingest(
        &self,
        work: &Work<'_>,
        row: &Value,
        doc: &mut Value,
        body: &Value,
    ) -> Local<(Value, bool)> {
        transfers::remember_closed(doc, row)?;
        let result = apply(work, doc, self, body)?;
        valid(doc)?;
        Ok(result)
    }

    pub(super) fn check_batch(
        root: &std::path::Path,
        work: &Work<'_>,
        mut read: impl FnMut(Self) -> Local<(Self, Value)>,
    ) -> Local<()> {
        use crate::fixture::HOME;
        let site = Site::parse(HOME).ok_or(BAD)?;
        let role = work.role;
        let open = || Store::open(root, HOME, role);
        let epoch = policy::generation();
        let store = open()?;
        let initial = store.private_records(role, fresh)?;
        let mut registry = initial.registry.clone();
        let refs = [42, 75].map(|id| json!({"id":id.to_string(),"url":site.ticket(id)}));
        registry["enrichment"] = json!({"tickets":refs,"results":[],"label":"Lecture","limit":2});
        let mut batch = ReadingQueue::load(&registry, work.settings)?.plan(work.settings)?;
        store.commit_private(
            role,
            &initial,
            initial.document.clone(),
            None,
            Some(registry),
            || Ok(()),
        )?;
        drop(store);
        for (i, id) in [42, 75].into_iter().enumerate() {
            let prev = open()?.private_records(role, fresh)?;
            let target = Self::first(batch, &prev, epoch, work.revision)?;
            if target.number != id {
                return Err(WRONG);
            }
            let (mut current, body) = read(target)?;
            batch = *current.batch.take().ok_or(BAD)?;
            let store = open()?;
            let saved = store.private_records(role, fresh)?;
            if receipt(&saved)? != current.stamp {
                return Err(BAD);
            }
            let mut registry = saved.registry.clone();
            let mut queue = ReadingQueue::load(&registry, work.settings)?;
            let mut doc = saved.document.clone();
            let row = batch.next()?.ok_or(BAD)?;
            let mut copy = None;
            let event = batch.advance(&mut queue, Ok(body), |body| {
                if current.ingest(work, &row, &mut doc, &body)?.1 {
                    copy = Some(body)
                }
                Ok(())
            })?;
            if event["completed"] != i + 1
                || event["outcome"]["state"] != "Lu"
                || event["ticketKey"] != current.key
                || doc["openTicketKeys"] != initial.document["openTicketKeys"]
                || doc["activeTicketKey"] != initial.document["activeTicketKey"]
            {
                return Err(BAD);
            }
            queue.save(&mut registry, work.settings)?;
            store.commit_private(
                role,
                &saved,
                doc,
                copy.as_ref().map(|b| (current.key.as_str(), b)),
                Some(registry),
                || Ok(()),
            )?;
        }
        let end = open()?.private_records(role, fresh)?;
        let q = ReadingQueue::load(&end.registry, work.settings)?;
        let report = batch.finish(&q, work.revision, false)?;
        if report["attempted"] != 2
            || q.plan(work.settings)?.next()?.is_some()
            || end.document["tickets"][0]["notes"] != "note privée"
        {
            return Err(BAD);
        }
        Ok(())
    }
}
