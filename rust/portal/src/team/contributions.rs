//! Public contributions only. Private ticket state never enters the shared cache.
use super::*;
use glpi_pilot::copies::lists::mapping::norm;
use serde_json::{Value, json};
use std::collections::BTreeSet;

const STALE: &str =
    "Cette contribution a changé. Actualisez-la avant d’enregistrer la modification.";
pub(crate) const ABSENT: &str = "Contribution absente de l’espace d’équipe.";

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct Content<'a> {
    format: u8,
    id: &'a str,
    kind: &'a str,
    title: &'a str,
    body: &'a str,
    ticket_key: &'a str,
    assignee: &'a str,
    status: &'a str,
    author: &'a str,
    deleted: bool,
    payload: &'a Option<Box<RawValue>>,
}
pub(super) fn hash(x: &Item) -> Result<String> {
    digest(
        &Content {
            format: x.format,
            id: &x.id,
            kind: &x.kind,
            title: &x.title,
            body: &x.body,
            ticket_key: &x.ticket_key,
            assignee: &x.assignee,
            status: &x.status,
            author: &x.author,
            deleted: x.deleted,
            payload: &x.payload,
        },
        false,
    )
}

#[derive(Default, Serialize, Deserialize)]
pub(crate) struct Space(BTreeMap<String, Item>);
impl Space {
    pub(crate) fn checked_local(&self) -> Result<()> {
        for (id, item) in &self.0 {
            if id != &item.id
                || !item.writable()
                || item.central_revision != 0
                || !item.pending
                || item.revision == 0
                || item.conflicts != 0
            {
                return Err(INVALID);
            }
            item.validate()?;
        }
        Ok(())
    }
    pub(crate) fn copy_registry(cache: &Cache) -> Result<Self> {
        let mut view = cache.items.clone();
        for (id, change) in &cache.pending {
            view.insert(id.clone(), change.item.clone());
        }
        for (id, item) in &mut view {
            if id != &item.id {
                return Err(INVALID);
            }
            item.validate()?;
            item.pending = cache.pending.contains_key(id);
            if cache.conflicts.contains_key(id) {
                item.conflicts = item.conflicts.max(1);
            }
        }
        Ok(Self(view))
    }
    pub(crate) fn pending_count(&self) -> usize {
        self.0.values().filter(|x| x.pending).count()
    }
    pub(crate) fn replicate(&mut self, remote: &mut BTreeMap<String, Item>) -> usize {
        let mut pushed = 0;
        for (key, item) in &mut self.0 {
            if !item.pending {
                continue;
            }
            item.pending = false;
            item.central_revision = item.revision;
            remote.insert(key.clone(), item.clone());
            pushed += 1;
        }
        pushed
    }
    pub(crate) fn get(&self, id: &str) -> Result<&Item> {
        self.0.get(id).filter(|x| !x.deleted).ok_or(ABSENT)
    }
    pub(crate) fn save(&mut self, mut x: Item, expected: Option<u64>) -> Result<Item> {
        x.validate()?;
        if let Some(old) = self.0.get(&x.id) {
            if Some(old.revision) != expected || old.deleted {
                return Err(STALE);
            }
            if old.kind != x.kind {
                return Err("Le type d’une contribution existante ne peut pas être modifié.");
            }
            if hash(old)? == hash(&x)? {
                return Ok(old.clone());
            }
            x.created_at.clone_from(&old.created_at);
            x.revision = old.revision.checked_add(1).ok_or(INVALID)?;
            x.central_revision = old.central_revision;
            x.conflicts = old.conflicts;
        } else {
            if expected.unwrap_or(0) != 0 {
                return Err(STALE);
            }
            x.revision = 1;
            x.central_revision = 0;
            x.conflicts = 0;
            if self.0.len() >= 2000 {
                return Err("Espace de contributions plein.");
            }
        }
        x.updated_at = chrono::DateTime::<chrono::Utc>::from(SystemTime::now())
            .to_rfc3339_opts(SecondsFormat::Micros, false);
        if x.revision == 1 {
            x.created_at.clone_from(&x.updated_at)
        }
        x.pending = true;
        self.0.insert(x.id.clone(), x.clone());
        Ok(x)
    }
    pub(crate) fn remove(&mut self, id: &str, expected: u64) -> Result<Item> {
        let mut x = self.get(id)?.clone();
        x.deleted = true;
        self.save(x, Some(expected))
    }
    pub(crate) fn list(
        &self,
        kind: &str,
        key: &str,
        text: &str,
        offset: u64,
        limit: u64,
    ) -> Result<Value> {
        if offset > 1_000_000 || !(1..=200).contains(&limit) || text.encode_utf16().count() > 1000 {
            return Err("Recherche d’équipe hors limites.");
        }
        let query = norm(text);
        let mut seen = BTreeSet::new();
        let words: Vec<_> = query
            .split_whitespace()
            .filter(|w| seen.insert(*w))
            .take(20)
            .collect();
        let mut rows: Vec<_> = self
            .0
            .values()
            .filter(|x| {
                if x.deleted
                    || !kind.is_empty() && x.kind != kind
                    || !key.is_empty() && x.ticket_key != key
                {
                    return false;
                }
                if words.is_empty() {
                    return true;
                }
                let s = norm(&format!(
                    "{} {} {} {}",
                    x.title, x.body, x.assignee, x.ticket_key
                ));
                words.iter().all(|w| s.contains(w))
            })
            .collect();
        rows.sort_by_cached_key(|x| {
            (
                std::cmp::Reverse(DateTime::parse_from_rfc3339(&x.updated_at).ok()),
                x.id.clone(),
            )
        });
        let total = rows.len();
        let items: Vec<_> = rows
            .into_iter()
            .skip(offset as usize)
            .take(limit as usize)
            .map(|x| {
                let mut summary = x.clone();
                summary.payload = None;
                if summary.body.encode_utf16().take(1201).count() > 1200 {
                    let short = summary.body.encode_utf16().take(1200).collect::<Vec<_>>();
                    summary.body = String::from_utf16_lossy(&short);
                    summary.body.push('…');
                }
                summary
            })
            .collect();
        Ok(json!({"total":total,"items":items}))
    }
}

fn export<'a>(items: impl Iterator<Item = &'a Item>) -> Result<Vec<u8>> {
    let mut bytes = format!(
        "{{\"protocol\":\"glpi-pilot-team-workspace\",\"format\":1,\"exportedAt\":\"{}\"}}\n",
        stamp()
    )
    .into_bytes();
    for x in items.filter(|x| !x.deleted) {
        x.validate()?;
        let line = wire(x, true)?;
        if bytes.len() + line.len() + 2 > MAX * 4 {
            return Err("Export d’équipe trop volumineux.");
        }
        bytes.extend_from_slice(&line);
        bytes.extend_from_slice(b"\r\n");
    }
    Ok(bytes)
}
impl Cache {
    pub(crate) fn team_export(&self) -> Result<Vec<u8>> {
        let mut items: BTreeMap<_, _> = self.items.iter().collect();
        for (id, c) in &self.pending {
            items.insert(id, &c.item);
        }
        export(items.into_values())
    }
    pub(crate) fn pair(&self, id: &str, save: bool) -> Result<Vec<u8>> {
        let a = self.items.get(id).ok_or(ABSENT)?;
        let b = self.conflicts.get(id).ok_or("Conflit absent.")?;
        if a.id != id || b.id != id {
            return Err(INVALID);
        }
        a.validate()?;
        b.validate()?;
        let data = if save {
            let (left, right, key) = pair_hash(a, b)?;
            // The local exchange cache does not reconstruct missing history.
            json!({"schema":"glpi-pilot.team-conflict","format":1,"exportedAt":stamp(),
      "id":key,"itemId":id,"recordedAt":null,"reason":null,
      "currentHash":left,"incomingHash":right,"current":a,"incoming":b})
        } else {
            comparison(a, b)?
        };
        serde_json::to_vec_pretty(&data).map_err(|_| INVALID)
    }
}
fn pair_hash(a: &Item, b: &Item) -> Result<(String, String, String)> {
    let left = hash(a)?;
    let right = hash(b)?;
    let key = format!("{:x}", Sha256::digest(format!("{}:{left}:{right}", a.id)));
    Ok((left, right, key))
}
type Leaf = (&'static str, String);
#[derive(Default)]
struct Fields {
    values: BTreeMap<String, Leaf>,
    incomplete: bool,
    nodes: usize,
}
impl Fields {
    fn add(&mut self, path: String, kind: &'static str, text: String) {
        self.nodes += 1;
        if self.nodes > 12000
            || path.encode_utf16().count() > 2000
            || self.values.insert(path, (kind, text)).is_some()
        {
            self.incomplete = true
        }
    }
    fn visit(&mut self, path: String, v: &Value) {
        if self.nodes >= 12000 || path.encode_utf16().count() > 2000 {
            self.incomplete = true;
            return;
        }
        match v {
            Value::Object(o) => {
                self.add(path.clone(), "object", "Objet".into());
                for (k, child) in o {
                    if self.nodes >= 12000 {
                        self.incomplete = true;
                        break;
                    }
                    self.visit(
                        format!("{path}/{}", k.replace('~', "~0").replace('/', "~1")),
                        child,
                    );
                }
            }
            Value::Array(a) => {
                self.add(path.clone(), "array", format!("Liste · {}", a.len()));
                for (i, child) in a.iter().enumerate() {
                    if self.nodes >= 12000 {
                        self.incomplete = true;
                        break;
                    }
                    self.visit(format!("{path}/{i}"), child);
                }
            }
            Value::String(s) => self.add(path, "text", s.clone()),
            Value::Bool(b) => self.add(path, "boolean", b.to_string()),
            Value::Number(n) => self.add(path, "number", n.to_string()),
            Value::Null => self.add(path, "null", String::new()),
        }
    }
    fn load(x: &Item) -> Result<Self> {
        let mut f = Self::default();
        for (key, s) in [
            ("kind", &x.kind),
            ("title", &x.title),
            ("body", &x.body),
            ("ticketKey", &x.ticket_key),
            ("assignee", &x.assignee),
            ("status", &x.status),
            ("author", &x.author),
        ] {
            f.add(format!("/{key}"), "text", s.clone());
        }
        f.add("/deleted".into(), "boolean", x.deleted.to_string());
        if let Some(p) = &x.payload {
            f.visit(
                "/payload".into(),
                &serde_json::from_str(p.get()).map_err(|_| INVALID)?,
            );
        }
        Ok(f)
    }
}
fn comparison(a: &Item, b: &Item) -> Result<Value> {
    let (l, r) = (Fields::load(a)?, Fields::load(b)?);
    let mut paths: Vec<_> = l.values.keys().chain(r.values.keys()).collect();
    paths.sort_unstable_by(|x, y| x.encode_utf16().cmp(y.encode_utf16()));
    paths.dedup();
    let mut rows = Vec::new();
    let mut total = 0;
    let mut budget = 400000usize;
    let complete = !l.incomplete && !r.incomplete;
    let mut truncated = !complete;
    for path in paths {
        let before = l.values.get(path);
        let after = r.values.get(path);
        if before == after {
            continue;
        }
        total += 1;
        if rows.len() >= 500 || budget == 0 {
            truncated = true;
            continue;
        }
        let mut cut = false;
        let mut preview = |v: Option<&Leaf>| {
            v.map(|(_, s)| {
                let mut left = budget.min(4096);
                let value: String = s
                    .chars()
                    .take_while(|c| {
                        if c.len_utf16() > left {
                            return false;
                        }
                        left -= c.len_utf16();
                        budget -= c.len_utf16();
                        true
                    })
                    .collect();
                cut |= value.len() < s.len();
                value
            })
        };
        let current = preview(before);
        let incoming = preview(after);
        truncated |= cut;
        rows.push(json!({"path":path,"change":if before.is_none(){"added"}else if after.is_none(){"removed"}else{"changed"},
      "current":current,"incoming":incoming,"currentType":before.map(|v|v.0),"incomingType":after.map(|v|v.0),"truncated":cut}));
    }
    Ok(
        json!({"differencesTotal":total,"scanComplete":complete,"truncated":truncated,"differences":rows}),
    )
}

impl Item {
    pub(crate) fn publication(
        kind: &str,
        title: &str,
        body: &str,
        key: &str,
        payload: &Value,
    ) -> Result<Item> {
        if !matches!(
            kind,
            "statistics" | "personal-note" | "configuration" | "technicians" | "dispatch"
        ) {
            return Err(INVALID);
        }
        let mut item = Self::new(kind, title, body, key, "")?;
        item.body = body.into();
        item.status = "published".into();
        item.author = "Simulation".into();
        item.payload = Some(RawValue::from_string(payload.to_string()).map_err(|_| INVALID)?);
        item.validate()?;
        Ok(item)
    }
}
impl Space {
    pub(crate) fn export(&self) -> Result<Vec<u8>> {
        export(self.0.values())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn note() -> Item {
        let mut x = Item::new("note", "Réseau & café", "", "demo-4", "Équipe").unwrap();
        x.body = " vérifier <VPN> + 🐈 ".into();
        x.author = "Essai".into();
        x.id = "b".repeat(32);
        x
    }
    fn state(x: &Item) -> Value {
        let mut v = json!(x);
        let o = v.as_object_mut().unwrap();
        for k in ["format", "createdAt", "updatedAt", "payload"] {
            o.remove(k);
        }
        v
    }
    #[test]
    fn reference_sqlite_changes_export_and_pair() {
        let expected: Value =
            serde_json::from_str(include_str!("../../../parity/contributions.json")).unwrap();
        let mut s = Space::default();
        let mut a = note();
        let saved = s.save(a.clone(), None).unwrap();
        assert_eq!(state(&saved), expected["saved"]);
        assert_eq!(
            state(&s.save(a.clone(), Some(1)).unwrap()),
            expected["same"]
        );
        let mut b = a.clone();
        b.status = "done".into();
        b.body = "Réparé".into();
        assert_eq!(
            state(&s.save(b.clone(), Some(1)).unwrap()),
            expected["updated"]
        );
        let mut wrong = b.clone();
        wrong.kind = "assignment".into();
        assert_eq!(s.save(b.clone(), Some(1)).unwrap_err(), expected["stale"]);
        assert_eq!(s.save(wrong, Some(2)).unwrap_err(), expected["kind"]);
        assert_eq!(s.list("", "", "", 0, 201).unwrap_err(), expected["page"]);
        for (letter, kind) in [("c", "comment"), ("d", "assignment"), ("a", "knowledge")] {
            let mut x = Item::new(kind, &format!("Essai {kind}"), "", "", "").unwrap();
            x.id = letter.repeat(32);
            s.save(x, Some(0)).unwrap();
        }
        assert_eq!(
            state(&s.remove(&"c".repeat(32), 1).unwrap()),
            expected["removed"]
        );
        let list = s
            .list("note", "demo-4", "EQUIPE repare cafe", 0, 50)
            .unwrap();
        assert_eq!(list["total"], expected["search"]["total"]);
        assert_eq!(
            state(&serde_json::from_value(list["items"][0].clone()).unwrap()),
            expected["search"]["items"][0]
        );
        let lines = String::from_utf8(export(s.0.values()).unwrap()).unwrap();
        let mut it = lines.lines();
        assert_eq!(
            serde_json::from_str::<Value>(it.next().unwrap()).unwrap()["protocol"],
            "glpi-pilot-team-workspace"
        );
        let rows: Vec<_> = it
            .map(|line| state(&serde_json::from_str(line).unwrap()))
            .collect();
        assert_eq!(json!(rows), expected["export"]);
        a.kind = "statistics".into();
        b.kind = "statistics".into();
        a.payload =
            Some(RawValue::from_string(r#"{"a/b~":[null,true,"3"],"avant":1}"#.into()).unwrap());
        b.payload =
            Some(RawValue::from_string(r#"{"a/b~":["",false,3,5],"après":"☀"}"#.into()).unwrap());
        let (left, right, key) = pair_hash(&a, &b).unwrap();
        assert_eq!(left, expected["currentHash"]);
        assert_eq!(right, expected["incomingHash"]);
        assert_eq!(key, expected["id"]);
        assert_eq!(comparison(&a, &b).unwrap(), expected["comparison"]);
    }
    #[test]
    fn conflicts_limits_and_pending_mask() {
        let a = note();
        let mut b = a.clone();
        b.body = "a".repeat(4095) + "🐈";
        let mut c = Cache::default();
        c.items.insert(a.id.clone(), a.clone());
        c.conflicts.insert(b.id.clone(), b.clone());
        let x: Value = serde_json::from_slice(&c.pair(&a.id, false).unwrap()).unwrap();
        assert_eq!(x["truncated"], true);
        assert_eq!(x["differences"][0]["incoming"], "a".repeat(4095));
        let backup: Value = serde_json::from_slice(&c.pair(&a.id, true).unwrap()).unwrap();
        assert_eq!(backup["current"], json!(a));
        assert_eq!(backup["incoming"], json!(b));
        assert!(c.pair("absent", false).is_err());
        b.deleted = true;
        c.stage(b.clone().change().unwrap()).unwrap();
        assert_eq!(
            String::from_utf8(c.team_export().unwrap())
                .unwrap()
                .lines()
                .count(),
            1
        );
        b.payload =
            Some(RawValue::from_string(serde_json::to_string(&vec![1; 12001]).unwrap()).unwrap());
        let big = comparison(&a, &b).unwrap();
        assert_eq!(big["scanComplete"], false);
        assert_eq!(big["differences"].as_array().unwrap().len(), 500);
    }
}
