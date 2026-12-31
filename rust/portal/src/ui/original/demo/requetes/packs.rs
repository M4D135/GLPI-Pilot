//! Immutable preview of the merged library. It can only be committed once.
use super::super::{config, team};
use super::*;
const EXPIRED: &str = "L’aperçu d’import est périmé. Prévisualisez à nouveau le pack.";
const TOO_BIG: &str = "Le pack de requêtes dépasse 2 Mio.";
const EMPTY_PACK: &str =
    "Pack métier au format 1, nommé et contenant au moins une requête attendu.";
pub(super) struct Preview {
    id: String,
    before: Vec<Value>,
    after: Vec<Value>,
}
pub(super) fn merge_pack(library: &[Value], pack: &Value) -> Local<(Vec<Value>, Value)> {
    merge_checked(
        library,
        pack,
        &mut Diagnostic::default(),
        Vocabulary::Compatible,
    )
}
fn merge_checked(
    library: &[Value],
    pack: &Value,
    diagnostic: &mut Diagnostic,
    vocabulary: Vocabulary,
) -> Local<(Vec<Value>, Value)> {
    let name = pack["Name"].as_str().ok_or(EMPTY_PACK)?;
    let description = q_str(pack, "Description", "").map_err(|_| EMPTY_PACK)?;
    let source = pack["Queries"].as_array().ok_or(EMPTY_PACK)?;
    if let Some(date) = pack.get("ExportedAt") {
        chrono::DateTime::parse_from_rfc3339(date.as_str().ok_or(EMPTY_PACK)?)
            .map_err(|_| EMPTY_PACK)?;
    }
    if pack.get("Version").is_some_and(|v| *v != 1)
        || !valid_text(name, 120, false, false)
        || !valid_text(&description, 2000, true, true)
        || source.is_empty()
    {
        return Err("Pack métier au format 1, nommé et contenant au moins une requête attendu.");
    }
    if source.len() > MAX_QUERIES {
        return Err("La bibliothèque doit contenir au maximum 128 requêtes.");
    }
    // Validate the entire incoming library before attempting an insertion
    // or a collision rename; an invalid late entry cannot replace the preview.
    let mut definitions = Vec::with_capacity(source.len());
    let mut seen = HashSet::new();
    for raw in source {
        if raw.is_null() {
            return Err("La bibliothèque contient une requête absente.");
        }
        let def = parse_query(&super::super::config::convert(raw, false))?;
        validate_definition(&def, diagnostic, vocabulary)?;
        if !seen.insert(def.id.to_ascii_lowercase()) {
            return Err("Chaque requête doit avoir un identifiant unique dans la bibliothèque.");
        }
        definitions.push(def);
    }
    let mut next = library.to_vec();
    let mut names = vec![];
    let (mut identical, mut conflicts) = (0, 0);
    for mut def in definitions {
        if let Some(old) = next.iter().find(|q| {
            q["id"]
                .as_str()
                .is_some_and(|id| id.eq_ignore_ascii_case(&def.id))
        }) {
            if parse_query(old)?.to_value() == def.to_value() {
                identical += 1;
                continue;
            }
            conflicts += 1;
            def.id = super::super::team::guid()?;
            def.name.push_str(" · import");
            while def.name.encode_utf16().count() > 120 {
                def.name.pop();
            }
            def.name = def.name.replace('\u{fffd}', " ").trim().to_owned();
        }
        if next.len() >= MAX_QUERIES {
            return Err(
                "L’import dépasserait 128 requêtes. Aucun ajout n’a été appliqué ; libérez de la place ou importez un pack plus petit.",
            );
        }
        names.push(def.name.clone());
        def.clean_labels()?;
        next.push(def.to_value());
    }
    Ok((
        next,
        json!({"name":name,"description":description,"added":names.len(),"identical":identical,"conflicts":conflicts,"names":names}),
    ))
}

fn exported(library: &[Value], category: &str, builtin: bool) -> Local<Value> {
    let entries = library
        .iter()
        .filter(|q| category.is_empty() || q["category"] == category)
        .map(|q| config::convert(q, true))
        .collect::<Vec<_>>();
    if entries.is_empty() {
        return Err(if builtin {
            "Pack métier inconnu."
        } else {
            EMPTY_PACK
        });
    }
    let name = if category.is_empty() {
        "Bibliothèque GLPI Pilot"
    } else {
        category
    };
    let detail = if builtin {
        format!(
            "Modèles de requêtes du métier « {name} ». Champs et échantillons contrôlés à chaque prévisualisation."
        )
    } else {
        String::new()
    };
    Ok(
        json!({"Version":1,"Name":name,"Description":detail,"ExportedAt":team::stamp(),"Queries":entries}),
    )
}
fn within_depth(v: &Value, d: u8) -> bool {
    match v {
        Value::Array(a) => d > 0 && a.iter().all(|v| within_depth(v, d - 1)),
        Value::Object(o) => d > 0 && o.values().all(|v| within_depth(v, d - 1)),
        _ => true,
    }
}
impl State {
    pub(in crate::ui::original) fn export_pack(&self, a: &Value) -> Local<(Vec<u8>, usize)> {
        let category = text_arg(a, "category", 80)?.unwrap_or("");
        let pack = exported(&self.queries, category, false)?;
        let bytes = serde_json::to_vec_pretty(&pack).map_err(|_| EMPTY_PACK)?;
        if bytes.len() > 2 * 1024 * 1024 {
            return Err(TOO_BIG);
        }
        Ok((bytes, pack["Queries"].as_array().ok_or(EMPTY_PACK)?.len()))
    }
    pub(in crate::ui::original) fn preview_pack(
        &mut self,
        a: &Value,
        data: Option<&[u8]>,
    ) -> Local<Value> {
        self.diagnostic.0 = None;
        let name = text_arg(a, "builtIn", 120)?.unwrap_or("");
        let pack = if name.is_empty() {
            let Some(bytes) = data else {
                return Ok(json!({"cancelled":true}));
            };
            if bytes.len() > 2 * 1024 * 1024 {
                return Err(TOO_BIG);
            }
            let bytes = bytes.strip_prefix(&[0xef, 0xbb, 0xbf]).unwrap_or(bytes);
            let pack: Value = serde_json::from_slice(bytes).map_err(|_| EMPTY_PACK)?;
            if pack.is_null() {
                return Err("Pack vide.");
            }
            if !within_depth(&pack, 24) {
                return Err(EMPTY_PACK);
            }
            pack
        } else {
            exported(&source::defaults(), name, true)?
        };
        let (after, mut info) = merge_checked(
            &self.queries,
            &pack,
            &mut self.diagnostic,
            Vocabulary::Published,
        )?;
        let id = team::guid()?;
        info["previewId"] = json!(id);
        self.preview = Some(Preview {
            id,
            before: self.queries.clone(),
            after,
        });
        Ok(info)
    }
    pub(in crate::ui::original) fn commit_pack(&mut self, a: &Value) -> Local<Value> {
        let p = self.preview.as_ref().ok_or(EXPIRED)?;
        if Some(p.id.as_str()) != text_arg(a, "previewId", 96)? || self.queries != p.before {
            return Err(EXPIRED);
        }
        let next = self.preview.take().ok_or(EXPIRED)?.after;
        let added = next.len() - self.queries.len();
        self.queries = next;
        self.run = None;
        Ok(json!({"added":added}))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn corrupt_over_limit_and_replaced_previews_leave_the_library_untouched() {
        let mut state = State::original();
        let initial = state.library().to_vec();
        let args = json!({});
        let file = |v: &Value| serde_json::to_vec(v).unwrap();
        let raw = exported(&initial, "Villes", false).unwrap();
        let mut bytes = vec![239, 187, 191];
        bytes.extend(file(&raw));
        let first = state.preview_pack(&args, Some(&bytes)).unwrap();
        let mut deep = json!({});
        for _ in 0..24 {
            deep = json!([deep]);
        }
        let mut nested = raw.clone();
        nested["unknown"] = deep;
        let mut wrong = raw.clone();
        wrong["Queries"][0]["Id"] = json!("../../");
        let mut duplicate = raw.clone();
        duplicate["Queries"][1] = duplicate["Queries"][0].clone();
        for bad in [
            vec![0; 2 * 1024 * 1024 + 1],
            b"[".to_vec(),
            b"null".to_vec(),
            file(&nested),
            file(&wrong),
            file(&duplicate),
        ] {
            assert!(state.preview_pack(&args, Some(&bad)).is_err());
            assert_eq!(state.library(), initial);
        }
        let next = state
            .preview_pack(&json!({"builtIn":"Villes"}), None)
            .unwrap();
        assert_ne!(first["previewId"], next["previewId"]);
        assert_eq!(state.commit_pack(&first), Err(EXPIRED));
        let mut changed = initial.clone();
        changed.pop();
        state.refresh(Some(changed.clone())).unwrap();
        assert_eq!(state.commit_pack(&next), Err(EXPIRED));
        assert_eq!(state.library(), changed);
    }
    #[test]
    fn published_packs_agree_on_export_collisions_cancellation_stale_commit_and_replay() {
        let data: Value =
            serde_json::from_str(include_str!("../../../../../../parity/packs-session.json"))
                .unwrap();
        let mut state = State::original();
        for case in data["exported"].as_array().unwrap() {
            let result = state.export_pack(case);
            if let Some(e) = case["error"].as_str() {
                assert_eq!(result.err(), Some(e));
                continue;
            }
            let (bytes, n) = result.unwrap();
            let mut payload: Value = serde_json::from_slice(&bytes).unwrap();
            let date = payload
                .as_object_mut()
                .unwrap()
                .remove("ExportedAt")
                .unwrap();
            assert!(chrono::DateTime::parse_from_rfc3339(date.as_str().unwrap()).is_ok());
            if !case["pack"].is_null() {
                assert_eq!(n, 11);
                assert_eq!(payload, case["pack"]);
            } else {
                assert_eq!(n, 80);
                assert_eq!(case["result"]["cancelled"], true);
            }
        }
        let bytes = serde_json::to_vec(&data["packIn"]).unwrap();
        let mut delta = 0;
        let mut id = Value::Null;
        for (i, c) in data["calls"].as_array().unwrap().iter().enumerate() {
            if i == 7 {
                state
                    .with_source(
                        None,
                        &Default::default(),
                        &json!({}),
                        "queries.save",
                        &json!({"query":data["query"]}),
                        delta,
                    )
                    .unwrap();
                delta += 1;
            }
            let key = c["key"].as_str().unwrap();
            let commit = c["action"] == "commit";
            let before = state.queries.clone();
            let result = if commit {
                let target = if c["stale"] == true {
                    json!("autre")
                } else {
                    id.clone()
                };
                state.commit_pack(&json!({"previewId":target}))
            } else {
                let builtin = if matches!(key, "cancel" | "file") {
                    ""
                } else {
                    key
                };
                state.preview_pack(
                    &json!({"builtIn":builtin}),
                    (key == "file").then_some(bytes.as_slice()),
                )
            };
            let mut events = vec![];
            match result {
                Err(e) => assert_eq!(e, c["error"], "case {i}"),
                Ok(mut answer) => {
                    if let Some(p) = answer.get_mut("previewId") {
                        assert!(guid_id(p.as_str().unwrap()));
                        id = p.clone();
                        *p = json!("checked");
                    }
                    if commit {
                        if before != state.queries {
                            delta += 1;
                        }
                        events.extend(
                            changes("queries.import.commit")
                                .iter()
                                .copied()
                                .filter(|t| *t != "session.changed" || before != state.queries),
                        );
                    }
                    assert_eq!(answer, c["answer"], "case {i}");
                }
            }
            assert_eq!(c["events"], json!(events));
            assert_eq!(c["count"], state.queries.len());
            assert_eq!(c["tail"], state.queries.last().unwrap()["name"]);
            assert_eq!(c["delta"], delta);
        }
    }
}
