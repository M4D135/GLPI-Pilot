//! Shared calendar edits stay grouped until the peer acknowledges the whole
//! change. A second edit of one member supersedes the earlier *batch* ID.
use super::*;
use std::collections::BTreeSet;

#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct Appointment {
    ids: Vec<String>,
    resolves: Vec<String>,
}

impl Item {
    pub(crate) fn calendar_resource(
        doc: &serde_json::Value,
        author: &str,
        expected: u64,
    ) -> Result<Self> {
        let key = doc["key"].as_str().ok_or(INVALID)?;
        let label = doc["label"].as_str().ok_or(INVALID)?;
        let active = doc["active"].as_bool().ok_or(INVALID)?;
        let now = stamp();
        let item = Self {
            format: 1,
            id: crate::hash(format!("calendar-resource:{key}"))[..32].to_owned(),
            kind: "calendar-resource".into(),
            title: label.into(),
            body: String::new(),
            ticket_key: String::new(),
            assignee: String::new(),
            status: if active { "open" } else { "done" }.into(),
            author: author.into(),
            created_at: now.clone(),
            updated_at: now,
            deleted: false,
            payload: Some(RawValue::from_string(doc.to_string()).map_err(|_| INVALID)?),
            revision: expected.checked_add(1).ok_or(INVALID)?,
            central_revision: 0,
            pending: true,
            conflicts: 0,
        };
        item.validate()?;
        Ok(item)
    }

    /// Older caches only retained the shared version. Keep their visible
    /// optimistic version until the next accepted edit or refresh.
    pub(crate) fn agenda_revision(&self, pending: bool) -> Result<u64> {
        let local = if self.revision != 0 {
            self.revision
        } else {
            self.central_revision
                .checked_add(u64::from(pending))
                .ok_or(INVALID)?
        };
        (local <= i64::MAX as u64).then_some(local).ok_or(INVALID)
    }
}

impl Cache {
    pub(super) fn pending_appointments(
        &self,
        batches: &mut Vec<Batch>,
        used: &mut BTreeSet<String>,
    ) -> Result<()> {
        for (batch_id, group) in &self.appointments {
            if !identifier(batch_id)
                || self.clashes.outbox.contains_key(batch_id)
                || !(1..=200).contains(&group.ids.len())
                || group.resolves.len() > 200
                || group.resolves.windows(2).any(|p| p[0] >= p[1])
                || group.ids.windows(2).any(|p| p[0] >= p[1])
            {
                return Err(INVALID);
            }
            for key in &group.resolves {
                let prior = self.clashes.groups.get(key).ok_or(INVALID)?;
                if !prior.resolved
                    || !identifier(key)
                    || prior.id != *key
                    || prior
                        .members
                        .iter()
                        .any(|m| group.ids.binary_search(&m.item_id).is_err())
                {
                    return Err(INVALID);
                }
            }
            let mut mutations = Vec::new();
            for id in &group.ids {
                let change = self.pending.get(id).ok_or(INVALID)?;
                if !used.insert(id.clone())
                    || change.item.id != *id
                    || !change.item.calendar()
                    || !identifier(&change.mutation_id)
                    || change.item.central_revision != change.base_revision
                {
                    return Err(INVALID);
                }
                change.item.validate()?;
                mutations.push(change.clone());
            }
            batches.push(Batch {
                mutation_id: batch_id.clone(),
                mutations,
                resolves_groups: group.resolves.clone(),
            });
        }
        Ok(())
    }

    /// Only called on a private candidate of the locked workspace.
    pub(crate) fn queue_appointments(&mut self, updates: Vec<(u64, Item)>) -> Result<()> {
        if self.identity.is_empty() || !(1..=200).contains(&updates.len()) {
            return Err("Lot de modifications du calendrier invalide.");
        }
        let mut ids = BTreeSet::new();
        let mut changes = Vec::new();
        for (expected, mut item) in updates {
            if !ids.insert(item.id.clone())
                || !item.calendar()
                || !item.pending
                || item.revision != expected.checked_add(1).ok_or(INVALID)?
                || item.revision > i64::MAX as u64
            {
                return Err(INVALID);
            }
            self.require_individual(&item.id)?;
            let pending = self.pending.get(&item.id);
            let old = pending
                .map(|x| &x.item)
                .or_else(|| self.items.get(&item.id));
            if let Some(previous) = old {
                if previous.kind != item.kind {
                    return Err("Le type de document de calendrier ne peut pas changer.");
                }
                if previous.agenda_revision(pending.is_some())? != expected {
                    return Err(INVALID);
                }
                item.created_at = previous.created_at.clone();
                item.central_revision = previous.central_revision;
                item.conflicts = previous.conflicts;
            } else if expected != 0 || item.central_revision != 0 {
                return Err(INVALID);
            }
            item.validate()?;
            changes.push(Change {
                mutation_id: guid()?,
                base_revision: item.central_revision,
                item,
            });
        }
        let mut resolves = BTreeSet::new();
        let (prior, _) = self.resolutions()?;
        for batch in prior {
            if batch.mutations.iter().any(|m| ids.contains(&m.item.id)) {
                ids.extend(batch.mutations.into_iter().map(|m| m.item.id));
                resolves.extend(batch.resolves_groups);
                self.appointments.remove(&batch.mutation_id);
                self.clashes.outbox.remove(&batch.mutation_id);
            }
        }
        if ids.len() > 200 || resolves.len() > 200 {
            return Err(
                "Ce lot de calendrier fusionne plus de 200 modifications en attente. Synchronisez les lots précédents avant de poursuivre.",
            );
        }
        for change in changes {
            self.pending.insert(change.item.id.clone(), change);
        }
        self.appointments.insert(
            guid()?,
            Appointment {
                ids: ids.into_iter().collect(),
                resolves: resolves.into_iter().collect(),
            },
        );
        Ok(())
    }

    /// The peer strips local revisions. Restore one monotone version per
    /// calendar document, without touching wire data or the receipt digest.
    pub(super) fn number_appointments(
        &self,
        incoming: &mut BTreeMap<String, Item>,
        send: bool,
    ) -> Result<()> {
        for (id, new) in incoming.iter_mut().filter(|(_, r)| r.calendar()) {
            let pending = self.pending.get(id).filter(|_| send);
            let old = pending.map(|p| &p.item).or_else(|| self.items.get(id));
            if let Some(row) = old {
                if row.kind != new.kind {
                    return Err(INVALID);
                }
                let changed = pending.is_some() || row.central_revision != new.central_revision;
                new.revision = row
                    .agenda_revision(pending.is_some())?
                    .checked_add(u64::from(changed))
                    .filter(|n| *n <= i64::MAX as u64)
                    .ok_or(INVALID)?;
            } else {
                new.revision = 1;
            }
        }
        Ok(())
    }
}
