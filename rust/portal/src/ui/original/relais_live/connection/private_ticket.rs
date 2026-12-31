//! The caller gets the rendered workplace result, never this browser's payload.
use super::*;
use crate::ui::collect::live::original::ticket::TicketRead;
use records_cache::personal::ReadTarget;
pub(super) struct PendingRead {
    pub(super) target: ReadTarget,
    reading: TicketRead,
}
impl Connection {
    pub(super) fn ticket_ready(&self) -> bool {
        !self.viewing
            && !self.publishing
            && self.active.is_some()
            && self.active == self.browser.current()
            && self.grid_ready()
    }
    pub(super) fn begin_ticket(&mut self, id: &str, target: ReadTarget) -> Local<()> {
        if self.request.is_some()
            || self.ticket.is_some()
            || self.revision != target.revision
            || target.url != self.browser.site.ticket(target.number)
            || team::ticket_key(&self.browser.site, target.number)? != target.key
            || !self.ticket_ready()
        {
            return Err(LOST);
        }
        let child = self
            .browser
            .ticket_view(Parent(self.frame.0))
            .map_err(|_| FAILED)?;
        if !self.ticket_ready() {
            return Err(LOST);
        }
        let reading = self
            .reader
            .ticket_read(child, target.number, target.tab.clone())?;
        self.request = Some(id.into());
        self.ticket = Some(PendingRead { target, reading });
        self.idle = Instant::now();
        Ok(())
    }
    pub(super) fn advance_ticket(&mut self) -> Local<Option<Value>> {
        if self.browser.current() != self.active || self.active.is_none() {
            return Err(LOST);
        }
        let pending = self.ticket.as_mut().ok_or(LOST)?;
        if pending.target.revision != self.revision {
            return Err(LOST);
        }
        pending.reading.advance(&self.reader)
    }
}
impl Host {
    pub(in crate::ui::original) fn start_ticket_read(
        &mut self,
        web: &Original,
        id: &str,
        target: ReadTarget,
    ) -> Local<Value> {
        let site = self.live_site()?;
        if self.pending.is_some() || self.relais_live.busy() || web.local_source().is_none() {
            return Err(LOST);
        }
        let c = self
            .relais_live
            .connection
            .as_mut()
            .filter(|c| c.revision == self.revision && c.browser.site.home() == site.home())
            .ok_or("Connectez-vous à GLPI et chargez la liste des tickets avant cette lecture.")?;
        let key = target.key.clone();
        c.begin_ticket(id, target)?;
        if event(
            web,
            "workplace.ticket.progress",
            json!({"ticketKey":key,"progress":{"message":"Lecture de la fiche GLPI…"}}),
        )
        .is_err()
        {
            self.relais_live.cancel(id);
            return Err(LOST);
        }
        Ok(Value::Null)
    }
}
