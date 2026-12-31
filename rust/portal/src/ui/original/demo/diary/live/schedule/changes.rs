//! One protected local commit for a series, move or undo. Private edits
//! stay private. Shared edits enter the attached workspace's durable queue.
use super::*;
use crate::{ui::original::event, workspace::Store};
use std::collections::VecDeque;
use std::time::{Duration, Instant as Clock};

pub(in crate::ui::original) mod clashes;
#[cfg(test)]
mod editor;
mod prepare;
pub(in crate::ui::original) mod review;
#[cfg(test)]
mod session;

pub(in crate::ui::original) const OPS: &[&str] = &[
    "calendar.preview",
    "calendar.save",
    "calendar.remove",
    "calendar.undo",
    "calendar.shift",
];
const STALE: &str = "L’intervention a changé. Rechargez sa version actuelle avant d’enregistrer ; saisie conservée.";
const VERSION: &str = "Version du calendrier invalide.";
const EXPIRED: &str = "L’annulation n’est plus disponible pour cette modification.";
const MOVED: &str = "Cet aperçu de déplacement a expiré. Préparez-le à nouveau.";
const OUTDATED: &str = "Cette intervention a été modifiée depuis. L’annulation n’écrasera pas une version plus récente.";
const LOCAL: &str = "Les écritures du planning nécessitent un registre local actif.";

#[derive(Clone)]
struct Edit {
    value: Intervention,
    expected: u64,
    deleted: bool,
}

impl Edit {
    fn new(value: Intervention) -> Self {
        Self {
            expected: value.revision,
            value,
            deleted: false,
        }
    }
    fn audit(&mut self, actor: &str, action: &str, detail: &str) -> Local<()> {
        let history = &mut self.value.history;
        history.push(Change {
            at_utc: team::stamp(),
            actor: actor.into(),
            action: action.into(),
            detail: detail.into(),
        });
        history.drain(..history.len().saturating_sub(200));
        self.value.validate_edit(false)
    }
}

struct Pending {
    token: String,
    expires: Clock,
    edits: Vec<Edit>,
}

#[derive(Default)]
pub(in crate::ui::original) struct Edits {
    // Match the source, role epoch and actor. A token never grants access
    // to the contents of a calendar from a different installation.
    scope: String,
    undos: VecDeque<Pending>,
    shifts: VecDeque<Pending>,
    committed: Vec<String>,
}

pub(super) fn current<'a>(cache: &'a Cache, id: &str) -> Option<&'a team::Item> {
    cache
        .pending
        .get(id)
        .map(|p| &p.item)
        .or_else(|| cache.items.get(id))
}

fn read_visit(cache: &Cache, id: &str) -> Local<Intervention> {
    serde_json::from_value(lookup(cache, id)?["intervention"].take()).map_err(|_| INVALID)
}
// Text() validates the original UTF-16 length and returns the raw value.
// Trimming an unknown scope could turn it into a valid, wider edit.
fn field<'a>(a: &'a Value, name: &str) -> Local<&'a str> {
    let (limit, default, error) = match name {
        "scope" => (20, "series", "Champ texte invalide : scope"),
        "originalStartLocal" => (16, "", "Champ texte invalide : originalStartLocal"),
        "id" => (32, "", FIELD),
        "token" => (32, "", "Champ texte invalide : token"),
        "conflictFingerprint" => (64, "", "Champ texte invalide : conflictFingerprint"),
        _ => return Err(INVALID),
    };
    match &a[name] {
        Value::Null => Ok(default),
        Value::String(s) if s.encode_utf16().count() <= limit => Ok(s),
        _ => Err(error),
    }
}
fn flag(a: &Value, name: &str) -> Local<bool> {
    match a.get(name) {
        None => Ok(false),
        Some(Value::Bool(b)) => Ok(*b),
        _ => Err(match name {
            "allowConflicts" => "Choix invalide : allowConflicts",
            "reviewExceptions" => "Choix invalide : reviewExceptions",
            _ => INVALID,
        }),
    }
}

fn expected(a: &Value) -> Local<Option<u64>> {
    match &a["expectedRevision"] {
        Value::Null => Ok(None),
        x => x
            .as_u64()
            .filter(|n| *n <= i64::MAX as u64)
            .map(Some)
            .ok_or(VERSION),
    }
}
fn check_revision(cache: &Cache, item: Option<&team::Item>, rev: Option<u64>) -> Local<()> {
    let stored = item
        .map(|p| p.agenda_revision(cache.pending.contains_key(&p.id)))
        .transpose()?;
    if stored.map_or(rev.unwrap_or_default() != 0, |p| Some(p) != rev) {
        return Err(STALE);
    }
    if item.is_some_and(|p| p.deleted) {
        return Err("Cette intervention a été retirée du planning. Rechargez la vue.");
    }
    Ok(())
}

// Never trust merge metadata from the editor. Edits before the next
// synchronization must retain the original server base, not each other.
fn record_base(cache: &Cache, value: &mut Intervention) -> Local<()> {
    value.merge_base = None;
    if value.recurrence.is_some() {
        return Ok(());
    }
    let Some(row) = current(cache, &value.id).filter(|v| !v.deleted && v.central_revision > 0)
    else {
        return Ok(());
    };
    let old = read_visit(cache, &value.id)?;
    if old.recurrence.is_none() && old.series_id == value.series_id {
        value.merge_base = if cache.pending.contains_key(&value.id) {
            old.merge_base
                .filter(|m| m.revision == row.central_revision)
        } else {
            Some(MergeBase {
                revision: row.central_revision,
                fields: clashes::versions::fields(&old)?,
            })
        };
    }
    Ok(())
}
struct Transaction<'a> {
    store: &'a Store,
    cache: &'a Cache,
    view: view::Context<'a>,
    author: &'a str,
    role: Role,
}

impl Edits {
    fn bind(&mut self, scope: String) {
        if self.scope != scope {
            *self = Self {
                scope,
                ..Self::default()
            }
        }
        let now = Clock::now();
        self.undos.retain(|d| d.expires > now);
        self.shifts.retain(|d| d.expires > now);
    }

    fn notice(&self, op: &str, a: &Value) -> Value {
        match op {
            "calendar.remove" => json!({"id":a["id"],"removed":true}),
            "calendar.undo" => json!({"undone":true,"ids":self.committed}),
            _ => json!({"saved":true,"ids":self.committed}),
        }
    }

    fn perform(
        &mut self,
        tx: &Transaction<'_>,
        op: &str,
        a: &Value,
        valid: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        valid()?;
        self.committed.clear();
        slots::access(tx.role)?;
        let shared = tx.view.plan.mode != "local";
        if tx.view.simulated
            || shared == tx.cache.identity.is_empty()
            || tx.store.calendar_cache().1 != tx.view.plan.mode
        {
            return Err(LOCAL);
        }
        let token = if matches!(op, "calendar.shift" | "calendar.undo") {
            field(a, "token")?
        } else {
            ""
        };
        let now = Clock::now();
        let edits = match op {
            "calendar.remove" => vec![tx.remove(a)?],
            "calendar.undo" => {
                let mut entries = self
                    .undos
                    .iter()
                    .find(|p| p.token == token && p.expires > now)
                    .ok_or(EXPIRED)?
                    .edits
                    .clone();
                for edit in &mut entries {
                    let cur = current(tx.cache, &edit.value.id).ok_or(MISSING)?;
                    if cur.agenda_revision(tx.cache.pending.contains_key(&edit.value.id))?
                        != edit.expected
                    {
                        return Err(OUTDATED);
                    }
                    edit.audit(tx.author, "undo", "Dernière modification locale annulée.")?;
                }
                entries
            }
            "calendar.shift" if !token.is_empty() => {
                let entries = &self
                    .shifts
                    .iter()
                    .find(|p| p.token == token && p.expires > now)
                    .ok_or(MOVED)?
                    .edits;
                for change in entries {
                    check_revision(
                        tx.cache,
                        current(tx.cache, &change.value.id),
                        Some(change.expected),
                    )?;
                }
                entries.clone()
            }
            "calendar.shift" => tx.shift(a)?,
            "calendar.save" | "calendar.preview" => tx.save(a)?,
            _ => return Err(INVALID),
        };
        let mut review = Value::Null;
        if matches!(op, "calendar.save" | "calendar.preview" | "calendar.shift") {
            review = tx.review(&edits)?;
            let shift = op == "calendar.shift";
            let preview = op == "calendar.preview" || shift && token.is_empty();
            if !preview && review["requiresCorrection"] == true {
                return Err(
                    "Le déplacement concerne un horaire inexistant ou ambigu. Corrigez les occurrences concernées avant d’appliquer.",
                );
            }
            if preview
                || review["requiresConfirmation"] == true
                    && (!flag(a, "allowConflicts")?
                        || review["conflictFingerprint"] != field(a, "conflictFingerprint")?)
            {
                review["saved"] = json!(false);
                review["preview"] = json!(preview || shift);
                if shift {
                    let key = if token.is_empty() {
                        team::guid()?
                    } else {
                        token.into()
                    };
                    valid()?;
                    if token.is_empty() {
                        if self.shifts.len() >= 5 {
                            self.shifts.pop_front();
                        }
                        self.shifts.push_back(Pending {
                            token: key.clone(),
                            expires: now + Duration::from_secs(1200),
                            edits,
                        });
                    }
                    let obj = review.as_object_mut().ok_or(INVALID)?;
                    obj.remove("exceptions");
                    let rows = obj.remove("occurrences").ok_or(INVALID)?;
                    obj.insert("changes".into(), rows);
                    obj.insert("token".into(), json!(key));
                }
                return Ok(review);
            }
        }
        let extra = if shared && matches!(op, "calendar.save" | "calendar.shift") {
            tx.participants(&edits)?
        } else {
            Vec::new()
        };
        let undo = op == "calendar.undo";
        let ticket = team::guid()?;
        let mut restored = Vec::new();
        let mut batch = Vec::new();
        let mut replies = Vec::new();
        for mut edit in edits {
            let id = &edit.value.id;
            let old = current(tx.cache, id);
            let revision = edit.expected.checked_add(1).ok_or(VERSION)?;
            if !undo {
                let previous = match old {
                    Some(_) => read_visit(tx.cache, id)?,
                    None => edit.value.clone(),
                };
                restored.push(Edit {
                    value: previous,
                    expected: revision,
                    deleted: old.is_none(),
                });
            }
            edit.value.revision = revision;
            if shared && !edit.deleted {
                record_base(tx.cache, &mut edit.value)?;
            }
            if !edit.value.valid(false) {
                return Err(INVALID);
            }
            let raw = serde_json::to_value(&edit.value).map_err(|_| INVALID)?;
            let mut row = team::Item::private_visit(&raw, tx.author, edit.deleted, old)?;
            if op == "calendar.save" {
                let metadata = serde_json::to_value(&row).map_err(|_| INVALID)?;
                replies.push(json!({"intervention":raw,"revision":revision,"pending":true,"conflicts":0,"deleted":false,
                    "author":tx.author,"updatedAt":metadata["updatedAt"],"history":edit.value.history}));
            }
            if let Some(previous) = old {
                forward::keep(previous, &mut row)?;
            }
            batch.push((edit.expected, row));
        }
        let response = match op {
            "calendar.undo" => json!({"saved":true,"undone":true}),
            "calendar.remove" => json!({"removed":true,"saved":true,"undoToken":ticket}),
            "calendar.shift" => {
                json!({"saved":true,"count":batch.len(),"undoToken":ticket,"issues":review["issues"]})
            }
            _ => {
                json!({"saved":true,"item":replies.last(),"items":replies,"undoToken":ticket,"issues":review["issues"],
                "checkedFrom":review["checkedFrom"],"checkedTo":review["checkedTo"]})
            }
        };
        let ids = batch.iter().map(|(_, i)| i.id.clone()).collect();
        if shared {
            batch.extend(extra);
            tx.store.commit_shared_agenda(tx.role, batch, valid)?;
        } else {
            tx.store.commit_appointments(tx.role, batch, valid)?;
        }
        self.committed = ids;
        if undo {
            self.undos.retain(|p| p.token != token);
        } else {
            if op == "calendar.shift" {
                self.shifts.retain(|p| p.token != token)
            }
            if self.undos.len() >= 20 {
                self.undos.pop_front();
            }
            self.undos.push_back(Pending {
                token: ticket,
                expires: now + Duration::from_secs(3600),
                edits: restored,
            });
        }
        Ok(response)
    }
}

impl Host {
    pub(in crate::ui::original) fn change_agenda(
        &mut self,
        web: &Original,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        slots::access(role)?;
        if self.records_cache.testing() || self.demo.is_some() {
            return Err(LOCAL);
        }
        if self.archives.busy() || self.pending.is_some() || self.relais_live.busy() {
            return Err(CHANGED);
        }
        let base = work::local(self.check)?;
        let valid = || {
            if policy::blocked()
                || policy::profile() != profile
                || policy::generation() != epoch
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        valid()?;
        let mut state = std::mem::take(&mut self.agenda_edits);
        let result = self.agenda_transaction(web, |view, local| {
            let (store, cache) = local.ok_or(LOCAL)?;
            let site = if self.settings.value["portalUrl"] == "" {
                "original:private-local".to_owned()
            } else {
                archives::site(&self.settings.value)?
            };
            let prefs = crate::library::sharing::Settings::load(&base, &site, role)?;
            let author = prefs.calendar_author(store)?;
            state.bind(crate::hash(
                json!([
                    site,
                    author,
                    role,
                    epoch,
                    cache.identity,
                    store.destination()
                ])
                .to_string(),
            ));
            let tx = Transaction {
                view,
                store,
                cache,
                author,
                role,
            };
            state.perform(&tx, op, a, valid)
        });
        self.agenda_edits = state;
        let answer = result?;
        if answer["saved"] == true {
            self.calendar_reminders = None;
            let notice = self.agenda_edits.notice(op, a);
            // Publication is already durable: never invite a duplicate write
            // by turning a disconnected WebView into a failed transaction.
            let _ = event(web, "calendar.changed", notice);
        }
        Ok(answer)
    }
}
