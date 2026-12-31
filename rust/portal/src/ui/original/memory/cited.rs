//! Only the latest answer delivered by this window can authorize a local rating.
//! No title, ticket number, revision or solution is accepted from a page.
use super::*;
use crate::{
    library::{Library, resolution::Evidence},
    workspace::ratings::Ratings,
};
use std::collections::BTreeMap;

const GONE: &str = "Cette source n’est plus dans la conversation. Posez de nouveau la question.";
const CONFIRM: &str = "Confirmez d’abord : la mémoire n’enregistre et n’oublie rien sans un clic.";

const TTL: Duration = Duration::from_secs(12 * 3600);
struct Scope {
    epoch: i64,
    role: Role,
    revision: u64,
    at: Instant,
}
impl Scope {
    fn new(role: Role, revision: u64) -> Self {
        Self {
            epoch: policy::generation(),
            role,
            revision,
            at: Instant::now(),
        }
    }
    fn valid(&self, role: Role, revision: u64, ttl: Duration) -> bool {
        role != Role::User
            && self.role == role
            && self.revision == revision
            && self.epoch == policy::generation()
            && self.at.elapsed() < ttl
    }
}
pub(in crate::ui::original) struct Proposal {
    token: String,
    scope: Scope,
    site: String,
}
impl Proposal {
    fn prepare(q: &str, role: Role, revision: u64, site: &str) -> Local<Option<(Self, Value)>> {
        static REQUEST: LazyLock<regex::Regex> = LazyLock::new(|| {
            regex::Regex::new(r"(?i)^(?:retiens|mémorise|memorise|souviens-toi)(?: que)?\s+([^;\r\n]{1,80}?)\s+(?:signifie|veut dire|=)\s+([^;\r\n]{1,80})$").unwrap()
        });
        let Some(m) = REQUEST.captures(q.trim()) else {
            return Ok(None);
        };
        if role == Role::User {
            return Err(PROFILE);
        }
        let term = m[1].trim();
        let meaning = m[2].trim().trim_end_matches('.');
        let mut words = Vocabulary::new(site);
        words.edit(&format!("{term};{meaning}"), false)?;
        let token = team::guid()?;
        let answer = json!({"mode":"memory","message":"Vérifiez cette définition avant de la retenir sur ce poste.",
           "memoryCard":{"action":"keep","kind":"vocabulaire","term":term,"meaning":meaning,"token":token}});
        Ok(Some((
            Self {
                token,
                scope: Scope::new(role, revision),
                site: site.into(),
            },
            answer,
        )))
    }
    pub(super) fn matches(&self, a: &Value, role: Role, revision: u64, site: &str) -> bool {
        a["token"] == self.token && self.site == site && self.scope.valid(role, revision, TTL)
    }
}
pub(in crate::ui::original) struct Query {
    scope: Scope,
    question: String,
    conversation: String,
    site: String,
}
pub(in crate::ui::original) struct Citations {
    query: Query,
    entries: BTreeMap<String, Evidence>,
    withdraw: Option<(String, String, Ratings, Instant)>,
}
impl Query {
    pub(in crate::ui::original) fn new(role: Role, revision: u64, a: &Value) -> Self {
        Self {
            scope: Scope::new(role, revision),
            question: a["question"].as_str().unwrap_or("").trim().into(),
            conversation: a["conversationId"].as_str().unwrap_or("").into(),
            site: a["installation"].as_str().unwrap_or("").into(),
        }
    }
    pub(in crate::ui::original) fn cited(self, answer: &Value) -> Citations {
        let mut entries = BTreeMap::new();
        if answer["simulated"] == false
            && let Some(sources) = answer["sources"].as_array()
        {
            for s in sources {
                let Some(key) = s["key"].as_str() else {
                    continue;
                };
                if s["verifiedSolution"] != true
                    || !answer["points"].as_array().is_some_and(|p| {
                        p.iter()
                            .any(|r| r["sourceKey"] == key && r["quote"] == s["excerpt"])
                    })
                {
                    continue;
                }
                let Some(number) = s["ticket"]["id"].as_str().and_then(|n| n.parse().ok()) else {
                    continue;
                };
                entries.insert(
                    key.to_owned(),
                    Evidence {
                        number,
                        revision: s["revision"].as_i64().unwrap_or(0),
                        title: s["title"].as_str().unwrap_or("").into(),
                        solution: s["excerpt"].as_str().unwrap_or("").into(),
                    },
                );
            }
        }
        Citations {
            query: self,
            entries,
            withdraw: None,
        }
    }
}
impl Citations {
    pub(super) fn displays(&self, matches: impl Fn(&str) -> bool) -> bool {
        self.entries
            .values()
            .any(|e| matches(&e.title) || matches(&e.solution))
    }
    pub(super) fn verify_link(
        &self,
        db: &Library,
        key: &str,
        role: Role,
        revision: u64,
    ) -> Local<String> {
        let entry = self.entries.get(key).ok_or(GONE)?;
        if !self
            .query
            .scope
            .valid(role, revision, Duration::from_secs(30 * 60))
            || db.cited_solution(role, key, entry.number)? != *entry
        {
            return Err(GONE);
        }
        Ok(hash(&entry.solution))
    }
    // A previous rating stores only its opaque key. Do not copy it or
    // manufacture the corresponding question in the new private book.
    pub(super) fn legacy_vote(
        &self,
        a: &Value,
        role: Role,
        revision: u64,
        ratings: &Ratings,
    ) -> Local<bool> {
        let (_, e, _) = self.checked(a, role, revision)?;
        let id = ratings.reference(e, &self.query.question)?;
        Ok(ratings.value(&id).is_some())
    }
    pub(super) fn preview_token(&self, a: &Value) -> bool {
        self.withdraw
            .as_ref()
            .is_some_and(|(token, _, _, _)| a["token"] == *token)
    }
    pub(super) fn check_link(&self, a: &Value, role: Role, revision: u64) -> Local<()> {
        let q = &self.query;
        if !q.scope.valid(role, revision, Duration::from_secs(30 * 60))
            || a["source"] != "cache"
            || a["conversationId"] != q.conversation
            || q.conversation.is_empty()
            || a["installation"].as_str().unwrap_or("") != q.site
            || a.get("chunkKey").is_some_and(|v| v != "")
            || ["number", "revision", "title", "solution"]
                .iter()
                .any(|k| a.get(*k).is_some())
        {
            return Err(GONE);
        }
        Ok(())
    }
    fn checked<'a>(
        &'a self,
        a: &Value,
        role: Role,
        revision: u64,
    ) -> Local<(&'a str, &'a Evidence, bool)> {
        if a["confirmed"] != true {
            return Err(CONFIRM);
        }
        self.check_link(a, role, revision)?;
        if a["question"].as_str().map(str::trim) != Some(self.query.question.as_str()) {
            return Err(GONE);
        }
        let (key, e) = self
            .entries
            .get_key_value(a["key"].as_str().ok_or(GONE)?)
            .ok_or(GONE)?;
        Ok((key, e, a["works"].as_bool().ok_or(GONE)?))
    }
    fn target(&self, ratings: &Ratings, id: &str) -> Local<Value> {
        for e in self.entries.values() {
            if ratings.reference(e, &self.query.question)? == id
                && let Some(value) = ratings.value(id)
            {
                return Ok(item(id, value, e));
            }
        }
        Err(GONE)
    }
}
fn item(id: &str, works: bool, e: &Evidence) -> Value {
    json!({"id":id,"works":works,"kind":"solution","label":if works{"A réglé"}else{"Sans effet"},
        "text":format!("Ticket #{} · {}",e.number,e.title),"source":"Bibliothèque locale"})
}
impl Host {
    pub(in crate::ui::original) fn ask_library(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User || self.archives.busy() {
            return Err(PROFILE);
        }
        let q = a["question"]
            .as_str()
            .map(str::trim)
            .filter(|s| !s.is_empty() && s.encode_utf16().count() <= 4000)
            .ok_or("Saisissez une demande.")?;
        let installation = a["installation"].as_str().unwrap_or("");
        if a["conversationId"]
            .as_str()
            .is_some_and(|c| c.encode_utf16().count() > 64)
        {
            return Err(STALE);
        }
        let home = if self.demo.is_some() {
            "simulation.glpi-pilot.invalid".to_owned()
        } else {
            if self.check || self.archives.source.is_none() {
                return Err(PROFILE);
            }
            archives::site(&self.settings.value)?
        };
        if !installation.is_empty() && installation != home && installation != &hash(&home)[..24] {
            return Err(STALE);
        }
        self.feedback = None;
        if a["omitMemory"] != true
            && a["plain"] != true
            && let Some((proposal, mut result)) = Proposal::prepare(q, role, self.revision, &home)?
        {
            if self.demo.is_some() {
                self.proposed = Some(proposal);
            } else {
                result["memoryCard"] = self.offer_private(web, &result["memoryCard"], &home)?;
            }
            result["simulated"] = json!(self.demo.is_some());
            return Ok(result);
        }
        if let Some(d) = &mut self.demo {
            return d.local_answer(q, installation);
        }
        self.archive_action(win, web, id, "library.relais.ask", a)
    }
    pub(super) fn dismiss(&mut self, a: &Value) -> Local<Value> {
        let token = a["token"].as_str().unwrap_or("");
        if token.encode_utf16().count() > 64 {
            return Err(UNSUPPORTED);
        }
        let role = self.profile.active();
        let site = if self.demo.is_some() {
            "simulation.glpi-pilot.invalid".into()
        } else {
            archives::site(&self.settings.value).unwrap_or_default()
        };
        let dismissed = self
            .proposed
            .as_ref()
            .is_some_and(|p| p.matches(a, role, self.revision, &site));
        if dismissed {
            self.proposed = None;
        }
        Ok(json!({"dismissed":dismissed}))
    }
    pub(super) fn rate_citation(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if op != "relais.memory.forget.preview" && a["confirmed"] != true {
            return Err(CONFIRM);
        }
        if self.check
            || self.demo.is_some()
            || role == Role::User
            || self.archives.busy()
            || self.archives.source.is_none()
        {
            return Err(GONE);
        }
        let cited = self.feedback.as_mut().ok_or(GONE)?;
        if !cited
            .query
            .scope
            .valid(role, self.revision, Duration::from_secs(30 * 60))
        {
            return Err(GONE);
        }
        let root = archives::site(&self.settings.value)?;
        let site = Site::parse(&root).ok_or(GONE)?;
        let base = work::local(false)?;
        let epoch = policy::generation();
        let valid = || {
            if policy::blocked()
                || policy::profile() != self.profile
                || policy::generation() != epoch
                || web.local_source().is_none()
                || archives::read(&base)? != self.archives.source
            {
                return Err(STALE);
            }
            Ok(())
        };
        valid()?;
        let store = workspace::Store::open(&base, site.home(), role)?;
        let current = store.ratings(role)?;
        let mut next = current.clone();
        if op == "relais.memory.forget.preview" {
            cited.withdraw = None;
            let ids = a["ids"].as_array().filter(|v| v.len() == 1).ok_or(STALE)?;
            let target = ids[0].as_str().ok_or(GONE)?;
            let row = cited.target(&current, target)?;
            let token = team::guid()?;
            let result = json!({"token":token,"items":[row],"total":1,"all":false,"unreadable":0});
            cited.withdraw = Some((token, target.into(), current, Instant::now()));
            return Ok(result);
        }
        if op == "relais.memory.forget" {
            let (token, target, old, at) = cited.withdraw.take().ok_or(STALE)?;
            if a["token"] != token || old != current || at.elapsed() > Duration::from_secs(300) {
                return Err(STALE);
            }
            next.withdraw(&target)?;
            valid()?;
            store.save_ratings(role, &current, &next)?;
            return Ok(json!({"forgotten":1}));
        }
        let (key, e, works) = cited.checked(a, role, self.revision)?;
        let q = &cited.query.question;
        let reference = current.reference(e, q)?;
        let known = !next.rate(e, q, Some(works))?;
        let db = Library::open(&base, &root, role)?;
        let recheck = || {
            valid()?;
            if db.cited_solution(role, key, e.number)? != *e {
                return Err(GONE);
            }
            Ok(())
        };
        recheck()?;
        if !known {
            if !web.confirming(id, || {
                win.confirm(&format!(
                    "Enregistrer cet avis local sur la solution du ticket #{} ?",
                    e.number
                ))
            }) {
                return Err("Choix annulé.");
            }
            recheck()?;
            store.save_ratings(role, &current, &next)?;
        }
        let response = json!({"saved":true,"known":known,"item":item(&reference,works,e)});
        cited.withdraw = None;
        Ok(response)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_a_displayed_cache_citation_authorizes_an_opinion() {
        let mut req = json!({"source":"cache","conversationId":"exchange","question":"réseau en panne","installation":"test","key":"known","confirmed":true,"works":false});
        let answer = json!({"simulated":false,"sources":[{"ticket":{"id":"65"},"key":"known","title":"réseau","revision":4,"verifiedSolution":true,"excerpt":"Rebrancher"}],"points":[{"sourceKey":"known","quote":"Rebrancher"}]});
        let citations = Query::new(Role::Tech, 1, &req).cited(&answer);
        let (_, e, works) = citations.checked(&req, Role::Tech, 1).unwrap();
        assert_eq!(e.number, 65);
        assert!(!works);
        for (k, v) in [
            ("works", Value::Null),
            ("confirmed", json!(false)),
            ("key", json!("fake")),
            ("question", json!("alt")),
            ("conversationId", json!("other")),
            ("installation", json!("other")),
            ("source", json!("live")),
            ("solution", json!("fake")),
        ] {
            let mut changed = req.clone();
            changed[k] = v;
            assert!(citations.checked(&changed, Role::Tech, 1).is_err());
        }
        assert!(citations.checked(&req, Role::User, 1).is_err());
        assert!(citations.checked(&req, Role::Tech, 2).is_err());
        req["works"] = json!(true);
        assert!(citations.checked(&req, Role::Tech, 1).unwrap().2);
        let mut hidden = answer;
        hidden["points"] = json!([]);
        assert!(
            Query::new(Role::Tech, 1, &req)
                .cited(&hidden)
                .checked(&req, Role::Tech, 1)
                .is_err()
        );
    }
    #[test]
    fn proposal_bound_to_scope_and_deadline() {
        let (mut p, view) = Proposal::prepare(
            "Retiens que RPV signifie réseau privé",
            Role::Tech,
            1,
            "site",
        )
        .unwrap()
        .unwrap();
        let card = &view["memoryCard"];
        assert_eq!(card["meaning"], "réseau privé");
        assert!(p.matches(card, Role::Tech, 1, "site"));
        assert!(!p.matches(card, Role::Admin, 1, "site"));
        assert!(!p.matches(card, Role::Tech, 1, "other"));
        p.scope.at -= TTL;
        assert!(!p.matches(card, Role::Tech, 1, "site"));
    }
}
