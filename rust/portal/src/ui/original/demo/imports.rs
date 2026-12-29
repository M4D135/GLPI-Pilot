use super::{BAD, Demo, Local, Value, json, team};
use crate::analytics::Inventory;
pub(in crate::ui::original) const OPS: &[&str] = &[
    "queries.import.preview",
    "queries.import.commit",
    "populations.import.preview",
    "populations.import.commit",
    "configuration.export",
    "configuration.preview",
];
const EXPIRED: &str = "L’aperçu d’import est périmé. Prévisualisez à nouveau le pack.";
const CHANGED: &str = "L’inventaire a changé. Prévisualisez à nouveau l’import.";
struct Preview<T> {
    id: String,
    rev: u64,
    before: T,
    next: T,
}
#[derive(Default)]
pub(super) struct State {
    queries: Option<Preview<Vec<Value>>>,
    people: Option<Preview<Inventory>>,
}

impl Demo {
    pub(in crate::ui::original) fn imports(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
        data: &[u8],
    ) -> Local<Value> {
        match op {
            "queries.import.preview" => {
                if data.len() > 2097152 {
                    return Err(BAD);
                }
                let pack: Value = serde_json::from_slice(data).map_err(|_| BAD)?;
                let (next, mut info) = self.merge_pack(&pack)?;
                let id = team::guid()?;
                info["previewId"] = json!(id);
                self.imports.queries = Some(Preview {
                    id,
                    rev,
                    before: self.query_library().to_vec(),
                    next,
                });
                Ok(info)
            }
            "queries.import.commit" => {
                let p = self.imports.queries.as_ref().ok_or(EXPIRED)?;
                if p.rev != rev || a["previewId"] != p.id || self.query_library() != p.before {
                    return Err(EXPIRED);
                }
                let added = p.next.len() - p.before.len();
                let p = self.imports.queries.take().ok_or(EXPIRED)?;
                self.assign_queries(p.next);
                Ok(json!({"added":added}))
            }
            "populations.import.preview" => {
                if data.len() > 4194304 {
                    return Err(BAD);
                }
                let input: Inventory = serde_json::from_slice(data).map_err(|_| BAD)?;
                let key = self.history_source_key();
                let count = input.entries.len();
                let rows = input
                    .entries
                    .iter()
                    .take(200)
                    .map(super::historique::pop_to_json)
                    .collect::<Vec<_>>();
                let before = self.populations_mut().clone();
                let (next, [added, replaced, identical]) = before.merge(&key, input)?;
                let id = team::guid()?;
                let result = json!({"previewId":id,"added":added,"replaced":replaced,"identical":identical,"total":next.entries.len(),"rows":rows,"previewRows":count});
                self.imports.people = Some(Preview {
                    id,
                    rev,
                    before,
                    next,
                });
                Ok(result)
            }
            "populations.import.commit" => {
                let before = self.populations_mut().clone();
                let p = self.imports.people.as_ref().ok_or(CHANGED)?;
                if p.rev != rev || a["previewId"] != p.id || before != p.before {
                    return Err(CHANGED);
                }
                let p = self.imports.people.take().ok_or(CHANGED)?;
                let count = p.next.entries.len();
                self.replace_inventory(p.next);
                Ok(json!({"saved":true,"count":count}))
            }
            _ => Err(BAD),
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn demo() -> Demo {
        Demo::at(Value::Null, super::super::time("01/03/2024 08:00").unwrap()).unwrap()
    }
    #[test]
    fn previews_are_atomic_and_single_use() {
        let mut d = demo();
        let data = d.query_pack(&json!({})).unwrap().0;
        let mut pack: Value = serde_json::from_slice(&data).unwrap();
        let n = d.query_library().len();
        let mut same = pack["Queries"][0].clone();
        same["Name"] = json!("Autre");
        pack["Queries"][0] = same.clone();
        let p = d
            .imports(OPS[0], &json!({}), 7, &serde_json::to_vec(&pack).unwrap())
            .unwrap();
        assert_eq!(p["conflicts"], 1);
        assert_eq!(p["identical"], n - 1);
        assert!(d.imports(OPS[1], &p, 8, &[]).is_err());
        assert!(d.imports(OPS[1], &json!({}), 7, &[]).is_err());
        assert_eq!(d.query_library().len(), n);
        assert_eq!(d.imports(OPS[1], &p, 7, &[]).unwrap()["added"], 1);
        assert_eq!(d.query_library()[n]["name"], "Autre · import");
        assert!(d.imports(OPS[1], &p, 7, &[]).is_err());
        pack["Queries"].as_array_mut().unwrap().push(same);
        assert!(
            d.imports(OPS[0], &json!({}), 7, &serde_json::to_vec(&pack).unwrap())
                .is_err()
        );
        assert_eq!(d.query_library().len(), n + 1);
    }
    #[test]
    fn population_import_checks_current_inventory_and_revision() {
        let mut d = demo();
        let bytes = d.inventory_data().unwrap().0;
        let p = d.imports(OPS[2], &json!({}), 1, &bytes).unwrap();
        assert_eq!(p["replaced"], 0);
        assert!(d.imports(OPS[3], &p, 2, &[]).is_err());
        d.populations_mut().version = 2;
        assert!(d.imports(OPS[3], &p, 1, &[]).is_err());
        d.populations_mut().version = 1;
        assert_eq!(d.imports(OPS[3], &p, 1, &[]).unwrap()["saved"], true);
        assert!(d.imports(OPS[3], &p, 1, &[]).is_err());
    }
}
