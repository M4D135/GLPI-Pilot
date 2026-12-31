//! The 6.4 journal belongs to the interactive Windows user, across GLPI
//! installations. It is not a shared team file or an installation-scoped rule
//! set. Incident row indices are session-only, never persisted.
use super::*;
use crate::workspace;
use base64::{Engine as _, engine::general_purpose::STANDARD};
use std::path::Path;

const MAX: usize = 32 * 1024 * 1024;
const PART: usize = 8 * 1024 * 1024;
const STALE: &str = "Les alertes ont changé dans une autre fenêtre. Actualisez cet écran.";
const NAME: &str = "alerts-v1";
#[derive(Default)]
pub(in crate::ui::original) struct Book {
    opened: Option<String>,
    rows: BTreeMap<String, Arc<[usize]>>,
    exercise: Option<(String, Journal)>,
}
#[derive(Serialize, Deserialize)]
struct Disk {
    version: u8,
    sequence: u64,
    journal: Journal,
}
impl Disk {
    fn validate(&self) -> Local<()> {
        let d = &self.journal;
        if self.version != 1
            || self.sequence == 0
            || d.rules.len() > 50
            || d.incidents.len() > 1000
            || d.observations.len() > 5000
            || d.notices.len() > 100
        {
            return Err(BAD);
        }
        let mut ids = HashSet::new();
        for r in &d.rules {
            r.validate()?;
            if !ids.insert(&r.id) {
                return Err(BAD);
            }
        }
        ids.clear();
        for i in &d.incidents {
            if !ids.insert(&i.id)
                || !team::identifier(&i.id)
                || i.history.len() > 100
                || i.contributor_ids.len() > 20_000
                || i.new_contributor_ids.len() > 500
            {
                return Err(BAD);
            }
            at(&i.first_observed)?;
            at(&i.last_observed)?;
            if let Some(t) = &i.snoozed_until {
                at(t)?;
            }
        }
        for item in &d.observations {
            at(&item.at)?;
        }
        for item in &d.notices {
            at(&item.at)?;
            if item.analyses.len() > 50 {
                return Err(BAD);
            }
        }
        Ok(())
    }
    // DPAPI on this client accepts at most 16 MiB per call. Seal bounded
    // parts under the same opaque identifier, ordering and total count.
    fn encode(&self) -> Local<Vec<u8>> {
        self.validate()?;
        if team::wire(&self.journal, false)?.len() > MAX {
            return Err(LIMIT);
        }
        let plain = serde_json::to_vec(self).map_err(|_| BAD)?;
        let tag = team::guid()?;
        let count = plain.len().div_ceil(PART);
        let mut bytes = Vec::new();
        for (index, chunk) in plain.chunks(PART).enumerate() {
            let sealed = workspace::sealed(&(NAME, &tag, index, count, STANDARD.encode(chunk)))?;
            bytes.extend_from_slice(&(sealed.len() as u32).to_le_bytes());
            bytes.extend(sealed);
        }
        Ok(bytes)
    }
    fn decode(mut bytes: &[u8]) -> Local<Self> {
        let mut tag = None;
        let mut total = 0;
        let mut index = 0;
        let mut plain = Vec::new();
        while !bytes.is_empty() {
            let (n, tail) = bytes.split_at_checked(4).ok_or(BAD)?;
            let n = u32::from_le_bytes(n.try_into().map_err(|_| BAD)?) as usize;
            let (part, tail) = tail.split_at_checked(n).ok_or(BAD)?;
            let (name, id, position, count, chunk): (String, String, usize, usize, String) =
                workspace::unseal(part)?;
            if index == 0 {
                tag = Some(id.clone());
                total = count;
            }
            if name != NAME
                || tag.as_ref() != Some(&id)
                || position != index
                || count != total
                || index >= total
                || total > 5
            {
                return Err(BAD);
            }
            let data = STANDARD.decode(chunk).map_err(|_| BAD)?;
            if data.len() > PART || plain.len() + data.len() > MAX + 1024 {
                return Err(BAD);
            }
            plain.extend(data);
            bytes = tail;
            index += 1;
        }
        if index != total {
            return Err(BAD);
        }
        let disk: Self = serde_json::from_slice(&plain).map_err(|_| BAD)?;
        disk.validate()?;
        Ok(disk)
    }
}
fn load(path: &Path) -> Local<Option<Vec<u8>>> {
    if path.try_exists().map_err(|_| team::IO)? {
        Ok(Some(team::read(path, 48 * 1024 * 1024)?))
    } else {
        Ok(None)
    }
}
impl Book {
    pub(super) fn transact(
        &mut self,
        base: &Path,
        ctx: &Context<'_>,
        op: &str,
        a: &Value,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Answer> {
        if ctx.role == Role::User {
            return Err(personal::DENIED);
        }
        guard()?;
        team::make_local(base)?;
        let _lock = team::exclusive(&base.join("alerts-v1.lock"))?;
        let path = base.join(NAME);
        let old = load(&path)?;
        let mut stamp = old.as_ref().map(crate::hash).unwrap_or_default();
        let same = self.opened.as_ref().is_some_and(|s| s == &stamp);
        if !same
            && self.opened.is_some()
            && !matches!(op, "alerts.get" | "alerts.measures" | "alerts.rows")
        {
            return Err(STALE);
        }
        let mut disk = match old.as_deref() {
            Some(data) => Disk::decode(data)?,
            None => Disk {
                version: 1,
                sequence: 0,
                journal: Journal::default(),
            },
        };
        if same {
            for i in &mut disk.journal.incidents {
                if let Some(rows) = self.rows.get(&i.id) {
                    i.rows = rows.clone();
                }
            }
        }
        let answer = disk.journal.request(ctx, op, a, team::guid)?;
        guard()?;
        if answer.save {
            disk.sequence = disk.sequence.checked_add(1).ok_or(BAD)?;
            let bytes = disk.encode()?;
            team::write_checked(&path, &bytes, old.is_some(), || {
                guard()?;
                if load(&path)?.as_deref() != old.as_deref() {
                    return Err(STALE);
                }
                Ok(())
            })?;
            stamp = crate::hash(bytes);
        }
        self.opened = Some(stamp);
        self.rows = disk
            .journal
            .incidents
            .into_iter()
            .filter(|i| !i.rows.is_empty())
            .map(|i| (i.id, i.rows))
            .collect();
        Ok(answer)
    }
    fn exercise(&mut self, ctx: &Context<'_>, op: &str, a: &Value) -> Local<Answer> {
        let run = evaluate::run(ctx)?;
        let mut journal = self
            .exercise
            .as_ref()
            .filter(|(id, _)| id == &run)
            .map(|(_, j)| j.clone())
            .unwrap_or_default();
        let answer = journal.request(ctx, op, a, team::guid)?;
        self.exercise = Some((run, journal));
        Ok(answer)
    }
}

pub(super) fn health(ctx: &Context<'_>) -> Vec<String> {
    service_alerts(ctx.settings, ctx.now)
}

pub(in crate::ui::original) fn routine_health(
    settings: &Value,
    operations: &Value,
) -> Local<Vec<String>> {
    Ok(service_alerts(&health_view(settings, operations)?, now()?))
}

fn service_alerts(settings: &Value, current: Time) -> Vec<String> {
    let conf = &settings["automation"];
    let failures = conf["failureAlertThreshold"]
        .as_u64()
        .unwrap_or(3)
        .clamp(1, 20);
    let freshness =
        chrono::TimeDelta::hours(conf["freshnessHours"].as_i64().unwrap_or(24).clamp(1, 720));
    let mut result = Vec::new();
    for source in settings["sources"]
        .as_array()
        .into_iter()
        .flatten()
        .filter(|s| s["includedInCampaign"] != false)
    {
        let Some(name) = source["name"].as_str() else {
            continue;
        };
        let entry = conf["health"]
            .as_array()
            .into_iter()
            .flatten()
            .find(|r| !source["id"].is_null() && r["sourceId"] == source["id"]);
        if let Some(e) = entry {
            let count = e["consecutiveFailures"].as_u64().unwrap_or(0);
            if count >= failures {
                let last = e["lastAttempt"]
                    .as_str()
                    .and_then(|v| at(v).ok())
                    .map(|v| v.format("%d/%m %H:%M").to_string())
                    .unwrap_or_default();
                result.push(format!(
                    "{name} : {count} échecs consécutifs ; dernier essai {last}."
                ));
                continue;
            }
            if e["lastSuccess"]
                .as_str()
                .and_then(|v| at(v).ok())
                .is_some_and(|t| current - t <= freshness)
            {
                continue;
            }
        }
        result.push(format!(
            "{name} : collecte attendue absente ou trop ancienne."
        ));
    }
    result
}
fn now() -> Local<Time> {
    let utc: DateTime<chrono::Utc> = std::time::SystemTime::now().into();
    let local = crate::schedule::local_time(utc.timestamp()).ok_or(BAD)?;
    let seconds = local.and_utc().timestamp() - utc.timestamp();
    Ok(utc.with_timezone(&FixedOffset::east_opt(seconds.try_into().map_err(|_| BAD)?).ok_or(BAD)?))
}
// The journal stores timestamps in UTC. Convert the *attempt* to its own
// local day and offset across DST changes. Success
// timestamps are compared as instants and must not be rounded to hours.
pub(super) fn health_view(settings: &Value, operations: &Value) -> Local<Value> {
    let entries = operations["health"].as_array().ok_or(BAD)?;
    let mut health = Vec::with_capacity(entries.len());
    for r in entries {
        let utc = at(r["lastAttempt"].as_str().ok_or(BAD)?)?.timestamp();
        let local = crate::schedule::local_time(utc).ok_or(BAD)?;
        let offset = i32::try_from(local.and_utc().timestamp() - utc).map_err(|_| BAD)?;
        let date = local
            .and_local_timezone(FixedOffset::east_opt(offset).ok_or(BAD)?)
            .single()
            .ok_or(BAD)?;
        health.push(
            json!({"sourceId":r["sourceId"],"consecutiveFailures":r["consecutiveFailures"],
            "lastSuccess":r["lastSuccess"],"lastAttempt":stamp(date)}),
        );
    }
    let sources = settings["sources"]
        .as_array()
        .into_iter()
        .flatten()
        .map(
            |s| json!({"id":s["id"],"name":s["name"],"includedInCampaign":s["includedInCampaign"]}),
        )
        .collect::<Vec<_>>();
    let automation = &settings["automation"];
    Ok(
        json!({"sources":sources,"automation":{"failureAlertThreshold":automation["failureAlertThreshold"],
        "freshnessHours":automation["freshnessHours"],"health":health}}),
    )
}

impl Host {
    pub(in crate::ui::original) fn alerts_after_collection(&mut self, web: &Original) -> Local<()> {
        if self.check
            || self.demo.is_some()
            || !self.records_cache.live()
            || self.records_cache.testing()
        {
            return Err(PROFILE);
        }
        self.alert_request(web, AFTER_COLLECTION, &Value::Null)
            .map(|_| ())
    }

    pub(in crate::ui::original) fn alert_request(
        &mut self,
        web: &Original,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let profile = self.profile;
        let role = profile.active();
        if role == Role::User {
            return Err(personal::DENIED);
        }
        let epoch = policy::generation();
        let guard = || {
            if policy::blocked()
                || policy::profile() != profile
                || policy::generation() != epoch
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        guard()?;
        if self.demo.is_some() || self.change || self.archives.busy() || self.journal.active() {
            return Err(PROFILE);
        }
        let session = self.current();
        let file = self.records_cache.file.as_ref();
        let now = now()?;
        let testing = self.records_cache.testing();
        // Alerts use the same site- and profile-checked health records as
        // operations.list. Never take health supplied by a mapping or import.
        let projection;
        let settings = if op == "alerts.get" && !testing {
            let active = if !self.check && self.archives.source.is_some() {
                let site = Site::parse(&archives::site(&self.settings.value)?).ok_or(PROFILE)?;
                let root = work::local(false)?;
                workspace::sources::health::Binding::read(
                    &root,
                    role,
                    site.home(),
                    &self.settings.value,
                )?
                .map(|b| (root, site, b))
            } else {
                None
            };
            projection = health_view(
                active
                    .as_ref()
                    .map_or(&self.settings.value, |(_, _, b)| &b.settings),
                &self.operations(false)?,
            )?;
            if let Some((root, site, binding)) = active {
                binding.verify(&root, role, site.home())?;
            }
            guard()?;
            &projection
        } else {
            file.map_or(&self.settings.value, |f| f.settings(&self.settings.value))
        };
        let mut source = if matches!(
            op,
            "alerts.get"
                | "alerts.rules"
                | "alerts.acknowledge"
                | "alerts.resolve"
                | "alerts.snooze"
        ) {
            None
        } else {
            file.map(|f| Source::local(&f.table, &session, "", now.naive_local(), &f.mapping))
        };
        let mut queries = demo::requetes::State::original();
        let base = if testing {
            None
        } else {
            Some(work::local(self.check)?)
        };
        if let (Some(data), Some(file)) = (&mut source, file)
            && matches!(op, "alerts.measures" | "alerts.evaluate" | AFTER_COLLECTION)
        {
            if let Some(base) = &base {
                let store = history::Store::new(base, role, || guard().is_ok())?;
                store.change("queries-v1", |previous: Option<Vec<Value>>| {
                    queries.refresh(previous)?;
                    Ok(((), None))
                })?;
                data.queries = queries.library();
            } else if let Some(q) = &file.queries {
                data.queries = q.library();
            }
        }
        let ctx = Context {
            role,
            revision: self.revision,
            now,
            settings,
            session: &session,
            source,
        };
        let answer = if let Some(base) = base {
            self.alert_book.exercise = None;
            self.alert_book.transact(&base, &ctx, op, a, guard)?
        } else {
            self.alert_book.exercise(&ctx, op, a)?
        };
        guard()?;
        if let Some(payload) = answer.event {
            event(web, "alerts.changed", payload).map_err(|_| FAILED)?;
        }
        Ok(answer.value)
    }
}
