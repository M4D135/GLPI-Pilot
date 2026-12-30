//! Persistent presentation settings only for actual lists. No ticket row is
//! written here. The selected profile is checked again just before replacement.
use super::{BAD, INVALID, Local, State, Value, grid, json, team};
use crate::{ui::lists::persistent_columns, workspace};
use glpi_pilot::{copies::lists::List, permissions::Role};
use std::path::{Path, PathBuf};
const LIMIT: usize = 2 * 1024 * 1024;
const TOO_LARGE: &str = "Les vues dépassent 2 Mio.";
const CANCEL: &str = "Changement annulé.";

pub(in crate::ui::original) struct Store<F> {
    dir: PathBuf,
    role: Role,
    valid: F,
}
impl<F: Fn() -> bool> Store<F> {
    pub(in crate::ui::original) fn new(base: &Path, role: Role, valid: F) -> Local<Self> {
        let directory = match role {
            Role::User => return Err(CANCEL),
            Role::Admin => "admin",
            Role::Tech => "technician",
        };
        if !valid() {
            return Err(CANCEL);
        }
        Ok(Self {
            dir: base.join("table-views").join(directory),
            role,
            valid,
        })
    }
    fn check(&self) -> Local<()> {
        if (self.valid)() { Ok(()) } else { Err(CANCEL) }
    }
    // A held exclusive handle spans read, validation and commit. Mutate a detached
    // copy so a denied write never leaks into the visible catalogue.
    pub(in crate::ui::original) fn named(
        &self,
        op: &str,
        request: &Value,
        headers: &[String],
        rev: u64,
    ) -> Local<Value> {
        self.check()?;
        let path = self.dir.join("views-v1.bin");
        team::make_local(&self.dir)?;
        team::directory(&self.dir)?;
        let _lock = team::exclusive(&self.dir.join("views.lock"))?;
        let mut state = State::default();
        let existed = path.try_exists().map_err(|_| team::IO)?;
        if existed {
            let payload = team::read(&path, LIMIT + 4096)?;
            let (role, stored): (String, Vec<Value>) = workspace::unseal(&payload)?;
            if self.scope() != role {
                return Err(INVALID);
            }
            if stored.len() > 64 {
                return Err("Le fichier des vues contient trop d’éléments.");
            }
            for item in &stored {
                let count = item["columnsCount"]
                    .as_u64()
                    .filter(|n| (1..=16384).contains(n))
                    .ok_or(INVALID)?;
                let key = item["headerFingerprint"]
                    .as_str()
                    .filter(|s| s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit()))
                    .ok_or(INVALID)?;
                if item.get("id").is_none() || super::validated(item, key, count as usize)? != *item
                {
                    return Err(INVALID);
                }
            }
            state.named = stored;
            state.named.sort_by(super::by_name);
        }
        let result = state.for_headers(headers, op, request, rev)?;
        self.check()?;
        if op != "records.views" {
            let bytes = workspace::sealed(&(self.scope(), &state.named))?;
            if bytes.len() > LIMIT + 4096 {
                return Err(TOO_LARGE);
            }
            team::write_checked(&path, &bytes, existed, || self.check())?;
        }
        Ok(result)
    }
    fn scope(&self) -> &'static str {
        if self.role == Role::Admin {
            "admin"
        } else {
            "technician"
        }
    }
    pub(in crate::ui::original) fn load_columns(
        &self,
        table: &List,
        state: &mut State,
    ) -> Local<()> {
        self.check()?;
        let columns =
            persistent_columns(&self.dir, self.role, &table.headers, None, &[], &self.valid)?;
        self.check()?;
        state.set_columns(&table.headers, columns);
        Ok(())
    }
    pub(in crate::ui::original) fn columns(
        &self,
        table: &mut List,
        state: &mut State,
        a: &Value,
        session: &Value,
        rev: u64,
    ) -> Local<Value> {
        self.check()?;
        if !a.is_object() {
            return Err(BAD);
        }
        let input = a.get("columns");
        if input.is_some() && a["revision"] != rev {
            return Err(grid::REVISION);
        }
        let mut result = grid::call(table, session, "records.columns", &json!({}))?;
        let previous = if state.has_columns(&table.headers) {
            state.columns.as_slice()
        } else {
            &[]
        };
        let columns = persistent_columns(
            &self.dir,
            self.role,
            &table.headers,
            input,
            previous,
            &self.valid,
        )?;
        self.check()?;
        result["columns"] = json!(columns);
        state.set_columns(&table.headers, columns);
        Ok(result)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn dir() -> PathBuf {
        std::env::temp_dir().join(format!("glpi-views-{}", team::guid().unwrap()))
    }
    fn widths(v: &mut Value) {
        match v {
            Value::Array(values) => values.iter_mut().for_each(widths),
            Value::Object(o) => {
                if let Some(w) = o.get_mut("width") {
                    *w = json!(w.as_f64().unwrap());
                }
                o.values_mut().for_each(widths);
            }
            _ => (),
        }
    }
    #[test]
    fn original_640_session_reopens_named_views_and_column_layouts() {
        let dir = dir();
        let data: Value =
            serde_json::from_str(include_str!("../../../../../../parity/views-session.json"))
                .unwrap();
        let mut table = List::from_snapshot(
            serde_json::from_value(data["headers"].clone()).unwrap(),
            vec![],
        )
        .unwrap();
        let rev = data["revision"].as_u64().unwrap();
        let session = json!({"loaded":true,"fileSource":true,"revision":rev});
        let rows = data["rows"].as_array().unwrap();
        assert_eq!(rows.len(), 33);
        for case in rows {
            let store = Store::new(&dir, Role::Tech, || true).unwrap();
            let op = format!("records.{}", case["op"].as_str().unwrap());
            let request = &case["request"];
            let result = if op == "records.columns" {
                store.columns(&mut table, &mut State::default(), request, &session, rev)
            } else {
                store.named(&op, request, &table.headers, rev)
            };
            if case["error"] == "" {
                let mut expected = case["result"].clone();
                widths(&mut expected);
                assert_eq!(result, Ok(expected), "{case}");
            } else {
                assert_eq!(
                    result.unwrap_err(),
                    case["error"].as_str().unwrap(),
                    "{case}"
                );
            }
        }
        std::fs::remove_dir_all(dir).unwrap();
    }
    #[test]
    fn revoked_presentation_writes_leave_no_changes_or_cross_profile_rows() {
        let dir = dir();
        assert!(Store::new(&dir, Role::User, || true).is_err());
        let access = std::cell::Cell::new(0);
        let deny = Store::new(&dir, Role::Tech, || {
            access.set(access.get() + 1);
            access.get() < 4
        })
        .unwrap();
        let headers = vec!["Titre".to_string(), "ID".to_string()];
        let query = json!({"name":"Écran privé","search":"mot confidentiel","revision":2});
        assert_eq!(
            deny.named("records.saveView", &query, &headers, 2),
            Err(CANCEL)
        );
        let store = Store::new(&dir, Role::Tech, || true).unwrap();
        let list = |h: &[String]| store.named("records.views", &json!({}), h, 2).unwrap();
        assert_eq!(list(&headers), json!([]));
        let view = store
            .named("records.saveView", &query, &headers, 2)
            .unwrap();
        let path = store.dir.join("views-v1.bin");
        let bytes = team::read(&path, LIMIT).unwrap();
        assert!(!String::from_utf8_lossy(&bytes).contains("mot confidentiel"));
        let admin = Store::new(&dir, Role::Admin, || true).unwrap();
        assert_eq!(
            admin
                .named("records.views", &json!({}), &headers, 2)
                .unwrap(),
            json!([])
        );
        assert_eq!(list(&["ID".into(), "Titre".into()]), json!([]));
        assert_eq!(list(&headers), json!([view]));
        let mut table = List::from_snapshot(headers.clone(), vec![]).unwrap();
        let session = json!({"loaded":true,"fileSource":true,"revision":2});
        let mut current = State::default();
        store.load_columns(&table, &mut current).unwrap();
        let update = json!({"columns":[{"sourceIndex":1,"width":470}],"revision":2});
        store
            .columns(&mut table, &mut State::default(), &update, &session, 2)
            .unwrap();
        assert!(
            store
                .columns(&mut table, &mut current, &update, &session, 2)
                .is_err()
        );
        let fresh = store
            .columns(
                &mut table,
                &mut current,
                &json!({"revision":1}),
                &session,
                2,
            )
            .unwrap();
        assert_eq!(fresh["columns"][1]["width"], 470.0);
        table.headers.reverse();
        assert!(!current.has_columns(&table.headers));
        assert_eq!(
            store
                .columns(&mut table, &mut current, &json!({}), &session, 2)
                .unwrap()["columns"][1]["width"],
            165.0
        );
        std::fs::write(&path, b"broken").unwrap();
        assert!(
            store
                .named("records.removeView", &json!({"id":view["id"]}), &headers, 2)
                .is_err()
        );
        assert_eq!(team::read(&path, LIMIT).unwrap(), b"broken");
        std::fs::remove_dir_all(dir).unwrap();
    }
}
