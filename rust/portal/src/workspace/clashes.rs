//! A resolution must replace the conflict review and enqueue the complete
//! transaction in one protected file, under the existing workspace lease.
use super::*;

impl Store {
    pub(crate) fn clash_storage_path(&self) -> PathBuf {
        self.root.join("workspace.v1")
    }

    pub(crate) fn resolve_agenda_group(
        &self,
        role: Role,
        group: &str,
        items: Vec<Item>,
        guard: impl Fn() -> Result<()>,
    ) -> Result<()> {
        require(role, false)?;
        guard()?;
        if self.data.cache.identity.is_empty() {
            return Err(INVALID);
        }
        let mut next = self.data.clone();
        next.cache.queue_resolution(group, items)?;
        self.publish_calendar(next, guard)
    }

    pub(crate) fn commit_shared_agenda(
        &self,
        role: Role,
        updates: Vec<(u64, Item)>,
        guard: impl Fn() -> Result<()>,
    ) -> Result<()> {
        require(role, false)?;
        guard()?;
        if self.calendar_cache().1 == "local" || self.data.cache.identity.is_empty() {
            return Err(INVALID);
        }
        let mut next = self.data.clone();
        next.cache.queue_appointments(updates)?;
        self.publish_calendar(next, guard)
    }

    fn publish_calendar(&self, mut next: Data, guard: impl Fn() -> Result<()>) -> Result<()> {
        next.revision = next.revision.checked_add(1).ok_or(INVALID)?;
        let bytes = next.protected()?;
        team::write_checked(&self.root.join("workspace.v1"), &bytes, true, || {
            let original: Data = decode(&self.root.join("workspace.v1"))?;
            if original.revision != self.data.revision
                || original.site != next.site
                || original.cache.identity != next.cache.identity
            {
                return Err(INVALID);
            }
            guard()
        })
    }

    #[cfg(test)]
    pub(crate) fn seed_clashes(
        &mut self,
        group: Option<team::clashes::Group>,
        items: Vec<Item>,
    ) -> Result<()> {
        self.data.cache.identity = "90000000000000000000000000000000".into();
        for row in items {
            self.data.cache.items.insert(row.id.clone(), row);
        }
        if let Some(g) = group {
            for m in &g.members {
                self.data
                    .cache
                    .conflicts
                    .insert(m.item_id.clone(), m.incoming.clone());
            }
            self.data.cache.clashes.groups.insert(g.id.clone(), g);
        }
        self.save(Role::Tech, false)
    }
}
