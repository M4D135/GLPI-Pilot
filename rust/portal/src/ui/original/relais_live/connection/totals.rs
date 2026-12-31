//! library.tickets.total. A page may request a count, never provide one.
//! Only the native session supplies identity, observation and title evidence.
use super::*;
use crate::{
    hash,
    library::{Library, sharing::Settings},
    ui::collect::live::original::capture::IndexRead,
};
use chrono::{DateTime, FixedOffset, Utc};
use records_cache::personal::Selection;
use serde::{Deserialize, Serialize};
use std::path::Path;
mod receipt;
mod remote;
#[cfg(test)]
mod tests;

const DENIED: &str = "Cette opération nécessite le profil Technicien ou Administrateur.";
const CONTEXT: &str = "Le contexte de la liste GLPI n’est pas confirmé.";
const CACHE: &str = "Ce relevé conservé ne correspond pas à la source GLPI sélectionnée.";
const CHANGED: &str = "La source GLPI a changé pendant le comptage.";
const MISMATCH: &str = "La session du navigateur ne correspond pas à cette installation GLPI.";
const UNKNOWN: &str = "GLPI n’a pas confirmé le total de ce périmètre.";
const RESTORE: &str = "Le filtre précédent n’a pas pu être restauré dans la session GLPI ; la page de recherche affichée est conservée.";

fn unavailable(message: &str) -> Value {
    let mut value = demo::resolution::unavailable();
    value["message"] = json!(message);
    value
}
fn access(role: Role) -> Local<()> {
    if role == Role::User {
        Err(DENIED)
    } else {
        Ok(())
    }
}
fn blocked(session: &Value, matched: bool) -> Option<Value> {
    let cached = session["cachedSource"] == true;
    let proof = &session["provenance"];
    if session["fileSource"] == true
        || session["testMode"] == true
        || session["demo"] == true
        || session["historical"] == true && !cached
        || matches!(
            proof["sourceKind"].as_str(),
            Some("demo" | "local" | "simulation" | "file")
        )
    {
        return Some(demo::resolution::unavailable());
    }
    if (session["loaded"] == true || cached)
        && (!matched
            || proof["scopeVerified"] != true
            || proof["searchVerified"] != true
            || !matches!(proof["sourceKind"].as_str(), Some("browser" | "glpi"))
            || proof["scopeFingerprint"].as_str().is_none_or(str::is_empty))
    {
        return Some(unavailable(if cached { CACHE } else { CONTEXT }));
    }
    None
}
fn requested(args: &Value, allowed: bool) -> Local<bool> {
    if !allowed {
        return Ok(false);
    }
    args.get("refresh")
        .map_or(Ok(false), |v| v.as_bool().ok_or("Choix invalide : refresh"))
}
type At = DateTime<FixedOffset>;

mod receipt_time {
    use super::At;
    use serde::{Deserialize, Deserializer, Serializer, de::Error};

    pub(super) fn serialize<S: Serializer>(at: &At, s: S) -> Result<S::Ok, S::Error> {
        s.serialize_str(&at.to_rfc3339())
    }

    pub(super) fn deserialize<'de, D: Deserializer<'de>>(d: D) -> Result<At, D::Error> {
        At::parse_from_rfc3339(&String::deserialize(d)?).map_err(D::Error::custom)
    }
}

fn now() -> At {
    let t: DateTime<Utc> = std::time::SystemTime::now().into();
    t.fixed_offset()
}

#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub(super) struct Observation {
    key: String,
    scope: String,
    total: u32,
    #[serde(with = "receipt_time")]
    at: At,
}
impl Observation {
    fn valid(&self, key: &str, scope: &str, time: At) -> bool {
        self.key == key
            && !key.is_empty()
            && self.scope == scope
            && !scope.is_empty()
            && self.total <= i32::MAX as u32
            && self.at.timestamp() > 0
            && self.at <= time
    }
    fn history(session: &Value, key: &str, scope: &str) -> Option<Self> {
        let proof = &session["provenance"];
        if session["complete"] != true
            || session["quality"]["finalTotalVerified"] != true
            || proof["method"] != "ticket-history-index"
            || proof["searchVerified"] != true
            || proof["scopeVerified"] != true
            || proof["scopeFingerprint"] != scope
        {
            return None;
        }
        let at = DateTime::parse_from_rfc3339(session["date"].as_str()?).ok()?;
        let total = u32::try_from(session["expectedTotal"].as_u64()?).ok()?;
        let result = Self {
            key: key.into(),
            scope: scope.into(),
            total,
            at,
        };
        result.valid(key, scope, now()).then_some(result)
    }
}
fn later(a: Option<Observation>, b: Option<Observation>) -> Option<Observation> {
    match (a, b) {
        (Some(a), Some(b)) if a.at >= b.at => Some(a),
        (a, b) => b.or(a),
    }
}
#[derive(Clone)]
struct Titles {
    observation: Observation,
    indexed: usize,
    complete: bool,
    filtered: bool,
}
fn render(
    mut value: Option<Observation>,
    titles: Option<Titles>,
    can_refresh: bool,
    refreshed: Option<bool>,
) -> Value {
    let titles = titles
        .filter(|i| i.indexed <= i.observation.total as usize && !i.observation.scope.is_empty());
    if let Some(index) = &titles
        && refreshed.is_none()
        && value.as_ref().is_none_or(|v| v.at < index.observation.at)
    {
        if value
            .as_ref()
            .is_some_and(|v| v.scope != index.observation.scope)
        {
            value = None
        }
        if !index.filtered {
            value = Some(index.observation.clone())
        }
    }
    let valid = titles.filter(|i| {
        !i.filtered
            && value.as_ref().is_some_and(|v| {
                v.scope == i.observation.scope
                    && v.key == i.observation.key
                    && i.indexed <= v.total as usize
            })
    });
    let message = match (&value, refreshed) {
        (None, _) if can_refresh => "Vérifiez le total tous statuts dans GLPI.".to_owned(),
        (None, _) => "Aucun total tous statuts vérifié pour ce périmètre.".to_owned(),
        (Some(_), Some(ok)) => {
            let base = "Tous statuts hors corbeille dans les entités actives.";
            if ok {
                base.to_owned()
            } else {
                format!("{base} {RESTORE}")
            }
        }
        (Some(_), None) => {
            "Dernier total vérifié dans GLPI, tous statuts hors corbeille.".to_owned()
        }
    };
    json!({"total":value.as_ref().map(|v|v.total),"observedAt":value.as_ref().map(|v|v.at.to_rfc3339()),
      "indexed":valid.as_ref().map(|i|i.indexed),
      "complete":valid.is_some_and(|i|i.complete&&value.as_ref().is_some_and(|v|v.total==i.observation.total&&i.indexed==v.total as usize)),
      "canRefresh":can_refresh,"message":message})
}

#[derive(Clone, PartialEq, Eq)]
struct Binding {
    key: String,
    scope: String,
    home: String,
    account: String,
    durable: bool,
    epoch: i64,
    revision: u64,
    role: Role,
}
impl Binding {
    fn observation(&self, total: u32, at: At) -> Observation {
        Observation {
            key: self.key.clone(),
            scope: self.scope.clone(),
            total,
            at,
        }
    }
    fn observe(
        &self,
        source: &str,
        all: bool,
        targeted: bool,
        total: Option<u32>,
        at: At,
    ) -> Option<Observation> {
        if source != self.home || !all || targeted {
            return None;
        }
        let observation = self.observation(total?, at);
        self.current(&observation).then_some(observation)
    }
    fn current(&self, o: &Observation) -> bool {
        o.valid(&self.key, &self.scope, now())
    }
    fn titles(&self, c: &Connection, root: &Path, history: Option<Observation>) -> Option<Titles> {
        // The native index scans the replica. It can corroborate an already
        // attested inventory, never create one or update its timestamp.
        let observation = history?;
        if c.displayed || c.reader.count() != observation.total as usize {
            return None;
        }
        let db =
            Library::existing_local(root, self.home.trim_end_matches('/'), self.role).ok()??;
        let (indexed, complete) = db
            .covered_titles(c.reader.verified_titles(), || policy::profile().active())
            .ok()?;
        Some(Titles {
            observation,
            indexed,
            complete,
            filtered: false,
        })
    }
}
impl Host {
    fn total_binding(&self, web: &Original) -> Local<Binding> {
        let site = self.live_site()?;
        let c = self.relais_live.connection.as_ref().ok_or(CONTEXT)?;
        if web.local_source().is_none() || self.revision != c.revision || !c.ticket_ready() {
            return Err(LOST);
        }
        if c.browser.site.home() != site.home() {
            return Err(MISMATCH);
        }
        let role = self.profile.active();
        let home = site.home().to_owned();
        let scope = c.reader.identity(&c.browser)?;
        let (account, durable) = remote::account(&c.browser)?;
        let preferences = Settings::load(&work::local(false)?, home.trim_end_matches('/'), role)?;
        let (zone, order) = preferences.collection_clock();
        let signature = Selection::binding(&self.settings.value, zone, order, &scope);
        let source = self.archives.source.as_deref().ok_or(CONTEXT)?;
        let key = hash(json!([home, signature, hash(source), role, account]).to_string());
        if !c.reader.valid() || c.active != c.browser.current() {
            return Err(LOST);
        }
        Ok(Binding {
            key,
            scope,
            home,
            account,
            durable,
            role,
            epoch: policy::generation(),
            revision: self.revision,
        })
    }
    fn verify_total(&self, web: &Original, expected: &Binding) -> Local<()> {
        if self.total_binding(web).as_ref() == Ok(expected) {
            Ok(())
        } else {
            Err(CHANGED)
        }
    }
    pub(in crate::ui::original) fn ticket_total(
        &mut self,
        web: &Original,
        id: &str,
        args: &Value,
    ) -> Local<Value> {
        access(self.profile.active())?;
        let session = self.current();
        if self.demo.is_some()
            || self.check
            || self.records_cache.testing()
            || self.archives.source.is_none()
            || policy::blocked()
        {
            return Ok(demo::resolution::unavailable());
        }
        // Only file/worksheet caches are currently restorable on this client.
        // None has the source-key receipt of a verified offline GLPI list.
        let live = self.records_cache.live();
        if let Some(v) = blocked(&session, live) {
            return Ok(v);
        }
        let binding = match self.total_binding(web) {
            Ok(value) => value,
            Err(e) => {
                if args["refresh"] == true {
                    return Err(e);
                }
                return Ok(unavailable(CONTEXT));
            }
        };
        if session["loaded"] == true
            && (!live
                || session["provenance"]["scopeFingerprint"] != binding.scope
                || session["source"] != binding.home)
        {
            return Ok(unavailable(CONTEXT));
        }
        let c = self.relais_live.connection.as_mut().ok_or(LOST)?;
        let can_refresh = !c.monitor.active()
            && c.request.is_none()
            && c.capture.is_none()
            && !self.archives.busy();
        if requested(args, can_refresh)? {
            c.begin_total(id, binding)?;
            return Ok(Value::Null);
        }
        let root = work::local(false)?;
        let saved = receipt::read(&root, &binding);
        let memory = c
            .last_total
            .as_ref()
            .filter(|v| binding.current(v))
            .cloned();
        let history = Observation::history(&session, &binding.key, &binding.scope);
        let titles = binding.titles(c, &root, history.clone());
        let value = later(later(saved, memory), history);
        self.verify_total(web, &binding)?;
        Ok(render(value, titles, can_refresh, None))
    }
    pub(super) fn finish_total(&mut self, web: &Original, completed: Counting) -> Local<Value> {
        let Counting {
            binding, outcome, ..
        } = completed;
        let (observation, restored) = outcome.ok_or(UNKNOWN)?;
        let root = work::local(false)?;
        self.verify_total(web, &binding)?;
        let session = self.current();
        let history = Observation::history(&session, &binding.key, &binding.scope);
        let c = self.relais_live.connection.as_ref().ok_or(LOST)?;
        let titles = binding.titles(c, &root, history);
        if !binding.current(&observation) {
            return Err(CHANGED);
        }
        // A write failure must not manufacture a failure of the GLPI read.
        // Use the receipt only in this connection if no account menu is visible.
        if binding.durable {
            let _ = receipt::save(&root, &binding, &observation, || {
                self.verify_total(web, &binding)
            });
        }
        self.verify_total(web, &binding)?;
        let c = self.relais_live.connection.as_mut().ok_or(LOST)?;
        c.last_total = Some(observation.clone());
        Ok(render(Some(observation), titles, true, Some(restored)))
    }
}

pub(super) struct Counting {
    binding: Binding,
    scan: Option<IndexRead>,
    prior: Option<Vec<[String; 2]>>,
    restore: Option<remote::Restore>,
    outcome: Option<(Observation, bool)>,
}

pub(super) fn check_on_fixture(
    c: &mut Connection,
    wait: impl FnOnce(&mut Connection) -> Local<Value>,
) -> Local<()> {
    if !c.browser.is_fixture_view() || c.request.is_some() || !c.ticket_ready() {
        return Err(LOST);
    }
    let (account, durable) = remote::account(&c.browser)?;
    let scope = c.reader.identity(&c.browser)?;
    let active = c.browser.current();
    let binding = Binding {
        key: hash("synthetic"),
        scope: scope.clone(),
        home: c.browser.site.home().into(),
        account,
        durable,
        role: policy::profile().active(),
        epoch: policy::generation(),
        revision: c.revision,
    };
    c.begin_total("fixture-total", binding)?;
    let result = wait(c)?;
    let completed = c.counting.take().ok_or(LOST)?;
    let (observed, restored) = completed.outcome.ok_or(UNKNOWN)?;
    let response = render(Some(observed), None, true, Some(restored));
    if !result.is_null()
        || response["total"] != 2
        || response["complete"] != false
        || !response["indexed"].is_null()
        || response["observedAt"].as_str().is_none()
        || c.browser.current() != active
        || !c.ticket_ready()
        || c.reader.identity(&c.browser)? != scope
        || fixture::posts() != 0
    {
        return Err(UNKNOWN);
    }
    Ok(())
}
