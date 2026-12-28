//! In-memory business records for the isolated original GUI. The journal and
//! the simulation are distinct. A decision never writes to the remote store.
use super::{Item, Result, contributions, stamp, wire};
use glpi_pilot::copies::lists::List;
use serde_json::{Value, json, value::RawValue};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, BTreeSet};
mod dataset;

const BAD: &str = "Identité ou version du document commun invalide.";
const LOST: &str = "Ces versions communes ne sont plus disponibles.";
const STALE: &str = "La version commune a changé. Relisez les deux propositions avant de choisir.";
const DIRTY: &str = "Les données de ce poste ont été modifiées depuis la comparaison. Synchronisez ces modifications, puis relisez les versions avant de choisir.";
const DATASET: &str = "team-dataset";
fn sha(s: impl AsRef<[u8]>) -> String {
    format!("{:x}", Sha256::digest(s.as_ref()))
}
fn identity(kind: &str, key: &str) -> String {
    sha(format!("shared-business-v1\n{kind}\n{key}"))[..32].to_owned()
}
fn label(kind: &str) -> Result<&'static str> {
    Ok(match kind {
        "team-configuration" => "Sites, règles et tableaux de bord",
        "team-tour" => "Tournée commune",
        "team-technician" => "Compétences et capacités",
        "team-dispatch" => "Répartition commune",
        DATASET => "Relevé partagé",
        "team-location" => "Localisation corrigée",
        "team-order" => "Ordre de tournée",
        _ => return Err(BAD),
    })
}
fn sorted(v: &Value) -> Value {
    match v {
        Value::Array(a) => Value::Array(a.iter().map(sorted).collect()),
        Value::Object(m) => {
            let mut keys: Vec<_> = m.keys().collect();
            keys.sort_by(|a, b| a.encode_utf16().cmp(b.encode_utf16()));
            Value::Object(
                keys.into_iter()
                    .map(|k| (k.clone(), sorted(&m[k])))
                    .collect(),
            )
        }
        _ => v.clone(),
    }
}
fn fingerprint(v: &Value) -> Result<String> {
    Ok(sha(wire(&sorted(v), false)?))
}
fn payload(v: &Value) -> Result<Box<RawValue>> {
    RawValue::from_string(v.to_string()).map_err(|_| BAD)
}
fn document(x: &Item) -> Result<Value> {
    x.validate()?;
    label(&x.kind)?;
    let v: Value = serde_json::from_str(x.payload.as_ref().ok_or(BAD)?.get()).map_err(|_| BAD)?;
    let k = v["key"].as_str().ok_or(BAD)?;
    let ids = v["acknowledgedConflicts"].as_array().ok_or(BAD)?;
    if v["schema"] != "glpi-pilot.shared-business"
        || v["version"] != 1
        || k.is_empty()
        || k.encode_utf16().count() > 1000
        || k.chars().any(char::is_control)
        || !v["data"].is_object()
        || identity(&x.kind, k) != x.id
        || ids.len() > 1000
        || ids.iter().any(|id| {
            id.as_str()
                .is_none_or(|id| id.len() != 64 || !id.bytes().all(|c| c.is_ascii_hexdigit()))
        })
    {
        return Err(BAD);
    }
    if x.kind == DATASET {
        dataset::metadata(&v["data"], k)?
    }
    Ok(v)
}
fn observation(data: Value, author: &str) -> Result<Item> {
    let key = data["sourceKey"].as_str().ok_or(BAD)?;
    let mut x = Item::new(DATASET, data["title"].as_str().ok_or(BAD)?, "", "", "")?;
    x.id = identity(DATASET, key);
    x.status = "published".into();
    x.author = author.into();
    x.revision = 1;
    x.payload = Some(payload(
        &json!({"schema":"glpi-pilot.shared-business","version":1,"key":key,"data":data,"acknowledgedConflicts":[]}),
    )?);
    document(&x)?;
    Ok(x)
}
fn preview(x: &Item) -> Result<Value> {
    let v = document(x)?;
    let d = &v["data"];
    let data = if x.kind == DATASET {
        json!({"rows":d["rows"],"columns":d["columns"],"observedAt":d["observedAt"],"sha256":d["sha256"]})
    } else {
        d.clone()
    };
    Ok(json!({"author":x.author,"updatedAt":x.updated_at,"deleted":x.deleted,"data":data}))
}
struct Conflict {
    incoming: Item,
    at: String,
    baseline: String,
}
#[derive(Default)]
pub(crate) struct Business {
    items: BTreeMap<String, Item>,
    versions: BTreeMap<String, Conflict>,
    followed: String,
}
impl Business {
    pub(crate) fn exercise(table: &List, observed: &str) -> Result<Self> {
        let mut state = Self::default();
        let current = observation(dataset::exercise(table, observed)?, "Équipe fictive")?;
        let mut rows = table.rows().to_vec();
        let title = rows.last_mut().and_then(|r| r.get_mut(1)).ok_or(BAD)?;
        title.push_str(" · revu par l’équipe");
        let other = List::from_snapshot(table.headers.clone(), rows)?;
        let incoming = observation(
            dataset::exercise(&other, observed)?,
            "Poste de démonstration",
        )?;
        state.record(current, incoming)?;
        Ok(state)
    }
    fn record(&mut self, mut current: Item, incoming: Item) -> Result<()> {
        let v = document(&current)?;
        let other = document(&incoming)?;
        if current.id != incoming.id
            || current.kind != incoming.kind
            || v["key"] != other["key"]
            || self.items.len() >= 25_000
        {
            return Err(BAD);
        }
        let id = sha(format!(
            "{}:{}:{}",
            current.id,
            contributions::hash(&current)?,
            contributions::hash(&incoming)?
        ));
        if !v["acknowledgedConflicts"]
            .as_array()
            .ok_or(BAD)?
            .contains(&json!(id))
            && !self.versions.contains_key(&id)
        {
            current.conflicts += 1;
            self.versions.insert(
                id,
                Conflict {
                    incoming,
                    at: stamp(),
                    baseline: fingerprint(&v["data"])?,
                },
            );
        }
        self.items.insert(current.id.clone(), current);
        Ok(())
    }
    pub(crate) fn status(&self) -> Result<Value> {
        let mut rows = Vec::new();
        for (key, conflict) in &self.versions {
            let x = self.items.get(&conflict.incoming.id).ok_or(BAD)?;
            let v = document(x)?;
            if v["acknowledgedConflicts"]
                .as_array()
                .ok_or(BAD)?
                .contains(&json!(key))
            {
                continue;
            }
            rows.push(json!({"id":x.id,"conflictId":key,"revision":x.revision,"title":x.title,"kind":x.kind,"label":label(&x.kind)?,"recordedAt":conflict.at}));
        }
        rows.sort_by(|a, b| {
            b["recordedAt"]
                .as_str()
                .cmp(&a["recordedAt"].as_str())
                .then_with(|| a["conflictId"].as_str().cmp(&b["conflictId"].as_str()))
        });
        let more = rows.len() > 100;
        rows.truncate(100);
        Ok(
            json!({"enabled":false,"newer":0,"documents":self.items.values().filter(|x|!x.deleted).count(),"conflicts":rows,"moreConflicts":more,
            "warnings":["Simulation locale. Les propositions et les décisions restent sur ce poste jusqu’à la fin de l’exercice."]}),
        )
    }
    fn pair(&self, args: &Value, check: bool) -> Result<(&Item, &Conflict)> {
        let id = args["id"].as_str().ok_or(LOST)?;
        let key = args["conflictId"].as_str().ok_or(LOST)?;
        let x = self.items.get(id).ok_or(LOST)?;
        let c = self
            .versions
            .get(key)
            .filter(|v| v.incoming.id == id && v.incoming.kind == x.kind)
            .ok_or(LOST)?;
        let v = document(x)?;
        if v["acknowledgedConflicts"]
            .as_array()
            .ok_or(BAD)?
            .contains(&json!(key))
        {
            return Err(LOST);
        }
        if check && args["expectedRevision"] != x.revision {
            return Err(STALE);
        }
        if fingerprint(&v["data"])? != c.baseline {
            return Err(DIRTY);
        }
        Ok((x, c))
    }
    pub(crate) fn review(&self, args: &Value) -> Result<Value> {
        let (x, c) = self.pair(args, false)?;
        Ok(
            json!({"id":x.id,"conflictId":args["conflictId"],"expectedRevision":x.revision,"title":x.title,"kind":x.kind,"current":preview(x)?,"incoming":preview(&c.incoming)?}),
        )
    }
    pub(crate) fn export(&self, args: &Value) -> Result<Vec<u8>> {
        let (x, c) = self.pair(args, true)?;
        wire(
            &json!({"schema":"glpi-pilot.shared-business-conflict","current":x,"incoming":c.incoming}),
            false,
        )
    }
    fn decision(&self, args: &Value) -> Result<Item> {
        let (x, c) = self.pair(args, true)?;
        let mut selected = match args["choice"].as_str() {
            Some("current") => x.clone(),
            Some("incoming") => c.incoming.clone(),
            _ => return Err("Choisissez la version actuelle ou la proposition reçue."),
        };
        let old = document(x)?;
        let mut v = document(&selected)?;
        let mut seen = BTreeSet::new();
        let mut ack: Vec<_> = v["acknowledgedConflicts"]
            .as_array()
            .ok_or(BAD)?
            .iter()
            .chain(old["acknowledgedConflicts"].as_array().ok_or(BAD)?)
            .chain(std::iter::once(&args["conflictId"]))
            .filter_map(Value::as_str)
            .filter(|s| seen.insert(*s))
            .map(|s| json!(s))
            .collect();
        ack.drain(..ack.len().saturating_sub(1000));
        v["acknowledgedConflicts"] = Value::Array(ack);
        selected.payload = Some(payload(&v)?);
        selected.author = "Simulation".into();
        selected.created_at.clone_from(&x.created_at);
        selected.updated_at = stamp();
        selected.revision = x.revision.checked_add(1).ok_or(BAD)?;
        selected.conflicts = x.conflicts.saturating_sub(1);
        selected.central_revision = x.central_revision;
        selected.pending = true;
        document(&selected)?;
        Ok(selected)
    }
    pub(crate) fn datasets(&self) -> Result<Value> {
        let mut items: Vec<_> = self
            .items
            .values()
            .filter(|x| x.kind == DATASET && !x.deleted)
            .collect();
        items.sort_by(|a, b| {
            b.updated_at
                .cmp(&a.updated_at)
                .then_with(|| a.id.cmp(&b.id))
        });
        let mut rows = Vec::new();
        for x in items.into_iter().take(201) {
            let v = document(x)?;
            let d = &v["data"];
            rows.push(json!({"id":x.id,"revision":x.revision,"sourceKey":d["sourceKey"],"title":d["title"],"observedAt":d["observedAt"],"rows":d["rows"],"columns":d["columns"],"urlKey":d["urlKey"]}));
        }
        Ok(json!({"items":rows,"followedId":self.followed,"enabled":false,"warnings":[]}))
    }
    pub(crate) fn load(&mut self, args: &Value, resolve: bool, old: &List) -> Result<List> {
        let x = if resolve {
            self.decision(args)?
        } else {
            let v = self
                .items
                .get(args["id"].as_str().ok_or(BAD)?)
                .ok_or("Ce relevé partagé n’est plus disponible.")?;
            if args["expectedRevision"] != v.revision {
                return Err("Le relevé a changé. Actualisez la liste avant de l’ouvrir.");
            }
            v.clone()
        };
        if x.kind != DATASET || x.deleted {
            return Err(BAD);
        }
        let v = document(&x)?;
        let mut list = dataset::open(&v["data"], v["key"].as_str().ok_or(BAD)?)?;
        // Never attach existing notes or calendar entries to another ticket.
        if list.headers != old.headers
            || list.rows().len() != old.rows().len()
            || list
                .rows()
                .iter()
                .zip(old.rows())
                .any(|(a, b)| a.first() != b.first())
        {
            return Err(BAD);
        }
        list.add(&old.basket().iter().copied().collect::<Vec<_>>())?;
        self.followed = x.id.clone();
        if resolve {
            self.items.insert(x.id.clone(), x);
        }
        Ok(list)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn probe() -> Value {
        serde_json::from_str(include_str!("../../../parity/business.json")).unwrap()
    }
    #[test]
    fn business_conflict_matches_pinned_identity_receipt_and_summaries() {
        let r = probe();
        let mut a: Item = serde_json::from_value(r["first"].clone()).unwrap();
        let b: Item = serde_json::from_value(r["second"].clone()).unwrap();
        let mut data: Item = serde_json::from_value(r["shared"].clone()).unwrap();
        let mut state = Business::default();
        a.revision = 2;
        data.revision = 1;
        assert_eq!(
            r["hash"],
            fingerprint(&document(&a).unwrap()["data"]).unwrap()
        );
        state.record(a, b).unwrap();
        state.items.insert(data.id.clone(), data);
        let s = state.status().unwrap();
        assert_eq!(s["documents"], r["count"]);
        for (k, v) in r["conflict"].as_object().unwrap() {
            assert_eq!(s["conflicts"][0][k], *v, "{k}")
        }
        assert_eq!(state.datasets().unwrap()["items"], r["summaries"]);
        let mut args = s["conflicts"][0].clone();
        args["expectedRevision"] = json!(2);
        args["choice"] = json!("incoming");
        let preview = state.review(&args).unwrap();
        assert_eq!(preview["incoming"]["data"]["skills"][0], "Stockage");
        let pair: Value = serde_json::from_slice(&state.export(&args).unwrap()).unwrap();
        assert_eq!(pair["schema"], "glpi-pilot.shared-business-conflict");
        assert_eq!(pair["incoming"]["payload"], r["second"]["payload"]);
        let x = state.decision(&args).unwrap();
        assert_eq!(x.revision, r["saved"]["revision"]);
        assert_eq!(x.pending, r["saved"]["pending"]);
        state.items.insert(x.id.clone(), x);
        assert_eq!(
            state.status().unwrap()["conflicts"]
                .as_array()
                .unwrap()
                .len(),
            r["saved"]["visible"]
        );
        assert!(state.review(&args).is_err());
    }
    #[test]
    fn business_revision_identity_and_non_destructive_refusals() {
        let r = probe();
        let mut state = Business::default();
        let mut a: Item = serde_json::from_value(r["first"].clone()).unwrap();
        let b: Item = serde_json::from_value(r["second"].clone()).unwrap();
        a.revision = 2;
        let id = a.id.clone();
        let mut foreign = b.clone();
        foreign.id = "a".repeat(32);
        assert!(state.record(a.clone(), foreign).is_err());
        state.record(a, b).unwrap();
        let mut args = r["conflict"].clone();
        args["choice"] = json!("incoming");
        assert!(state.export(&args).is_err());
        assert!(state.decision(&args).is_err());
        args["expectedRevision"] = json!(2);
        args["choice"] = json!("both");
        assert!(state.decision(&args).is_err());
        args["choice"] = json!("current");
        assert!(state.decision(&args).is_ok());
        let item = state.items.get_mut(&id).unwrap();
        let mut doc = document(item).unwrap();
        doc["data"]["skills"] = json!(["Impression"]);
        item.payload = Some(payload(&doc).unwrap());
        assert_eq!(state.review(&args).unwrap_err(), DIRTY);
        assert_eq!(state.decision(&args).unwrap_err(), DIRTY);
        assert_eq!(state.items[&id].revision, 2);
    }
    #[test]
    fn business_load_preserves_references_and_rejects_replay() {
        let date = chrono::NaiveDate::from_ymd_opt(2024, 3, 1).unwrap();
        let mut table = glpi_pilot::copies::lists::demo::create(date).unwrap().table;
        table.add(&[3, 7]).unwrap();
        let mut s = Business::exercise(&table, "2024-03-01T10:00:00+00:00").unwrap();
        let mut choice = s.status().unwrap()["conflicts"][0].clone();
        choice["expectedRevision"] = json!(1);
        choice["choice"] = json!("incoming");
        assert!(
            s.review(&choice).unwrap()["incoming"]["data"]
                .get("gzipBase64")
                .is_none()
        );
        let initial = s.load(&choice, false, &table).unwrap();
        assert_eq!(initial.rows(), table.rows());
        assert_eq!(initial.basket(), table.basket());
        let after = s.load(&choice, true, &initial).unwrap();
        assert_ne!(after.rows()[59][1], table.rows()[59][1]);
        assert!(s.load(&choice, true, &after).is_err());
        assert!(s.load(&choice, false, &after).is_err());
        assert_eq!(s.datasets().unwrap()["followedId"], choice["id"]);
        assert_eq!(s.status().unwrap()["conflicts"], json!([]));
    }
}
