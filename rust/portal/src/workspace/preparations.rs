//! Per-installation encrypted documents for preparation of visits. Like the
//! private calendar, this queue never becomes a shared outbox on attachment.
use super::*;
use serde_json::Value;
use std::collections::BTreeMap;
const FILE: &str = "field-private.v1";
const SHARED: &str = "La préparation locale exige un espace de travail local. Le registre partagé n’a pas été modifié.";
const STALE: &str =
    "Cette préparation ou ce catalogue a changé. Rechargez avant d’enregistrer ; saisie conservée.";
pub(crate) const MISSING: &str = "Document de préparation introuvable.";
pub(crate) const CATALOGUE: &str = "field-catalogue";
pub(crate) const PLAN: &str = "field-preparation";
#[derive(Serialize, Deserialize, Clone)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(crate) struct Sheet {
    pub id: String,
    pub kind: String,
    pub payload: Value,
    pub revision: u64,
    pub updated_at: String,
    pub created_at: String,
    pub pending: bool,
    pub conflicts: u32,
    pub author: String,
    pub mutation_id: String,
}
#[derive(Serialize, Deserialize, Clone)]
#[serde(deny_unknown_fields)]
pub(crate) struct Register {
    version: u8,
    site: String,
    revision: u64,
    pub items: BTreeMap<String, Sheet>,
}
pub(crate) fn catalogue_id() -> String {
    crate::hash("glpi-pilot.field-catalogue.v1")[..32].to_owned()
}
impl Register {
    fn validate(&self) -> Result<()> {
        if self.version != 1 || self.items.len() > 5001 {
            return Err(INVALID);
        }
        for (key, sheet) in &self.items {
            if key != &sheet.id
                || !team::identifier(key)
                || !team::identifier(&sheet.mutation_id)
                || sheet.revision == 0
                || sheet.revision > self.revision
                || sheet.conflicts != 0
                || !sheet.pending
                || chrono::DateTime::parse_from_rfc3339(&sheet.updated_at).is_err()
                || chrono::DateTime::parse_from_rfc3339(&sheet.created_at).is_err()
                || sheet.payload["format"] != 1
            {
                return Err(INVALID);
            }
            match sheet.kind.as_str() {
                CATALOGUE
                    if catalogue_id() == *key
                        && sheet.payload["schema"] == "glpi-pilot.field-catalogue"
                        && sheet.payload["catalogue"].is_object() => {}
                PLAN if sheet.payload["schema"] == "glpi-pilot.field-preparation"
                    && sheet.payload["plan"]["id"] == key.as_str() => {}
                _ => return Err(INVALID),
            }
        }
        Ok(())
    }
    pub(crate) fn number(&self) -> u64 {
        self.revision
    }
    pub(crate) fn put(
        &mut self,
        expected: u64,
        kind: &str,
        payload: Value,
        author: &str,
    ) -> Result<&Sheet> {
        let id = match kind {
            CATALOGUE => catalogue_id(),
            PLAN => payload["plan"]["id"]
                .as_str()
                .filter(|id| team::identifier(id))
                .ok_or(INVALID)?
                .to_string(),
            _ => return Err(INVALID),
        };
        let old = self.items.get(&id);
        if expected != old.map_or(0, |x| x.revision) {
            return Err(STALE);
        }
        if old.is_some_and(|x| x.kind != kind || x.conflicts != 0) {
            return Err(STALE);
        }
        if old.is_none()
            && kind == PLAN
            && self.items.values().filter(|x| x.kind == PLAN).count() >= 5000
        {
            return Err("Le maximum de 5 000 préparations enregistrées est atteint.");
        }
        if author.encode_utf16().count() > 120 || author.contains('\0') {
            return Err(INVALID);
        }
        if old.is_none_or(|x| x.payload != payload || x.author != author) {
            let created_at = old.map_or_else(team::stamp, |x| x.created_at.clone());
            let next = Sheet {
                id: id.clone(),
                kind: kind.into(),
                payload,
                created_at,
                updated_at: team::stamp(),
                author: author.into(),
                revision: expected.checked_add(1).ok_or(INVALID)?,
                pending: true,
                conflicts: 0,
                mutation_id: team::guid()?,
            };
            self.revision = self.revision.checked_add(1).ok_or(INVALID)?;
            self.items.insert(id.clone(), next);
        }
        self.items.get(&id).ok_or(INVALID)
    }
}
impl Store {
    pub(crate) fn preparations(&self, role: Role) -> Result<Register> {
        require(role, false)?;
        if self.calendar_cache().1 != "local" || !self.data.cache.identity.is_empty() {
            return Err(SHARED);
        }
        let path = self.root.join(FILE);
        let book = if path.try_exists().map_err(|_| IO)? {
            decode::<Register>(&path)?
        } else {
            Register {
                version: 1,
                site: self.data.site.clone(),
                revision: 0,
                items: BTreeMap::new(),
            }
        };
        if book.site != self.data.site {
            return Err(INVALID);
        }
        book.validate()?;
        Ok(book)
    }
    /// local.lock is held from opening the store until the atomic rename.
    pub(crate) fn save_preparations(
        &self,
        role: Role,
        before: u64,
        next: &Register,
        valid: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        require(role, false)?;
        if next.site != self.data.site
            || next.revision != before.checked_add(1).ok_or(INVALID)?
            || self.preparations(role)?.revision != before
        {
            return Err(STALE);
        }
        next.validate()?;
        let data = sealed(next)?;
        if data.len() > 16 * 1024 * 1024 {
            return Err(INVALID);
        }
        team::write_checked(&self.root.join(FILE), &data, before != 0, valid)
    }
}
