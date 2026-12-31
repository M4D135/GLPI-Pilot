//! Private, same-installation index scan. Use the existing all-status
//! parser, scope checks, pagination and operator limits. Stop at the first
//! detail before the original full-history reader requests any ticket.
use super::*;
use glpi_pilot::copies::lists::List;
mod count;

pub(in crate::ui) struct IndexRead {
    browser: Browser,
    run: Box<Session>,
    epoch: i64,
}
impl Reader {
    pub(in crate::ui) fn index_read(&self, browser: Browser) -> Result<IndexRead> {
        if !self.valid() || !self.started || !self.session.confirmed() {
            return Err(LOST);
        }
        let mut run = Box::new(Session::new());
        run.scope = self.session.scope.clone();
        run.limits = self.session.limits;
        run.capture = Some(Default::default());
        // The private view has no active document yet. Navigate once
        // explicitly, just as when opening a private ticket.
        run.phase = Action::Loading;
        browser.go(&run.address(&browser.site)).map_err(|_| LOST)?;
        Ok(IndexRead {
            browser,
            run,
            epoch: self.epoch,
        })
    }
    pub(in crate::ui) fn identity(&self, b: &Browser) -> Result<String> {
        if !self.valid()
            || !self.session.confirmed()
            || b.read_objects(SCOPE.into()) != Some(json!(self.session.scope))
        {
            return Err(LOST);
        }
        crate::analytics::scope(
            b.site.home(),
            self.session.role,
            self.session.scope.as_deref().ok_or(LOST)?,
        )
    }
}
impl IndexRead {
    pub(in crate::ui) fn advance(&mut self, reader: &Reader) -> Result<Option<List>> {
        if self.epoch != reader.epoch || !reader.valid() || self.run.scope != reader.session.scope {
            return Err(LOST);
        }
        self.run.advance(&self.browser)?;
        if matches!(self.run.run.step(), Step::Index(_)) {
            return Ok(None);
        }
        if self.browser.read_objects(SCOPE.into()) != Some(json!(self.run.scope)) || !reader.valid()
        {
            return Err(LOST);
        }
        self.run
            .capture
            .take()
            .ok_or(LOST)?
            .index(&self.run.run)
            .map(Some)
    }
}
