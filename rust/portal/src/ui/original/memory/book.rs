//! Private assistant memories, independent of shared libraries, backups and exports.
//! Scope and origin proofs come from the host, never from page arguments.
use super::*;
use chrono::{DateTime, Utc};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, HashSet};
use std::path::Path;
mod host;
mod rules;
#[cfg(test)]
mod tests;
mod view;
use rules::*;

const DESK: &str = "poste-local";
const DAMAGED: &str = "Le fichier de la mémoire ne peut pas être lu.";
const DENIED: &str = "Cette opération nécessite le profil Technicien ou Administrateur.";
const OWNER: &str = "La mémoire personnelle nécessite une identité GLPI vérifiée.";
const REPLACED: &str = "La solution de ce ticket a changé. Vérifiez la source et retirez l’ancien retour si nécessaire.";
const CHANGED: &str = "La mémoire a changé depuis cet aperçu. Relancez la demande.";
const GONE: &str = "Ce souvenir n’existe plus.";
const MISSING: &str = "Cette source n’est plus dans la conversation. Posez de nouveau la question.";
const EXPIRED: &str = "Cette proposition n’est plus valable. Écrivez-la de nouveau.";
const CONSENT: &str = "Confirmez d’abord : la mémoire n’enregistre et n’oublie rien sans un clic.";
const COPIED: &str = "Cette phrase reprend un texte de ticket ou de réponse. À écrire autrement : la mémoire ne garde que ce qui est tapé ici.";
const FULL: &str =
    "La mémoire est pleine. Oubliez des souvenirs dans Réglages › Assistant › Mémoire.";
const LIMIT: usize = 500;
const PENDING: u64 = 12 * 3600;
const MAX_SIZE: usize = 64 * 1024 * 1024;
const FILE: &str = "memory.v1";

fn now() -> DateTime<Utc> {
    std::time::SystemTime::now().into()
}
fn expires(seconds: u64) -> String {
    (now() + chrono::TimeDelta::seconds(seconds as i64)).to_rfc3339()
}

#[derive(Clone, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Item {
    id: String,
    kind: String,
    text: String,
    context: String,
    term: String,
    meaning: String,
    target: String,
    works: bool,
    owner: String,
    site: String,
    author: String,
    ticket: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    passage: String,
    date: String,
    previous: String,
    active: bool,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Book {
    version: u32,
    generation: String,
    revision: u64,
    items: Vec<Item>,
    forgotten: BTreeSet<String>,
}
struct Scope<'a> {
    role: Role,
    owner: String,
    site: &'a str,
    author: &'a str,
    revision: u64,
    epoch: i64,
}
impl<'a> Scope<'a> {
    fn new(
        role: Role,
        verified: Option<&str>,
        site: &'a str,
        author: &'a str,
        revision: u64,
        epoch: i64,
    ) -> Local<Self> {
        let owner = if role == Role::User {
            let subject = verified
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .ok_or(OWNER)?;
            hash(format!("{site}\n{subject}"))
        } else {
            String::new()
        };
        Ok(Self {
            role,
            owner,
            site,
            author,
            revision,
            epoch,
        })
    }
    fn stamp(&self) -> String {
        hash(format!(
            "{:?}\n{}\n{}\n{}\n{}",
            self.role, self.owner, self.site, self.revision, self.epoch
        ))
    }
    fn owns(&self, item: &Item) -> bool {
        item.owner == self.owner
    }
}
struct Plan {
    scope: String,
    revision: String,
    at: Instant,
    ids: BTreeSet<String>,
    pending: BTreeSet<String>,
    reset: bool,
}
struct Offer {
    scope: String,
    at: Instant,
    expires: String,
    token: String,
    closed: Vec<u8>,
}
#[derive(Default)]
pub(in crate::ui::original) struct Pending {
    plans: BTreeMap<String, Plan>,
    offers: Vec<Offer>,
}
impl Pending {
    fn purge(&mut self) {
        self.offers
            .retain(|p| p.at.elapsed() <= Duration::from_secs(PENDING));
        self.plans
            .retain(|_, p| p.at.elapsed() <= Duration::from_secs(PREVIEW_SECONDS));
    }
    fn offer(&mut self, scope: &Scope<'_>, a: &Value, site: &str) -> Local<Value> {
        self.purge();
        let mut item = Item {
            site: site.into(),
            owner: scope.owner.clone(),
            author: scope.author.into(),
            ..Item::default()
        };
        item.fields(a, false, true)?;
        item.check()?;
        let origin = scope.stamp();
        let mut duplicate = None;
        for (n, p) in self.offers.iter().enumerate() {
            if p.scope == origin && p.item()?.identity() == item.identity() {
                duplicate = Some(n);
                break;
            }
        }
        let pending = Offer {
            scope: origin,
            at: Instant::now(),
            expires: expires(PENDING),
            token: team::guid()?,
            closed: workspace::sealed(&item)?,
        };
        let out = pending.view()?;
        if let Some(n) = duplicate {
            self.offers.remove(n);
        }
        if self.offers.len() == 20 {
            self.offers.remove(0);
        }
        self.offers.push(pending);
        Ok(out)
    }
}
impl Offer {
    fn item(&self) -> Local<Item> {
        workspace::unseal(&self.closed)
    }
    fn view(&self) -> Local<Value> {
        let x = self.item()?;
        Ok(
            json!({"action":"keep","token":self.token,"kind":x.kind,"text":x.text,"term":x.term,"meaning":x.meaning,"expiresAt":self.expires}),
        )
    }
}
type Inspect<'a> = dyn Fn(&str, &str, &[&str]) -> Local<String> + 'a;
type Export<'a> = dyn Fn(&[u8]) -> Local<Option<String>> + 'a;
struct Hooks<'a> {
    guard: &'a dyn Fn() -> Local<()>,
    confirm: &'a dyn Fn(&str) -> bool,
    inspect: &'a Inspect<'a>,
    export: &'a Export<'a>,
    legacy: Option<&'a Value>,
}
impl Book {
    fn open(file: &Path) -> Local<Self> {
        if !file.try_exists().map_err(|_| team::IO)? {
            return Ok(Self {
                version: 1,
                generation: team::guid()?,
                revision: 0,
                items: vec![],
                forgotten: BTreeSet::new(),
            });
        }
        let book: Self = workspace::unseal(&team::read(file, MAX_SIZE)?).map_err(|_| DAMAGED)?;
        book.validate()?;
        Ok(book)
    }
    fn validate(&self) -> Local<()> {
        if self.version != 1
            || !team::identifier(&self.generation)
            || self.items.len() > LIMIT * 11
            || self
                .forgotten
                .iter()
                .any(|s| s.len() != 64 || !s.bytes().all(|c| c.is_ascii_hexdigit()))
        {
            return Err(DAMAGED);
        }
        let mut seen = BTreeMap::new();
        let mut live = HashSet::new();
        for x in &self.items {
            if !team::identifier(&x.id)
                || DateTime::parse_from_rfc3339(&x.date).is_err()
                || x.site.is_empty()
                || x.site.len() > 4096
                || !x.owner.is_empty() && x.owner.len() != 64
                || !x.ticket.is_empty() && (!valid_key(&x.site, &x.ticket) || !x.owner.is_empty())
                || !x.passage.is_empty()
                    && (x.ticket.is_empty()
                        || x.passage.len() != 64
                        || !x.passage.bytes().all(|b| b.is_ascii_hexdigit()))
                || x.kind == "solution"
                    && !x.ticket.is_empty()
                    && (x.target != x.ticket || x.passage.is_empty())
                || !matches!(
                    x.kind.as_str(),
                    "consigne" | "vocabulaire" | "correction" | "solution"
                )
                || x.active && !live.insert(x.identity())
            {
                return Err(DAMAGED);
            }
            if let Some(old) = seen.get(&x.previous).copied() {
                let old: &Item = old;
                if old.active || old.site != x.site || old.owner != x.owner {
                    return Err(DAMAGED);
                }
            }
            if seen.insert(x.id.clone(), x).is_some() {
                return Err(DAMAGED);
            }
        }
        if live.len() > LIMIT {
            return Err(DAMAGED);
        }
        Ok(())
    }
    fn stamp(&self) -> String {
        if self.revision == 0 {
            String::new()
        } else {
            format!("{}:{}", self.generation, self.revision)
        }
    }
    fn commit(&mut self, file: &Path, hooks: &Hooks<'_>, started: Option<Instant>) -> Local<()> {
        let stamp = self.stamp();
        if self.items.is_empty() && self.forgotten.is_empty() {
            self.generation = team::guid()?;
        }
        self.revision = self.revision.checked_add(1).ok_or(FULL)?;
        self.validate()?;
        let sealed = workspace::sealed(self)?;
        if sealed.len() > MAX_SIZE {
            return Err(FULL);
        }
        team::write_checked(file, &sealed, self.revision > 1, || {
            if Self::open(file)?.stamp() != stamp {
                return Err(CHANGED);
            }
            if started.is_some_and(|s| s.elapsed() > Duration::from_secs(PREVIEW_SECONDS)) {
                return Err(PREVIEW_EXPIRED);
            }
            (hooks.guard)()?;
            // Only a new or corrected row is appended. Erasure has its own
            // expiring plan and must still work when a ticket is no longer visible.
            if started.is_none()
                && let Some(item) = self.items.last().filter(|x| !x.ticket.is_empty())
            {
                let fresh = (hooks.inspect)(&item.site, &item.ticket, &[])?;
                if item.passage != fresh {
                    return Err(REPLACED);
                }
            }
            (hooks.guard)()
        })
    }
    fn current<'a>(&'a self, scope: &'a Scope<'_>) -> impl Iterator<Item = &'a Item> {
        self.items
            .iter()
            .rev()
            .filter(move |x| x.active && scope.owns(x))
    }
    fn versions<'a>(&'a self, item: &'a Item) -> Vec<&'a Item> {
        let mut result = Vec::new();
        let mut key = &item.previous;
        // A correction replies from the pre-commit snapshot (previous
        // item + ten ancestors). Only ten stay in the local journal.
        for _ in 0..=10 {
            if key.is_empty() {
                break;
            }
            let Some(row) = self.items.iter().rev().find(|x| &x.id == key) else {
                break;
            };
            result.push(row);
            key = &row.previous;
        }
        result
    }
    fn record(
        &mut self,
        scope: &Scope<'_>,
        op: &str,
        a: &Value,
        proposal: Option<Item>,
        hooks: &Hooks<'_>,
    ) -> Local<(Value, bool)> {
        let correct = op == "correct";
        let feedback = op == "feedback";
        let mut item = if correct {
            let id = text(a, "id", 64, "")?;
            self.items
                .iter()
                .find(|x| x.id == id && scope.owns(x))
                .cloned()
                .ok_or(GONE)?
        } else {
            Item {
                owner: scope.owner.clone(),
                author: scope.author.into(),
                ..Item::default()
            }
        };
        let mut answer = String::new();
        if feedback {
            let key = text(a, "key", 3000, "")?;
            item.site = scope.origin(a, key)?;
            if let Some(source) = sheet(key) {
                item.target = source.key.clone();
            } else if scope.role != Role::User
                && item.site == scope.site
                && a["source"] == "cache"
                && valid_key(scope.site, key)
            {
                // The host checked the question and its proof before taking
                // the private lock. The current solution is verified below.
                item.ticket = key.into();
                item.target = key.into();
            } else {
                return Err(MISSING);
            }
            item.kind = "solution".into();
            item.works = flag(a, "works", false)?;
            item.text = clip(&tidy(text(a, "question", 2000, "")?), 600);
        } else {
            item.fields(a, correct, proposal.is_some())?;
            item.author = scope.author.into();
            if !correct {
                if item.kind == "solution" {
                    return Err("Utilisez les boutons placés sous la réponse.");
                }
                if let Some(p) = proposal {
                    item.site = p.site;
                    item.author = p.author;
                } else {
                    let key = text(a, "key", 3000, "")?;
                    item.site = scope.origin(a, key)?;
                    if let Some(s) = sheet(key) {
                        answer = s.answer.clone();
                    } else if valid_key(scope.site, key)
                        && a["source"] == "cache"
                        && item.site == scope.site
                        && scope.role != Role::User
                    {
                        // The hook compares this key with host citations and the local version.
                        item.ticket = key.into();
                    } else if !key.is_empty() {
                        return Err(
                            "Cette source n’est plus dans la conversation. Posez de nouveau la question. Sans lien choisi, la phrase peut être retenue seule.",
                        );
                    }
                }
            }
        }
        item.check()?;
        let sentences = item.sentences();
        if !sentences.is_empty() || !item.ticket.is_empty() {
            let shown = text(a, "answer", 8000, "")?;
            if sentences
                .iter()
                .any(|s| copies(s, shown) || copies(s, &answer))
            {
                return Err(COPIED);
            }
            let passage = (hooks.inspect)(&item.site, &item.ticket, &sentences)?;
            if !item.ticket.is_empty() {
                if passage.is_empty() {
                    return Err(MISSING);
                }
                if !item.passage.is_empty() && item.passage != passage {
                    return Err(REPLACED);
                }
                item.passage = passage;
            }
        }
        let again = feedback || flag(a, "again", false)?;
        let identity = item.identity();
        let old = if correct {
            if !item.active {
                return Err("Ce souvenir a déjà été corrigé : corrigez sa version courante.");
            }
            let prior = self.items.iter().find(|x| x.id == item.id).ok_or(GONE)?;
            if prior.identity() == identity
                && prior.text == item.text
                && prior.context == item.context
            {
                return Err("Rien n’a changé.");
            }
            Some(item.id.clone())
        } else {
            self.current(scope)
                .find(|x| {
                    x.site == item.site
                        && x.kind == item.kind
                        && if feedback {
                            x.target == item.target
                                && x.works != item.works
                                && fold(&x.text) == fold(&item.text)
                        } else {
                            !item.context.is_empty()
                                && x.ticket == item.ticket
                                && fold(&x.context) == fold(&item.context)
                                && x.identity() != identity
                        }
                })
                .map(|x| x.id.clone())
        };
        if let Some(same) = self
            .current(scope)
            .find(|x| x.identity() == identity && Some(&x.id) != old.as_ref())
        {
            if feedback && same.passage != item.passage {
                return Err(REPLACED);
            }
            if old.is_some() {
                return Err("Un autre souvenir dit déjà la même chose.");
            }
            return Ok((
                json!({"saved":true,"known":true,"item":same.view(&[])}),
                false,
            ));
        }
        if old.is_none() && self.items.iter().filter(|x| x.active).count() >= LIMIT {
            return Err(FULL);
        }
        let mark = hash(format!("{}\n{identity}", self.generation));
        if self.forgotten.contains(&mark) && !again {
            return Ok((
                json!({"saved":false,"forgotten":true,"message":"Ce souvenir a été oublié, sur demande : il ne revient pas tout seul."}),
                false,
            ));
        }
        let prompt = if !item.ticket.is_empty() {
            format!(
                "Retenir dans la mémoire privée de ce poste ?\n{} · ticket #{}\n{}\nLe texte et le numéro du ticket seront enregistrés, chiffrés sur ce poste et inclus dans tout export manuel de la mémoire.",
                item.label(),
                item.ticket.rsplit(':').next().unwrap_or_default(),
                item.text
            )
        } else {
            format!(
                "Retenir dans la mémoire privée de ce poste ?\n{}\n{}",
                item.label(),
                item.text
            )
        };
        if !(hooks.confirm)(&prompt) {
            return Err("Choix annulé.");
        }
        self.forgotten.remove(&mark);
        let mut prune = None;
        if let Some(key) = old {
            let before = self.items.iter().find(|x| x.id == key).ok_or(GONE)?;
            prune = self.versions(before).get(9).map(|x| x.id.clone());
            self.items
                .iter_mut()
                .find(|x| x.id == key)
                .ok_or(GONE)?
                .active = false;
            item.previous = key;
        }
        item.active = true;
        item.id = team::guid()?;
        item.date = now().to_rfc3339();
        let result = if correct {
            json!({"saved":true,"item":item.view(&self.versions(&item))})
        } else {
            json!({"saved":true,"known":false,"item":item.view(&[])})
        };
        if let Some(id) = prune {
            self.items.retain(|x| x.id != id);
        }
        self.items.push(item);
        Ok((result, true))
    }
}
impl Pending {
    fn request(
        &mut self,
        root: &Path,
        scope: &Scope<'_>,
        name: &str,
        a: &Value,
        hooks: &Hooks<'_>,
    ) -> Local<Value> {
        (hooks.guard)()?;
        let op = name.strip_prefix("relais.memory.").ok_or(UNSUPPORTED)?;
        if scope.role == Role::User && op == "export" {
            return Err(DENIED);
        }
        if matches!(op, "save" | "correct" | "feedback" | "forget") && !flag(a, "confirmed", false)?
        {
            return Err(CONSENT);
        }
        self.purge();
        let stamp = scope.stamp();
        let token = if matches!(op, "dismiss" | "save" | "forget") {
            text(a, "token", 64, "")?
        } else {
            ""
        };
        if op == "dismiss" {
            let n = self.offers.len();
            self.offers.retain(|x| x.scope != stamp || x.token != token);
            return Ok(json!({"dismissed":n!=self.offers.len()}));
        }
        let proposal = if op == "save" && !token.is_empty() {
            Some(
                self.offers
                    .iter()
                    .find(|x| x.scope == stamp && x.token == token)
                    .ok_or(EXPIRED)?
                    .item()?,
            )
        } else {
            None
        };
        let plan = if op == "forget" {
            Some(
                self.plans
                    .remove(token)
                    .filter(|x| x.scope == stamp)
                    .ok_or(PREVIEW_EXPIRED)?,
            )
        } else {
            None
        };
        let home = root.join("memoire-relais");
        team::make_local(&home)?;
        let _lock = team::exclusive(&home.join("local.lock"))?;
        let file = home.join(FILE);
        let mut book = match Book::open(&file) {
            Ok(b) => b,
            Err(DAMAGED) if op == "list" => return Ok(unavailable(DAMAGED, true)),
            Err(e) => return Err(e),
        };
        (hooks.guard)()?;
        let out = match op {
            "list" => book.list(self, scope, hooks.legacy)?,
            "clear.preview" | "forget.preview" => {
                book.preview(self, scope, a, op == "clear.preview")?
            }
            "forget" => {
                let plan = plan.ok_or(PREVIEW_EXPIRED)?;
                let count = book.forget(&plan, scope, self, hooks)?;
                if plan.reset || !plan.ids.is_empty() {
                    book.commit(&file, hooks, Some(plan.at))?;
                }
                self.offers.retain(|p| !plan.pending.contains(&p.token));
                json!({"forgotten":count})
            }
            "correct" | "save" | "feedback" => {
                let (value, write) = book.record(scope, op, a, proposal, hooks)?;
                if write {
                    book.commit(&file, hooks, None)?;
                }
                if op == "save" && value["saved"] == true {
                    self.offers.retain(|p| p.token != token);
                }
                value
            }
            "export" => {
                let bytes = book.export(scope, hooks.legacy)?;
                (hooks.guard)()?;
                let name = (hooks.export)(&bytes)?;
                json!({"saved":name.is_some(),"name":name.unwrap_or_default()})
            }
            _ => return Err(UNSUPPORTED),
        };
        (hooks.guard)()?;
        Ok(out)
    }
}
fn unavailable(reason: &str, damaged: bool) -> Value {
    json!({"available":false,"reason":reason,"damaged":damaged,"locked":"","items":[],"pending":[],"total":0,"unreadable":0,"limit":LIMIT})
}
