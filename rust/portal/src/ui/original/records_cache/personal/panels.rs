//! Selection and merge for a single verified consultation tab. The browser
//! independently revalidates the discovered key/name before reading anything.
use super::*;

#[cfg(test)]
mod tests;

const MISSING_TAB: &str = "Cet onglet n’a pas été découvert dans la fiche. Actualisez la lecture.";
const INVALID_TAB: &str = "L’identité de l’onglet est absente ou invalide. Actualise la fiche.";
const FOREIGN: &str = "L’onglet reçu appartient à un autre ticket.";

fn discovered<'a>(old: &'a Value, key: &str) -> Local<&'a Value> {
    let mut matching = old["tabs"]
        .as_array()
        .ok_or(MISSING_TAB)?
        .iter()
        .filter(|t| t["key"] == key);
    let tab = matching.next().ok_or(MISSING_TAB)?;
    if matching.next().is_some() {
        return Err(MISSING_TAB);
    }
    let name = tab["name"].as_str().ok_or(INVALID_TAB)?;
    if key.trim().is_empty()
        || key.encode_utf16().count() > 2048
        || name.trim().is_empty()
        || name.encode_utf16().count() > 120
    {
        return Err(INVALID_TAB);
    }
    Ok(tab)
}

pub(super) fn select<'a>(old: &'a Value, a: &Value) -> Local<&'a Value> {
    let key = if a["tabKey"].is_null() {
        ""
    } else {
        field(a, "tabKey", 2048, "Champ texte invalide : tabKey")?
    };
    discovered(old, key)
}

fn items<'a>(v: &'a Value, key: &str) -> Local<&'a [Value]> {
    match v.get(key) {
        None => Ok(&[]),
        Some(raw) => raw.as_array().map(Vec::as_slice).ok_or(BAD),
    }
}

fn tabs(old: &Value, updated: &[Value], key: &str) -> Local<Vec<Value>> {
    let known = items(old, "tabs")?;
    let mut out = Vec::with_capacity(known.len() + updated.len());
    for tab in known {
        if let Some(new) = updated.iter().find(|t| t["key"] == tab["key"]) {
            let mut observed = super::select(
                new,
                &["key", "name", "selector", "category", "isActive", "loaded"],
            );
            observed["loaded"] =
                json!(new["loaded"] == true || (tab["loaded"] == true && tab["key"] != key));
            out.push(observed);
        } else {
            out.push(tab.clone());
        }
    }
    out.extend(
        updated
            .iter()
            .filter(|new| known.iter().all(|t| t["key"] != new["key"]))
            .cloned(),
    );
    Ok(out)
}

pub(super) fn merge(old: &Value, tab: &Value, part: &Value) -> Local<Option<Value>> {
    let key = tab["key"].as_str().ok_or(INVALID_TAB)?;
    // Never let a selector supplied by the caller decide what to replace.
    let known = discovered(old, key)?;
    if tab != known {
        return Err(MISSING_TAB);
    }
    let selector = known["selector"].as_str().ok_or(INVALID_TAB)?;
    for prop in ["id", "url"] {
        if old["ticket"][prop].as_str().is_none_or(str::is_empty)
            || part["ticket"][prop] != old["ticket"][prop]
        {
            return Err(FOREIGN);
        }
    }
    let updated = items(part, "tabs")?;
    if !updated
        .iter()
        .any(|t| t["key"] == key && t["loaded"] == true)
    {
        return Ok(None);
    }
    // A selector may identify an older incarnation of the same tab.
    // Keep every other body, observation and extraction timestamp untouched.
    let replace = |list: &str, id: &str, sel: &str| -> Local<Vec<Value>> {
        let retained = items(old, list)?.iter().filter(|v| {
            v[id].as_str().unwrap_or_default() != key
                && v[sel].as_str().unwrap_or_default() != selector
        });
        Ok(retained.chain(items(part, list)?).cloned().collect())
    };
    let sections = replace("sections", "tabKey", "tabSelector")?;
    let observed = replace("observedItems", "sourceTabKey", "sourceTabSelector")?;
    let mut seen = BTreeSet::new();
    let warnings = items(old, "warnings")?
        .iter()
        .chain(items(part, "warnings")?)
        .filter_map(Value::as_str)
        .filter(|s| seen.insert(*s))
        .take(200)
        .collect::<Vec<_>>();
    let title = part["title"]
        .as_str()
        .filter(|s| !s.is_empty())
        .unwrap_or_else(|| old["title"].as_str().unwrap_or_default());
    if instant(&part["readAt"]).is_none() {
        return Err(BAD);
    }
    Ok(Some(
        json!({"ticket":old["ticket"],"title":title,"readAt":part["readAt"],
        "sections":sections,"observedItems":observed,"tabs":tabs(old,updated,key)?,"warnings":warnings}),
    ))
}

// WorkAcceptDetail retains only the *previous* body's evidence after a tab
// read. A confirmed library copy may adopt the local comparison context,
// never the modification date or read time of the new observation.
pub(super) fn retained(
    version: &Value,
    from_library: bool,
    read_at: &Value,
    source: &Value,
    merged: &Value,
) -> Local<Value> {
    if version.is_null() {
        return Ok(Value::Null);
    }
    if !version.is_object() {
        return Err(BAD);
    }
    let mut retained = version.clone();
    if from_library {
        if retained["mainReadAt"].is_null() {
            retained["mainReadAt"] = read_at.clone();
        }
        if !source.is_null() {
            if source["ticketKey"] != version["ticketKey"] {
                return Err(FOREIGN);
            }
            retained["context"] = source["context"].clone();
            retained["rowFingerprint"] = source["rowFingerprint"].clone();
        }
    }
    let sections = items(merged, "sections")?;
    retained["mainReadComplete"] = json!(
        version["mainReadComplete"] == true
            && !sections.is_empty()
            && sections.iter().all(|s| s["data"]["complete"] == true)
    );
    Ok(retained)
}
