//! Installation-local, sealed collection journal. The bridge exposes only the
//! report and pages. Mutations require a native lease and verified documents,
//! never ticket IDs, diagnostic strings or bodies received from the WebView.
use super::*;
use chrono::Utc;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};
use std::sync::{LazyLock, Mutex};
mod bodies;
pub(crate) mod desktop;
mod report;
pub(crate) use report::{Deferral, report_message};
#[cfg(test)]
mod tests;
pub(crate) mod update;

pub(super) const CATALOG: &str = "capture-v1/runs";
const PAGE: usize = 128;
const MAX: usize = 1_000_000;
const LIMIT: usize = 20;
const DEFAULT_READER: &str = "glpi-browser-library-v4-confirmed";
const ALL_READER: &str = "glpi-browser-library-v4-all-tabs";
const UNKNOWN: &str = "Cet essai n’est plus présent dans le journal local.";
const EXPIRED: &str = "L’essai de collecte n’est plus actif.";
const UNLISTED: &str = "La fiche n’est pas autorisée par l’index de cet essai.";
const CHANGED: &str = "La version de la fiche ne correspond pas à l’index de cet essai.";
const DENIED: &str = "Cette opération nécessite le profil Technicien ou Administrateur.";
const PREVIOUS: &str =
    "Le passage d’origine ou son périmètre a changé. Vérifiez la sélection avant de reprendre.";
const SELECTION: &str = "La liste de reprise ne correspond plus aux fiches du passage d’origine.";
const MODE: &str = "Mode ou essai de reprise invalide.";
const INVALID: &str = "Le contexte de collecte est invalide.";

static OWNERS: LazyLock<Mutex<BTreeSet<String>>> = LazyLock::new(Default::default);
fn time() -> String {
    chrono::DateTime::<Utc>::from(std::time::SystemTime::now()).to_rfc3339()
}
fn run_id(id: &str) -> Result<()> {
    if id.len() != 32 || !id.bytes().all(|c| c.is_ascii_hexdigit()) {
        return Err("Identifiant d’essai invalide.");
    }
    Ok(())
}
fn trim(s: &str, limit: usize) -> String {
    let mut remaining = limit;
    s.chars()
        .take_while(|c| {
            if remaining < c.len_utf16() {
                return false;
            }
            remaining -= c.len_utf16();
            true
        })
        .collect()
}
fn limits(items: &[String]) -> Vec<String> {
    let mut seen = BTreeSet::new();
    items
        .iter()
        .filter(|s| !s.trim().is_empty())
        .map(|s| trim(s, 2000))
        .filter(|s| seen.insert(s.clone()))
        .take(50)
        .collect()
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(crate) struct Context {
    pub installation: String,
    pub fingerprint: String,
    pub reader_signature: String,
}
impl Context {
    fn valid(&self, site: &str) -> Result<()> {
        if self.installation != site
            || self.installation.is_empty()
            || self.installation.encode_utf16().count() > 3000
            || self.fingerprint.len() != 64
            || !self.fingerprint.bytes().all(|b| b.is_ascii_hexdigit())
            || !(1..=200).contains(&self.reader_signature.encode_utf16().count())
        {
            return Err(INVALID);
        }
        Ok(())
    }
    fn continues(&self, next: &Context) -> bool {
        self.installation == next.installation
            && self.fingerprint == next.fingerprint
            && (self.reader_signature == next.reader_signature
                || (next.reader_signature == DEFAULT_READER
                    && matches!(
                        self.reader_signature.as_str(),
                        ALL_READER
                            | "glpi-browser-library-v2-confirmed"
                            | "glpi-browser-library-v3-confirmed"
                    )))
    }
}
#[derive(Clone, Serialize, Deserialize, PartialEq, Eq, PartialOrd, Ord)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(crate) struct Target {
    pub ticket_key: String,
    pub ticket_id: String,
}
impl Target {
    pub(crate) fn from_doc(d: &Doc) -> Self {
        Self {
            ticket_key: d.key.clone(),
            ticket_id: d.seed.ticket.id.clone(),
        }
    }
    fn valid(&self, site: &str) -> bool {
        let id = self.ticket_id.trim_start_matches('0');
        !id.is_empty()
            && self.ticket_id.len() <= 20
            && id.bytes().all(|b| b.is_ascii_digit())
            && self.ticket_key == format!("{}:ticket:{id}", &hash(site)[..24])
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Pending {
    hash: String,
    revision: i64,
    disputes: u32,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Entry {
    target: Target,
    seed: String,
    // Older pages have no trustworthy date for this run.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    modified: Option<crate::document::Modification>,
    state: String,
    category: String,
    processed: bool,
    read: bool,
    reused: bool,
    failed: bool,
    partial: bool,
    disputed: bool,
    confirmed: bool,
    final_seen: bool,
    receipt: Option<Pending>,
}
impl Entry {
    fn pending(target: Target) -> Self {
        Self {
            target,
            seed: String::new(),
            modified: None,
            state: "pending".into(),
            category: "pending".into(),
            processed: false,
            read: false,
            reused: false,
            failed: false,
            partial: false,
            disputed: false,
            confirmed: false,
            final_seen: false,
            receipt: None,
        }
    }
    fn set(&mut self, state: &str, category: &str) {
        self.state = state.into();
        self.category = category.into();
    }
    fn retry(&self) -> bool {
        !self.confirmed || self.partial || self.failed || self.disputed
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Run {
    id: String,
    parent: String,
    started: String,
    ended: Option<String>,
    mode: String,
    context: Context,
    scope: String,
    scope_hash: String,
    targeted: usize,
    observed: usize,
    indexed: bool,
    status: String,
    verified: bool,
    limitations: Vec<String>,
}
impl Run {
    fn page_key(&self, page: usize) -> String {
        format!("capture-v1/{}/page/{page:07}", self.id)
    }
    fn position(&self, key: &str) -> String {
        format!("capture-v1/{}/key/{}", self.id, hash(key))
    }
    fn pages(&self) -> usize {
        self.targeted.div_ceil(PAGE)
    }
}
/// A redb file admits one owning process. A lease is registered across
/// close/reopen of the same store and abandoned by cancellation or a crash.
pub(crate) struct Lease {
    id: String,
    site: String,
    role: Role,
}
impl Lease {
    pub(crate) fn id(&self) -> &str {
        &self.id
    }
}
impl Drop for Lease {
    fn drop(&mut self) {
        if let Ok(mut owners) = OWNERS.lock() {
            owners.remove(&self.id);
        }
    }
}
pub(crate) struct Journal<'a> {
    db: &'a Library,
    role: Role,
    check: &'a dyn Fn() -> Result<()>,
}
impl Library {
    pub(crate) fn journal<'a>(
        &'a self,
        role: Role,
        check: &'a dyn Fn() -> Result<()>,
    ) -> Result<Journal<'a>> {
        if role == Role::User {
            return Err(DENIED);
        }
        check()?;
        Ok(Journal {
            db: self,
            role,
            check,
        })
    }
}
type Table<'a> = redb::Table<'a, &'static str, &'static [u8]>;
fn put(table: &mut Table<'_>, key: &str, v: &impl Serialize) -> Result<()> {
    table
        .insert(key, encoded(key, v)?.as_slice())
        .map_err(|_| IO)?;
    Ok(())
}
impl Journal<'_> {
    fn guard(&self) -> Result<()> {
        (self.check)()
    }
    fn catalog(&self) -> Result<Vec<Run>> {
        self.guard()?;
        let rows = get::<Vec<Run>>(&self.db.db, CATALOG)?.unwrap_or_default();
        let mut ids = BTreeSet::new();
        if rows.len() > LIMIT + 1 {
            return Err(IO);
        }
        for run in &rows {
            run_id(&run.id)?;
            run.context.valid(&self.db.state.site)?;
            if run.targeted > MAX
                || run.observed > MAX
                || !ids.insert(&run.id)
                || run.ended.is_none() != (run.status == "running")
            {
                return Err(IO);
            }
        }
        Ok(rows)
    }
    fn find(&self, id: &str) -> Result<Run> {
        run_id(id)?;
        self.catalog()?
            .into_iter()
            .find(|r| r.id == id)
            .ok_or(UNKNOWN)
    }
    fn page(&self, run: &Run, index: usize) -> Result<Vec<Entry>> {
        self.guard()?;
        if index >= run.pages() {
            return Err(IO);
        }
        let items: Vec<Entry> = get(&self.db.db, &run.page_key(index))?.ok_or(IO)?;
        if items.len() != PAGE.min(run.targeted - index * PAGE)
            || items.iter().any(|e| !e.target.valid(&self.db.state.site))
        {
            return Err(IO);
        }
        Ok(items)
    }
    fn for_each(&self, run: &Run, mut f: impl FnMut(Entry) -> Result<()>) -> Result<()> {
        for i in 0..run.pages() {
            for row in self.page(run, i)? {
                f(row)?
            }
        }
        self.guard()
    }
    fn ticket(&self, t: &Target) -> Result<Option<Doc>> {
        if !t.valid(&self.db.state.site) {
            return Err(IO);
        }
        let id = &t.ticket_id;
        let Some(doc) = self.db.local_copy(id)? else {
            return Ok(None);
        };
        if doc.key != t.ticket_key {
            return Err(IO);
        }
        let disputes = self.db.keys(&format!("alternative/{id}/"))?.len();
        doc.with_disputes(disputes).map(Some)
    }
    fn edit<T>(&self, write: impl FnOnce(&mut Table<'_>, &mut Vec<Run>) -> Result<T>) -> Result<T> {
        self.guard()?;
        let tx = self.db.db.begin_write().map_err(|_| IO)?;
        let result = {
            let mut table = tx.open_table(TABLE).map_err(|_| IO)?;
            let mut runs = self.catalog()?;
            let result = write(&mut table, &mut runs)?;
            put(&mut table, CATALOG, &runs)?;
            result
        };
        // Any failure, including a late profile/source change, drops all
        // changes to the report, slots, provisional body and confirmation.
        self.guard()?;
        tx.commit().map_err(|_| IO)?;
        Ok(result)
    }
    fn active<T>(
        &self,
        owner: &Lease,
        apply: impl FnOnce(&mut Table<'_>, &mut Run) -> Result<T>,
    ) -> Result<T> {
        if self.role != owner.role || self.db.state.site != owner.site {
            return Err(DENIED);
        }
        self.edit(|table, runs| {
            let run = runs
                .iter_mut()
                .find(|r| r.id == owner.id && r.status == "running")
                .ok_or(EXPIRED)?;
            apply(table, run)
        })
    }
    fn record<T>(
        &self,
        owner: &Lease,
        key: &str,
        apply: impl FnOnce(&mut Table<'_>, &Run, &mut Entry) -> Result<T>,
    ) -> Result<T> {
        self.active(owner, |table, run| {
            let pos = get::<usize>(&self.db.db, &run.position(key))?.ok_or(UNLISTED)?;
            let mut page = self.page(run, pos / PAGE)?;
            let item = page.get_mut(pos % PAGE).ok_or(IO)?;
            if item.seed.is_empty() || item.target.ticket_key != key {
                return Err(UNLISTED);
            }
            let result = apply(table, run, item)?;
            put(table, &run.page_key(pos / PAGE), &page)?;
            Ok(result)
        })
    }
    fn set_members(&self, table: &mut Table<'_>, run: &mut Run, members: Vec<Entry>) -> Result<()> {
        if members.len() > MAX {
            return Err("Le journal de collecte dépasse sa limite de tickets.");
        }
        run.targeted = members.len();
        for (i, page) in members.chunks(PAGE).enumerate() {
            self.guard()?;
            put(table, &run.page_key(i), &page)?;
            for (j, item) in page.iter().enumerate() {
                put(
                    table,
                    &run.position(&item.target.ticket_key),
                    &(i * PAGE + j),
                )?;
            }
        }
        Ok(())
    }
    fn recover(&self) -> Result<()> {
        let runs = self.catalog()?;
        let Some(run) = runs.iter().find(|r| r.status == "running") else {
            return Ok(());
        };
        if OWNERS.lock().map_err(|_| IO)?.contains(&run.id) {
            return Ok(());
        }
        self.edit(|table, runs| {
            if let Some(old) = runs
                .iter_mut()
                .find(|r| r.id == run.id && r.status == "running")
            {
                self.close(table, old, "interrupted", None)?;
            }
            Ok(())
        })
    }
}
