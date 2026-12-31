//! Mutations of the active, private calendar. Stage an entire change, then
//! publish the encrypted file once, including series and undo batches.
use super::*;
use crate::{ui::original::event, workspace::Store};
use std::collections::VecDeque;
use std::time::{Duration, Instant as Clock};

pub(in crate::ui::original) mod clashes;
mod prepare;
mod review;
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
        self.value.valid(false).then_some(()).ok_or(INVALID)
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
}

fn current<'a>(cache: &'a Cache, id: &str) -> Option<&'a team::Item> {
    cache
        .pending
        .get(id)
        .map(|p| &p.item)
        .or_else(|| cache.items.get(id))
}

fn read_visit(cache: &Cache, id: &str) -> Local<Intervention> {
    serde_json::from_value(lookup(cache, id)?["intervention"].take()).map_err(|_| INVALID)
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
fn check_revision(item: Option<&team::Item>, rev: Option<u64>) -> Local<()> {
    if item.map_or(rev.unwrap_or_default() != 0, |p| {
        Some(p.local_revision()) != rev
    }) {
        return Err(STALE);
    }
    if item.is_some_and(|p| p.deleted) {
        return Err("Cette intervention a été retirée du planning. Rechargez la vue.");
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

    fn perform(
        &mut self,
        tx: &Transaction<'_>,
        op: &str,
        a: &Value,
        valid: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        valid()?;
        if tx.view.plan.mode != "local" || tx.view.simulated || !tx.cache.identity.is_empty() {
            return Err(LOCAL);
        }
        let token = if matches!(op, "calendar.shift" | "calendar.undo") {
            param(a, "token", 32, "")?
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
                    if cur.local_revision() != edit.expected {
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
                    check_revision(current(tx.cache, &change.value.id), Some(change.expected))?;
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
                    && (a["allowConflicts"] != true
                        || a["conflictFingerprint"] != review["conflictFingerprint"])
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
            if !edit.value.valid(false) {
                return Err(INVALID);
            }
            let raw = serde_json::to_value(&edit.value).map_err(|_| INVALID)?;
            let row = team::Item::private_visit(&raw, tx.author, edit.deleted, old)?;
            if op == "calendar.save" {
                let metadata = serde_json::to_value(&row).map_err(|_| INVALID)?;
                replies.push(json!({"intervention":raw,"revision":revision,"pending":true,"conflicts":0,"deleted":false,
                    "author":tx.author,"updatedAt":metadata["updatedAt"],"history":edit.value.history}));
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
        tx.store.commit_appointments(tx.role, batch, valid)?;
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
            let author = prefs.calendar_author()?;
            state.bind(crate::hash(json!([site, author, epoch]).to_string()));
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
            let notice = match op {
                "calendar.remove" => json!({"id":a["id"],"removed":true}),
                "calendar.undo" => json!({"undone":true}),
                _ => {
                    json!({"saved":true,"ids":answer["items"].as_array().into_iter().flatten().map(|r|&r["intervention"]["id"]).collect::<Vec<_>>()})
                }
            };
            // Publication is already durable: never invite a duplicate write
            // by turning a disconnected WebView into a failed transaction.
            let _ = event(web, "calendar.changed", notice);
        }
        Ok(answer)
    }
}
