//! Separate per-installation personal records from team exports and snapshots.
//! The caller holds the installation lock in Store and supplies a final guard.
use super::{INVALID, IO, Result, Role, Store, decode, require, sealed, team};
use serde::{Deserialize, Serialize};
use serde_json::Value;
mod offline;
use std::collections::BTreeMap;

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Personal {
    site: String,
    generation: u64,
    pub(crate) document: Value,
    // Keep adapter configuration outside the UI document and all team exports.
    #[serde(default, skip_serializing_if = "Value::is_null")]
    pub(crate) registry: Value,
    #[serde(default)]
    copies: BTreeMap<String, offline::Link>,
}
impl Personal {
    pub(crate) fn scope(&self) -> &str {
        &self.site
    }
}
impl Store {
    pub(crate) fn private_records(&self, role: Role, fresh: fn() -> Value) -> Result<Personal> {
        require(role, false)?;
        let path = self.root.join("personal.v1");
        if !path.try_exists().map_err(|_| IO)? {
            return Ok(Personal {
                site: self.data.site.clone(),
                generation: 0,
                document: fresh(),
                registry: Value::Null,
                copies: BTreeMap::new(),
            });
        }
        let current: Personal = decode(&path)?;
        if current.site != self.data.site || current.generation == 0 {
            return Err(INVALID);
        }
        Ok(current)
    }
    pub(crate) fn save_private_records(
        &self,
        role: Role,
        before: &Personal,
        document: Value,
        guard: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        self.save_personal_with_copy(role, before, document, None, guard)
    }
    pub(crate) fn save_personal_with_copy(
        &self,
        role: Role,
        before: &Personal,
        document: Value,
        copy: Option<(&str, &Value)>,
        guard: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        self.commit_private(role, before, document, copy, None, guard)
    }
    pub(crate) fn commit_private(
        &self,
        role: Role,
        before: &Personal,
        document: Value,
        copy: Option<(&str, &Value)>,
        registry: Option<Value>,
        guard: impl FnOnce() -> Result<()>,
    ) -> Result<()> {
        require(role, false)?;
        let path = self.root.join("personal.v1");
        let exists = path.try_exists().map_err(|_| IO)?;
        if before.site != self.data.site
            || exists != (before.generation != 0)
            || (exists && decode::<Personal>(&path)? != *before)
        {
            return Err(crate::analytics::STALE);
        }
        if serde_json::to_vec_pretty(&document)
            .map_err(|_| INVALID)?
            .len()
            > 12 * 1024 * 1024
        {
            return Err("Le fichier personnel dépasse la limite de taille autorisée.");
        }
        let mut next = Personal {
            copies: before.copies.clone(),
            registry: registry.unwrap_or_else(|| before.registry.clone()),
            site: self.data.site.clone(),
            generation: before.generation.checked_add(1).ok_or(INVALID)?,
            document,
        };
        let prepared = offline::prepare(&mut next, copy)?;
        let payload = sealed(&next)?;
        if payload.len() > 16 * 1024 * 1024 {
            return Err(INVALID);
        }
        let staged = prepared
            .map(|(id, bytes)| {
                let target = self.root.join(id);
                team::write(&target, &bytes, false)?;
                Ok::<_, &'static str>(target)
            })
            .transpose()?;
        if let Err(e) = team::write_checked(&path, &payload, exists, guard) {
            if let Some(target) = staged {
                let _ = std::fs::remove_file(target);
            }
            return Err(e);
        }
        offline::retire(self, before, &next);
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    use std::fs;
    fn empty() -> Value {
        json!({"tickets":[]})
    }
    #[test]
    fn registry_is_private_encrypted_and_saved_with_the_expected_workplace_only() {
        let base = std::env::temp_dir().join(format!("glpi-registry-{}", team::guid().unwrap()));
        fs::create_dir(&base).unwrap();
        let open = |site| Store::open(&base, site, Role::Tech).unwrap();
        let site = "https://first.example/";
        let data = json!({"adapters":[{"name":"synthetic form setting"}],"receipts":[]});
        {
            let store = open(site);
            let before = store.private_records(Role::Tech, empty).unwrap();
            assert!(before.registry.is_null());
            assert!(
                store
                    .commit_private(
                        Role::User,
                        &before,
                        empty(),
                        None,
                        Some(data.clone()),
                        || Ok(())
                    )
                    .is_err()
            );
            assert_eq!(
                store.commit_private(
                    Role::Tech,
                    &before,
                    empty(),
                    None,
                    Some(data.clone()),
                    || Err("revoked")
                ),
                Err("revoked")
            );
            assert!(!store.root.join("personal.v1").exists());
            store
                .commit_private(
                    Role::Tech,
                    &before,
                    empty(),
                    None,
                    Some(data.clone()),
                    || Ok(()),
                )
                .unwrap();
            let raw = fs::read(store.root.join("personal.v1")).unwrap();
            assert!(!String::from_utf8_lossy(&raw).contains("synthetic form"));
            assert_eq!(
                store.commit_private(Role::Tech, &before, empty(), None, None, || Ok(())),
                Err(crate::analytics::STALE)
            );
        }
        {
            let store = open(site);
            let reloaded = store.private_records(Role::Admin, empty).unwrap();
            assert_eq!(reloaded.registry, data);
            assert_eq!(reloaded.document, empty());
            store
                .save_private_records(Role::Tech, &reloaded, empty(), || Ok(()))
                .unwrap();
            assert_eq!(
                store.private_records(Role::Tech, empty).unwrap().registry,
                data
            );
        }
        assert!(
            open("https://other.example/")
                .private_records(Role::Tech, empty)
                .unwrap()
                .registry
                .is_null()
        );
        fs::remove_dir_all(&base).unwrap()
    }
}
