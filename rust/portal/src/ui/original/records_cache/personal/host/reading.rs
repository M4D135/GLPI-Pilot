//! No untrusted address or body enters from the local UI. A read is bound
//! to the version of the encrypted workplace that was open at dispatch.
use super::*;
use crate::workspace::personal::Personal;
mod batch;

const WRONG: &str = "La lecture reçue correspond à un autre ticket.";

pub(in crate::ui::original) struct ReadTarget {
    pub key: String,
    pub number: u64,
    pub url: String,
    pub revision: u64,
    pub tab: Value,
    pub inspect: bool,
    pub(super) recheck: Option<recheck::Comparison>,
    batch: Option<Box<enrichment::Batch>>,
    epoch: i64,
    stamp: String,
}
impl ReadTarget {
    pub(super) fn new(record: &Value, before: &Personal, epoch: i64, revision: u64) -> Local<Self> {
        Ok(Self {
            key: record["key"].as_str().ok_or(MISSING)?.into(),
            number: record["id"]
                .as_str()
                .and_then(|s| s.parse::<u64>().ok())
                .filter(|n| *n > 0)
                .ok_or(MISSING)?,
            url: record["url"].as_str().ok_or(MISSING)?.into(),
            revision,
            epoch,
            stamp: receipt(before)?,
            tab: Value::Null,
            inspect: false,
            recheck: None,
            batch: None,
        })
    }
    pub(super) fn view(&self) -> opening::Target {
        opening::Target {
            key: self.key.clone(),
            row: None,
            number: String::new(),
        }
    }
}
fn receipt(before: &Personal) -> Local<String> {
    Ok(crate::hash(serde_json::to_vec(before).map_err(|_| BAD)?))
}
impl opening::Bodies {
    pub(super) fn load_copy(
        &mut self,
        work: &Work<'_>,
        record: &Value,
        store: &Store,
        before: &Personal,
        check: bool,
    ) -> Local<bool> {
        let mut failed = self.restore(work, record, store, before)?;
        if let Ok(site) = archives::site(work.settings) {
            let base = work::local(check)?;
            match crate::library::Library::private_copy(&base, &site, work.role, record) {
                Ok(Some((detail, receipt))) => self.offer(work, record, detail, receipt)?,
                Err(_) => failed = true,
                Ok(None) => (),
            }
        }
        Ok(failed)
    }
    pub(super) fn actions(&self) -> Value {
        let mut actions = json!({});
        for (key, detail) in self.details.as_object().into_iter().flatten() {
            if self.library[key].is_null() {
                actions[key] = json!({"read":detail["readAt"],"action":waiting::latest(detail)});
            }
        }
        actions
    }
}
fn apply(
    work: &Work<'_>,
    doc: &mut Value,
    target: &ReadTarget,
    body: &Value,
) -> Local<(Value, bool)> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    let i = index(doc, &json!({"ticketKey":target.key}))?;
    let row = &mut doc["tickets"][i];
    opening::verified(work.settings, row)?;
    if target.url != row["url"]
        || row["id"].as_str().and_then(|s| s.parse::<u64>().ok()) != Some(target.number)
        || body["ticket"]["id"] != row["id"]
        || body["ticket"]["url"] != row["url"]
    {
        return Err(WRONG);
    }
    let title = body["title"]
        .as_str()
        .ok_or(BAD)?
        .chars()
        .map(|c| if c.is_control() { ' ' } else { c })
        .collect::<String>();
    row["title"] = json!(
        String::from_utf16_lossy(&title.encode_utf16().take(2000).collect::<Vec<_>>()).trim()
    );
    let changes = observed::observe(row, body)?;
    if target.tab.is_null() {
        row["latestAction"] = waiting::latest(body).unwrap_or(Value::Null);
        row["lastReadSource"] = cache::observe(work, row, body)?;
    }
    Ok((changes, row["offline"] == true))
}
impl Host {
    pub(in crate::ui::original) fn finish_ticket_read(
        &mut self,
        web: &Original,
        target: ReadTarget,
        body: Value,
    ) -> Local<Value> {
        let profile = self.profile;
        let role = profile.active();
        let base = work::local(self.check)?;
        let source = &self.archives.source;
        let guard = || {
            if role == Role::User
                || policy::blocked()
                || policy::generation() != target.epoch
                || policy::profile() != profile
                || web.local_source().is_none()
                || &archives::read(&base)? != source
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
        let session = self.current();
        let settings = &self.settings.value;
        let file = self.records_cache.file.as_ref();
        if file.is_some_and(|f| f.browser.is_none() || f.cached) {
            return Err(PROFILE);
        }
        let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
        let store = people::active_store(settings, false, role)?;
        let before = store.private_records(role, fresh)?;
        if target.stamp != receipt(&before)? {
            return Err(crate::analytics::STALE);
        }
        let mut doc = before.document.clone();
        valid(&doc)?;
        let work = Work {
            role,
            revision: self.revision,
            settings,
            file,
            identity: file.map_or("", |f| f.calendar_person(settings)),
            now: local_now()?,
            auto_read: settings["ticketDetails"]["autoLoadOnSelection"] != false
                && session["provenance"]["method"] != "ticket-library",
        };
        if let Some(check) = &target.recheck {
            guard()?;
            return check.finish(&body);
        }
        if target.inspect {
            if body["ticketKey"] != target.key || !body["candidates"].is_array() {
                return Err(PROFILE);
            }
            let mut profiles = if before.registry.is_null() {
                json!({"adapters":[],"receipts":[]})
            } else {
                before.registry.clone()
            };
            let response = adapters::request(
                &work,
                "workplace.actions.get",
                &json!({"ticketKey":target.key}),
                &doc,
                &session,
                &body,
                &mut profiles,
            )?;
            guard()?;
            return Ok(response);
        }
        let tab = !target.tab.is_null();
        let warnings = if tab {
            body["warnings"].clone()
        } else {
            Value::Null
        };
        let historical = session["historical"] == true;
        let body = if tab {
            let prior = &self.personal.bodies;
            let old = &prior.details[&target.key];
            let Some(merged) = panels::merge(old, &target.tab, &body)? else {
                let ticket = prior.present(&work, historical, &doc, &target.view(), false)?;
                guard()?;
                return Ok(json!({"loaded":false,"ticket":ticket,"warnings":warnings}));
            };
            let i = index(&doc, &json!({"ticketKey":target.key}))?;
            let record = &mut doc["tickets"][i];
            record["lastReadSource"] =
                cache::retained(&work, record, old, &prior.library[&target.key], &merged)?;
            merged
        } else {
            body
        };
        let (changes, offline) = apply(&work, &mut doc, &target, &body)?;
        valid(&doc)?;
        // Build and validate the reply before touching either cache.
        let mut staged = opening::Bodies::default();
        staged.insert(&target.key, body, Value::Null);
        staged.changes[&target.key] = changes;
        let view = staged.present(
            &work,
            session["historical"] == true,
            &doc,
            &target.view(),
            false,
        )?;
        let copied = offline.then_some((target.key.as_str(), &staged.details[&target.key]));
        guard()?;
        store.save_personal_with_copy(role, &before, doc, copied, guard)?;
        let cache = &mut self.personal.bodies;
        cache.bind(before.scope(), target.epoch);
        cache.insert(&target.key, staged.details[&target.key].take(), Value::Null);
        cache.changes[&target.key] = staged.changes[&target.key].take();
        event(web, "workplace.changed", json!({"revision":self.revision})).map_err(|_| BAD)?;
        if tab {
            Ok(json!({"loaded":true,"ticket":view,"warnings":warnings}))
        } else {
            Ok(view)
        }
    }
}

impl ReadTarget {
    /// Only the intercepted Windows fixture supplies this callback. It drives
    /// the STA until a complete browser reply, then reads the saved body back.
    pub(in crate::ui::original) fn check_on_fixture(
        revision: u64,
        mut read: impl FnMut(Self) -> Local<(Self, Value)>,
    ) -> Local<()> {
        use crate::fixture::HOME;
        let root = std::env::temp_dir().join(format!("glpi-live-{}", team::guid()?));
        std::fs::create_dir(&root).map_err(|_| BAD)?;
        let result = (|| {
            let mut settings = preferences::defaults();
            settings["portalUrl"] = json!(HOME);
            let site = Site::parse(HOME).ok_or(BAD)?;
            let key = team::ticket_key(&site, 75)?;
            let role = policy::profile().active();
            let store = Store::open(&root, HOME, role)?;
            let empty = store.private_records(role, fresh)?;
            let mut row =
                ticket(&json!({"key":key,"id":"75","url":site.ticket(75),"title":"Poste"}));
            row["offline"] = json!(true);
            row["notes"] = json!("note privée");
            let mut doc = fresh();
            doc["tickets"] = json!([row]);
            doc["activeTicketKey"] = json!(key);
            doc["openTicketKeys"] = json!([key]);
            valid(&doc)?;
            let target = Self::new(&row, &empty, policy::generation(), revision)?;
            drop(store);
            let (target, body) = read(target)?;
            let work = Work {
                role,
                revision,
                settings: &settings,
                file: None,
                identity: "",
                now: local_now()?,
                auto_read: true,
            };
            let mut wrong = body.clone();
            wrong["ticket"]["id"] = json!("42");
            let before = doc.clone();
            if apply(&work, &mut doc, &target, &wrong) != Err(WRONG) || before != doc {
                return Err(BAD);
            }
            let (changes, offline) = apply(&work, &mut doc, &target, &body)?;
            valid(&doc)?;
            if !offline
                || changes["hasPrevious"] != false
                || !body["sections"].to_string().contains("Bobine remplacée")
                || doc["tickets"][0]["notes"] != "note privée"
            {
                return Err(BAD);
            }
            let store = Store::open(&root, HOME, role)?;
            store.save_personal_with_copy(
                role,
                &empty,
                doc.clone(),
                Some((&key, &body)),
                || Ok(()),
            )?;
            drop(store);
            let again = Store::open(&root, HOME, role)?;
            let after = again.private_records(role, fresh)?;
            if after.document != doc || receipt(&after)? == target.stamp {
                return Err(BAD);
            }
            let mut bodies = opening::Bodies::default();
            if bodies.restore(&work, &row, &again, &after)? {
                return Err(BAD);
            }
            let view = bodies.present(&work, false, &after.document, &target.view(), false)?;
            if view["loaded"] != true
                || view["personal"]["id"] != "75"
                || !view["summary"].to_string().contains("Bobine remplacée")
            {
                return Err("Historique du dossier rouvert incomplet.");
            }
            drop(again);
            let mut selected = Self::new(&row, &after, policy::generation(), revision)?;
            selected.tab = panels::select(&body, &json!({"tabKey":"local:#itil-form"}))?.clone();
            let (selected, part) = read(selected)?;
            let merged = panels::merge(&body, &selected.tab, &part)?.ok_or("Onglet non chargé.")?;
            let stable = doc["tickets"][0]["latestAction"].clone();
            let (changes, _) = apply(&work, &mut doc, &selected, &merged)?;
            if changes["hasPrevious"] != true
                || merged["sections"].as_array().map(Vec::len)
                    != body["sections"].as_array().map(Vec::len)
                || doc["tickets"][0]["latestAction"] != stable
                || !merged["sections"].to_string().contains("Bobine remplacée")
            {
                return Err("Onglet du dossier mal relu.");
            }
            Self::check_batch(&root, &work, read)
        })();
        std::fs::remove_dir_all(root).map_err(|_| BAD)?;
        result
    }
}
