//! Two DPAPI-protected generations of an imported list. The original interface and
//! the manual list tool use independent stores, including independent recovery slots.
//! The selector and both values commit together. No live browser state.
use super::{List, Local, Overrides, Path, Role, View, mapping, team};
use crate::{
    document::hash,
    workspace::{require, sealed, unseal},
};
use redb::{Database, ReadableDatabase, TableDefinition};
use serde::{Deserialize, Serialize};
use std::os::windows::fs::MetadataExt;
const TABLE: TableDefinition<&str, &[u8]> = TableDefinition::new("retained_file_v1");
const BAD: &str = "Copie hors connexion corrompue ou incompatible. Aucune liste chargée.";
const BUSY: &str = "Cache inaccessible ou utilisé par une autre fenêtre.";
const LOST: &str = "Profil ou liste modifié. Recommencez.";
const EMPTY: &str = "Aucune liste conservée.";
pub(super) const SIM: &str = "Quittez la simulation avant d’utiliser les copies hors connexion.";
const LARGE: &str = "La liste dépasse 16 Mio une fois protégée. La copie précédente est conservée.";
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Index {
    owner: String,
    current: String,
    backup: Option<String>,
    membership: Option<String>,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Data {
    version: u8,
    id: String,
    owner: String,
    saved: String,
    name: String,
    headers: Vec<String>,
    rows: Vec<Vec<String>>,
    map: Overrides,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    observation: Option<Observation>,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(in crate::ui) struct BrowserSource {
    // Only the canonical installation and bounded, non-navigable evidence.
    pub installation: String,
    pub expected: usize,
    pub method: String,
    pub run: Option<String>,
}
impl BrowserSource {
    pub(in crate::ui) fn address(&self) -> String {
        format!("{}/front/ticket.php", self.installation)
    }
    fn valid(&self, rows: usize) -> bool {
        !self.installation.is_empty()
            && self.installation.len() <= 2048
            && crate::site::Site::parse(&self.installation)
                .is_some_and(|s| s.home() == format!("{}/", self.installation))
            && self.expected >= rows
            && self.expected <= i32::MAX as usize
            && (self.expected == rows || self.method == "displayed-page")
            && match self.method.as_str() {
                "ticket-history-index" => self.run.is_none(),
                "displayed-page" | "displayed-list" | "native-csv" => {
                    self.run.as_ref().is_some_and(|r| team::identifier(r))
                }
                _ => false,
            }
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(in crate::ui) struct Observation {
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub browser: Option<BrowserSource>,
    pub extracted: String,
    pub scope: String,
    pub missing: usize,
    pub hidden: bool,
    pub interpretation: serde_json::Value,
}
pub(in crate::ui) struct Snapshot {
    pub name: String,
    pub saved: String,
    pub table: List,
    pub observation: Observation,
    pub recovered: bool,
}
fn digest(s: &str) -> bool {
    s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit())
}
impl Data {
    fn validate(&self) -> Local<()> {
        if self.version != 1
            || self.observation.as_ref().is_some_and(|o| {
                chrono::DateTime::parse_from_rfc3339(&o.extracted).is_err()
                    || match &o.browser {
                        Some(source) => {
                            !source.valid(self.rows.len())
                                || o.missing != 0
                                || o.hidden
                                || !digest(&o.scope)
                        }
                        None => !o.scope.strip_prefix("file:").is_some_and(digest),
                    }
                    || !o.interpretation.is_object()
                    || !self.map.is_empty()
            })
            || self.name.is_empty()
            || self.name.contains(['\\', '/'])
            || self.name.encode_utf16().count() > 500
            || self.headers.is_empty()
            || !team::identifier(&self.id)
            || self.rows.iter().any(|r| r.len() != self.headers.len())
            || chrono::DateTime::parse_from_rfc3339(&self.saved).is_err()
        {
            return Err(BAD);
        }
        mapping::validate(&self.headers, &self.map)
    }
    fn membership(&self) -> Option<String> {
        let col = mapping::resolve(&self.headers, &self.map)
            .into_iter()
            .find(|r| r.key == "id")?
            .index?;
        let mut ids = Vec::new();
        let mut seen = std::collections::BTreeSet::new();
        for row in &self.rows {
            let n = row[col].trim().parse::<u64>().ok()?;
            if n == 0 || !seen.insert(n) {
                return None;
            }
            ids.push(n);
        }
        if ids.is_empty() {
            return None;
        }
        if let Some(obs) = &self.observation {
            if let Some(b) = &obs.browser {
                return Some(hash(
                    serde_json::to_vec(&(
                        &self.owner,
                        &b.installation,
                        &b.method,
                        b.expected,
                        &obs.scope,
                        &self.headers,
                        &obs.interpretation,
                        ids,
                    ))
                    .ok()?,
                ));
            }
            return Some(hash(
                serde_json::to_vec(&(
                    &self.owner,
                    &obs.scope,
                    &self.name,
                    &self.headers,
                    &obs.interpretation,
                    ids,
                ))
                .ok()?,
            ));
        }
        Some(hash(
            serde_json::to_vec(&(&self.owner, &self.name, &self.headers, &self.map, ids)).ok()?,
        ))
    }
}
pub(super) struct Stored {
    data: Data,
    pub(super) recovered: bool,
}
impl Stored {
    pub(super) fn label(&self) -> String {
        let d = &self.data;
        format!(
            "Liste privée hors connexion • {} • {} ligne(s), {} colonne(s) • {}{}",
            d.name,
            d.rows.len(),
            d.headers.len(),
            d.saved,
            if self.recovered {
                " • secours vérifié"
            } else {
                ""
            }
        )
    }
    pub(super) fn open(self) -> Local<View> {
        let description = format!(
            "{}\r\nCopie de fichier. Couverture GLPI non vérifiée. Aucune fiche détaillée.",
            self.label()
        );
        let d = self.data;
        let table = List::from_snapshot(d.headers, d.rows)?;
        Ok(View {
            name: d.name,
            description,
            map: d.map,
            indices: (0..table.rows().len()).collect(),
            table,
            tasks: None,
            only: false,
            layout: vec![],
        })
    }
}
pub(in crate::ui) struct Cache {
    db: Database,
    owner: String,
}
impl Cache {
    pub(super) fn open(base: &Path, role: Role) -> Local<Self> {
        Self::open_at(base, role, false, true)?.ok_or(BUSY)
    }
    pub(in crate::ui) fn automatic(base: &Path, role: Role, create: bool) -> Local<Option<Self>> {
        Self::open_at(base, role, true, create)
    }
    fn open_at(base: &Path, role: Role, automatic: bool, create: bool) -> Local<Option<Self>> {
        require(role, false)?;
        let owner = match role {
            Role::Tech => "technician",
            Role::Admin => "admin",
            Role::User => return Err(LOST),
        };
        let dir = base.join(if automatic {
            "last-source"
        } else {
            "retained-files"
        });
        let path = dir.join(format!("{owner}.redb"));
        if create {
            team::make_local(&dir)?;
        } else if !path.try_exists().map_err(|_| BUSY)? {
            return Ok(None);
        }
        team::directory(&dir)?;
        match path.symlink_metadata() {
            Ok(m) if m.is_file() && m.file_attributes() & 0x400 == 0 => (),
            Err(e) if create && e.kind() == std::io::ErrorKind::NotFound => (),
            _ => return Err(BUSY),
        }
        let db = if create {
            Database::create(path)
        } else {
            Database::open(path)
        }
        .map_err(|_| BUSY)?;
        if create {
            let tx = db.begin_write().map_err(|_| BUSY)?;
            tx.open_table(TABLE).map_err(|_| BUSY)?;
            tx.commit().map_err(|_| BUSY)?;
        }
        Ok(Some(Self {
            db,
            owner: if automatic {
                format!("last-source:{owner}")
            } else {
                owner.into()
            },
        }))
    }
    fn bytes(&self, key: &str) -> Local<Option<Vec<u8>>> {
        let tx = self.db.begin_read().map_err(|_| BUSY)?;
        let table = tx.open_table(TABLE).map_err(|_| BUSY)?;
        Ok(table
            .get(key)
            .map_err(|_| BUSY)?
            .map(|v| v.value().to_vec()))
    }
    fn read(&self) -> Local<Option<Stored>> {
        let Some(bytes) = self.bytes("index")? else {
            return Ok(None);
        };
        let idx: Index = unseal(&bytes).map_err(|_| BAD)?;
        if idx.owner != self.owner || !team::identifier(&idx.current) {
            return Err(BAD);
        }
        for (key, id) in [("current", Some(idx.current)), ("backup", idx.backup)] {
            let Some(id) = id else { continue };
            if key == "backup" && idx.membership.is_none() {
                continue;
            }
            if let Some(raw) = self.bytes(key)?
                && let Ok(data) = unseal::<Data>(&raw)
                && data.id == id
                && data.owner == self.owner
                && data.validate().is_ok()
                && data.membership() == idx.membership
            {
                return Ok(Some(Stored {
                    data,
                    recovered: key == "backup",
                }));
            }
        }
        Err(BAD)
    }
    pub(super) fn load(&self) -> Local<Stored> {
        self.read()?.ok_or(EMPTY)
    }
    pub(super) fn state(&self) -> Local<String> {
        Ok(self.read()?.map_or_else(|| EMPTY.to_owned(), |s| s.label()))
    }
    pub(super) fn save(&self, v: &View, valid: impl Fn() -> bool) -> Local<()> {
        if v.tasks.is_some() {
            return Err(SIM);
        }
        if !valid() {
            return Err(LOST);
        }
        self.store(&v.name, &v.table, v.map.clone(), None, valid)
    }
    pub(in crate::ui) fn remember(
        &self,
        name: &str,
        table: &List,
        observation: Observation,
        valid: impl Fn() -> bool,
    ) -> Local<()> {
        if !self.owner.starts_with("last-source:") || !valid() {
            return Err(LOST);
        }
        self.store(name, table, Overrides::new(), Some(observation), valid)
    }
    pub(in crate::ui) fn snapshot(&self) -> Local<Option<Snapshot>> {
        let Some(stored) = self.read()? else {
            return Ok(None);
        };
        let d = stored.data;
        Ok(Some(Snapshot {
            name: d.name,
            saved: d.saved,
            table: List::from_snapshot(d.headers, d.rows)?,
            observation: d.observation.ok_or(BAD)?,
            recovered: stored.recovered,
        }))
    }
    fn store(
        &self,
        name: &str,
        table: &List,
        map: Overrides,
        observation: Option<Observation>,
        valid: impl Fn() -> bool,
    ) -> Local<()> {
        let data = Data {
            version: 1,
            id: team::guid()?,
            owner: self.owner.clone(),
            saved: team::stamp(),
            name: name.to_owned(),
            headers: table.headers.clone(),
            rows: table.rows().to_vec(),
            map,
            observation,
        };
        data.validate()?;
        let membership = data.membership();
        let current = sealed(&data).map_err(|_| LARGE)?;
        if current.len() > 16 * 1024 * 1024 {
            return Err(LARGE);
        }
        let previous = self
            .read()?
            .filter(|old| membership.is_some() && old.data.membership() == membership);
        let index = sealed(&Index {
            owner: self.owner.clone(),
            current: data.id,
            backup: previous.as_ref().map(|old| old.data.id.clone()),
            membership,
        })?;
        let tx = self.db.begin_write().map_err(|_| BUSY)?;
        {
            let mut t = tx.open_table(TABLE).map_err(|_| BUSY)?;
            t.insert("index", index.as_slice()).map_err(|_| BUSY)?;
            t.insert("current", current.as_slice()).map_err(|_| BUSY)?;
            if let Some(prev) = previous {
                t.insert("backup", sealed(&prev.data)?.as_slice())
                    .map_err(|_| BUSY)?;
            } else {
                t.remove("backup").map_err(|_| BUSY)?;
            }
        }
        if !valid() {
            return Err(LOST);
        }
        tx.commit().map_err(|_| BUSY)
    }
    pub(in crate::ui) fn clear(&self, valid: impl Fn() -> bool) -> Local<()> {
        let tx = self.db.begin_write().map_err(|_| BUSY)?;
        {
            let mut t = tx.open_table(TABLE).map_err(|_| BUSY)?;
            for key in ["index", "current", "backup"] {
                t.remove(key).map_err(|_| BUSY)?;
            }
        }
        if !valid() {
            return Err(LOST);
        }
        tx.commit().map_err(|_| BUSY)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    use std::cell::Cell;
    fn data(i: usize) -> View {
        let table = List::csv(&format!(
            "ID;Titre;Statut\n11;État {i};Clos\n12;Laser A4;Nouveau\n"
        ))
        .unwrap();
        View {
            table,
            name: "Import.csv".into(),
            tasks: None,
            indices: vec![0],
            layout: vec![],
            only: false,
            map: Overrides::new(),
            description: String::new(),
        }
    }
    fn damage(c: &Cache, slot: &str) {
        let tx = c.db.begin_write().unwrap();
        {
            let mut t = tx.open_table(TABLE).unwrap();
            let mut raw = c.bytes(slot).unwrap().unwrap();
            raw[0] ^= 1;
            t.insert(slot, raw.as_slice()).unwrap();
        }
        tx.commit().unwrap()
    }
    fn observed(c: &Cache, op: &str) -> Value {
        let saved = match c.read() {
            Err(BAD) => return json!({"op":op,"invalid":true}),
            Err(e) => panic!("{e}"),
            Ok(item) => item,
        };
        let d = saved.as_ref().map(|s| &s.data);
        json!({"op":op,"available":saved.is_some(),"recovered":saved.as_ref().is_some_and(|s|s.recovered),"kind":d.map(|_|"file"),"name":d.map(|d|&d.name),"rows":d.map_or(0,|d|d.rows.len()),"columns":d.map_or(0,|d|d.headers.len()),"complete":d.is_some(),"data":d.map(|d|&d.rows)})
    }
    fn scratch() -> std::path::PathBuf {
        std::env::temp_dir().join(format!("glpi-offline-{}", team::guid().unwrap()))
    }
    #[test]
    fn retained_cache_file_decisions_against_631() {
        let steps: Vec<Value> =
            serde_json::from_str(include_str!("../../../../parity/cache.json")).unwrap();
        assert_eq!(steps.len(), 10);
        let base = scratch();
        for row in steps {
            let c = Cache::open(&base, Role::Tech).unwrap();
            let op = row["op"].as_str().unwrap();
            match op {
                "empty" => (),
                "save1" | "save2" | "save3" => {
                    c.save(&data(op[4..].parse().unwrap()), || true).unwrap()
                }
                "simulation" => assert_eq!(
                    c.save(&View::demo("2026-03-01").unwrap(), || true),
                    Err(SIM)
                ),
                "cancel" => {
                    let active = Cell::new(true);
                    assert_eq!(c.save(&data(4), || active.replace(false)), Err(LOST));
                }
                "fallback" => damage(&c, "current"),
                "corrupt" => damage(&c, "backup"),
                "clear" | "clear2" => {
                    c.clear(|| true).unwrap();
                    if op == "clear2" {
                        c.clear(|| true).unwrap()
                    }
                }
                _ => panic!(),
            }
            drop(c);
            let reopened = Cache::open(&base, Role::Tech).unwrap();
            assert_eq!(observed(&reopened, op), row, "{op}");
        }
        std::fs::remove_dir_all(base).unwrap()
    }
    #[test]
    fn retained_cache_no_resurrection_isolation_and_mapping() {
        let base = scratch();
        assert!(Cache::open(&base, Role::User).is_err());
        let c = Cache::open(&base, Role::Tech).unwrap();
        let mut a = data(1);
        a.map.insert("title".into(), "Titre".into());
        a.table.add(&[1]).unwrap();
        c.save(&a, || true).unwrap();
        assert!(Cache::open(&base, Role::Tech).is_err());
        assert_eq!(c.clear(|| false), Err(LOST));
        let v = c.load().unwrap().open().unwrap();
        assert_eq!(v.table.rows(), a.table.rows());
        assert_eq!(v.map, a.map);
        assert_eq!(v.indices, [0, 1]);
        assert!(v.table.basket().is_empty());
        assert!(
            Cache::open(&base, Role::Admin)
                .unwrap()
                .read()
                .unwrap()
                .is_none()
        );
        a.table = List::csv("ID;Titre;Statut\n12;Laser A4;Nouveau\n").unwrap();
        c.save(&a, || true).unwrap();
        assert!(c.bytes("backup").unwrap().is_none());
        damage(&c, "current");
        assert!(c.load().is_err());
        c.clear(|| true).unwrap();
        assert!(c.bytes("current").unwrap().is_none() && c.bytes("index").unwrap().is_none());
        drop(c);
        std::fs::remove_dir_all(base).unwrap()
    }
    #[test]
    fn retained_cache_malformed_and_duplicate_columns_refused() {
        let h = vec!["ID".to_string(), "ID".to_string()];
        assert!(List::from_snapshot(h.clone(), vec![]).is_err());
        assert!(List::from_snapshot(h, vec![vec!["12".into()]]).is_err());
        assert!(List::from_snapshot(vec!["ID".into()], vec![vec!["a\0b".into()]]).is_err());
    }
}
