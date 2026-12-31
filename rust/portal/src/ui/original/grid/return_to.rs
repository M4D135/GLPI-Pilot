//! Optional original-window continuity. The classic 6.4 numbers lookup keeps
//! its first match. A remembered selection instead needs one unambiguous ID
//! both when leaving the list and when arriving at the new observation.
use super::*;
use std::collections::BTreeMap;

fn number(table: &List, id: usize, index: usize) -> Option<String> {
    glpi_pilot::ticket::normalize_id(table.rows().get(index)?.get(id)?)
}
fn ids<'a>(
    table: &List,
    id: usize,
    wanted: impl Iterator<Item = &'a str>,
) -> BTreeMap<String, Option<usize>> {
    let wanted: BTreeSet<_> = wanted.collect();
    let mut found = BTreeMap::new();
    if !wanted.is_empty() {
        for i in 0..table.rows().len() {
            if let Some(n) = number(table, id, i)
                && wanted.contains(n.as_str())
            {
                found.entry(n).and_modify(|x| *x = None).or_insert(Some(i));
            }
        }
    }
    found
}

// Supply canonical, unique numbers to the view so an old duplicate can
// never silently become a unique selection after one copy disappears.
pub(super) fn mark(table: &List, mapping: &Mapping, out: &mut Value) -> Result<(), &'static str> {
    let id = mapping
        .indices(&table.headers)
        .get("id")
        .copied()
        .ok_or(BAD)?;
    let rows = out["rows"].as_array_mut().ok_or(BAD)?;
    let visible: Vec<_> = rows
        .iter()
        .map(|row| num(&row["index"]).and_then(|i| number(table, id, i)))
        .collect();
    let found = ids(table, id, visible.iter().filter_map(Option::as_deref));
    for (row, n) in rows.iter_mut().zip(visible) {
        row["returnNumber"] = json!(n.filter(|n| found.get(n).copied().flatten().is_some()));
    }
    Ok(())
}

pub(super) fn locate(
    table: &List,
    mapping: &Mapping,
    args: &Value,
    matches: &[usize],
    limit: usize,
    scope: Option<&str>,
) -> Result<(Value, Value), &'static str> {
    let target = args["returnTo"].as_object().ok_or(BAD)?;
    let miss = |state: &str| json!({"state":state,"rowIndex":null,"position":null,"offset":null,"column":null});
    if scope.is_none() || target.get("scope").and_then(Value::as_str) != scope {
        return Ok((miss("changed"), json!({})));
    }
    let id = mapping
        .indices(&table.headers)
        .get("id")
        .copied()
        .ok_or(BAD)?;
    let checked = |value: &Value| {
        value
            .as_str()
            .filter(|s| {
                s.len() <= 20
                    && !s.starts_with('0')
                    && !s.is_empty()
                    && s.bytes().all(|c| c.is_ascii_digit())
            })
            .map(str::to_owned)
            .ok_or(BAD)
    };
    let primary = target
        .get("number")
        .filter(|n| !n.is_null())
        .map(checked)
        .transpose()?;
    let header = target
        .get("header")
        .filter(|n| !n.is_null())
        .map(|v| {
            v.as_str()
                .filter(|n| n.encode_utf16().count() <= 2000)
                .ok_or(BAD)
        })
        .transpose()?;
    let mut selected = BTreeSet::new();
    if let Some(s) = args.get("numbers") {
        let values = s.as_array().filter(|v| v.len() <= 1_000_000).ok_or(BAD)?;
        for v in values {
            selected.insert(checked(v)?);
        }
    }
    let found = ids(
        table,
        id,
        selected.iter().chain(primary.iter()).map(String::as_str),
    );
    let mut by_row = BTreeMap::new();
    for (key, index) in &found {
        if let Some(i) = index
            && selected.contains(key)
        {
            by_row.insert(*i, key);
        }
    }
    let mut retained = serde_json::Map::new();
    for &i in matches {
        if let Some(n) = by_row.get(&i) {
            retained.insert((*n).clone(), json!(i));
        }
    }
    let state = match primary.as_ref() {
        None => miss("none"),
        Some(number) => match found.get(number) {
            None => miss("missing"),
            Some(None) => miss("ambiguous"),
            Some(Some(index)) => match matches.iter().position(|i| i == index) {
                None => miss("filtered"),
                Some(position) => {
                    let column = header.and_then(|name| {
                        let mut each = table
                            .headers
                            .iter()
                            .enumerate()
                            .filter(|(_, h)| h.as_str() == name);
                        let (i, _) = each.next()?;
                        each.next().is_none().then_some(i)
                    });
                    json!({"state":"visible","rowIndex":index,"position":position,"offset":position/limit*limit,"column":column})
                }
            },
        },
    };
    Ok((state, Value::Object(retained)))
}
