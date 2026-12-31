//! Local cancellation and manual acknowledgement of workplace action receipts.
//! A review never sends an action, rereads a ticket, or turns a pending or
//! uncertain outcome into a verified one.
use super::*;

#[cfg(test)]
mod tests;

const CONFIRM: &str = "Confirmez la vérification manuelle dans GLPI.";
const UNKNOWN: &str = "Reçu introuvable.";
const MULTIPLE: &str = "Sequence contains more than one matching element";
const OVERFLOW: &str =
    "Le registre des reçus dépasse sa limite ; aucun nouvel envoi n’est autorisé.";

// No dossier, receipt registry, active list or form inspection is required.
// The host discards only its ephemeral preview(s). Keep the key borrowed:
// it is never included in the command result or the personal registry.
pub(super) fn invalidate(
    role: Role,
    a: &Value,
    discard: impl FnOnce(Option<&str>),
) -> Local<Value> {
    if role == Role::User {
        return Err(DENIED);
    }
    let key = if a["token"].is_null() {
        ""
    } else {
        field(a, "token", 64, "Champ texte invalide : token")?
    };
    discard((!key.is_empty()).then_some(key));
    Ok(json!({"invalidated":true}))
}

// The caller commits the updated private registry under its original site,
// role and generation lock before returning this result to the WebView.
pub(super) fn review(
    work: &Work<'_>,
    a: &Value,
    doc: &Value,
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
    match a.get("confirmed") {
        Some(Value::Bool(true)) => {}
        None | Some(Value::Bool(false)) => return Err(CONFIRM),
        _ => return Err("Choix invalide : confirmed"),
    }

    // WorkReceipts validates the whole journal first. The 6.4 predicate
    // short-circuits on TicketKey before it even parses receiptId.
    let rows = registry
        .get_mut("receipts")
        .ok_or("Le registre des reçus est illisible.")?;
    let receipts = adapters::validation::receipts(rows, key)?;
    if receipts.is_empty() {
        return Err(UNKNOWN);
    }
    let id = if a["receiptId"].is_null() {
        ""
    } else {
        field(a, "receiptId", 64, "Champ texte invalide : receiptId")?
    };
    let mut matched = receipts.into_iter().filter(|row| row["id"] == id);
    let mut result = matched.next().ok_or(UNKNOWN)?;
    if matched.next().is_some() {
        return Err(MULTIPLE);
    }
    let index = rows
        .as_array()
        .ok_or(BAD)?
        .iter()
        .position(|row| row["ticketKey"] == key && row["id"] == id)
        .ok_or(UNKNOWN)?;
    let reviewed = Value::String(cache::source::stamp(work.now));
    let old = rows[index]
        .as_object_mut()
        .ok_or(BAD)?
        .insert("reviewedAt".into(), reviewed.clone());
    // An extra timestamp can cross the journal byte budget. Recheck with the
    // same serializer and restore the old field on failure, even if missing.
    // The impossible empty ticket key prevents cloning another projection.
    if adapters::validation::receipts(rows, "").is_err() {
        let row = rows[index].as_object_mut().ok_or(BAD)?;
        if let Some(value) = old {
            row.insert("reviewedAt".into(), value);
        } else {
            row.remove("reviewedAt");
        }
        return Err(OVERFLOW);
    }
    result["reviewedAt"] = reviewed;
    Ok(result)
}
