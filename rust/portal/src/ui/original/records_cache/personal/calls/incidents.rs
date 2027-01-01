//! A caller's other tickets and a site's incidents are two distinct lists.
//! No free text, assignment or personal identifier leaves the local incident index.
use super::*;

const LIMIT: usize = 20;

fn number(row: Row<'_>) -> Option<u64> {
    glpi_pilot::ticket::normalize_id(row.get(Col::Id))?
        .parse()
        .ok()
}

pub(super) fn at_site(
    cols: &Columns,
    headers: &[String],
    rows: &[Vec<String>],
    target: Hit<'_>,
) -> Option<Value> {
    cols.0[Col::Kind as usize]?;
    if target.who == Who::Unknown {
        return None;
    }
    // Never use the entity as a fallback site. Refuse ambiguous columns even if
    // the regular search could display the first one.
    let fields: Vec<_> = headers.iter().map(|h| role(h)).collect();
    for field in [Col::Id, Col::Site, Col::Status, Col::Kind, Col::Entity] {
        let n = fields.iter().filter(|v| **v == Some(field)).count();
        if n > 1 || (n == 0 && field != Col::Entity) {
            return None;
        }
    }
    let entity_required = cols.0[Col::Entity as usize].is_some();
    let mut place = None;
    for raw in rows {
        let row = Row { cols, raw };
        if target.selected(row).is_some() {
            let pair = (row.get(Col::Site), row.get(Col::Entity));
            if pair.0.is_empty()
                || (entity_required && pair.1.is_empty())
                || place.is_some_and(|p| p != pair)
            {
                return None;
            }
            place = Some(pair);
        }
    }
    let (site, entity) = place?;
    let mut candidates = Vec::new();
    let mut truncated = false;
    for (index, raw) in rows.iter().enumerate() {
        let row = Row { cols, raw };
        if row.get(Col::Site) != site
            || row.get(Col::Entity) != entity
            || target.selected(row).is_some()
            || !row.get(Col::Kind).eq_ignore_ascii_case("incident")
            || !matches!(crate::signals::status(row.get(Col::Status)), 1..=4)
        {
            continue;
        }
        let Some(id) = number(row) else { continue };
        if candidates.len() == LIMIT {
            truncated = true;
            break;
        }
        candidates.push((id, index));
    }
    // A duplicate elsewhere in the source invalidates the shortcut, even if it
    // appears beyond the limit. Keep the extra memory bounded by LIMIT.
    let mut counts: std::collections::HashMap<_, usize> =
        candidates.iter().map(|(id, _)| (*id, 0)).collect();
    if !counts.is_empty() {
        for raw in rows {
            if let Some(id) = number(Row { cols, raw })
                && let Some(n) = counts.get_mut(&id)
            {
                *n += 1;
            }
        }
    }
    let mut items = Vec::new();
    for (id, index) in candidates {
        if counts[&id] != 1 {
            truncated = true;
            continue;
        }
        let row = Row {
            cols,
            raw: &rows[index],
        };
        items.push(json!({"id":id.to_string(),"rowIndex":index,"status":row.get(Col::Status)}));
    }
    Some(json!({"site":site,"items":items,"truncated":truncated}))
}
