use super::*;
use crate::workspace::Store;
use workload::day;
mod assistant;
mod briefing;
mod reading;
pub(in crate::ui::original) use reading::ReadTarget;

#[derive(Default)]
pub(in crate::ui::original) struct Session {
    external: Option<assistant::Active>,
    analysis: ledger::analysis::Session,
    piles: continuity::piles::Desk,
    comparison: ledger::comparison::Session,
    collection: collection::Session,
    bodies: opening::Bodies,
    lookup: briefing::Lookup,
    previews: BTreeMap<String, dispatch::Pending>,
    previous: Option<(String, Value)>,
    exercise: Option<Value>,
    notifications: demo::diary::live::schedule::reminders::PersonalNotices,
}
impl Session {
    pub(in crate::ui::original) fn revoke_link(&mut self) {
        self.external = None;
    }
    pub(in crate::ui::original) fn after_reopen(&mut self) {
        let analysis = std::mem::take(&mut self.analysis);
        *self = Self {
            analysis,
            ..Self::default()
        };
    }
}
pub(super) fn local_now() -> Local<DateTime<FixedOffset>> {
    let utc: DateTime<chrono::Utc> = std::time::SystemTime::now().into();
    let local = crate::schedule::local_time(utc.timestamp()).ok_or(BAD)?;
    let seconds = local.and_utc().timestamp() - utc.timestamp();
    Ok(utc.with_timezone(&FixedOffset::east_opt(seconds.try_into().map_err(|_| BAD)?).ok_or(BAD)?))
}
fn scope(work: &Work<'_>, session: &Value) -> String {
    let Some(f) = work.file else {
        return String::new();
    };
    let proof = &session["provenance"];
    let Some(fingerprint) = f.calendar_scope().filter(|s| !s.is_empty()) else {
        return String::new();
    };
    if proof["searchVerified"] != true || proof["scopeVerified"] != true || f.cached || f.test_mode
    {
        return String::new();
    }
    crate::hash(
        json!([
            f.browser,
            fingerprint,
            work.identity,
            f.table.headers,
            f.settings(work.settings)["dashboard"],
            f.settings(work.settings)["ticketDetails"],
            f.settings(work.settings)["cities"]
        ])
        .to_string(),
    )
}
impl Work<'_> {
    fn daily(
        &self,
        store: Option<&Store>,
        session: &Value,
        op: &str,
        a: &Value,
        doc: &mut Value,
        mut history: briefing::Day<'_>,
    ) -> Local<Option<Value>> {
        let file = self.file;
        let data = file.map(|f| f.workload_source(session)).transpose()?;
        let catalog = file
            .map(|f| f.dispatch_catalog(self.settings))
            .transpose()?
            .unwrap_or_default();
        let ctx = workload::Context {
            data: data.as_ref(),
            historical: session["historical"] == true,
            catalog: &catalog,
            today: self.now.date_naive(),
            extracted_at: file.map_or("", LocalFileState::workload_date),
            identity: self.identity,
            revision: self.revision,
        };
        let tours = match (store, file.and_then(LocalFileState::calendar_scope)) {
            (Some(store), Some(key)) if op == "workplace.day.get" => {
                let date = a["date"]
                    .as_str()
                    .filter(|s| !s.is_empty())
                    .map_or_else(|| ctx.today.to_string(), String::from);
                store.tours(self.role, key)?.day_items(&date)
            }
            _ => Vec::new(),
        };
        let actions = if op == "workplace.day.handover" {
            let mut current = history.bodies.actions();
            if !history.collect(self, &ctx, doc, a, &mut current)? {
                return Ok(None);
            }
            current
        } else {
            Value::Null
        };
        let input = day::Input {
            now: self.now,
            previous: history.previous,
            scope: &scope(self, session),
            tours: &tours,
            actions: &actions,
        };
        day::request(&ctx, self.role, op, a, doc, &input).map(Some)
    }
}
pub(super) fn writes(op: &str, a: &Value) -> bool {
    matches!(
        op,
        "workplace.ticket.open"
            | "workplace.ticket.close"
            | "workplace.ticket.position"
            | "workplace.preferences.save"
            | "workplace.template.save"
            | "workplace.template.remove"
            | "workplace.draft.compose"
            | "workplace.draft.save"
            | "workplace.personal.save"
            | "workplace.personal.remove"
            | "workplace.queue.move"
            | "workplace.queue.add"
    ) || op == "workplace.day.handover" && a.get("waitingFor").is_some()
}
impl Host {
    pub(in crate::ui::original) fn bind_verified_search(&self, source: &mut Value) {
        let settings = &self.settings.value;
        // A configured search may supply a key only when this revision
        // was actually read through that verified search.
        let expected = adapters::reference::source_key(&settings["portalUrl"]);
        if expected.is_some()
            && self.relais_live.verified_grid(self.revision, |url| {
                adapters::reference::source_key(&json!(url)) == expected
            })
        {
            source["provenance"]["requestedUrl"] = settings["portalUrl"].clone();
        }
    }

    pub(in crate::ui::original) fn private_workplace(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        let guard = || {
            if role == Role::User
                || policy::blocked()
                || policy::generation() != epoch
                || policy::profile() != profile
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        guard()?;
        if op == "pilot.assistant.open"
            && !self.check
            && self.demo.is_none()
            && !self.records_cache.testing()
            && !self.change
            && a["revision"] == self.revision
            && a.get("ticket").is_none()
            && a.get("selection").is_none()
            && self.records_cache.file.is_none()
        {
            return assistant::standalone(win, web, id, guard);
        }
        let controls = matches!(
            op,
            "library.collection.status"
                | "library.collection.control"
                | "library.collection.reception"
                | "library.collection.resumePreview"
                | "library.collection.events"
        );
        if self.demo.is_some()
            || self.change
            || self.archives.busy()
            || self.relais_live.busy() && !controls
            || self.journal.active()
        {
            return Err(PROFILE);
        }
        if op == "workplace.actions.invalidate" {
            return receipts::invalidate(role, a, |key| match key {
                Some(token) => {
                    self.personal.previews.remove(token);
                }
                None => self.personal.previews.clear(),
            });
        }
        if matches!(op, "history.open" | "history.export") {
            return self.read_receipt(win, web, id, op, a);
        }
        let mut source = self.current();
        let settings = &self.settings.value;
        let file = self.records_cache.file.as_ref();
        let testing = self.records_cache.testing();
        let identity = file.map_or_else(
            || {
                settings["dashboard"]["personalTechnician"]
                    .as_str()
                    .unwrap_or_default()
            },
            |f| f.calendar_person(settings),
        );
        let work = Work {
            role,
            revision: self.revision,
            identity,
            settings,
            now: local_now()?,
            file,
            auto_read: file.is_none_or(|f| f.browser.is_some() && !f.cached && !f.test_mode)
                && settings["ticketDetails"]["autoLoadOnSelection"] != false
                && source["provenance"]["method"] != "ticket-library",
        };
        if matches!(op, "pilot.assistant.open" | "pilot.console.run")
            || op.starts_with("history.")
            || op == "library.capture"
            || op.starts_with("library.collection.")
            || op == "workplace.ticket.recurrence"
            || op.starts_with("workplace.enrichment.")
            || op.starts_with("workplace.actions.")
        {
            self.bind_verified_search(&mut source);
        }
        if op == "library.capture" || op.starts_with("library.collection.") {
            if controls {
                let available =
                    !testing && !self.check && adapters::reference::can_write(&work, &source);
                if available && op == "library.collection.reception" && !self.relais_live.busy() {
                    if a["revision"].as_u64() != Some(self.revision) {
                        return Err(
                            "Le relevé a changé. Actualisez cet écran avant de poursuivre.",
                        );
                    }
                    return self.archive_action(win, web, id, op, a);
                }
                let list = if available
                    && op == "library.collection.resumePreview"
                    && !self.relais_live.busy()
                {
                    Some(Selection::current_list(&collection::Context {
                        work: &work,
                        source: &source,
                        zone: "",
                        order: "",
                        lookup: &|_| Ok(None),
                        deferred: None,
                        saved: None,
                    })?)
                } else {
                    None
                };
                return self.monitor_collection(web, op, a, available, list.as_ref());
            }
            let mut prefs = crate::library::sharing::Settings::default();
            let preview = op == "library.collection.preview" && a["scope"]["enabled"] == true;
            let read_plan = op == "library.collection.scope"
                && a.get("column").is_none_or(|v| v.is_null() || v == "");
            let mut library = None;
            let mut home: Option<String> = None;
            let mut _lock = None;
            if !testing && adapters::reference::can_write(&work, &source) {
                let base = work::local(self.check)?;
                _lock = Some(team::exclusive(&base.join("source-bibliotheque.lock"))?);
                if archives::read(&base)? != self.archives.source {
                    return Err(PROFILE);
                }
                let site_home = archives::site(settings)?;
                prefs = crate::library::sharing::Settings::load(&base, &site_home, role)?;
                if preview || read_plan {
                    library = crate::library::Library::existing_local(&base, &site_home, role)?;
                }
                home = Some(site_home);
            }
            let (zone, order) = prefs.collection_clock();
            let mut deferred = std::collections::BTreeMap::new();
            let mut saved = None;
            // A failed journal read must not silently clear exclusions.
            if let (Some(db), Some(home)) = (&library, &home)
                && self.relais_live.connection_active()
            {
                let (capture_ctx, _, _) = self.collection_proof(home)?;
                let journal = db.journal(role, &guard)?;
                if preview {
                    deferred = journal.deferrals(&capture_ctx)?;
                } else {
                    saved = journal.saved_plan(&capture_ctx)?;
                }
            }
            let lookup = |number: &str| {
                guard()?;
                library
                    .as_ref()
                    .map_or(Ok(None), |db| db.inventory_copy(number))
            };
            let ctx = collection::Context {
                work: &work,
                source: &source,
                zone,
                order,
                lookup: &lookup,
                deferred: Some(&deferred),
                saved: saved.as_ref(),
            };
            if op == "library.capture" {
                if testing
                    || self.check
                    || self.pending.is_some()
                    || self.editing
                    || self.assistant.busy()
                {
                    return Err(PROFILE);
                }
                let selection = self.personal.collection.take_selection(&ctx, a)?;
                guard()?;
                drop(_lock);
                return self.start_library_read(web, id, selection);
            }
            let result = self.personal.collection.request(&ctx, op, a, team::guid)?;
            guard()?;
            return Ok(result);
        }
        if crate::ui::original::NATIVE.contains(&op) {
            if testing || self.check || a["revision"].as_u64() != Some(self.revision) {
                return Err(PROFILE);
            }
            let base = work::local(false)?;
            let _lease = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            if archives::read(&base)? != self.archives.source {
                return Err(PROFILE);
            }
            guard()?;
            if op == "pilot.console.run" {
                let result = assistant::console(&work, &source, a)?;
                guard()?;
                return Ok(result);
            }
            if op == "pilot.assistant.open" {
                return self.personal.open_assistant(
                    &work,
                    &source,
                    a,
                    |text| web.confirming(id, || win.confirm(text)),
                    || {
                        guard()?;
                        if archives::read(&base)? != self.archives.source {
                            return Err(PROFILE);
                        }
                        Ok(())
                    },
                );
            }
            let result = if op == "pilot.calls" && a["action"] == "piles" {
                self.personal.piles.request(&work, a, epoch)?
            } else {
                continuity::run(&work, op, a, &base)?
            };
            guard()?;
            return Ok(result);
        }
        let reminder = op == "workplace.reminders.check";
        let local = if testing {
            None
        } else {
            let base = work::local(self.check)?;
            let lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            if archives::read(&base)? != self.archives.source {
                return Err(PROFILE);
            }
            let store = people::active_store(settings, self.check, role)?;
            let before = store.private_records(role, fresh)?;
            Some((lock, store, before))
        };
        let mut doc = local
            .as_ref()
            .map(|(_, _, before)| before.document.clone())
            .or_else(|| self.personal.exercise.clone())
            .unwrap_or_else(fresh);
        valid(&doc)?;
        if op.starts_with("history.") || op == "workplace.ticket.recurrence" {
            if testing
                || file.is_some_and(|f| {
                    f.test_mode
                        || (f.cached || f.browser.is_none())
                            && !(f.archive.is_some()
                                && matches!(
                                    op,
                                    "history.list"
                                        | "history.protect"
                                        | "history.ticket"
                                        | "history.compare"
                                        | "history.changes"
                                        | "history.analyze"
                                        | "history.analysis.page"
                                        | "history.analysis.rows"
                                ))
                })
            {
                return Err(FILE_DETAIL);
            }
            let base = work::local(self.check)?;
            let home = archives::site(settings)?;
            let mut book = ledger::Book::open(&base, &home, role, &guard)?;
            let result = if op == "workplace.ticket.recurrence" {
                recurrence::request(&work, a, &doc, &source, book.list(), |meta| book.read(meta))?
            } else if matches!(
                op,
                "history.compare" | "history.changes" | "history.absent.references"
            ) {
                self.personal
                    .comparison
                    .request(&book, &work, &source, op, a, team::guid)?
            } else if matches!(
                op,
                "history.analyze" | "history.analysis.page" | "history.analysis.rows"
            ) {
                self.personal.analysis.request(
                    &book,
                    &work,
                    &source,
                    op,
                    a,
                    (team::guid, |value| {
                        guard()?;
                        event(web, "analytics.progress", value).map_err(|_| BAD)
                    }),
                )?
            } else {
                book.request(&work, &source, op, a, team::guid)?
            };
            guard()?;
            if op == "history.archive" {
                event(web, "history.changed", json!({"id":result["id"]})).map_err(|_| BAD)?
            }
            return Ok(result);
        }
        let scope = local
            .as_ref()
            .map_or("exercise", |(_, _, before)| before.scope());
        let prior = self
            .personal
            .previous
            .as_ref()
            .filter(|(site, _)| site == scope);
        let first = prior.is_none() && !reminder;
        let old = first.then(|| doc.clone());
        if first {
            doc["lastSessionStartedAt"] = json!(work.now.to_rfc3339());
        }
        let historical = source["historical"] == true;
        let bodies = &mut self.personal.bodies;
        bodies.bind(scope, epoch);
        let mut save_body = None;
        let mut pending_profiles = None;
        let mut related = false;
        let mut result = if matches!(
            op,
            "workplace.ticket.browser" | "workplace.document.download" | "workplace.relation.open"
        ) {
            use relais_live::connection::Destination;
            use transfers::Transfer;
            let file_only = testing || file.is_some_and(|f| !f.cached && f.browser.is_none());
            if file_only && op != "workplace.relation.open" {
                return Err(FILE_DETAIL);
            }
            if file.is_some_and(|f| f.cached) {
                return Err(OFFLINE);
            }
            let (_, store, before) = local.as_ref().ok_or(PROFILE)?;
            let record = &doc["tickets"][index(&doc, a)?];
            if op == "workplace.ticket.browser" {
                opening::verified(settings, record)?;
                guard()?;
                self.relais_live
                    .open_private(win, id, self.revision, record, Destination::Show)?;
                return Ok(Value::Null);
            }
            if opening::verified(settings, record).is_ok() {
                bodies.restore(&work, record, store, before)?;
            }
            let launch = |state: &mut relais_live::State,
                          ticket: &Value,
                          destination: Destination|
             -> Local<Value> {
                guard()?;
                if store.private_records(role, fresh)? != *before {
                    return Err(crate::analytics::STALE);
                }
                state.open_private(win, id, self.revision, ticket, destination)?;
                Ok(Value::Null)
            };
            let reference = |ticket: &Value,
                             item: &Value,
                             target: url::Url,
                             filename: String|
             -> Local<crate::read::Reference> {
                Ok(crate::read::Reference {
                    ticket: ticket["id"]
                        .as_str()
                        .and_then(|v| v.parse().ok())
                        .ok_or(BAD)?,
                    target: target.into(),
                    label: item["title"].as_str().unwrap_or_default().into(),
                    document: item["kind"] == "document",
                    identity: item["identity"].as_str().ok_or(BAD)?.into(),
                    filename,
                })
            };
            match transfers::request(&work, op, a, &mut doc, &bodies.details)? {
                Transfer::Internal(value) => {
                    related = true;
                    value
                }
                Transfer::Relation {
                    ticket,
                    item,
                    target,
                } => {
                    let link = reference(&ticket, &item, target, String::new())?;
                    return launch(&mut self.relais_live, &ticket, Destination::Link(link));
                }
                Transfer::Document {
                    ticket,
                    item,
                    target,
                    filename,
                } => {
                    let link = reference(&ticket, &item, target, filename)?;
                    let suggestion = if link
                        .filename
                        .to_ascii_lowercase()
                        .ends_with(&link.extension())
                        && !link.filename.starts_with('.')
                    {
                        link.filename.clone()
                    } else {
                        link.suggested()
                    };
                    if self.check {
                        return Ok(json!({"saved":false,"cancelled":true}));
                    }
                    let Some(path) = win.choose_suggested(&link, &suggestion) else {
                        return Ok(json!({"saved":false,"cancelled":true}));
                    };
                    return launch(
                        &mut self.relais_live,
                        &ticket,
                        Destination::Save(link, path),
                    );
                }
            }
        } else if op.starts_with("workplace.enrichment.")
            || op.starts_with("workplace.actions.") && op != "workplace.actions.inspect"
        {
            if testing || file.is_some_and(|f| !f.cached && f.browser.is_none()) {
                return Err(FILE_DETAIL);
            }
            let (_, _, before) = local.as_ref().ok_or(PROFILE)?;
            let mut profiles = if before.registry.is_null() {
                json!({"adapters":[],"receipts":[]})
            } else {
                before.registry.clone()
            };
            if op.starts_with("workplace.enrichment.") {
                use enrichment::{Action, ReadingQueue};
                let mut queue = ReadingQueue::load(&profiles, settings)?;
                match queue.request(&work, &source, op, a, &mut doc)? {
                    Action::Result(value) => {
                        guard()?;
                        return Ok(value);
                    }
                    Action::Save(value, notice) => {
                        let (_, store, before) = local.as_ref().ok_or(PROFILE)?;
                        valid(&doc)?;
                        queue.save(&mut profiles, settings)?;
                        store.commit_private(role, before, doc, None, Some(profiles), guard)?;
                        if let Some(message) = notice {
                            event(web, enrichment::CHANGED, message).map_err(|_| BAD)?;
                        }
                        if op == "workplace.enrichment.open" {
                            event(web, "workplace.changed", json!({"revision":self.revision}))
                                .map_err(|_| BAD)?;
                        }
                        return Ok(value);
                    }
                    Action::Run(batch) => {
                        let target = ReadTarget::first(batch, before, epoch, self.revision)?;
                        guard()?;
                        drop(local);
                        return self.start_ticket_read(web, id, target);
                    }
                }
            }
            if op == "workplace.actions.recheck" {
                match recheck::prepare(&work, a, &doc, &profiles, &source)? {
                    recheck::Check::Local(answer) => {
                        guard()?;
                        return Ok(answer);
                    }
                    recheck::Check::Read(comparison) => {
                        let record = &doc["tickets"][index(&doc, a)?];
                        let mut wanted = ReadTarget::new(record, before, epoch, self.revision)?;
                        wanted.recheck = Some(comparison);
                        guard()?;
                        drop(local);
                        return self.start_ticket_read(web, id, wanted);
                    }
                }
            }
            if matches!(
                op,
                "workplace.actions.preview" | "workplace.actions.confirm"
            ) {
                let ctx = dispatch::Context {
                    work: &work,
                    session: &source,
                    doc: &doc,
                    registry: &profiles,
                };
                let key = a["ticketKey"].as_str().unwrap_or_default();
                if op == "workplace.actions.preview" {
                    let observed = self.relais_live.action_forms(self.revision, key, role)?;
                    let token = team::guid()?;
                    let mut pending = ctx.preview(
                        a,
                        &observed,
                        || self.personal.previews.clear(),
                        |_| {
                            dispatch::observe(
                                self.relais_live
                                    .action_view(self.revision, key)
                                    .ok_or(dispatch::CLOSED)?,
                            )
                        },
                        token.clone(),
                    )?;
                    guard()?;
                    pending.reread(
                        self.relais_live
                            .action_view(self.revision, key)
                            .ok_or(dispatch::CLOSED)?,
                    )?;
                    guard()?;
                    if self.relais_live.action_view(self.revision, key).is_none() {
                        return Err(PROFILE);
                    }
                    let response = pending.response.clone();
                    self.personal.previews.insert(token, pending);
                    return Ok(response);
                }
                let pending = ctx.consume(a, |token| {
                    let p = self.personal.previews.remove(token)?;
                    Some((p.key.clone(), p.expires, p))
                })?;
                let (_, store, before) = local.as_ref().ok_or(PROFILE)?;
                let view = self.relais_live.action_view(self.revision, key);
                let checked = || {
                    guard()?;
                    if archives::read(&work::local(false)?)? != self.archives.source
                        || view.is_some()
                            && self.relais_live.action_view(self.revision, key).is_none()
                    {
                        return Err(PROFILE);
                    }
                    Ok(())
                };
                checked()?;
                let result = ctx.confirm(pending, view, store, before, checked, |id, stage| {
                    event(
                        web,
                        "workplace.actions.stage",
                        json!({"ticketKey":key,"stage":stage,"receiptId":id}),
                    )
                    .map_err(|_| BAD)
                });
                bodies.forget(key);
                guard()?;
                event(web, "workplace.changed", json!({"revision":self.revision}))
                    .map_err(|_| BAD)?;
                return result;
            }
            let answer = if op == "workplace.actions.review" {
                receipts::review(&work, a, &doc, &mut profiles)?
            } else {
                let observed = self.relais_live.action_forms(
                    self.revision,
                    a["ticketKey"].as_str().unwrap_or_default(),
                    role,
                )?;
                adapters::request(&work, op, a, &doc, &source, &observed, &mut profiles)?
            };
            if op != "workplace.actions.get" {
                pending_profiles = Some(profiles)
            }
            answer
        } else if op == "workplace.ticket.intelligence" {
            if file.is_some_and(|f| !f.cached && !f.test_mode && f.browser.is_none()) {
                return Err(FILE_DETAIL);
            }
            if a["ticketKey"].is_null() {
                return Err(MISSING);
            }
            let record = &doc["tickets"][index(&doc, a)?];
            if let Some((_, store, before)) = &local {
                bodies.restore(&work, record, store, before)?;
            }
            if let Some(home) = file
                .filter(|f| !f.cached && !f.test_mode)
                .and_then(|f| f.browser.as_deref())
                .filter(|_| {
                    source["provenance"]["searchVerified"] == true
                        && source["provenance"]["scopeVerified"] == true
                })
            {
                source["sourceUrl"] =
                    json!(format!("{}/front/ticket.php", home.trim_end_matches('/')));
            }
            intelligence::request(&work, a, &doc, &bodies.details, &source)?
        } else if matches!(
            op,
            "workplace.draft.compose" | "workplace.draft.copy" | "workplace.draft.save"
        ) {
            let record = &doc["tickets"][index(&doc, a)?];
            let key = record["key"].as_str().ok_or(MISSING)?.to_owned();
            if op == "workplace.draft.compose"
                && let Some((_, store, before)) = &local
            {
                bodies.restore(&work, record, store, before)?;
            }
            let mut answer = drafting::request(role, op, a, &mut doc, &bodies.details[&key])?;
            if op == "workplace.draft.copy" {
                let private = answer
                    .as_object_mut()
                    .and_then(|o| o.remove("_text"))
                    .ok_or(BAD)?;
                let text = private.as_str().ok_or(BAD)?;
                win.copy_value(
                    self.check || testing,
                    || {
                        guard()?;
                        if let Some((_, store, before)) = &local
                            && store.private_records(role, fresh)? != *before
                        {
                            return Err(crate::analytics::STALE);
                        }
                        Ok(text.to_owned())
                    },
                    "le brouillon de suivi",
                )?;
            }
            answer
        } else if matches!(
            op,
            "workplace.ticket.read" | "workplace.ticket.tab" | "workplace.actions.inspect"
        ) {
            if testing || file.is_some_and(|f| !f.cached && f.browser.is_none()) {
                return Err(FILE_DETAIL);
            }
            if file.is_some_and(|f| f.cached) {
                return Err(OFFLINE);
            }
            let (_, store, before) = local.as_ref().ok_or(PROFILE)?;
            let record = &doc["tickets"][index(&doc, a)?];
            opening::verified(settings, record)?;
            let automatic = op == "workplace.ticket.read"
                && a.get("automatic")
                    .map_or(Some(false), Value::as_bool)
                    .ok_or("Choix invalide : automatic")?;
            let mut wanted = ReadTarget::new(record, before, epoch, self.revision)?;
            if op == "workplace.actions.inspect" {
                if historical || file.is_none_or(|f| f.browser.is_none()) {
                    return Err(PROFILE);
                }
                if !a["kind"].is_null() {
                    field(a, "kind", 20, "Champ texte invalide : kind")?;
                }
                if a.get("openTicket").is_some_and(|v| !v.is_boolean()) {
                    return Err("Choix invalide : openTicket");
                }
                wanted.inspect = true;
            } else if op == "workplace.ticket.tab" {
                bodies.restore(&work, record, store, before)?;
                let old = &bodies.details[&wanted.key];
                if old.is_null() {
                    return Err(NOT_READ);
                }
                wanted.tab = panels::select(old, a)?.clone();
            } else if automatic {
                let failed = bodies.load_copy(&work, record, store, before, self.check)?;
                let view = bodies.present(&work, historical, &doc, &wanted.view(), failed)?;
                if view["cache"]["autoRead"] != true {
                    guard()?;
                    return Ok(view);
                }
            }
            guard()?;
            drop(local);
            return self.start_ticket_read(web, id, wanted);
        } else if op == "workplace.ticket.open" {
            if testing || file.is_some_and(|f| !f.cached && f.browser.is_none()) {
                return Err(FILE_DETAIL);
            }
            let target = opening::remember(&work, historical, &mut doc, a)?;
            let record = doc["tickets"]
                .as_array()
                .and_then(|rows| rows.iter().find(|r| r["key"] == target.key))
                .ok_or(MISSING)?;
            let mut failed = false;
            if let Some((_, store, before)) = &local {
                failed = bodies.load_copy(&work, record, store, before, self.check)?;
            }
            bodies.present(&work, historical, &doc, &target, failed)?
        } else if matches!(
            op,
            "workplace.ticket.section" | "workplace.ticket.cell" | "workplace.ticket.search"
        ) {
            if testing || file.is_some_and(|f| !f.cached && f.browser.is_none()) {
                return Err(FILE_DETAIL);
            }
            let record = &doc["tickets"][index(&doc, a)?];
            opening::verified(settings, record)?;
            if let Some((_, store, before)) = &local {
                bodies.restore(&work, record, store, before)?;
            }
            sections::request(role, op, a, &doc, &bodies.details, &bodies.changes)?
        } else if matches!(
            op,
            "workplace.ticket.links"
                | "workplace.ticket.insights"
                | "workplace.ticket.handover"
                | "workplace.ticket.compare"
        ) {
            if testing || file.is_some_and(|f| !f.cached && f.browser.is_none()) {
                return Err(FILE_DETAIL);
            }
            if let Some((_, store, before)) = &local {
                for key in ["ticketKey", "otherKey"] {
                    if key == "otherKey" && op != "workplace.ticket.compare" {
                        continue;
                    }
                    if let Some(id) = a[key].as_str()
                        && let Some(record) = doc["tickets"]
                            .as_array()
                            .and_then(|rows| rows.iter().find(|t| t["key"] == id))
                        && opening::verified(settings, record).is_ok()
                    {
                        bodies.restore(&work, record, store, before)?;
                    }
                }
            }
            let answer = details::request(&work, op, a, &doc, &bodies.details)?;
            if op == "workplace.ticket.handover" && a["copy"] == true {
                win.copy_value(
                    self.check || testing,
                    || {
                        guard()?;
                        if let Some((_, store, before)) = &local
                            && store.private_records(role, fresh)? != *before
                        {
                            return Err(crate::analytics::STALE);
                        }
                        Ok(answer["text"].as_str().ok_or(BAD)?.to_owned())
                    },
                    "la passation du ticket",
                )?;
            }
            answer
        } else if op == "workplace.personal.save" && a["offline"] == true {
            let record = &doc["tickets"][index(&doc, a)?];
            if record["offline"] != true {
                let key = record["key"].as_str().ok_or(MISSING)?;
                if testing || bodies.details[key].is_null() {
                    return Err(NOT_READ);
                }
                save_body = Some((key.to_owned(), &bodies.details[key]));
            }
            update(&mut doc, a, work.now, true)?
        } else if op.starts_with("workplace.day.") {
            let previous = old.as_ref().or_else(|| prior.map(|(_, v)| v)).ok_or(BAD)?;
            let Some(answer) = work.daily(
                local.as_ref().map(|(_, s, _)| s),
                &source,
                op,
                a,
                &mut doc,
                briefing::Day {
                    previous,
                    bodies,
                    lookup: &mut self.personal.lookup,
                    id,
                    check: self.check || testing,
                },
            )?
            else {
                return Ok(Value::Null);
            };
            answer
        } else {
            work.request(&mut doc, op, a)?
        };
        valid(&doc)?;
        let notify = related
            || writes(op, a)
            || (op == "workplace.day.get"
                && local.as_ref().is_some_and(|(_, _, before)| {
                    ["dayBaselineAt", "dayBaselineScope"]
                        .iter()
                        .any(|k| before.document[*k] != doc[*k])
                }));
        guard()?;
        if notify || first || pending_profiles.is_some() {
            if let Some((_, store, before)) = &local {
                if let Some(registry) = pending_profiles {
                    store.commit_private(role, before, doc.clone(), None, Some(registry), guard)?;
                } else if let Some((key, body)) = save_body {
                    store.save_personal_with_copy(
                        role,
                        before,
                        doc.clone(),
                        Some((&key, body)),
                        guard,
                    )?;
                } else {
                    store.save_private_records(role, before, doc.clone(), guard)?;
                }
            } else {
                self.personal.exercise = Some(doc.clone());
            }
            if op == "workplace.personal.remove"
                && let Some(key) = a["ticketKey"].as_str()
            {
                bodies.forget(key);
            }
            if let Some(old) = old {
                self.personal.previous = Some((scope.to_owned(), old));
            }
        }
        if reminder {
            let due = work.due(&doc)?;
            event(web, "workplace.reminders.due", json!({"count":due.len()})).map_err(|_| BAD)?;
            if doc["desktopReminders"] == true && !self.check && !testing {
                let (notified, deferred) =
                    self.personal.notifications.show(win, &due, scope, settings);
                result["notified"] = json!(notified);
                result["deferred"] = json!(deferred);
            }
        } else if notify {
            event(web, "workplace.changed", json!({"revision":self.revision})).map_err(|_| BAD)?;
        }
        Ok(result)
    }
    pub(in crate::ui::original) fn private_tick(&mut self, web: &Original) {
        let enabled = !self.check
            && self.demo.is_none()
            && !self.records_cache.testing()
            && !policy::blocked()
            && self.profile.active() != Role::User
            && self.profile == policy::profile()
            && web.local_source().is_some();
        if policy::blocked()
            || self.profile != policy::profile()
            || self.profile.active() == Role::User
        {
            self.personal = Session::default();
        }
        if let Some(link) = &mut self.personal.external
            && (!enabled
                || self.change
                || self.records_cache.file.as_ref().is_none_or(|f| {
                    !link.tick(
                        self.revision,
                        self.profile.active(),
                        &assistant::owner(f, &self.settings.value),
                        web,
                    )
                }))
        {
            self.personal.external = None;
        }
        self.personal.notifications.tick(enabled);
    }
}
