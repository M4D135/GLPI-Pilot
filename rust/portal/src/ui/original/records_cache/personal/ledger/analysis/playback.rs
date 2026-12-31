//! Opt-in timeline for the original history panel. The page receives counts
//! only. A path lives no longer than adjacent compatible observations.
use super::*;

const TRACKED: usize = 100_000;
const GROUPS: usize = 32_768;

fn verified(doc: &Doc) -> bool {
    let meta = &doc.meta;
    meta["complete"] == true
        && meta["scopeVerified"] == true
        && meta["identityReliable"] == true
        && meta["searchVerified"] == true
        && meta["rows"] == doc.data.rows.len()
        && (meta["expectedTotal"].is_null() || meta["expectedTotal"] == meta["rows"])
        && ["sourceKey", "rulesFingerprint", "schemaFingerprint"]
            .iter()
            .all(|k| meta[*k].as_str().is_some_and(|s| !s.is_empty()))
}
fn single(doc: &Doc, row: usize, names: &mut HashMap<String, u32>) -> Option<u32> {
    let column = *doc.cols.get("group")?;
    let value = doc.map.normalize("group", doc.cell(row, column));
    if value.len() > 512 {
        return None;
    }
    let labels = doc.map.query_members(value);
    let [one] = labels.as_slice() else {
        return None;
    };
    let label = one.trim().to_uppercase();
    if label.is_empty() || demo::tableaux::participation::is_missing(&label) {
        return None;
    }
    if let Some(number) = names.get(&label) {
        return Some(*number);
    }
    if names.len() >= GROUPS {
        return None;
    }
    let key = names.len() as u32;
    names.insert(label, key);
    Some(key)
}
pub(super) fn observe(docs: &[Doc], cadence: i64) -> Value {
    let mut previous = HashMap::<u64, Vec<u32>>::new();
    let mut names = HashMap::new();
    let mut prior: Option<&Doc> = None;
    let mut samples = Vec::with_capacity(docs.len());
    for doc in docs {
        let at = doc.at.to_rfc3339();
        let total = doc.data.rows.len();
        let mut sample = json!({"at":at,"verified":false});
        let mut current = HashMap::new();
        let track = verified(doc) && total <= TRACKED && doc.cols.contains_key("id");
        let linked = track
            && prior.is_some_and(|before| {
                comparable(&before.meta, &doc.meta)
                    && interval_within(before.at, doc.at, cadence)
                    && before.data.headers == doc.data.headers
                    && doc.cols.contains_key("group")
                    && before.cols.get("group") == doc.cols.get("group")
            });
        if !linked {
            previous.clear();
            names.clear();
        }
        if track {
            let (mut active, mut unknown, mut moves, mut returns, mut uncertain) =
                (0usize, 0usize, 0usize, 0usize, 0usize);
            let col = doc.cols["id"];
            for row in 0..total {
                let Some(id) = normalize_id(doc.cell(row, col)).and_then(|s| s.parse::<u64>().ok())
                else {
                    break;
                };
                if current.contains_key(&id) {
                    break;
                }
                match doc.status(row) {
                    1..=4 => active += 1,
                    5 | 6 => {}
                    _ => unknown += 1,
                }
                let old = previous.remove(&id);
                let mut path = old.unwrap_or_default();
                if let Some(key) = single(doc, row, &mut names) {
                    if let Some(last) = path.last() {
                        if *last != key {
                            moves += 1;
                            if path.contains(&key) {
                                returns += 1;
                            }
                            path.push(key);
                        }
                    } else {
                        path.push(key);
                    }
                } else {
                    path.clear();
                    uncertain += 1;
                }
                current.insert(id, path);
            }
            if current.len() == total {
                let events =
                    linked.then(|| json!({"moves":moves,"returns":returns,"uncertain":uncertain}));
                sample = json!({"at":at,"verified":true,"total":total,"active":active,"unknown":unknown,"events":events});
            }
        }
        if sample["verified"] == true {
            prior = Some(doc);
            previous = current;
        } else {
            prior = None;
            previous.clear();
        }
        samples.push(sample);
    }
    json!({"samples":samples})
}

#[cfg(test)]
mod tests {
    use super::*;
    use demo::correspondance::State as Mapping;
    fn sample(minute: u32, group: &str) -> Doc {
        let at: DateTime<FixedOffset> = format!("2026-03-10T10:{minute:02}:00+01:00")
            .parse()
            .unwrap();
        let mapping = json!({"columnMappings":{"id":"ID","status":"Statut","group":"Groupe"}});
        let data = Payload {
            mapping: mapping.clone(),
            dashboard: None,
            queries: None,
            headers: vec!["ID".into(), "Statut".into(), "Groupe".into()],
            rows: vec![
                vec!["48391".into(), "En cours (attribué)".into(), group.into()],
                vec!["29".into(), "Statut inconnu".into(), "Atelier".into()],
                vec!["30".into(), "Clos".into(), "X;Y".into()],
            ],
        };
        let grid = Grid {
            meta: json!({"capturedAt":at.to_rfc3339(),"complete":true,"searchVerified":true,"scopeVerified":true,
             "identityReliable":true,"rows":3,"sourceKey":"contexte","schemaFingerprint":"v1","rulesFingerprint":"r1"}),
            map: Mapping::restored(&mapping).unwrap(),
            data: data.into(),
            cols: BTreeMap::from([("id", 0), ("status", 1), ("group", 2)]),
        };
        Doc {
            grid,
            at,
            day: at.date_naive(),
            counters: Value::Null,
        }
    }
    #[test]
    fn playback_returns_are_anonymous_and_same_group_is_not_a_transfer() {
        let docs = [
            sample(0, "Nord"),
            sample(10, "Sud"),
            sample(20, "sud"),
            sample(30, "Nord"),
        ];
        let value = observe(&docs, 1);
        let rows = &value["samples"];
        for i in 0..4 {
            assert_eq!(rows[i]["active"], 1);
            assert_eq!(rows[i]["unknown"], 1);
        }
        assert!(rows[0]["events"].is_null());
        assert_eq!(rows[1]["events"]["moves"], 1);
        assert_eq!(rows[2]["events"]["moves"], 0);
        assert_eq!(
            rows[3]["events"],
            json!({"moves":1,"returns":1,"uncertain":1})
        );
        for term in ["48391", "Nord", "Sud", "Atelier", "contexte"] {
            assert!(!value.to_string().contains(term));
        }
    }
    #[test]
    fn playback_ambiguous_moved_missing_or_incomplete_rows_break_a_return() {
        for variant in [
            "group",
            "id",
            "duplicate",
            "scope",
            "gap",
            "schema",
            "incomplete",
        ] {
            let mut docs = [sample(0, "Nord"), sample(10, "Sud"), sample(20, "Nord")];
            let grid = &mut docs[1].grid;
            match variant {
                "id" => std::sync::Arc::get_mut(&mut grid.data).unwrap().rows[0][0] = "44".into(),
                "duplicate" => {
                    std::sync::Arc::get_mut(&mut grid.data).unwrap().rows[0][0] = "029".into()
                }
                "group" => {
                    std::sync::Arc::get_mut(&mut grid.data).unwrap().rows[0][2] = "Sud;Nord".into()
                }
                "scope" => grid.meta["scopeVerified"] = json!(false),
                "schema" => grid.meta["schemaFingerprint"] = json!("v2"),
                "gap" => grid.meta["expectedTotal"] = json!(4),
                _ => grid.meta["complete"] = json!(false),
            }
            let v = observe(&docs, 1);
            let samples = &v["samples"];
            if matches!(variant, "duplicate" | "scope" | "gap" | "incomplete") {
                assert_eq!(samples[1]["verified"], false);
            }
            assert!(
                samples[2]["events"].is_null() || samples[2]["events"]["returns"] == 0,
                "{variant}"
            );
        }
    }
}
