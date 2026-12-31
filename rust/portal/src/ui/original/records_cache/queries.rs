//! Per-role library, with the current preview bound to a single source.
//! A test file gets its own, in-memory copy, including the default templates.
use super::*;
use demo::correspondance::State as Mapping;
use demo::requetes::State as Queries;
#[cfg(test)]
mod edits;

fn apply<T>(
    state: &mut Queries,
    write: bool,
    call: impl FnOnce(&mut Queries) -> Local<T>,
) -> Local<(T, Option<Vec<Value>>)> {
    let before = write.then(|| state.library().to_vec());
    let answer = call(state)?;
    let changed = before.as_ref().is_some_and(|v| v != state.library());
    Ok((answer, changed.then(|| state.library().to_vec())))
}
fn persisted<T>(
    store: &history::Store<impl Fn() -> bool>,
    state: &mut Queries,
    write: bool,
    call: impl FnOnce(&mut Queries) -> Local<T>,
) -> Local<(T, bool)> {
    let mut changed = false;
    let result = store.change("queries-v1", |previous: Option<Vec<Value>>| {
        state.refresh(previous)?;
        let result = apply(state, write, call)?;
        changed = result.1.is_some();
        Ok(result)
    });
    if result.is_err() && changed {
        // Never keep a replacement or a comparison after a declined write.
        *state = Queries::original();
    }
    result.map(|value| (value, changed))
}

impl Host {
    pub(in crate::ui::original) fn query_message(&mut self, reason: &str) -> Option<String> {
        let cache = &mut self.records_cache;
        let slot = match cache.file.as_mut() {
            Some(file) => &mut file.queries,
            None => &mut cache.empty_queries,
        };
        slot.as_mut()?.message(reason)
    }
    fn with_query_library<T>(
        &mut self,
        op: &str,
        call: impl FnOnce(&mut Queries, Option<&List>, &Mapping) -> Local<T>,
    ) -> Local<T> {
        let role = self.profile.active();
        if role == Role::User {
            return Err(PROFILE);
        }
        let rev = self.revision;
        let next = demo::requetes::revision(op, rev)?;
        let write = next != rev;
        let fallback = Mapping::default();
        let cache = &mut self.records_cache;
        let (table, mapping, state, test) = match cache.file.as_mut() {
            Some(f) => (Some(&f.table), &f.mapping, &mut f.queries, f.test_mode),
            None => (None, &fallback, &mut cache.empty_queries, false),
        };
        let state = state.get_or_insert_with(Queries::original);
        let epoch = policy::generation();
        state.bind_profile(role, epoch);
        let run = |s: &mut Queries| call(s, table, mapping);
        let (result, changed) = if test {
            let (answer, pending) = apply(state, write, run)?;
            (answer, pending.is_some())
        } else {
            let profile = self.profile;
            let store = history::Store::new(&work::local(self.check)?, role, || {
                !policy::blocked() && policy::profile() == profile && policy::generation() == epoch
            })?;
            persisted(&store, state, write, run)?
        };
        if changed {
            self.revision = next;
        }
        Ok(result)
    }
    pub(in crate::ui::original) fn reload_dashboard_queries(&mut self) -> Local<()> {
        self.with_query_library("queries.list", |_, _, _| Ok(()))
    }
    pub(in crate::ui::original) fn source_query(&mut self, op: &str, args: &Value) -> Local<Value> {
        let mut session = self.current();
        // Host-only context. None of these keys comes from the WebView payload or
        // goes back to it. An imported worksheet cannot assert its own city evidence.
        if let Some(file) = &self.records_cache.file {
            session["queryTerrainWidth"] = json!(file.terrain_width);
            if op == "queries.preview" && args["compareSaved"] == true && !file.test_mode {
                let dashboard = &self.settings.value["dashboard"];
                session["queryDashboard"] = json!({"layout":dashboard["layout"],"personalLayout":dashboard["personalLayout"],"personalTechnician":dashboard["personalTechnician"]});
            }
        }
        let rev = self.revision;
        self.with_query_library(op, |state, table, mapping| {
            state.with_source(table, mapping, &session, op, args, rev)
        })
    }
    pub(in crate::ui::original) fn query_files(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        if self.profile.active() == Role::User || self.journal.active() {
            return Err(PROFILE);
        }
        let profile = self.profile;
        let epoch = policy::generation();
        let allowed =
            || !policy::blocked() && policy::profile() == profile && policy::generation() == epoch;
        if !allowed() {
            return Err(PROFILE);
        }
        match op {
            "queries.import.preview" => {
                let mut data = None;
                if a["builtIn"].as_str().unwrap_or("").is_empty() && !self.check {
                    let path = match files::dialog(win, None, "", "JSON\0*.json\0") {
                        Ok(p) => p,
                        Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                        Err(e) => return Err(e),
                    };
                    if !allowed() {
                        return Err(PROFILE);
                    }
                    let path = metrics::file_path(path.to_str().ok_or(team::IO)?, "json")?;
                    data = Some(team::read(path, 2 * 1024 * 1024 + 1)?);
                }
                self.with_query_library(op, |s, _, _| s.preview_pack(a, data.as_deref()))
            }
            "queries.import.commit" => self.with_query_library(op, |s, _, _| s.commit_pack(a)),
            "queries.export" => {
                let (bytes, count) = self.with_query_library(op, |s, _, _| s.export_pack(a))?;
                let cancel =
                    || json!({"cancelled":true,"preparedBytes":bytes.len(),"preparedRows":count});
                if self.check {
                    return Ok(cancel());
                }
                let path = match files::dialog(
                    win,
                    Some("json"),
                    "GLPI-requetes.json",
                    "JSON\0*.json\0",
                ) {
                    Ok(path) => path,
                    Err("Choix annulé.") => return Ok(cancel()),
                    Err(e) => return Err(e),
                };
                let name = path.to_str().ok_or(team::IO)?;
                let target = metrics::file_path(name, "json")?;
                if !web.confirming(id,||win.confirm(&format!("Créer un nouveau fichier en clair contenant {count} requêtes et leurs paramètres ?\n{name}"))){return Ok(cancel());}
                team::write_checked(target, &bytes, false, || {
                    if !allowed() || self.change || web.local_source().is_none() {
                        return Err(PROFILE);
                    }
                    Ok(())
                })?;
                Ok(json!({"path":name,"count":count}))
            }
            _ => Err(UNAVAILABLE),
        }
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
