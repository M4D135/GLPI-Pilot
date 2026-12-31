//! Workstation controls for the received index. A successful response never
//! asserts that a local batch verified an online account or a remote page.
use super::*;
use serde_json::{Value, json};
pub(super) mod schedule;
mod search;
#[cfg(test)]
mod tests;
use schedule::{Schedule, clock};
const REPLACE: &str = "Confirmez le nouveau passage avec les filtres choisis. Le point de reprise précédent sera remplacé.";
const FIRST: &str = "Choisissez les filtres et lancez d’abord un index.";
const DONE: &str =
    "Le tableau de cet index est déjà complet. Lancez une actualisation ou reprenez seulement BGE.";
const BAD_VALUE: &str = "Un filtre de l’index contient une valeur invalide.";
const BAD_CHOICE: &str = "Le statut ou la priorité de l’index GLPI est invalide.";
pub(crate) const INDEX_BUSY: &str =
    "L’index est déjà en cours. Mettez-le en pause avant de changer ses filtres ou son rythme.";

pub(crate) fn access(role: Role, op: &str, running: bool) -> Result<()> {
    if role == Role::User {
        return Err("Cette opération nécessite le profil Technicien ou Administrateur.");
    }
    if op == "library.history.package" {
        // A verified, previously offered package is required for accept *and* decline.
        // Never reinterpret a missing decision as a request to browse arbitrary files.
        return Err("Rouvrez l’accueil pour vérifier le pack et la session.");
    }
    if running
        && matches!(
            op,
            "library.index.start"
                | "library.index.resume"
                | "library.index.settings"
                | "library.index.embed"
        )
    {
        return Err(INDEX_BUSY);
    }
    Ok(())
}
pub(crate) fn running(v: &mut Value) {
    v["activity"]["running"] = json!(true);
    v["activity"]["state"] = json!("working");
    v["activity"]["phase"] = json!("index");
    v["state"]["state"] = json!("running");
}
// The background worker has already stored one page. Report its accepted
// cursor to the original GUI and use the newer cursor for scheduling only.
pub(crate) fn admission(v: &mut Value) {
    if let Some(obj) = v.as_object_mut() {
        obj.remove("delay");
        if let Some(start) = obj.remove("_accepted") {
            obj.insert("state".into(), start);
        }
    }
}
fn input(f: &Value) -> Result<String> {
    if !f.is_object() {
        return Err(BAD_VALUE);
    }
    let field = |key: &str, n: usize| -> Result<&str> {
        let value = match f.get(key) {
            None if key == "status" => "all",
            None | Some(Value::Null) => "",
            Some(value) => value.as_str().ok_or(BAD_VALUE)?.trim(),
        };
        if value.encode_utf16().count() > n || value.chars().any(char::is_control) {
            return Err(BAD_VALUE);
        }
        Ok(value)
    };
    let status = field("status", 16)?;
    let query = field("text", 200)?;
    let from = field("dateFrom", 10)?;
    let to = field("dateTo", 10)?;
    let tech = field("technician", 200)?;
    let group = field("group", 200)?;
    let entity = field("entity", 200)?;
    let category = field("category", 200)?;
    if !matches!(
        status,
        "all" | "active" | "closed" | "1" | "2" | "3" | "4" | "5" | "6"
    ) || !f["priority"].is_null()
        && !f["priority"].as_u64().is_some_and(|p| (1..=6).contains(&p))
    {
        return Err(BAD_CHOICE);
    }
    for date in [from, to] {
        if !date.is_empty()
            && (date.starts_with("0000")
                || date == "9999-12-31"
                || date.len() != 10
                || !chrono::NaiveDate::parse_from_str(date, "%Y-%m-%d")
                    .is_ok_and(|d| d.to_string() == date))
        {
            return Err("Les dates de l’index doivent être au format AAAA-MM-JJ.");
        }
    }
    if !to.is_empty() && from > to {
        return Err("La fin de période précède son début.");
    }
    if !f["priority"].is_null() || [group, tech, entity].iter().any(|v| !v.is_empty()) {
        return Err(
            "Les filtres d’affectation, de priorité et d’entité nécessitent une collecte en direct.",
        );
    }
    if query.contains(';') || category.contains(';') {
        return Err(BAD_VALUE);
    }
    Ok([status, query, from, to, category].join(";"))
}
#[derive(Default, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct Receipt {
    pub(super) start: String,
    updated: String,
    observed: String,
    first: String,
    last: String,
    pub(super) first_rows: usize,
    last_start: usize,
    last_id: String,
}
impl Receipt {
    pub(super) fn begin() -> Self {
        let now = clock().to_rfc3339();
        Self {
            start: now.clone(),
            updated: now,
            ..Self::default()
        }
    }
    pub(super) fn record(
        &mut self,
        offset: usize,
        tickets: &[crate::document::Ticket],
    ) -> Result<()> {
        self.last = hash(serde_json::to_vec(tickets).map_err(|_| IO)?);
        if offset == 0 {
            self.first = self.last.clone();
            self.first_rows = tickets.len();
        }
        self.last_start = offset;
        self.last_id = tickets.last().ok_or(IO)?.id.clone();
        self.updated = clock().to_rfc3339();
        self.observed.clone_from(&self.updated);
        Ok(())
    }
}
fn idle(scope: &str) -> Value {
    json!({"runId":"","sourceKey":hash(scope),"installation":"","scope":"",
      "filter":{"status":"all","text":"","dateFrom":"","dateTo":"","priority":null,"technician":"","group":"","entity":"","category":""},
      "state":"idle","expected":null,"totalObservedAt":null,"indexed":0,"pages":0,"pageSize":0,"nextStart":0,"lastStart":0,
      "lastPageHash":"","firstPageHash":"","firstPageRows":0,"lastTicketId":"","startedAt":null,"updatedAt":null,
      "message":"","complete":false,"indexOnly":true,"embedded":0,"vectorModel":"bge-m3/1"})
}
fn state(site: &str, h: &Head, embedded: usize) -> Value {
    let f = &h.filter;
    let complete = h.total == h.seen;
    let receipt = &h.receipt;
    let observed = (!receipt.updated.is_empty()).then_some(&receipt.updated);
    json!({"runId":h.run,"sourceKey":hash(&h.scope),"installation":site,
        "scope":if h.seen==0 {""}else{h.scope.as_str()},"complete":complete,
        "state":if complete{"completed"}else if h.held{"paused"}else{"running"},"nextStart":h.seen,
        "indexed":h.included,"expected":(h.seen!=0).then_some(if complete{h.included}else{h.total}),
        "pages":h.pages(),"pageSize":if h.seen==0{0}else{h.width()},"embedded":embedded,"indexOnly":true,"vectorModel":"bge-m3/1",
        "totalObservedAt":(!receipt.observed.is_empty()).then_some(&receipt.observed),"startedAt":(!receipt.start.is_empty()).then_some(&receipt.start),"updatedAt":observed,
        "lastPageHash":receipt.last,"firstPageHash":receipt.first,"lastStart":receipt.last_start,"firstPageRows":receipt.first_rows,"lastTicketId":receipt.last_id,
        "message":format!("Réplique locale • {} fiches examinées sur {}. Aucune collecte distante.",h.seen,h.total),
        "filter":{"status":f.status,"text":f.text,"dateFrom":f.date_from,"dateTo":f.date_to,"category":f.category,
        "priority":null,"technician":"","group":"","entity":""}})
}
impl Library {
    fn embedding_count(&self, h: &Head) -> Result<usize> {
        let key = format!("{}/vectors", h.scope);
        match get::<(String, usize)>(&self.db, &key)? {
            None => Ok(0),
            Some((run, n)) if run == h.run && n <= h.included => Ok(n),
            _ => Err(IO),
        }
    }
    fn current_index(&self, active: Role) -> Result<Value> {
        let scope = self.index_prefix(active)?;
        match self.checkpoint(active) {
            Ok(h) => Ok(state(&self.state.site, &h, self.embedding_count(&h)?)),
            Err(EMPTY) => Ok(idle(&scope)),
            Err(STALE) => Ok(
                json!({"runId":get::<Head>(&self.db,&scope)?.ok_or(IO)?.run,"state":"attention","message":STALE}),
            ),
            Err(e) => Err(e),
        }
    }
    pub(crate) fn title_schedule(&self, active: Role) -> Result<Value> {
        Ok(json!(Schedule::read(self, &self.index_prefix(active)?)?))
    }
    pub(crate) fn original_index(
        &self,
        op: &str,
        a: &Value,
        role: impl Fn() -> Role,
    ) -> Result<Value> {
        self.title_request(op, a, &role, PAGE, || {
            self.index_command(39, "", &role).map(|_| ())
        })
    }
    fn title_request(
        &self,
        op: &str,
        a: &Value,
        role: impl Fn() -> Role,
        page_size: usize,
        prepare: impl FnOnce() -> Result<()>,
    ) -> Result<Value> {
        if !(1..=PAGE).contains(&page_size) {
            return Err(IO);
        }
        let active = role();
        access(active, op, false)?;
        check(active, &role)?;
        let key = self.index_prefix(active)?;
        let result = match op {
            "library.index.get" => {
                let summary = self.current_index(active)?;
                let phase = match summary["state"].as_str() {
                    Some("completed") => "completed",
                    Some("idle") => "idle",
                    Some("attention") => "attention",
                    _ => "paused",
                };
                json!({"available":true,"state":summary,"schedule":self.title_schedule(active)?,"applicationMustRemainOpen":true,
                "activity":{"running":false,"state":phase,"phase":if phase=="paused"{"index"}else{""},"message":summary["message"],"requests":0}})
            }
            "library.index.pause" => {
                let mut schedule = Schedule::read(self, &key)?;
                schedule.held = true;
                schedule.next_at = None;
                let mut rows = vec![schedule.row(&key)?];
                if let Ok(mut h) = self.checkpoint(active)
                    && h.seen < h.total
                {
                    h.held = true;
                    h.receipt.updated = clock().to_rfc3339();
                    rows.push((key.clone(), encoded(&key, &h)?));
                }
                check(active, &role)?;
                self.commit(&rows, None, || {
                    if role() == active { active } else { Role::User }
                })?;
                json!({"paused":true,"state":self.current_index(active)?})
            }
            "library.index.settings" => {
                let known = get::<Head>(&self.db, &key)?.is_some();
                let schedule = Schedule::parse(&a["schedule"], known)?;
                schedule.store(self, &key, active, &role)?;
                json!({"schedule":schedule})
            }
            "library.index.search" => self.original_search(a, &role)?,
            "library.index.open" => json!({"number":self.indexed_number(a,&role)?}),
            "library.index.embed" => {
                let empty = match self.checkpoint(active) {
                    Ok(h) => h.included == 0,
                    Err(EMPTY) => true,
                    Err(error) => return Err(error),
                };
                if empty {
                    return Err("L’index ne contient pas encore de titre à préparer avec BGE.");
                }
                prepare()?;
                json!({"started":true})
            }
            "library.index.start" | "library.index.resume" | "advance_index" | "refresh_index" => {
                let schedule = Schedule::read(self, &key)?;
                let mut h = match op {
                    "library.index.start" => {
                        let raw = input(&a["filter"])?;
                        if get::<Head>(&self.db, &key)?.is_some() && a["replace"] != true {
                            return Err(REPLACE);
                        }
                        self.start_index(&raw, active, &role)?
                    }
                    "refresh_index" => {
                        if !schedule.due()? {
                            return Ok(json!({"idle":true}));
                        }
                        let old = get::<Head>(&self.db, &key)?
                            .filter(|h| h.scope == key)
                            .ok_or(STALE)?;
                        if old.seen == 0 || old.seen != old.total {
                            return Ok(json!({"idle":true,"suspended":true}));
                        }
                        let f = &old.filter;
                        let raw =
                            [&*f.status, &f.text, &f.date_from, &f.date_to, &f.category].join(";");
                        self.start_index(&raw, active, &role)?
                    }
                    _ => self
                        .checkpoint(active)
                        .map_err(|e| if e == EMPTY { FIRST } else { e })?,
                };
                if op == "advance_index" && (a["runId"] != h.run || schedule.held) {
                    return Err(STALE);
                }
                if h.seen == h.total {
                    return Err(DONE);
                }
                let entry = if matches!(op, "library.index.start" | "library.index.resume") {
                    h.held = false;
                    h.receipt.updated = clock().to_rfc3339();
                    Some(state(&self.state.site, &h, self.embedding_count(&h)?))
                } else {
                    None
                };
                let mut keys = self.keys("ticket/")?;
                if keys.len() as u64 != self.state.count {
                    return Err(IO);
                }
                // The runtime's GLPI cursor is numerical, not lexicographic.
                // Keep the storage order for legacy checkpoints and native tool callers.
                if !h.receipt.start.is_empty() {
                    keys.sort_unstable_by_key(|k| k[7..].parse::<u64>().unwrap_or(u64::MAX));
                }
                if h.seen == 0 {
                    h.receipt.first_rows = page_size;
                }
                let page = &keys[h.seen..(h.seen + h.width()).min(h.total)];
                self.save_page(&mut h, page, active, &role)?;
                let mut result = json!({"started":true,"state":state(&self.state.site,&h,self.embedding_count(&h)?),"delay":schedule.delay_milliseconds});
                if let Some(entry) = entry {
                    result["_accepted"] = entry;
                }
                result
            }
            _ => return Err(IO),
        };
        check(active, &role)?;
        Ok(result)
    }
}
