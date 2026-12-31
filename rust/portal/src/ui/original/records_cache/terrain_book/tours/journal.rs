//! Persist the draft, its base version and the saved register in one sealed
//! transaction. Never replace a draft last modified by another window.
use super::*;
use crate::workspace;
use serde::{Deserialize, Serialize};
use std::path::Path;
const KEY: &str = "scheduled-tours-v1";
const LIMIT: usize = 16 * 1024 * 1024;
const INVALID: &str = "Le registre des tournées est invalide.";
const LOST: &str = "Le brouillon a changé sur ce poste. Rouvrez les tournées.";
pub(super) const CHANGED: &str = "La tournée enregistrée a changé depuis son ouverture. Rechargez-la pour préserver les modifications existantes.";

#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Draft {
    stamp: String,
    base: Option<String>,
    tour: Value,
}
#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct Register {
    draft: Option<Draft>,
    pub(super) saved: Vec<Value>,
}
fn digest(row: &Value) -> String {
    crate::hash(row.to_string())
}
impl Register {
    fn validate(&self) -> Local<()> {
        if self.saved.len() > 5000 {
            return Err(INVALID);
        }
        let mut ids = BTreeSet::new();
        for row in &self.saved {
            validate_tour(row)?;
            if !ids.insert(s(row, "id").to_ascii_lowercase()) {
                return Err(INVALID);
            }
        }
        if let Some(draft) = &self.draft {
            chrono::DateTime::parse_from_rfc3339(&draft.stamp).map_err(|_| INVALID)?;
            validate_tour(&draft.tour)?;
        }
        Ok(())
    }
    pub(super) fn version(&self) -> Option<String> {
        self.draft
            .as_ref()
            .map(|d| crate::hash(json!([d.stamp, d.base, d.tour]).to_string()))
    }
    pub(super) fn restore(&self, state: &mut Session) -> Local<()> {
        if state.loaded {
            return Ok(());
        }
        if let Some(d) = &self.draft {
            state.recovered = Some(d.stamp.clone());
            state.base = d.base.clone();
            state.replace(Some(d.tour.clone()), true)?;
        }
        state.kept = self.version();
        state.loaded = true;
        Ok(())
    }
    pub(super) fn keep(&mut self, state: &mut Session, now: &str) -> Local<()> {
        if self.version() != state.kept {
            return Err(LOST);
        }
        self.draft = if state.dirty {
            let tour = state.draft.clone().ok_or(INVALID)?;
            Some(Draft {
                stamp: now.to_owned(),
                base: state.base.clone(),
                tour,
            })
        } else {
            None
        };
        state.kept = self.version();
        Ok(())
    }
    pub(super) fn open(&self, state: &mut Session, id: &str) -> Local<()> {
        let tour = self
            .saved
            .iter()
            .find(|t| t["id"] == id)
            .ok_or("Cette tournée n’existe plus dans le registre local.")?;
        state.base = Some(digest(tour));
        state.replace(Some(tour.clone()), false)
    }
    pub(super) fn commit(
        &mut self,
        state: &mut Session,
        mut tour: Value,
        now: &str,
        remove: bool,
    ) -> Local<()> {
        let old = self.saved.iter().find(|t| t["id"] == tour["id"]);
        if remove && (old.is_none() || old.map(digest) != state.base) {
            return Err("Rechargez la tournée enregistrée avant de la supprimer.");
        }
        if old.map(digest) != state.base {
            return Err(CHANGED);
        }
        self.saved.retain(|t| t["id"] != tour["id"]);
        if remove {
            state.base = None;
            state.replace(None, false)
        } else {
            tour["updatedUtc"] = json!(now);
            validate_tour(&tour)?;
            state.base = Some(digest(&tour));
            self.saved.push(tour.clone());
            state.replace(Some(tour), false)
        }
    }
}

pub(super) fn transact<T>(
    root: Option<&Path>,
    test: &mut Register,
    guard: impl Fn() -> Local<()>,
    run: impl FnOnce(&mut Register) -> Local<(T, bool)>,
) -> Local<T> {
    guard()?;
    let Some(root) = root else {
        let mut trial = test.clone();
        let (value, write) = run(&mut trial)?;
        guard()?;
        if write {
            trial.validate()?;
            *test = trial;
        }
        return Ok(value);
    };
    team::make_local(root)?;
    team::directory(root)?;
    let _hold = team::exclusive(&root.join("scheduled-tours.lock"))?;
    let path = root.join(KEY);
    let exists = path.try_exists().map_err(|_| team::IO)?;
    let mut store = if exists {
        let (tag, data): (String, Register) = workspace::unseal(&team::read(&path, LIMIT)?)?;
        if tag != KEY {
            return Err(INVALID);
        }
        data.validate()?;
        data
    } else {
        Register::default()
    };
    let (value, write) = run(&mut store)?;
    guard()?;
    if write {
        store.validate()?;
        let data = workspace::sealed(&(KEY, &store))?;
        if data.len() > LIMIT {
            return Err("Le registre des tournées dépasse la taille autorisée.");
        }
        team::write_checked(&path, &data, exists, guard)?;
    }
    Ok(value)
}
