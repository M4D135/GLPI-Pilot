//! Read an already verified local TicketDetailResult. No cache lookup by path,
//! network call or automatic reading of an absent ticket is allowed here.
use super::*;
use glpi_pilot::ticket::treatment::contains;
pub(super) mod dates;
mod guide;
pub(super) mod page;
#[cfg(test)]
mod session;

const STALE: &str =
    "La fiche a changé ; actualisez la rubrique avant de consulter son texte complet.";
const WRONG: &str = "L’identité de la fiche ne correspond pas à ce ticket.";
const TRUNCATED: &str = "… [texte tronqué dans cet aperçu]";

pub(super) fn request(
    role: Role,
    op: &str,
    a: &Value,
    doc: &Value,
    details: &Value,
    changes: &Value,
) -> Local<Value> {
    if role == Role::User {
        return Err(DENIED);
    }
    if a["ticketKey"].is_null() {
        return Err(MISSING);
    }
    let i = index(doc, a)?;
    let ticket = &doc["tickets"][i];
    let key = ticket["key"].as_str().ok_or(BAD)?;
    let detail = details.get(key).filter(|v| !v.is_null()).ok_or(NOT_READ)?;
    let reference = &detail["ticket"];
    // The host checks installation, operator, profile and trust before loading.
    // Refuse a stale cache map pointing at a different ticket nonetheless.
    if reference["id"] != ticket["id"] || reference["url"] != ticket["url"] {
        return Err(WRONG);
    }
    let sections = array(&detail["sections"])?;
    match op {
        "workplace.ticket.section" => page::section(a, sections, &detail["readAt"], &changes[key]),
        "workplace.ticket.cell" => cell(a, sections, &detail["readAt"]),
        "workplace.ticket.search" => search(a, sections),
        _ => Err(BAD),
    }
}

fn array(v: &Value) -> Local<&[Value]> {
    v.as_array().map(Vec::as_slice).ok_or(BAD)
}
fn at(row: &[Value], i: usize) -> &str {
    row.get(i).and_then(Value::as_str).unwrap_or_default()
}
fn text<'a>(a: &'a Value, k: &str) -> Local<&'a str> {
    if a[k].is_null() {
        return Ok("");
    }
    let (limit, error) = match k {
        "search" => (500, "Champ texte invalide : search"),
        "type" => (100, "Champ texte invalide : type"),
        "author" => (200, "Champ texte invalide : author"),
        "from" => (80, "Champ texte invalide : from"),
        "to" => (80, "Champ texte invalide : to"),
        "readAt" => (80, "Champ texte invalide : readAt"),
        _ => return Err(BAD),
    };
    field(a, k, limit, error)
}

fn number(a: &Value, k: &str, fallback: i64, min: i64, max: i64) -> Local<i64> {
    let Some(raw) = a.get(k) else {
        return Ok(fallback);
    };
    raw.as_i64()
        .filter(|n| (min..=max).contains(n))
        .ok_or(match k {
            "sectionIndex" => "Valeur numérique hors limites : sectionIndex",
            "rowIndex" => "Valeur numérique hors limites : rowIndex",
            "columnIndex" => "Valeur numérique hors limites : columnIndex",
            "page" => "Valeur numérique hors limites : page",
            "pageSize" => "Valeur numérique hors limites : pageSize",
            "focusRowIndex" => "Valeur numérique hors limites : focusRowIndex",
            _ => BAD,
        })
}

fn coordinate(a: &Value, k: &str, len: usize, missing: &'static str) -> Local<usize> {
    let i = number(a, k, -1, 0, len.saturating_sub(1) as i64)?;
    usize::try_from(i).ok().filter(|n| *n < len).ok_or(missing)
}
fn cell(a: &Value, sections: &[Value], read_at: &Value) -> Local<Value> {
    let expected = text(a, "readAt")?;
    if expected.is_empty()
        || dates::timestamp(expected).ok_or("Date invalide : readAt")?
            != instant(read_at).ok_or(BAD)?
    {
        return Err(STALE);
    }
    let i = coordinate(a, "sectionIndex", sections.len(), "Rubrique inconnue.")?;
    let section = &sections[i];
    let data = &section["data"];
    let rows = array(&data["rows"])?;
    let row_index = coordinate(a, "rowIndex", rows.len(), "Ligne inconnue.")?;
    let row = array(&rows[row_index])?;
    let column = coordinate(a, "columnIndex", row.len(), "Colonne inconnue.")?;
    let header = array(&data["headers"])?
        .get(column)
        .cloned()
        .unwrap_or_else(|| json!(format!("Colonne {}", column + 1)));
    Ok(
        json!({"text":row[column],"section":section["name"],"header":header,"readAt":read_at,
        "rowIndex":row_index,"columnIndex":column}),
    )
}

// Truncate the generated preview, never the source cell. Reading one extra
// UTF-16 unit is enough to detect truncation even for a very long result.
pub(super) fn clip<'a>(parts: impl IntoIterator<Item = &'a str>, limit: usize) -> (String, bool) {
    let mut units = parts
        .into_iter()
        .flat_map(str::encode_utf16)
        .take(limit + 1)
        .collect::<Vec<_>>();
    let truncated = units.len() > limit;
    units.truncate(limit);
    let mut result = String::from_utf16_lossy(&units);
    if truncated {
        result.push_str(TRUNCATED)
    }
    (result, truncated)
}

fn search(a: &Value, sections: &[Value]) -> Local<Value> {
    let query = text(a, "search")?.trim();
    let mut found = Vec::new();
    if query.is_empty() {
        return Ok(Value::Array(found));
    }
    for (i, s) in sections.iter().enumerate() {
        let all = contains(s["name"].as_str().ok_or(BAD)?, query);
        let headers = array(&s["data"]["headers"])?;
        for (r, raw) in array(&s["data"]["rows"])?.iter().enumerate() {
            let row = array(raw)?;
            if !all
                && !row
                    .iter()
                    .filter_map(Value::as_str)
                    .any(|c| contains(c, query))
            {
                continue;
            }
            // Include empty values for short rows. Extra cells may match,
            // but only the columns with headers are in the preview.
            let parts = headers.iter().enumerate().flat_map(|(j, h)| {
                [
                    if j == 0 { "" } else { "\n" },
                    h.as_str().unwrap_or_default(),
                    " : ",
                    at(row, j),
                ]
            });
            found.push(json!({"sectionIndex":i,"rowIndex":r,"section":s["name"],
                "kind":s["kind"],"text":clip(parts,6000).0}));
            if found.len() == 2000 {
                return Ok(Value::Array(found));
            }
        }
    }
    Ok(Value::Array(found))
}
