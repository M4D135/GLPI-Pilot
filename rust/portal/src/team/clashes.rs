//! The flat conflict index cannot represent a rejected multi-row transaction.
//! Keep the original pairs, including tombstones, and the group ID together.
//! Resolutions have one durable batch ID and can never fall back to singles.
use super::*;
use std::collections::BTreeSet;

#[cfg(test)]
mod tests;

const GROUPED: &str = "Examinez cette modification complète dans les versions du calendrier.";
const QUEUED: &str =
    "Une autre résolution concerne déjà ce rendez-vous. Synchronisez d’abord le planning.";
pub(crate) const RESOLVED: &str = "Ce lot a déjà été rapproché. Rechargez les versions.";

#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(crate) struct Member {
    pub id: String,
    pub item_id: String,
    pub reason: String,
    pub recorded_at: String,
    pub current: Item,
    pub incoming: Item,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(crate) struct Group {
    pub id: String,
    pub recorded_at: String,
    pub members: Vec<Member>,
    pub resolved: bool,
}
impl Group {
    pub(crate) fn latest(&self, cache: &Cache) -> Result<Vec<Item>> {
        let mut result = Vec::new();
        for m in &self.members {
            let pending = cache.pending.get(&m.item_id);
            let mut item = pending
                .map(|change| &change.item)
                .or_else(|| cache.items.get(&m.item_id))
                .ok_or("Une identité du lot a disparu du registre local.")?
                .clone();
            if item.id != m.item_id || item.kind != m.incoming.kind || !item.calendar() {
                return Err(INVALID);
            }
            if item.revision == 0 {
                item.revision = item
                    .central_revision
                    .checked_add(u64::from(pending.is_some()))
                    .ok_or(INVALID)?;
            }
            if item.revision == 0 || item.revision > i64::MAX as u64 {
                return Err(INVALID);
            }
            item.pending = pending.is_some();
            if item.conflicts == 0 {
                item.conflicts = 1
            }
            result.push(item);
        }
        Ok(result)
    }
}
#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Ledger {
    pub groups: BTreeMap<String, Group>,
    pub(super) outbox: BTreeMap<String, String>,
    #[serde(default)]
    pub(super) cursor: u64,
}
impl Ledger {
    pub(super) fn empty(&self) -> bool {
        self.cursor == 0 && self.groups.is_empty() && self.outbox.is_empty()
    }
    pub(crate) fn unresolved(&self) -> usize {
        self.groups.values().filter(|g| !g.resolved).count()
    }
    pub(super) fn covers(&self, id: &str) -> bool {
        self.groups
            .values()
            .any(|g| !g.resolved && g.members.iter().any(|m| m.item_id == id))
    }
    pub(super) fn settle(&mut self, ids: &[String]) {
        for id in ids {
            if let Some(g) = self.groups.get_mut(id) {
                g.resolved = true;
            }
        }
    }
    pub(super) fn record(
        &mut self,
        id: String,
        pairs: Vec<(Item, Item)>,
        when: String,
    ) -> Result<()> {
        if !identifier(&id)
            || !(1..=200).contains(&pairs.len())
            || self.groups.contains_key(&id)
            || DateTime::parse_from_rfc3339(&when).is_err()
        {
            return Err(INVALID);
        }
        let mut members = Vec::new();
        for (current, incoming) in pairs {
            if current.id != incoming.id || current.kind != incoming.kind || !current.calendar() {
                return Err(INVALID);
            }
            current.validate()?;
            incoming.validate()?;
            let key = crate::hash(format!(
                "{}:{}:{}",
                current.id,
                server::content(&current)?,
                server::content(&incoming)?
            ));
            members.push(Member {
                id: key,
                item_id: current.id.clone(),
                reason: format!(
                    "Lot de calendrier concurrent : toutes les versions sont conservées ({id})."
                ),
                recorded_at: when.clone(),
                current,
                incoming,
            });
        }
        members.sort_by(|a, b| a.item_id.cmp(&b.item_id));
        if members.windows(2).any(|p| p[0].item_id == p[1].item_id) {
            return Err(INVALID);
        }
        self.groups.insert(
            id.clone(),
            Group {
                id,
                recorded_at: when,
                members,
                resolved: false,
            },
        );
        Ok(())
    }
}
impl Cache {
    // The conflict map is just the latest proposal per item. The calendar
    // ledger retains a separate entry for each outstanding group. Do not
    // add the map entry again when it mirrors a recorded conflict.
    pub(crate) fn calendar_item_conflicts(&self, id: &str) -> usize {
        let n = self
            .clashes
            .groups
            .values()
            .filter(|group| !group.resolved)
            .flat_map(|group| &group.members)
            .filter(|m| m.item_id == id && m.current.id == id && m.incoming.id == id)
            .map(|m| m.id.as_str())
            .collect::<BTreeSet<_>>()
            .len();
        n.max(usize::from(
            self.conflicts
                .get(id)
                .is_some_and(|item| item.id == id && item.calendar()),
        ))
    }

    #[cfg(test)]
    pub(crate) fn calendar_test_conflict(
        &mut self,
        group: String,
        current: Item,
        incoming: Item,
    ) -> Result<()> {
        self.clashes
            .record(group, vec![(current, incoming.clone())], super::stamp())?;
        self.conflicts.insert(incoming.id.clone(), incoming);
        Ok(())
    }

    pub(crate) fn calendar_group_count(&self) -> usize {
        let legacy = self
            .conflicts
            .iter()
            .filter(|(id, v)| v.calendar() && !self.clashes.covers(id))
            .count();
        self.clashes.unresolved() + legacy
    }
    pub(super) fn require_individual(&self, id: &str) -> Result<()> {
        if self.clashes.covers(id) {
            Err(GROUPED)
        } else {
            Ok(())
        }
    }
    pub(crate) fn queue_resolution(&mut self, id: &str, items: Vec<Item>) -> Result<()> {
        let group = self.clashes.groups.get_mut(id).ok_or(INVALID)?;
        if group.resolved {
            return Err(RESOLVED);
        }
        if items.len() != group.members.len() || items.is_empty() || items.len() > 200 {
            return Err(INVALID);
        }
        if group
            .members
            .iter()
            .any(|m| self.pending.contains_key(&m.item_id))
        {
            return Err(QUEUED);
        }
        let mut staged = Vec::new();
        for (m, item) in group.members.iter().zip(items) {
            let old = self.items.get(&m.item_id).ok_or(INVALID)?;
            let previous = if old.revision > 0 {
                old.revision
            } else {
                old.central_revision
            };
            if item.id != m.item_id
                || item.kind != old.kind
                || item.kind != m.incoming.kind
                || !item.calendar()
                || !item.pending
                || item.central_revision != old.central_revision
                || item.revision != previous.checked_add(1).ok_or(INVALID)?
                || item.revision > i64::MAX as u64
            {
                return Err(INVALID);
            }
            item.validate()?;
            staged.push(Change {
                mutation_id: guid()?,
                base_revision: old.central_revision,
                item,
            });
        }
        self.clashes.outbox.insert(guid()?, id.to_owned());
        group.resolved = true;
        for change in staged {
            let item = &change.item.id;
            self.conflicts.remove(item);
            self.pending.insert(item.clone(), change);
        }
        self.refresh_clashes();
        Ok(())
    }
    fn refresh_clashes(&mut self) {
        for g in self.clashes.groups.values().filter(|g| !g.resolved) {
            for m in &g.members {
                self.conflicts.insert(m.item_id.clone(), m.incoming.clone());
            }
        }
    }
    pub(super) fn resolutions(&self) -> Result<(Vec<Batch>, BTreeSet<String>)> {
        let mut batches = Vec::new();
        let mut used = BTreeSet::new();
        for (id, group_id) in &self.clashes.outbox {
            let group = self
                .clashes
                .groups
                .get(group_id)
                .filter(|g| g.resolved)
                .ok_or(INVALID)?;
            let mut changes = Vec::new();
            for member in &group.members {
                let p = self.pending.get(&member.item_id).ok_or(INVALID)?;
                if !used.insert(member.item_id.clone())
                    || p.item.id != member.item_id
                    || p.item.kind != member.incoming.kind
                    || !p.item.calendar()
                    || !identifier(&p.mutation_id)
                {
                    return Err(INVALID);
                }
                p.item.validate()?;
                changes.push(p.clone());
            }
            if !(1..=200).contains(&changes.len()) || !identifier(id) || group.id != *group_id {
                return Err(INVALID);
            }
            batches.push(Batch {
                mutation_id: id.clone(),
                mutations: changes,
                resolves_groups: vec![group_id.clone()],
            });
        }
        self.pending_appointments(&mut batches, &mut used)?;
        Ok((batches, used))
    }
    pub(super) fn acknowledge(&mut self, feed: Ledger, published: &[Batch]) {
        self.clashes.cursor = feed.cursor;
        for batch in published {
            self.clashes.outbox.remove(&batch.mutation_id);
            self.appointments.remove(&batch.mutation_id);
            for m in &batch.mutations {
                self.pending.remove(&m.item.id);
            }
        }
        for (id, incoming) in feed.groups {
            if incoming.resolved {
                for member in &incoming.members {
                    self.conflicts.remove(&member.item_id);
                }
            }
            // Do not renew the local receipt date on every log replay.
            self.clashes
                .groups
                .entry(id)
                .and_modify(|g| g.resolved |= incoming.resolved)
                .or_insert(incoming);
        }
        self.refresh_clashes();
    }
}
