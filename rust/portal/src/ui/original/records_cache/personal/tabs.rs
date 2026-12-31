//! Ticket lists and reading state from the active profile. Opening a GLPI tab
//! is a browser read, never a successful side effect of these local operations.
use super::*;
use glpi_pilot::ticket::Search;
mod position;
#[cfg(test)]
mod session;

const STALE: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";

pub(super) fn request(work: &Work<'_>, doc: &mut Value, op: &str, a: &Value) -> Local<Value> {
    // Work::request checks the operator before any source or ticket lookup.
    if op == "workplace.ticket.list" {
        return list(work, doc, a);
    }
    if op == "workplace.ticket.position"
        && work
            .file
            .is_some_and(|f| !f.cached && !f.test_mode && f.browser.is_none())
    {
        return Err(FILE_DETAIL);
    }
    if a["ticketKey"].is_null() {
        return Err(MISSING);
    }
    let i = index(doc, a)?;
    match op {
        "workplace.ticket.position" => {
            let value = position::parse(a.get("position").ok_or("Champ requis : position")?)?;
            doc["tickets"][i]["readingPosition"] = value;
            Ok(json!({"saved":true}))
        }
        "workplace.ticket.close" => {
            let key = &a["ticketKey"];
            let active = doc["activeTicketKey"] == *key;
            let open = doc["openTicketKeys"].as_array_mut().ok_or(BAD)?;
            if let Some(i) = open.iter().position(|k| k == key) {
                open.remove(i);
            }
            if active {
                let next = open.last().cloned().unwrap_or(json!(""));
                doc["activeTicketKey"] = next;
            }
            work.state(doc)
        }
        _ => Err(BAD),
    }
}

fn list(work: &Work<'_>, doc: &Value, a: &Value) -> Local<Value> {
    let query = if a["search"].is_null() {
        ""
    } else {
        field(a, "search", 300, "Champ texte invalide : search")?
    };
    let page = a
        .get("page")
        .map_or(Some(0), Value::as_u64)
        .filter(|n| *n <= 100_000)
        .ok_or("Valeur numérique hors limites : page")? as usize;
    let size = a
        .get("pageSize")
        .map_or(Some(50), Value::as_u64)
        .filter(|n| (1..=100).contains(n))
        .ok_or("Valeur numérique hors limites : pageSize")? as usize;
    let saved = a
        .get("saved")
        .map_or(Some(false), Value::as_bool)
        .ok_or("Choix invalide : saved")?
        || work.file.is_none();
    let search = Search::new(query);
    let mut rows = Vec::with_capacity(size);
    let start = page * size;
    let mut total = 0;
    if saved {
        // Search notes, but keep both notes and drafts out of the list.
        let mut found = doc["tickets"]
            .as_array()
            .ok_or(BAD)?
            .iter()
            .filter(|t| {
                query.is_empty()
                    || search.matches(
                        ["id", "title", "notes"]
                            .into_iter()
                            .filter_map(|k| t[k].as_str()),
                    )
            })
            .collect::<Vec<_>>();
        found.sort_by_cached_key(|r| {
            std::cmp::Reverse((r["pinned"] == true, instant(&r["lastOpenedAt"])))
        });
        total = found.len();
        for row in found.into_iter().skip(start).take(size) {
            rows.push(
                json!({"ticketKey":row["key"],"id":row["id"],"title":row["title"],
            "status":"État à relire","pinned":row["pinned"],"lastReadAt":row["lastReadAt"]}),
            );
        }
    } else {
        if a["revision"] != work.revision {
            return Err(STALE);
        }
        let file = work.file.ok_or(BAD)?;
        let columns = file.mapping.indices(&file.table.headers);
        for (index, row) in file.table.rows().iter().enumerate() {
            if !query.is_empty() && !search.matches(row.iter().map(String::as_str)) {
                continue;
            }
            // Keep the original source index, including repeated or malformed IDs.
            if (start..start + size).contains(&total) {
                let cell = |role: &str| {
                    columns
                        .get(role)
                        .and_then(|&i| row.get(i))
                        .map_or("", String::as_str)
                };
                rows.push(
                    json!({"rowIndex":index,"id":cell("id"),"title":cell("title"),
                 "status":cell("status"),"assignee":cell("assignee"),"due":cell("due")}),
                );
            }
            total += 1;
        }
    }
    Ok(
        json!({"revision":work.revision,"total":total,"page":page,"pageSize":size,"saved":saved,"rows":rows}),
    )
}
