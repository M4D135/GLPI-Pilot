//! Local action profile catalogue for the original workplace. This module
//! neither discovers forms nor sends actions. "canWrite" is a source-state
//! indicator. It cannot authorize a preview or a submission.
use super::*;

pub(super) mod reference;
#[cfg(test)]
mod tests;
pub(super) mod validation;

const READ: &str = "workplace.actions.get";
const SAVE: &str = "workplace.actions.adapter.save";
const REMOVE: &str = "workplace.actions.adapter.remove";
const INSPECT: &str = "Inspectez le formulaire de ce ticket avant de mémoriser son adaptateur.";
const INFO: &[&str] = &["key", "name", "kind"];

pub(super) fn adapter_key(a: &Value) -> Local<&str> {
    if a["adapterKey"].is_null() {
        return Ok("");
    }
    field(a, "adapterKey", 100, "Champ texte invalide : adapterKey")
}

// Only a host-bound inspection may supply candidates. Match the dictionary
// ordering of 6.4 and keep no more than its first 100 inspected forms.
pub(super) fn candidates<'a>(inspection: &'a Value, key: &str) -> Local<Option<Vec<&'a Value>>> {
    if inspection["ticketKey"] != key {
        return Ok(None);
    }
    let rows = inspection["candidates"].as_array().ok_or(BAD)?;
    let mut list = Vec::new();
    let mut positions = BTreeMap::new();
    for row in rows.iter().take(100) {
        let adapter = row["adapter"]["key"].as_str().ok_or(validation::INVALID)?;
        if let Some(&i) = positions.get(adapter) {
            list[i] = row;
        } else {
            positions.insert(adapter, list.len());
            list.push(row);
        }
    }
    Ok(Some(list))
}

fn public_candidate(candidate: &Value) -> Local<Value> {
    let mut out = select(&candidate["adapter"], INFO);
    let choices = candidate["choices"].as_array().ok_or(validation::INVALID)?;
    out["choices"] = Value::Array(
        choices
            .iter()
            .map(|item| select(item, &["value", "label"]))
            .collect(),
    );
    for name in ["currentValue", "otherFields"] {
        out[name] = Value::from(candidate[name].as_str().ok_or(validation::INVALID)?);
    }
    Ok(out)
}

// The host must persist the resulting private registry atomically before
// returning a successful mutation, and discard inspections on session change.
pub(super) fn request(
    work: &Work<'_>,
    op: &str,
    a: &Value,
    doc: &Value,
    session: &Value,
    inspection: &Value,
    registry: &mut Value,
) -> Local<Value> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    if let Some(file) = work.file {
        if file.cached {
            return Err(OFFLINE);
        }
        if !file.test_mode && file.browser.is_none() {
            return Err(FILE_DETAIL);
        }
    }
    if a["ticketKey"].is_null() {
        return Err(MISSING);
    }
    let record = &doc["tickets"][index(doc, a)?];
    let key = record["key"].as_str().ok_or(BAD)?;
    let inspected = candidates(inspection, key)?;
    let learned = if op == SAVE {
        let selected = adapter_key(a)?;
        let found = inspected
            .as_ref()
            .and_then(|list| list.iter().find(|row| row["adapter"]["key"] == selected))
            .ok_or(INSPECT)?;
        Some(&found["adapter"])
    } else {
        None
    };
    let site = reference::installation(record, work.settings)?;
    let learned = learned
        .map(|adapter| validation::profile(adapter, Some(&site)))
        .transpose()?;
    let removed = if op == REMOVE {
        Some(adapter_key(a)?)
    } else {
        None
    };
    let mut saved = validation::profiles(&registry["adapters"])?;
    match op {
        SAVE => {
            let adapter = learned.ok_or(INSPECT)?;
            saved.retain(|item| {
                item["installation"] != site
                    || item["kind"] != adapter["kind"]
                    || item["formSelector"] != adapter["formSelector"]
            });
            saved.push(adapter);
            validation::budget(&saved)?;
        }
        REMOVE => {
            let key = removed.ok_or(BAD)?;
            saved.retain(|item| item["installation"] != site || item["key"] != key);
        }
        READ => {}
        _ => return Err(BAD),
    }
    // Complete validation before replacing the registry. Never erase a
    // malformed profile or overwrite an unreadable action journal.
    let receipts = validation::receipts(&registry["receipts"], key)?;
    let adapters = saved
        .iter()
        .filter(|item| item["installation"] == site)
        .map(|row| select(row, INFO))
        .collect::<Vec<_>>();
    let candidates = inspected
        .map(|items| {
            items
                .into_iter()
                .map(public_candidate)
                .collect::<Local<Vec<_>>>()
        })
        .transpose()?;
    if op != READ {
        registry["adapters"] = Value::Array(saved);
    }
    Ok(
        json!({"adapters":adapters,"candidates":candidates,"receipts":receipts,
        "legacyReceipt":record["lastActionReceipt"].as_str().unwrap_or_default(),
        "canWrite":reference::can_write(work,session)}),
    )
}
