//! The journal does not enqueue a remote upload. The body and its local
//! receipt change in a single transaction. Earlier confirmed content survives
//! a partial read and competing versions remain separate.
use super::*;
use crate::document::{Merge, merge};

fn body_key(ticket: &Target) -> String {
    format!("capture-body/{}", ticket.ticket_id)
}
fn check_seed(item: &Entry, seed: &Doc) -> Result<()> {
    if item.target.ticket_id != seed.seed.ticket.id
        || item.target.ticket_key != seed.key
        || item.seed != seed.content_hash
        || seed.read_at.is_some()
    {
        return Err(CHANGED);
    }
    Ok(())
}
fn refuse_freshness(e: &mut Entry, reason: &str) {
    e.confirmed = false;
    e.set(
        if e.partial {
            "partial"
        } else if reason == "conflicting-version" {
            "conflict"
        } else {
            "unconfirmed"
        },
        reason,
    );
}
impl Journal<'_> {
    /// Observe the exact seed before a native read. The returned local
    /// revision must be presented again with the body.
    pub(crate) fn observe(&self, owner: &Lease, seed: &Doc) -> Result<i64> {
        seed.validate(&self.db.state.site)?;
        self.record(owner, &seed.key, |table, run, item| {
            check_seed(item, seed)?;
            if item.processed {
                return Err(UNLISTED);
            }
            let old = self.ticket(&item.target)?;
            let previous = old.as_ref().map_or(0, |d| d.local_revision);
            if run.mode == "retry-missing" && old.as_ref().is_some_and(|d| d.read_at.is_some()) {
                item.processed = true;
                item.set("unconfirmed", "stored-preserved");
                return Ok(previous);
            }
            let Merge(mut current, outcome, conflict) = merge(old, seed)?;
            item.disputed = current.conflict_count() > 0 || conflict;
            if !conflict && outcome != "identical" {
                current.local_revision = previous.checked_add(1).ok_or(BAD)?;
                current.validate(&self.db.state.site)?;
                put(table, &body_key(&item.target), &current)?;
                put(table, history::IMPORT_EPOCH, &team::guid()?)?;
            }
            Ok(current.local_revision)
        })
    }
    pub(crate) fn save(&self, owner: &Lease, seed: &Doc, body: &Doc, revision: i64) -> Result<()> {
        seed.validate(&self.db.state.site)?;
        body.validate(&self.db.state.site)?;
        if !body.capture_matches(seed) {
            return Err(CHANGED);
        }
        let provisional = body.capture_provisional(owner.id())?;
        self.record(owner, &seed.key, |table, run, item| {
            check_seed(item, seed)?;
            if item.processed {
                return Err(UNLISTED);
            }
            let old = self.ticket(&item.target)?.ok_or(CHANGED)?;
            if old.local_revision != revision || !old.capture_matches(seed) {
                return Err(CHANGED);
            }
            if run.mode == "retry-missing" && old.read_at.is_some() {
                item.processed = true;
                item.set("unconfirmed", "stored-preserved");
                return Ok(());
            }
            let Merge(mut current, outcome, conflict) = merge(Some(old), &provisional)?;
            if conflict {
                let key = format!(
                    "alternative/{}/{}",
                    item.target.ticket_id, body.content_hash
                );
                if get::<Doc>(&self.db.db, &key)?.is_none() {
                    put(table, &key, &provisional)?;
                    let receipt = crate::library::original::Receipt::new(&key, outcome);
                    put(table, &format!("receipt/{key}"), &receipt)?;
                }
            } else if outcome != "partial-extension" {
                current.local_revision = revision.checked_add(1).ok_or(BAD)?;
                current.validate(&self.db.state.site)?;
                put(table, &body_key(&item.target), &current)?;
                put(table, history::IMPORT_EPOCH, &team::guid()?)?;
            }
            item.processed = true;
            item.read = true;
            item.confirmed = false;
            item.partial = !provisional.complete();
            item.disputed |= conflict || current.conflict_count() > 0;
            item.receipt = Some(Pending {
                hash: provisional.content_hash,
                revision: current.local_revision,
                disputes: current.conflict_count(),
            });
            if item.partial {
                item.set("partial", "incomplete-content")
            } else if item.disputed {
                item.set("conflict", "conflicting-version")
            } else {
                item.set("unconfirmed", "awaiting-final-check")
            }
            Ok(())
        })
    }
    pub(crate) fn confirm(&self, owner: &Lease, seed: &Doc, verified: bool) -> Result<()> {
        seed.validate(&self.db.state.site)?;
        if seed.read_at.is_some() {
            return Err(CHANGED);
        }
        // An extra row from a broader final index cannot mutate the target
        // or make a previous exclusion disappear.
        if get::<usize>(
            &self.db.db,
            &format!("capture-v1/{}/key/{}", owner.id(), hash(&seed.key)),
        )?
        .is_none()
        {
            return self.active(owner, |_, _| Ok(()));
        }
        self.record(owner, &seed.key, |table, _run, e| {
            e.final_seen = true;
            e.modified = seed.capture_modification();
            if !e.read && !e.reused {
                return Ok(());
            }
            if e.seed != seed.content_hash {
                refuse_freshness(e, "changed-during-capture");
                return Ok(());
            }
            if e.read && !verified {
                refuse_freshness(e, "scope-not-confirmed");
                return Ok(());
            }
            if e.read && !seed.capture_dated() {
                refuse_freshness(e, "missing-last-modified");
                return Ok(());
            }
            let Some(mut current) = self.ticket(&e.target)? else {
                refuse_freshness(e, "local-changed");
                return Ok(());
            };
            if !current.capture_matches(seed) || current.conflict_count() != 0 {
                e.disputed |= current.conflict_count() != 0;
                refuse_freshness(e, "conflicting-version");
                return Ok(());
            }
            if e.reused {
                if !current.confirmed() || !current.complete() {
                    refuse_freshness(e, "local-changed")
                }
                return Ok(());
            }
            let Some(receipt) = &e.receipt else {
                return Ok(());
            };
            if receipt.revision != current.local_revision
                || receipt.hash != current.content_hash
                || receipt.disputes != current.conflict_count()
                || !current.capture_confirm(owner.id())?
            {
                refuse_freshness(e, "local-changed");
                return Ok(());
            }
            put(table, &body_key(&e.target), &current)?;
            put(table, history::IMPORT_EPOCH, &team::guid()?)?;
            e.receipt = None;
            e.confirmed = true;
            if e.partial {
                e.set("partial", "incomplete-content")
            } else {
                e.set("confirmed", "confirmed")
            }
            Ok(())
        })
    }
}
