//! Resolve one previously observed document or relation. Never follow a
//! caller-provided address, choose a destination or open a browser here.
use super::*;
use url::Url;

#[cfg(test)]
mod tests;

const DOCUMENT: &str = "workplace.document.download";
const RELATION: &str = "workplace.relation.open";
const NO_DOCUMENT: &str = "Document non observé dans cette fiche.";
const NO_RELATION: &str = "Relation non observée dans cette fiche.";
const OLD_DOCUMENT: &str =
    "La fiche a changé ; actualisez les documents avant de choisir le transfert.";
const OLD_RELATION: &str = "La fiche a changé ; actualisez les relations avant de choisir un lien.";
const OUTSIDE: &str = "Valeur numérique hors limites : index";
const WRONG: &str = "L’identité de la fiche ne correspond pas à ce ticket.";
const FULL: &str = "L’espace personnel contient déjà 500 tickets conservés. Retirez un dossier avant d’en ajouter un.";

// Internal is returned only after updating the in-memory dossier. The other
// variants describe a request for the native host, never a successful transfer.
pub(in crate::ui::original) enum Transfer {
    Internal(Value),
    Relation {
        ticket: Value,
        item: Value,
        target: Url,
    },
    Document {
        ticket: Value,
        item: Value,
        target: Url,
        filename: String,
    },
}

// Windows SaveFileAsync receives a suggestion only, not a path. Apply the
// UTF-16 limit before replacing the invalid Windows file-name characters.
fn suggested(item: &Value) -> Local<String> {
    let title = item["title"].as_str().ok_or(BAD)?;
    if title.is_empty() {
        return Ok(format!(
            "document-{}",
            item["identity"].as_str().ok_or(BAD)?
        ));
    }
    let units = title
        .encode_utf16()
        .take(160)
        .map(|c| {
            if c < 32 || c < 128 && b"\"<>|:/\\?*".contains(&(c as u8)) {
                b'_' as u16
            } else {
                c
            }
        })
        .collect::<Vec<_>>();
    Ok(String::from_utf16_lossy(&units))
}

fn remember(settings: &Value, doc: &mut Value, item: &Value, mut target: Url) -> Local<Value> {
    // WorkValidateReference normalizes numeric IDs (including leading zeros)
    // and rebuilds the query, so the remembered address has an unescaped id.
    let identity = item["identity"].as_str().ok_or(WRONG)?;
    let raw = json!({"id":identity,"url":target.as_str()});
    adapters::reference::installation(&raw, settings)?;
    let id = glpi_pilot::ticket::normalize_id(identity).ok_or(WRONG)?;
    target.set_query(None);
    let key = crate::hash(format!("{}\n{id}", target.as_str()));
    target.set_query(Some(&format!("id={id}")));
    let title = item["title"].as_str().unwrap_or_default();
    let units = title
        .encode_utf16()
        .take(2000)
        .map(|c| {
            if c <= 31 || (127..=159).contains(&c) {
                32
            } else {
                c
            }
        })
        .collect::<Vec<_>>();
    let display = String::from_utf16_lossy(&units);
    let row = json!({"key":key,"id":id,"url":target.as_str(),"title":display.trim()});
    remember_closed(doc, &row)?;
    Ok(json!({"ticketKey":key,"external":false}))
}
pub(super) fn remember_closed(doc: &mut Value, row: &Value) -> Local<()> {
    let key = row["key"].as_str().ok_or(BAD)?;
    let open = doc["openTicketKeys"].as_array().ok_or(BAD)?.clone();
    let tickets = doc["tickets"].as_array_mut().ok_or(BAD)?;
    if let Some(record) = tickets.iter_mut().find(|r| r["key"] == key) {
        // No change to the active tab, last opening, draft, notes or queue.
        record["title"] = row["title"].clone();
    } else {
        if tickets.len() >= 500 {
            let victim = tickets
                .iter()
                .enumerate()
                .filter(|(_, r)| queue::disposable(r, &open))
                .min_by_key(|(_, r)| instant(&r["lastOpenedAt"]))
                .map(|(i, _)| i)
                .ok_or(FULL)?;
            tickets.remove(victim);
        }
        tickets.push(ticket(row));
    }
    Ok(())
}

pub(super) fn request(
    work: &Work<'_>,
    op: &str,
    a: &Value,
    doc: &mut Value,
    details: &Value,
) -> Local<Transfer> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    let (kind, stale, missing) = match op {
        RELATION => ("relation", OLD_RELATION, NO_RELATION),
        DOCUMENT => ("document", OLD_DOCUMENT, NO_DOCUMENT),
        _ => return Err(BAD),
    };
    if let Some(file) = work.file {
        if file.cached {
            return Err(OFFLINE);
        }
        // FileSource forbids downloads. A saved dossier may still contain
        // locally readable relations, checked against the configured site.
        if op == DOCUMENT && !file.test_mode && file.browser.is_none() {
            return Err(FILE_DETAIL);
        }
    }
    if a["ticketKey"].is_null() {
        return Err(MISSING);
    }
    let record = &doc["tickets"][index(doc, a)?];
    let key = record["key"].as_str().ok_or(BAD)?;
    let detail = details.get(key).filter(|v| !v.is_null()).ok_or(NOT_READ)?;
    let ticket = &detail["ticket"];
    if ticket["id"] != record["id"] || ticket["url"] != record["url"] {
        return Err(WRONG);
    }
    let items = detail["observedItems"].as_array().ok_or(BAD)?;
    // Number(index, -1, 0, Max(0, Count - 1)) distinguishes omitted,
    // explicitly invalid, stale and simply unobserved references.
    let position = a
        .get("index")
        .map(|v| {
            v.as_u64()
                .and_then(|n| usize::try_from(n).ok())
                .filter(|&i| i <= items.len().saturating_sub(1))
                .ok_or(OUTSIDE)
        })
        .transpose()?;
    details::current(a, detail, stale)?;
    let item = position
        .and_then(|i| items.get(i))
        .filter(|item| item["kind"] == kind)
        .ok_or(missing)?;
    let target = details::validated(ticket, item)?;
    adapters::reference::installation(ticket, work.settings)?;
    if op == DOCUMENT {
        return Ok(Transfer::Document {
            ticket: ticket.clone(),
            item: item.clone(),
            target,
            filename: suggested(item)?,
        });
    }
    if item["relatedType"] == "ticket" {
        return remember(work.settings, doc, item, target).map(Transfer::Internal);
    }
    Ok(Transfer::Relation {
        ticket: ticket.clone(),
        item: item.clone(),
        target,
    })
}
