use super::*;
use glpi_pilot::context::plain;

impl ReadingQueue {
    pub(in crate::ui::original::records_cache::personal) fn plan(
        &self,
        settings: &Value,
    ) -> Local<Batch> {
        let complete = self
            .results
            .iter()
            .filter(|r| r.state == "Lu")
            .map(|r| r.ticket.key())
            .collect::<Local<BTreeSet<_>>>()?;
        let mut remaining = VecDeque::new();
        for row in &self.tickets {
            if !complete.contains(&row.key()?) {
                opening::verified(settings, &row.record()?)?;
                remaining.push_back(row.clone());
                if remaining.len() == self.limit {
                    break;
                }
            }
        }
        Ok(Batch {
            remaining,
            attempted: 0,
        })
    }
    fn progress(&mut self, outcome: Outcome) -> Local<Value> {
        let key = outcome.ticket.key()?;
        if !self.tickets.contains(&outcome.ticket) {
            return Err(INVALID);
        }
        self.results.retain(|r| r.ticket != outcome.ticket);
        self.results.push(outcome);
        Ok(
            json!({"ticketKey":key,"outcome":self.results.last(),"total":self.tickets.len(),
            "completed":self.results.iter().filter(|r|r.state=="Lu").count()}),
        )
    }
}
fn observed_status(sections: &[Value]) -> String {
    let mut values = BTreeSet::new();
    for section in sections.iter().filter(|s| s["kind"] == "fields") {
        for row in section["data"]["rows"].as_array().into_iter().flatten() {
            if matches!(
                plain(row[0].as_str().unwrap_or_default()).trim(),
                "etat" | "statut" | "status"
            ) && let Some(v) = row[1].as_str().filter(|v| !v.is_empty())
            {
                values.insert(v);
            }
        }
    }
    match values.len() {
        0 => "Non collecté",
        1 => values.first().copied().unwrap_or_default(),
        _ => "Champs contradictoires ; vérifier GLPI",
    }
    .to_owned()
}
impl Outcome {
    fn accepted(ticket: Reference, body: &Value) -> Local<Self> {
        if body["ticket"]["id"] != ticket.id || body["ticket"]["url"] != ticket.url {
            return Err("La lecture ne correspond pas au ticket demandé.");
        }
        let sections = body["sections"].as_array().ok_or(INVALID)?;
        let read_at = body["readAt"]
            .as_str()
            .filter(|s| DateTime::parse_from_rfc3339(s).is_ok())
            .ok_or(INVALID)?;
        let status = observed_status(sections);
        if status.encode_utf16().count() > 1000 {
            return Err(INVALID);
        }
        Ok(Self{ticket,state:"Lu".into(),read_at:Some(read_at.into()),observed_status:status,sections:sections.len(),
            message:"État observé lors de cette lecture ; aucune modification du relevé ou des archives.".into()})
    }
    fn missing(ticket: Reference, reason: Option<&'static str>) -> Self {
        Self {
            ticket,
            state: if reason.is_some() { "Échec" } else { "Non lu" }.into(),
            read_at: None,
            observed_status: "Inconnu".into(),
            sections: 0,
            message: reason
                .unwrap_or("File interrompue ; aucune conclusion sur l’état du ticket.")
                .into(),
        }
    }
}
impl Batch {
    pub(in crate::ui::original::records_cache::personal) fn next(&self) -> Local<Option<Value>> {
        self.remaining.front().map(Reference::record).transpose()
    }
    pub(in crate::ui::original::records_cache::personal) fn advance(
        &mut self,
        q: &mut ReadingQueue,
        result: Local<Value>,
        accept: impl FnOnce(Value) -> Local<()>,
    ) -> Local<Value> {
        let ticket = self.remaining.pop_front().ok_or(INVALID)?;
        self.attempted += 1;
        let outcome = match result.and_then(|body| {
            let outcome = Outcome::accepted(ticket.clone(), &body)?;
            accept(body)?;
            Ok(outcome)
        }) {
            Ok(o) => o,
            Err(e) => Outcome::missing(ticket, Some(e)),
        };
        q.progress(outcome)
    }
    pub(in crate::ui::original::records_cache::personal) fn interrupt(
        &mut self,
        q: &mut ReadingQueue,
    ) -> Local<Vec<Value>> {
        self.remaining
            .drain(..)
            .map(|ticket| q.progress(Outcome::missing(ticket, None)))
            .collect()
    }
    pub(in crate::ui::original::records_cache::personal) fn finish(
        &self,
        q: &ReadingQueue,
        revision: u64,
        interrupted: bool,
    ) -> Local<Value> {
        Ok(json!({"queue":q.view(revision)?,"interrupted":interrupted,"attempted":self.attempted}))
    }
}
