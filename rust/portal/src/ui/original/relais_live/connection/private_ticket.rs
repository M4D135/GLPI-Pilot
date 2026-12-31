//! The caller gets the rendered workplace result, never this browser's payload.
use super::*;
use crate::ui::collect::live::original::ticket::TicketRead;
use records_cache::personal::ReadTarget;
pub(super) struct PendingRead {
    pub(super) target: ReadTarget,
    pub(super) reading: TicketRead,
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
        self.inspection = None;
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

use records_cache::personal::inspection;
pub(super) struct CheckedForms {
    reading: TicketRead,
    forms: Value,
    revision: u64,
    grid: Option<u64>,
}
impl Connection {
    pub(super) fn inspect_ticket(
        &mut self,
        pending: PendingRead,
        role: Role,
    ) -> Local<(ReadTarget, Value)> {
        let PendingRead { target, reading } = pending;
        let view = reading.checked_view(&self.reader)?;
        let forms = inspection::inspect(view, &target.key, role)?;
        reading.checked_view(&self.reader)?;
        if !self.ticket_ready() || self.revision != target.revision {
            return Err(LOST);
        }
        self.inspection = Some(CheckedForms {
            reading,
            forms: forms.clone(),
            revision: target.revision,
            grid: self.active,
        });
        Ok((target, forms))
    }
}
impl State {
    pub(in crate::ui::original) fn action_forms(
        &mut self,
        revision: u64,
        key: &str,
        role: Role,
    ) -> Local<Value> {
        let Some(c) = self.connection.as_mut() else {
            return Ok(Value::Null);
        };
        let Some(prior) = c.inspection.take() else {
            return Ok(Value::Null);
        };
        if prior.revision != revision
            || prior.grid != c.active
            || c.revision != revision
            || !c.ticket_ready()
            || prior.forms["ticketKey"] != key
        {
            return Ok(Value::Null);
        }
        let view = prior.reading.checked_view(&c.reader)?;
        inspection::recheck(view, &prior.forms, role)?;
        prior.reading.checked_view(&c.reader)?;
        if !c.ticket_ready() {
            return Err(LOST);
        }
        let forms = prior.forms.clone();
        c.inspection = Some(prior);
        Ok(forms)
    }
}

// The same private controller must still be bound to the exact ticket
// and grid before a confirmation or a second inspection can proceed.
impl State {
    pub(in crate::ui::original) fn verified_grid(
        &self,
        revision: u64,
        matches: impl FnOnce(&str) -> bool,
    ) -> bool {
        self.connection.as_ref().is_some_and(|c| {
            c.revision == revision && c.ticket_ready() && c.browser.matches_grid(matches)
        })
    }
    pub(in crate::ui::original) fn action_view(
        &self,
        revision: u64,
        key: &str,
    ) -> Option<&Browser> {
        let c = self.connection.as_ref()?;
        let prior = c.inspection.as_ref()?;
        if prior.revision != revision
            || prior.grid != c.active
            || c.revision != revision
            || prior.forms["ticketKey"] != key
            || !c.ticket_ready()
        {
            return None;
        }
        prior.reading.checked_view(&c.reader).ok()
    }
}
