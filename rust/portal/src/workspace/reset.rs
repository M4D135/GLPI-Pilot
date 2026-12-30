//! The ticket store is locked by the caller. Keep the workspace lock from
//! preview comparison through the last commit, including any compensation.
use super::*;

impl Store {
    #[cfg(test)]
    pub(crate) fn read_reset_fixture(path: &Path) -> (usize, serde_json::Value) {
        let data: Data = decode(path).unwrap();
        (
            data.cache.pending.len(),
            serde_json::to_value(data.atlas).unwrap(),
        )
    }
    pub(crate) fn reset_snapshot(&self) -> Result<([u8; 32], usize, usize)> {
        let path = self.root.join("workspace.v1");
        let mut digest = Sha256::new();
        digest.update(&self.data.site);
        if path.try_exists().map_err(|_| IO)? {
            digest.update(team::read(&path, 16 * 1024 * 1024)?);
        }
        Ok((
            digest.finalize().into(),
            self.data.cache.items.len()
                + self
                    .data
                    .cache
                    .pending
                    .keys()
                    .filter(|id| !self.data.cache.items.contains_key(*id))
                    .count(),
            self.data.cache.pending.len(),
        ))
    }

    pub(crate) fn backup_for_reset(&self, dir: &Path) -> Result<()> {
        let path = dir.join("workspace.v1");
        let bytes = sealed(&self.data)?;
        team::write(&path, &bytes, false)?;
        let restored: Data = decode(&path)?;
        if team::read(&path, 16 * 1024 * 1024)? != bytes
            || restored.site != self.data.site
            || restored.version != self.data.version
            || restored.revision != self.data.revision
        {
            return Err(INVALID);
        }
        restored.atlas.validate()
    }

    pub(crate) fn reset_with(
        &mut self,
        role: Role,
        include_team: bool,
        check: &dyn Fn() -> Result<()>,
        commit: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        require(role, true)?;
        check()?;
        if !include_team || self.data.cache.identity.is_empty() {
            return commit();
        }
        let path = self.root.join("workspace.v1");
        let previous = team::read(&path, 16 * 1024 * 1024)?;
        let old = std::mem::take(&mut self.data.cache);
        self.data.cache.identity.clone_from(&old.identity);
        let revision = self.data.revision;
        if let Err(e) = self.save(role, true) {
            self.data.cache = old;
            return Err(e);
        }
        // No cancellation between the last check and the ticket commit.
        if let Err(e) = check().and_then(|_| commit()) {
            self.data.cache = old;
            self.data.revision = revision;
            team::write(&path,&previous,true).map_err(|_|"Reprise du cache d’équipe impossible. Conservez la sauvegarde vérifiée dans Backups.")?;
            return Err(e);
        }
        Ok(())
    }
}
