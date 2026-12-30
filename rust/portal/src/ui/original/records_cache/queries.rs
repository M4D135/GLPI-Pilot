//! Per-role library, with the current preview bound to a single source.
//! A test file gets its own, in-memory copy, including the default templates.
use super::*;
use demo::correspondance::State as Mapping;
use demo::requetes::State as Queries;

impl Host {
    pub(in crate::ui::original) fn source_query(&mut self, op: &str, args: &Value) -> Local<Value> {
        let session = self.current();
        let role = self.profile.active();
        if role == Role::User {
            return Err(PROFILE);
        }
        let rev = self.revision;
        let next = demo::requetes::revision(op, rev)?;
        let write = next != rev;
        let file = self.records_cache.file.as_mut();
        let test = file.as_ref().is_some_and(|f| f.test_mode);
        let mut idle = None;
        let fallback = Mapping::default();
        let (table, mapping, state) = match file {
            Some(f) => (Some(&f.table), &f.mapping, &mut f.queries),
            None => (None, &fallback, &mut idle),
        };
        let state = state.get_or_insert_with(Queries::original);
        let result = if test {
            state.with_source(table, mapping, &session, op, args, rev)?
        } else {
            let profile = self.profile;
            let epoch = policy::generation();
            let store = history::Store::new(&work::local(self.check)?, role, || {
                !policy::blocked() && policy::profile() == profile && policy::generation() == epoch
            })?;
            let execute = |previous: Option<Vec<Value>>| {
                state.refresh(previous)?;
                let answer = state.with_source(table, mapping, &session, op, args, rev)?;
                Ok((answer, write.then(|| state.library().to_vec())))
            };
            let result = store.change("queries-v1", execute);
            if result.is_err() && write {
                // Never let an uncommitted library survive a failed disk write.
                *state = Queries::original();
            }
            result?
        };
        self.revision = next;
        Ok(result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn encrypted_config_is_role_private_and_a_revoked_save_preserves_the_previous_library() {
        let base = std::env::temp_dir().join(format!("glpi-queries-{}", team::guid().unwrap()));
        let _cleanup = Cleanup(base.clone());
        assert!(history::Store::new(&base, Role::User, || true).is_err());
        let open = |role| history::Store::new(&base, role, || true).unwrap();
        let technician = open(Role::Tech);
        let mut library = Queries::original();
        let mut q = library.library()[0].clone();
        let private = "HP-fictif-2026-bibliotheque-Privee";
        q["name"] = json!(private);
        let key = "queries-v1";
        let input = json!({"query":q});
        let empty = json!({});
        library
            .with_source(None, &Default::default(), &empty, "queries.save", &input, 0)
            .unwrap();
        let saved = library.library().to_vec();
        technician
            .change(key, |v: Option<Vec<Value>>| {
                assert!(v.is_none());
                Ok(((), Some(saved.clone())))
            })
            .unwrap();
        let path = base.join("history-grid/technician/queries-v1.bin");
        let bytes = std::fs::read(&path).unwrap();
        assert!(
            !bytes
                .windows(private.len())
                .any(|p| p == private.as_bytes())
        );
        let read = |role| {
            open(role)
                .change(key, |v: Option<Vec<Value>>| Ok((v, None)))
                .unwrap()
        };
        assert_eq!(read(Role::Admin), None);
        let mut other = Queries::original();
        other.refresh(read(Role::Tech)).unwrap();
        assert_eq!(other.library(), saved);
        let allowed = std::cell::Cell::new(true);
        let revoked = history::Store::new(&base, Role::Tech, || allowed.get()).unwrap();
        let denied = revoked.change(key, |_: Option<Vec<Value>>| {
            allowed.set(false);
            Ok(((), Some(Vec::new())))
        });
        assert!(denied.is_err());
        assert_eq!(std::fs::read(&path).unwrap(), bytes);
        assert_eq!(read(Role::Tech).unwrap(), saved);
    }
    struct Cleanup(std::path::PathBuf);
    impl Drop for Cleanup {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }
}
