//! C# 6.4 saved selections describe filters, never the current tickets.
//! Keep insertion order for display. Only use the canonical form for equality.
use super::{BTreeSet, INVALID, Local, MISSING, MODELS, Value, array, json, layout, store};
use glpi_pilot::copies::lists::mapping::category_key;
const SCOPE: &str =
    "La sélection doit contenir au maximum 64 équipes ou groupes et une identité valide.";
const COUNT: &str = "Un périmètre accepte au maximum 12 filtres.";
const FILTER: &str = "Un filtre du dashboard est invalide.";
const DATE: &str = "Un filtre de dates demande deux dates ISO valides, dans l’ordre chronologique.";
const DESC: &str =
    "Les sous-catégories nécessitent une catégorie valide, dont chaque niveau est séparé par >.";

fn default_text<'a>(
    v: &'a Value,
    k: &str,
    fallback: &'a str,
    limit: usize,
    err: &'static str,
) -> Local<&'a str> {
    v.get(k)
        .map_or(Some(fallback), Value::as_str)
        .filter(|s| s.encode_utf16().count() <= limit)
        .ok_or(err)
}
fn request_text<'a>(a: &'a Value, name: &str, limit: usize, err: &'static str) -> Local<&'a str> {
    if a[name].is_null() {
        Ok("")
    } else {
        default_text(a, name, "", limit, err)
    }
}
fn items<'a>(v: &'a Value, k: &str, n: usize, err: &'static str) -> Local<&'a [Value]> {
    v.get(k)
        .map_or(Some(&[][..]), |s| s.as_array().map(Vec::as_slice))
        .filter(|s| s.len() <= n)
        .ok_or(err)
}
fn checked_filter(f: &Value) -> Local<Value> {
    let kind = default_text(f, "kind", "distribution", 32, FILTER)?;
    let source = default_text(f, "sourceKey", "", 120, FILTER)?;
    let value = default_text(f, "value", "", 2000, FILTER)?;
    let end = default_text(f, "value2", "", 2000, FILTER)?;
    let choices = items(
        f,
        "values",
        if kind == "matrix-row" && source == "group-status" {
            2048
        } else {
            32
        },
        FILTER,
    )?;
    let flag = |name: &str| {
        f.get(name)
            .map_or(Some(false), Value::as_bool)
            .ok_or(FILTER)
    };
    let exclude = flag("exclude")?;
    let descendants = flag("includeDescendants")?;
    if source.trim().is_empty()
        || !matches!(kind, "distribution" | "matrix-row" | "metric" | "date")
        || !choices.is_empty() && !matches!(kind, "distribution" | "matrix-row")
        || choices.iter().any(|x| {
            x.as_str()
                .is_none_or(|s| s.trim().is_empty() || s.encode_utf16().count() > 2000)
        })
    {
        return Err(FILTER);
    }
    if kind == "date" {
        let date = |s: &str| {
            chrono::NaiveDate::parse_from_str(s, "%Y-%m-%d")
                .ok()
                .filter(|d| d.to_string() == s && !s.starts_with("0000") && s.len() == 10)
                .ok_or(DATE)
        };
        if !matches!(
            source,
            "created" | "updated" | "resolved" | "closed" | "due"
        ) || date(value)? > date(end)?
        {
            return Err(DATE);
        }
    }
    if descendants {
        let bad = |s: &str| s.split('>').any(|x| x.trim().is_empty());
        if kind != "distribution"
            || !matches!(source, "category" | "active-category")
            || if choices.is_empty() {
                bad(value)
            } else {
                choices.iter().any(|v| v.as_str().is_none_or(bad))
            }
        {
            return Err(DESC);
        }
    }
    Ok(
        json!({"kind":kind,"sourceKey":source,"value":value,"value2":end,"values":choices,"exclude":exclude,"includeDescendants":descendants}),
    )
}
pub(super) fn normalized(s: &Value) -> Local<Value> {
    if !s.is_object() {
        return Err(SCOPE);
    }
    let mut keys = vec![];
    let mut seen = BTreeSet::new();
    for v in items(s, "focusKeys", 64, SCOPE)? {
        let k = v
            .as_str()
            .filter(|k| !k.trim().is_empty() && k.encode_utf16().count() <= 1200)
            .ok_or(SCOPE)?;
        if seen.insert(k) {
            keys.push(k)
        }
    }
    let technician = default_text(s, "technicianKey", "", 300, SCOPE)?;
    let filters = items(s, "crossFilters", 12, COUNT)?
        .iter()
        .map(checked_filter)
        .collect::<Local<Vec<_>>>()?;
    Ok(json!({"focusKeys":keys,"technicianKey":technician,"crossFilters":filters}))
}
pub(super) fn canonical(filters: &[Value]) -> Local<Vec<Value>> {
    if filters.len() > 12 {
        return Err(COUNT);
    }
    let mut unique = std::collections::BTreeMap::new();
    for f in filters {
        let mut item = checked_filter(f)?;
        if matches!(item["kind"].as_str(), Some("distribution" | "matrix-row")) {
            let hierarchical = item["includeDescendants"] == true;
            let values = array(&item["values"])?;
            let fallback = [item["value"].clone()];
            let values = if values.is_empty() {
                &fallback[..]
            } else {
                values
            };
            let folded = values
                .iter()
                .map(|v| category_key(v.as_str().unwrap_or_default(), hierarchical))
                .collect::<BTreeSet<_>>();
            item["values"] = json!(folded);
        }
        if item["kind"] != "date" {
            item["value"] = json!("");
            item["value2"] = json!("");
        }
        unique.insert(item.to_string(), item);
    }
    Ok(unique.into_values().collect())
}
fn comparable(s: &Value) -> Local<Value> {
    let mut next = normalized(s)?;
    next["focusKeys"]
        .as_array_mut()
        .ok_or(SCOPE)?
        .sort_by(|a, b| a.as_str().cmp(&b.as_str()));
    next["crossFilters"] = json!(canonical(array(&next["crossFilters"])?)?);
    Ok(next)
}
pub(super) fn target_group(a: &Value) -> Local<String> {
    let key = request_text(a, "businessView", 40, "Champ texte invalide : businessView")?;
    let group = if key.is_empty() {
        if a["personal"] == true {
            "personalLayout".into()
        } else {
            "layout".into()
        }
    } else {
        let group = format!("business-{key}");
        if !MODELS.iter().any(|b| b["id"] == group) {
            return Err("Rubrique de pilotage inconnue.");
        }
        group
    };
    if a.get("personal").is_some_and(|p| !p.is_boolean()) {
        return Err("Choix invalide : personal");
    }
    Ok(group)
}
fn locate(a: &Value, settings: &Value) -> Local<(String, Value, usize)> {
    let group = target_group(a)?;
    let target = layout(settings, &group)?;
    let requested = request_text(a, "boardId", 96, "Champ texte invalide : boardId")?;
    let id = if requested.is_empty() {
        target["activeBoardId"].as_str().ok_or(MISSING)?
    } else {
        requested
    };
    let position = array(&target["boards"])?
        .iter()
        .position(|b| b["id"] == id)
        .ok_or(MISSING)?;
    Ok((group, target, position))
}
pub(in crate::ui::original) fn read(a: &Value, s: &Value) -> Local<Value> {
    let (_, target, pos) = locate(a, s)?;
    let b = &target["boards"][pos];
    if !b["savedSelection"].is_null() && !b["savedSelection"].is_object() {
        return Err("Sélection enregistrée invalide.");
    }
    Ok(json!({"selection":b["savedSelection"],"boardId":b["id"]}))
}
pub(in crate::ui::original) fn remember(a: &Value, s: &mut Value, rev: u64) -> Local<Value> {
    let (group, mut target, pos) = locate(a, s)?;
    let chosen = a.get("selection").ok_or("Argument requis : selection")?;
    if chosen.is_null() {
        return Err("Données absentes ou illisibles.");
    }
    let selection = normalized(chosen)?;
    let before = &target["boards"][pos]["savedSelection"];
    let changed = before.is_null() || comparable(before)? != comparable(&selection)?;
    if changed {
        target["boards"][pos]["savedSelection"] = selection;
        let mut next = s.clone();
        store(&mut next, &group, &target)?;
        if next["dashboard"].to_string().len() > super::MAX {
            return Err(INVALID);
        }
        *s = next;
    }
    Ok(json!({"saved":changed,"revision":rev,"settings":s}))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn board_changes_preserve_the_source_revision_like_the_session_runtime() {
        let cases: Value = serde_json::from_str(include_str!(
            "../../../../../../parity/selection-session.json"
        ))
        .unwrap();
        let mut settings = crate::ui::original::preferences::defaults();
        assert_eq!(cases.as_array().unwrap().len(), 8);
        for case in cases.as_array().unwrap() {
            assert_eq!(case["delta"], 0);
            if case.get("keys").is_none() {
                continue;
            }
            let args = json!({"businessView":"groups","selection":{"focusKeys":case["keys"]}});
            let reply = remember(&args, &mut settings, 11).unwrap();
            assert_eq!(reply["saved"], case["saved"]);
            assert_eq!(reply["revision"], 11);
            assert_eq!(
                read(&args, &settings).unwrap()["selection"]["focusKeys"],
                case["selection"]
            );
        }
    }
    #[test]
    fn actual_get_and_remember_handlers_match_the_640_fixture() {
        let cases: Value = serde_json::from_str(include_str!(
            "../../../../../../parity/selection-saved.json"
        ))
        .unwrap();
        let mut s = crate::ui::original::preferences::defaults();
        let mut rev = 1;
        for c in cases.as_array().unwrap() {
            let a = &c["request"];
            let old = s.clone();
            let result = if a.get("selection").is_some() {
                remember(a, &mut s, rev)
            } else {
                read(a, &s)
            };
            assert_eq!(
                json!(result.as_ref().err().copied().unwrap_or("")),
                c["error"],
                "{a}"
            );
            if let Ok(mut r) = result {
                if r.get("saved").is_some() {
                    assert_eq!(r["settings"], s);
                    r["settings"] = json!({});
                    rev = r["revision"].as_u64().unwrap();
                }
                assert_eq!(r, c["result"], "{a}");
            }
            if c["result"]["saved"] != true {
                assert_eq!(s, old);
            }
            assert_eq!(rev, c["revision"]);
        }
    }
}
