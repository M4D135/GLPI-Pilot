//! Compare a new body (or the merged result of a tab read) against the
//! previous personal receipt. Keep section digests complete even when the
//! per-row receipt reaches the 6.4 limit.
use super::*;
use opening::summary::{change_view, row_fingerprint, section_key};
use serde_json::Map;
use sha2::{Digest, Sha256};
use std::collections::BTreeMap;

#[cfg(test)]
mod tests;

const ROW_LIMIT: usize = 10_000;
const LIMITS: &str = "Les limites d’un ticket personnel sont dépassées.";
const INVALID_ROWS: &str = "Les empreintes détaillées ou la position de lecture sont invalides.";
const INVALID_HASH: &str = "Une empreinte de lecture est invalide.";
const MISMATCH: &str = "L’identité de la fiche ne correspond pas à ce ticket.";

fn append(digest: &mut Sha256, cell: &str) -> Local<()> {
    let length = i32::try_from(cell.len()).map_err(|_| LIMITS)?;
    digest.update(length.to_le_bytes());
    digest.update(cell.as_bytes());
    Ok(())
}

struct Reading {
    sections: Map<String, Value>,
    rows: Map<String, Value>,
    complete: bool,
}

fn fingerprints(detail: &Value) -> Local<Reading> {
    let mut groups = BTreeMap::<String, Sha256>::new();
    let mut rows = Map::new();
    let mut count = 0usize;
    for section in detail["sections"].as_array().ok_or(BAD)? {
        let key = section_key(section);
        let digest = groups.entry(key.clone()).or_default();
        let data = &section["data"];
        append(digest, section["kind"].as_str().ok_or(BAD)?)?;
        for header in data["headers"].as_array().ok_or(BAD)? {
            append(digest, header.as_str().ok_or(BAD)?)?;
        }
        let stored = rows
            .entry(key)
            .or_insert_with(|| Value::Array(Vec::new()))
            .as_array_mut()
            .ok_or(BAD)?;
        for row in data["rows"].as_array().ok_or(BAD)? {
            append(digest, "ROW")?;
            for cell in row.as_array().ok_or(BAD)? {
                append(digest, cell.as_str().ok_or(BAD)?)?;
            }
            if count < ROW_LIMIT {
                stored.push(Value::String(row_fingerprint(row)?));
            }
            count += 1;
        }
        append(
            digest,
            if data["complete"] == true {
                "complete"
            } else {
                "unconfirmed"
            },
        )?;
    }
    if groups.len() > 100 {
        return Err(LIMITS);
    }
    // The row map retains the original group order, including empty groups.
    let mut sections = Map::new();
    for key in rows.keys() {
        if key.encode_utf16().count() > 1000 {
            return Err(INVALID_ROWS);
        }
        let digest = groups.remove(key).ok_or(BAD)?.finalize();
        sections.insert(key.clone(), Value::String(format!("{digest:x}")));
    }
    Ok(Reading {
        sections,
        rows,
        complete: count <= ROW_LIMIT,
    })
}

fn digest(v: &Value) -> Option<&str> {
    v.as_str()
        .filter(|s| s.len() == 64 && s.bytes().all(|c| c.is_ascii_hexdigit()))
}

fn prior(record: &Value) -> Local<()> {
    if let Some(v) = record.get("sectionFingerprints") {
        let sections = v.as_object().ok_or(LIMITS)?;
        if sections.len() > 100 {
            return Err(LIMITS);
        }
        if sections.values().any(|v| digest(v).is_none()) {
            return Err(INVALID_HASH);
        }
    }
    if let Some(v) = record.get("rowFingerprints") {
        let rows = v.as_object().ok_or(INVALID_ROWS)?;
        if rows.len() > 100 {
            return Err(INVALID_ROWS);
        }
        let mut count = 0;
        for (key, value) in rows {
            let hashes = value.as_array().ok_or(INVALID_ROWS)?;
            count += hashes.len();
            if count > ROW_LIMIT
                || key.encode_utf16().count() > 1000
                || hashes.iter().any(|v| digest(v).is_none())
            {
                return Err(INVALID_ROWS);
            }
        }
    }
    Ok(())
}

fn additions(record: &Value, rows: &Map<String, Value>) -> Local<Value> {
    let previous = &record["rowFingerprints"];
    let mut changed = Map::new();
    for (key, values) in rows {
        // HashSet in the reference keeps the first appearance of each new
        // fingerprint. Reordering and repeated rows are not new observations.
        let mut known = previous[key]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(Value::as_str)
            .collect::<BTreeSet<_>>();
        let mut added = Vec::new();
        for v in values.as_array().ok_or(BAD)? {
            if known.insert(v.as_str().ok_or(BAD)?) {
                added.push(v.clone())
            }
        }
        changed.insert(key.clone(), Value::Array(added));
    }
    Ok(Value::Object(changed))
}

pub(super) fn observe(record: &mut Value, detail: &Value) -> Local<Value> {
    let reference = &detail["ticket"];
    if record["id"].as_str().is_none_or(str::is_empty)
        || record["url"].as_str().is_none_or(str::is_empty)
        || reference["id"] != record["id"]
        || reference["url"] != record["url"]
    {
        return Err(MISMATCH);
    }
    if instant(&detail["readAt"]).is_none() {
        return Err(BAD);
    }
    prior(record)?;
    let Reading {
        sections,
        rows,
        complete,
    } = fingerprints(detail)?;
    let previous = &record["sectionFingerprints"];
    let mut added = Vec::new();
    let mut changed = Vec::new();
    let mut stored = Map::new();
    for (key, value) in &sections {
        match previous.get(key) {
            None => added.push(key),
            Some(old) if old != value => changed.push(key),
            _ => {}
        }
        // WorkplaceStore.Validate trims only the keys of SectionFingerprints.
        let cleaned = clean(&Value::String(key.clone()), 1000, false)?;
        if stored.insert(cleaned, value.clone()).is_some() {
            return Err(INVALID_HASH);
        }
    }
    let missing = previous
        .as_object()
        .into_iter()
        .flat_map(|map| map.keys())
        .filter(|key| !sections.contains_key(key.as_str()))
        .collect::<Vec<_>>();
    let has_previous = !record["lastReadAt"].is_null();
    let prior_complete = record
        .get("rowsFullyCompared")
        .map_or(Some(true), Value::as_bool)
        .ok_or(INVALID_ROWS)?;
    let highlights = if has_previous && prior_complete {
        additions(record, &rows)?
    } else {
        json!({})
    };
    let mut changes = json!({"previousReadAt":record["lastReadAt"],"addedSections":added,
        "changedSections":changed,"missingSections":missing,"newOrChangedRows":highlights,
        "rowComparisonComplete":prior_complete && complete,"hasPrevious":has_previous});
    changes["summary"] = change_view(&changes)?["summary"].clone();
    // A caller can now persist these four fields atomically with the body.
    // Nothing above modified the original dossier on a rejected input.
    record["rowFingerprints"] = Value::Object(rows);
    record["rowsFullyCompared"] = json!(complete);
    record["sectionFingerprints"] = Value::Object(stored);
    record["lastReadAt"] = detail["readAt"].clone();
    Ok(changes)
}
