//! Verified GLPI tables only. A basket follows a ticket across observations of
//! one installation. A schema belongs to the exact observed scope. Both stores
//! are private to the Windows profile. They never hold ticket text.
use super::*;
use crate::{hash, workspace};
use std::collections::{BTreeSet, HashMap};
use std::path::{Path, PathBuf};
const INVALID: &str = "Les préférences du relevé ne sont plus lisibles.";
const LIMIT: &str = "Le panier accepte 10 000 objets. Retirez des éléments avant d’en ajouter.";
const MAX: usize = 4 * 1024 * 1024;

pub(in crate::ui::original) fn key_prefix(home: &str) -> String {
    format!("{}:ticket:", &hash(home.trim_end_matches('/'))[..24])
}
pub(in crate::ui::original) fn key(
    prefix: &str,
    row: &[String],
    column: Option<usize>,
) -> Option<String> {
    let id = row.get(column?)?.replace([' ', '\u{a0}', '\u{202f}'], "");
    let digits = id.trim();
    if digits.len() > 20 || !digits.bytes().all(|c| c.is_ascii_digit()) {
        return None;
    }
    let id = digits.trim_start_matches('0');
    (!id.is_empty()).then(|| format!("{prefix}{id}"))
}

fn similarity(a: &str, b: &str) -> f64 {
    if a == b {
        return 1.0;
    }
    if a.is_empty() || b.is_empty() {
        return 0.0;
    }
    let left: BTreeSet<_> = a.split_whitespace().collect();
    let right: BTreeSet<_> = b.split_whitespace().collect();
    let tokens = left.intersection(&right).count() as f64 / left.len().max(right.len()) as f64;
    if a.contains(b) || b.contains(a) {
        let (x, y) = (a.encode_utf16().count(), b.encode_utf16().count());
        tokens.max(x.min(y) as f64 / x.max(y) as f64)
    } else {
        tokens
    }
}
fn compare(previous: &[String], current: &[String]) -> Value {
    let (added, removed, reordered) = crate::harvest::records::changes(previous, current);
    let mut renames = vec![];
    let normalized: Vec<_> = added.iter().map(|s| mapping::norm(s)).collect();
    for from in &removed {
        let old = mapping::norm(from);
        for (to, new) in added.iter().zip(&normalized) {
            let score = similarity(&old, new);
            if score >= 0.55 {
                let value = if score == 1.0 { json!(1) } else { json!(score) };
                renames.push((
                    score,
                    json!({"previous":from,"current":to,"similarity":value}),
                ));
            }
        }
    }
    renames.sort_by(|a, b| b.0.total_cmp(&a.0));
    let proposals: Vec<_> = renames.into_iter().map(|(_, v)| v).collect();
    json!({"added":added,"removed":removed,"proposedRenames":proposals,"reordered":reordered,
        "changed":!added.is_empty()||!removed.is_empty()||reordered})
}
pub(super) struct Store<F> {
    dir: PathBuf,
    role: &'static str,
    valid: F,
}
impl<F: Fn() -> bool> Store<F> {
    pub(super) fn new(base: &Path, role: Role, valid: F) -> Local<Self> {
        let role = match role {
            Role::User => return Err(PROFILE),
            Role::Tech => "technician",
            Role::Admin => "admin",
        };
        if !valid() {
            return Err(PROFILE);
        }
        let dir = base.join("history-grid").join(role);
        team::make_local(&dir)?;
        team::directory(&dir)?;
        Ok(Self { dir, role, valid })
    }
    fn check(&self) -> Local<()> {
        if (self.valid)() { Ok(()) } else { Err(PROFILE) }
    }
    // Read, validate and write in the same exclusive section. The scope inside
    // the sealed payload prevents swapping files across profiles or sources.
    pub(super) fn change<T: serde::Serialize + serde::de::DeserializeOwned, R>(
        &self,
        name: &str,
        mutate: impl FnOnce(Option<T>) -> Local<(R, Option<T>)>,
    ) -> Local<R> {
        self.check()?;
        let _lock = team::exclusive(&self.dir.join("history.lock"))?;
        let path = self.dir.join(format!("{name}.bin"));
        let exists = path.try_exists().map_err(|_| team::IO)?;
        let data = if exists {
            let (role, stored, value): (String, String, T) =
                workspace::unseal(&team::read(&path, MAX)?)?;
            if self.role != role || name != stored {
                return Err(INVALID);
            }
            Some(value)
        } else {
            None
        };
        let (result, next) = mutate(data)?;
        self.check()?;
        if let Some(next) = next {
            let sealed = workspace::sealed(&(self.role, name, next))?;
            if sealed.len() > MAX {
                return Err(INVALID);
            }
            team::write_checked(&path, &sealed, exists, || self.check())?;
        }
        Ok(result)
    }
    fn schema(&self, source: &LocalFileState, a: &Value, rev: u64) -> Local<Value> {
        let accept = a["accept"] == true;
        if accept && a["revision"] != rev {
            return Err(grid::REVISION);
        }
        let scope = source.fingerprint.as_deref().ok_or(INVALID)?;
        let home = source.browser.as_deref().ok_or(INVALID)?;
        let name = hash(format!("ticket-history-index|{home}|{scope}"));
        let current = &source.table.headers;
        self.change(&name, |prev: Option<Vec<String>>| {
            let next = accept || prev.is_none();
            let previous = if next {
                current
            } else {
                prev.as_ref().ok_or(INVALID)?
            };
            if previous.len() > 256 || previous.iter().any(|h| h.encode_utf16().count() > 500) {
                return Err(INVALID);
            }
            Ok((
                json!({"available":true,"change":compare(previous,current),"revision":rev}),
                next.then(|| current.clone()),
            ))
        })
    }
    fn basket(&self, source: &mut LocalFileState, a: &Value, rev: u64) -> Local<Value> {
        let prefix = key_prefix(source.browser.as_deref().ok_or(INVALID)?);
        let id = source
            .mapping
            .indices(&source.table.headers)
            .get("id")
            .copied();
        let data = source.table.rows();
        let resolve = |i: usize| key(&prefix, data.get(i)?, id);
        let rows = a.get("rows");
        if rows.is_some() && a["revision"] != rev {
            return Err(grid::REVISION);
        }
        let clear = a["clear"] == true;
        let (count, selected) = self.change("basket", |saved: Option<BTreeSet<String>>| {
            let mut keys = saved.unwrap_or_default();
            if keys.len() > 10_000 || keys.iter().any(|k| k.len() > 1000) {
                return Err(INVALID);
            }
            if let Some(values) = rows {
                for n in values.as_array().ok_or(INVALID)? {
                    let n = n
                        .as_i64()
                        .and_then(|i| i32::try_from(i).ok())
                        .ok_or(INVALID)?;
                    if let Ok(i) = usize::try_from(n)
                        && let Some(key) = resolve(i)
                    {
                        keys.insert(key);
                        if keys.len() > 10_000 {
                            return Err(LIMIT);
                        }
                    }
                }
            }
            if clear {
                keys.clear();
            }
            let mut matches: HashMap<String, Option<usize>> = HashMap::new();
            if !keys.is_empty() {
                for i in 0..data.len() {
                    if let Some(key) = resolve(i)
                        && keys.contains(&key)
                    {
                        matches
                            .entry(key)
                            .and_modify(|v| *v = None)
                            .or_insert(Some(i));
                    }
                }
            }
            let mut selected: Vec<_> = matches.into_values().flatten().collect();
            selected.sort_unstable();
            Ok((
                (keys.len(), selected),
                (clear || rows.is_some()).then_some(keys),
            ))
        })?;
        source.table.clear();
        source.table.add(&selected)?;
        Ok(json!({"count":count,"rows":selected}))
    }
}

impl LocalFileState {
    pub(super) fn history_command(
        &mut self,
        root: &Path,
        role: Role,
        valid: impl Fn() -> bool,
        op: &str,
        a: &Value,
        revision: u64,
    ) -> Local<Option<Value>> {
        if self.browser.is_none() {
            return Ok(None);
        }
        let store = Store::new(root, role, valid)?;
        match op {
            "records.schema" => store.schema(self, a, revision).map(Some),
            "records.basket" => store.basket(self, a, revision).map(Some),
            "records.list" if a["basketOnly"] == true => {
                store.basket(self, &json!({}), revision)?;
                Ok(None)
            }
            _ => Ok(None),
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn dir() -> PathBuf {
        std::env::temp_dir().join(format!("glpi-history-{}", team::guid().unwrap()))
    }
    #[test]
    fn history_640_basket_schema_identity_types_and_reordered_numbers() {
        let base = dir();
        let data: Value =
            serde_json::from_str(include_str!("../../../../../parity/history-session.json"))
                .unwrap();
        for change in data["changes"].as_array().unwrap() {
            let v =
                |name: &str| serde_json::from_value::<Vec<String>>(change[name].clone()).unwrap();
            assert_eq!(compare(&v("before"), &v("after")), change["change"]);
        }
        let mut calls = 0;
        for case in data["cases"].as_array().unwrap() {
            let home = case["deployment"].as_str().unwrap();
            let rev = case["revision"].as_u64().unwrap();
            let table = List::from_snapshot(
                serde_json::from_value(case["cols"].clone()).unwrap(),
                serde_json::from_value(case["input"].clone()).unwrap(),
            )
            .unwrap();
            let mut state = State::default();
            state.install_history(home, table, case["scope"].as_str().unwrap().into());
            let session = state.describe(home::session(rev));
            for call in case["calls"].as_array().unwrap() {
                let op = format!("records.{}", call["op"].as_str().unwrap());
                let a = &call["args"];
                let response=state.file.as_mut().unwrap().history_command(&base,Role::Tech,||true,&op,a,rev).and_then(|v|{
                    if let Some(value)=v{return Ok(value)}
                    let page=state.grid(&op,a,&session,rev)?;
                    let fields=|k:&str|page["rows"].as_array().unwrap().iter().map(|r|r[k].clone()).collect::<Vec<_>>();
                    Ok(json!({"types":page["columnTypes"],"found":page["numberRows"],"keys":fields("key"),"indices":fields("index")}))
                });
                let expected = if call["error"] == "" {
                    Ok(call["result"].clone())
                } else {
                    Err(call["error"].as_str().unwrap())
                };
                assert_eq!(response, expected, "step {calls}: {op}");
                calls += 1;
            }
        }
        assert_eq!(calls, 36);
        std::fs::remove_dir_all(&base).unwrap();
    }
    #[test]
    fn keys_are_private_and_do_not_select_ambiguous_objects() {
        let root = dir();
        let table = List::csv("ID;Titre\n42;secret fictif\n00042;reprise\n92;unique\n").unwrap();
        let mut state = State::default();
        state.install_history("https://session-glpi.test/glpi/", table, "scope".into());
        let file = state.file.as_mut().unwrap();
        let store = Store::new(&root, Role::Tech, || true).unwrap();
        let a = json!({"revision":3,"rows":[0,1,2]});
        assert_eq!(store.basket(file, &a, 3), Ok(json!({"count":2,"rows":[2]})));
        assert!(Store::new(&root, Role::User, || true).is_err());
        let admin = Store::new(&root, Role::Admin, || true).unwrap();
        assert_eq!(
            admin.basket(file, &json!({}), 3),
            Ok(json!({"count":0,"rows":[]}))
        );
        let n = std::cell::Cell::new(0);
        let revoked = Store::new(&root, Role::Tech, || {
            n.set(n.get() + 1);
            n.get() < 4
        })
        .unwrap();
        assert!(revoked.basket(file, &json!({"clear":true}), 3).is_err());
        assert_eq!(
            store.basket(file, &json!({}), 3),
            Ok(json!({"count":2,"rows":[2]}))
        );
        assert!(file.retain(&root, Role::Tech, || true).is_err());
        assert!(!state.close_file(false));
        let suspended = state.suspend();
        assert!(!suspended.live() && !state.live());
        std::fs::remove_dir_all(root).unwrap();
    }
}
