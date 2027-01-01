use super::*;
pub(super) const START: &str =
    "Journal ouvert ; lecture des tickets de tous les statuts dans les entités accessibles.";
const SEQUENCE: &str = "capture-v1/event-sequence";
const TAIL: usize = 1_000;
pub(crate) enum Notice<'a> {
    Preparation(bool),
    Started(bool),
    Indexed(usize),
    Reading(usize),
    Failure(&'a str, &'a str),
    Verification,
    Suspended(&'static str),
    Finished(bool),
    Interrupted,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(super) struct Item {
    sequence: u64,
    at: String,
    level: String,
    stage: String,
    code: String,
    message: String,
    ticket_id: String,
}
impl Item {
    pub(super) fn new(notice: Notice<'_>) -> Self {
        use Notice::*;
        let mut level = "info";
        let mut ticket_id = "";
        let (stage, code, message) = match notice {
            Preparation(true) => {
                level = "warning";
                (
                    "Préparation de la collecte",
                    "interrupted",
                    "La préparation de la collecte a été annulée.".to_owned(),
                )
            }
            Preparation(false) => {
                level = "error";
                (
                    "Préparation de la collecte",
                    "browser-unavailable",
                    "La préparation n’a pas abouti. Vérifiez la session GLPI et le stockage local."
                        .into(),
                )
            }
            Started(false) => ("Lecture de l’index accessible", "index-start", START.into()),
            Started(true) => (
                "Lecture de l’index accessible",
                "collection-resume",
                "Reprise du même journal ; les contenus déjà enregistrés sont conservés.".into(),
            ),
            Indexed(n) => (
                "Index enregistré",
                "index-saved",
                format!(
                    "{n} tickets distincts enregistrés dans le point de reprise. Pagination confirmée."
                ),
            ),
            Reading(n) => (
                "Lecture des fiches",
                "details-start",
                format!(
                    "{n} tickets à examiner ; réutilisation des contenus encore valides et lecture des autres."
                ),
            ),
            Failure(category, id) => {
                ticket_id = id;
                level = "error";
                let (code, message) = match category {
                    "read-timeout" => (
                        "read-timeout",
                        "Le délai de lecture a été dépassé. La fiche pourra être relue.",
                    ),
                    "invalid-content" => (
                        "invalid-content",
                        "La fiche reçue n’a pas satisfait les contrôles de structure ou d’identité.",
                    ),
                    _ => (
                        "browser-unavailable",
                        "La lecture du navigateur n’a pas abouti. Vérifiez la session GLPI avant de reprendre.",
                    ),
                };
                ("Lecture d’une fiche", code, message.into())
            }
            Verification => (
                "Confirmation finale",
                "verification-start",
                "Relecture de l’index pour confirmer les dates, les contenus et le périmètre."
                    .into(),
            ),
            Suspended(state) => {
                level = "warning";
                (
                    "Collecte suspendue",
                    if state == "stopped" {
                        "collection-stopped"
                    } else {
                        "collection-paused"
                    },
                    SUSPENDED.into(),
                )
            }
            Finished(ok) => {
                if !ok {
                    level = "warning"
                }
                (
                    "Passage terminé",
                    "collection-completed",
                    if ok {
                        "Collecte validée."
                    } else {
                        "Collecte terminée, à compléter."
                    }
                    .into(),
                )
            }
            Interrupted => {
                level = "warning";
                (
                    "Collecte suspendue",
                    "collection-interrupted",
                    SUSPENDED.into(),
                )
            }
        };
        Self {
            sequence: 0,
            at: time(),
            stage: stage.into(),
            code: code.into(),
            level: level.into(),
            message,
            ticket_id: ticket_id.into(),
        }
    }
    fn valid(&self) -> Result<()> {
        if !matches!(self.level.as_str(), "warning" | "error" | "info")
            || !(1..=160).contains(&self.stage.encode_utf16().count())
            || !(1..=1600).contains(&self.message.encode_utf16().count())
            || self
                .message
                .chars()
                .chain(self.stage.chars())
                .any(char::is_control)
            || !(1..=80).contains(&self.code.len())
            || !self
                .code
                .bytes()
                .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_'))
            || self.ticket_id.len() > 32
            || !self.ticket_id.bytes().all(|b| b.is_ascii_digit())
            || chrono::DateTime::parse_from_rfc3339(&self.at).is_err()
        {
            return Err("Événement de collecte invalide.");
        }
        Ok(())
    }
}
impl Desk {
    pub(super) fn record(&mut self, mut item: Item) {
        item.sequence = self.tail.back().map_or(1, |i| i.sequence.saturating_add(1));
        if self.tail.len() >= TAIL {
            self.tail.pop_front();
        }
        let phase = match item.code.as_str() {
            "index-start" | "index-saved" | "collection-resume" => "index",
            "details-start" => "details",
            "verification-start" => "verification",
            "collection-completed" => "completed",
            "collection-stopped" | "collection-paused" | "collection-interrupted" => "interrupted",
            _ if !item.ticket_id.is_empty() => "",
            _ => "prepare",
        };
        if !phase.is_empty() {
            self.activity["phase"] = json!(item.stage);
            self.activity["phaseCode"] = json!(phase)
        }
        self.activity["updatedAt"] = json!(item.at);
        self.activity["message"] = json!(item.message);
        if item.level == "error" || phase == "interrupted" {
            self.activity["errorCode"] = json!(item.code)
        }
        if phase == "completed" {
            self.activity["errorCode"] = json!(if item.level == "info" {
                ""
            } else {
                "collection-incomplete"
            })
        }
        self.tail.push_back(item);
        self.dirty = true;
    }
    pub(crate) fn note(
        &mut self,
        j: &Journal<'_>,
        owner: &Lease,
        notice: Notice<'_>,
    ) -> Result<()> {
        if self.activity["runId"] != owner.id() {
            return Err(EXPIRED);
        }
        if let Notice::Reading(n) = &notice {
            self.activity["total"] = json!(n)
        }
        let item = Item::new(notice);
        item.valid()?;
        if !self.memory_only {
            match j.append(owner, &item) {
                Ok(()) => (),
                Err(IO) => self.memory_only = true,
                Err(e) => return Err(e),
            }
        }
        self.record(item);
        Ok(())
    }
    pub(super) fn events(&self, access: &Access<'_>, a: &Value, bound: bool) -> Result<Value> {
        let id = text(a, "runId", 32)?;
        let offset = super::bound(a, "offset", 0, 0, MAX)?;
        let limit = super::bound(a, "limit", 50, 1, 100)?;
        let live = bound && (id.is_empty() || self.activity["runId"] == id);
        let memory = || {
            let items: Vec<_> = self.tail.iter().rev().skip(offset).take(limit).collect();
            json!({"runId":self.activity["runId"],"total":self.tail.len(),"offset":offset,"limit":limit,"persisted":false,"items":items})
        };
        if live && self.memory_only {
            return Ok(memory());
        }
        let id = if live {
            self.activity["runId"].as_str().ok_or(IO)?
        } else {
            id
        };
        if !id.is_empty() {
            run_id(id)?
        }
        if let (Some(j), Some(ctx)) = (access.journal, access.context) {
            let read = || {
                let Some(run) = j.matching(ctx, id)? else {
                    return Ok(None);
                };
                j.saved(&run, offset, limit).map(Some)
            };
            match read() {
                Ok(Some(v)) => return Ok(v),
                Ok(None) => (),
                Err(IO) if live => return Ok(memory()),
                Err(e) => return Err(e),
            }
        }
        if access.context.is_none()
            && let Some(j) = access.journal
            && let Some(v) = j.saved_offline(id, offset, limit)?
        {
            return Ok(v);
        }
        if !id.is_empty() {
            return Err(FOREIGN);
        }
        Ok(json!({"runId":"","total":0,"offset":offset,"limit":limit,"persisted":true,"items":[]}))
    }
}

impl Journal<'_> {
    // Event records share the capture-v1/<id> prefix. Existing retention and
    // reset therefore remove precisely the journal for a pruned local run.
    pub(super) fn append(&self, owner: &Lease, item: &Item) -> Result<()> {
        item.valid()?;
        if owner.role != self.role || owner.site != self.db.state.site {
            return Err(DENIED);
        }
        self.edit(|table, runs| {
            if !runs.iter().any(|r| r.id == owner.id())
                || !OWNERS.lock().map_err(|_| IO)?.contains(owner.id())
            {
                return Err(EXPIRED);
            }
            let key = format!("capture-v1/{}/events", owner.id());
            let total = get::<usize>(&self.db.db, &key)?.unwrap_or(0);
            let mut item = item.clone();
            item.sequence = get::<u64>(&self.db.db, SEQUENCE)?
                .unwrap_or(0)
                .checked_add(1)
                .ok_or(IO)?;
            put(table, SEQUENCE, &item.sequence)?;
            put(table, &format!("{key}/{total}"), &item)?;
            put(table, &key, &total.checked_add(1).ok_or(IO)?)
        })
    }
    // Read-only stored page without a live context: the run named by id, or
    // the newest finished run when id is empty. None when there is no such
    // run, so the caller keeps its refusal for a foreign run.
    pub(super) fn saved_offline(
        &self,
        id: &str,
        offset: usize,
        limit: usize,
    ) -> Result<Option<Value>> {
        if !id.is_empty() {
            run_id(id)?;
        }
        let run = self
            .catalog()?
            .into_iter()
            .filter(|r| r.status != "running" && (id.is_empty() || r.id == id))
            .max_by(|a, b| a.started.cmp(&b.started).then(a.id.cmp(&b.id)));
        match run {
            Some(run) => Ok(Some(self.saved(&run, offset, limit)?)),
            None => Ok(None),
        }
    }
    pub(super) fn saved(&self, run: &Run, offset: usize, limit: usize) -> Result<Value> {
        let key = format!("capture-v1/{}/events", run.id);
        let total = get::<usize>(&self.db.db, &key)?.unwrap_or(0);
        let mut items = Vec::new();
        for n in (0..total.saturating_sub(offset)).rev().take(limit) {
            self.guard()?;
            let item = get::<Item>(&self.db.db, &format!("{key}/{n}"))?.ok_or(IO)?;
            item.valid()?;
            if item.sequence == 0
                || items
                    .last()
                    .is_some_and(|last: &Item| last.sequence <= item.sequence)
            {
                return Err(IO);
            }
            items.push(item);
        }
        Ok(
            json!({"runId":run.id,"total":total,"offset":offset,"limit":limit,"persisted":true,"items":items}),
        )
    }
}
