//! The portable 6.4 format uses PascalCase and computed labels. Storage and
//! the UI use the same typed rows. Keys compare exact strings (including the
//! original spelling of a site GUID) across all source scopes.
use super::*;
use serde::Serialize;
use serde_json::value::RawValue;
use std::collections::{HashMap, HashSet};

const FORMAT: &str = "Référentiel d’effectifs au format 1 attendu.";
const COUNT: &str = "10 000 lignes d’effectifs au maximum.";

fn label(p: &Population) -> &'static str {
    if p.unit == "people" {
        "personnes"
    } else {
        "postes"
    }
}
pub(super) fn view(p: &Population) -> Value {
    json!({"sourceKey":p.source_key,"siteId":p.site_id,"siteLabel":p.site_label,"unit":p.unit,
        "fromDate":p.from_date,"untilDate":p.until_date,"count":p.count,"reference":p.reference,"unitLabel":label(p)})
}
fn field<'a>(value: &'a Value, name: &str) -> Option<&'a Value> {
    value
        .as_object()?
        .iter()
        .rev()
        .find(|(k, _)| k.eq_ignore_ascii_case(name))
        .map(|(_, v)| v)
}
pub(super) fn entry(value: &Value) -> Local<Population> {
    if !value.is_object() {
        return Err(ABSENT);
    }
    let text = |name: &str, default: &str| -> Local<String> {
        field(value, name)
            .map_or(Some(default), Value::as_str)
            .map(str::to_owned)
            .ok_or(BAD)
    };
    Ok(Population {
        source_key: text("sourceKey", "")?,
        site_id: text("siteId", "")?,
        site_label: text("siteLabel", "")?,
        unit: text("unit", "people")?,
        from_date: text("fromDate", "")?,
        until_date: text("untilDate", "")?,
        count: field(value, "count")
            .and_then(Value::as_u64)
            .and_then(|n| n.try_into().ok())
            .unwrap_or_default(),
        reference: text("reference", "")?,
        unit_label: None,
    })
}
fn guid(raw: &str) -> bool {
    let s = raw.trim();
    let bare = s
        .strip_prefix('{')
        .and_then(|s| s.strip_suffix('}'))
        .or_else(|| s.strip_prefix('(').and_then(|s| s.strip_suffix(')')))
        .unwrap_or(s);
    if s.starts_with('{') && s.ends_with('}') && bare.contains(',') {
        // Guid.TryParse also accepts the hexadecimal initializer (format X).
        // Keep the original label intact, including its punctuation.
        let compact: String = bare.chars().filter(|c| !c.is_whitespace()).collect();
        let mut fields = compact.splitn(4, ',');
        let hex = |field: &str, max: u32| {
            field
                .strip_prefix("0x")
                .or_else(|| field.strip_prefix("0X"))
                .filter(|s| !s.is_empty() && s.bytes().all(|v| v.is_ascii_hexdigit()))
                .and_then(|s| u32::from_str_radix(s, 16).ok())
                .is_some_and(|v| v <= max)
        };
        for bound in [u32::MAX, u16::MAX as u32, u16::MAX as u32] {
            if !fields.next().is_some_and(|v| hex(v, bound)) {
                return false;
            }
        }
        let Some(tail) = fields
            .next()
            .and_then(|v| v.strip_prefix('{'))
            .and_then(|v| v.strip_suffix('}'))
        else {
            return false;
        };
        return tail.split(',').count() == 8 && tail.split(',').all(|v| hex(v, 255));
    }
    (s == bare || bare.len() == 36) && crate::analytics::canonical(bare).is_some()
}
fn key(row: &Population) -> (&str, &str, &str, &str) {
    (&row.source_key, &row.site_id, &row.unit, &row.from_date)
}
pub(super) fn validate(rows: &[Population], message: &mut Option<String>) -> Local<()> {
    if rows.len() > 10_000 {
        return Err(COUNT);
    }
    let mut groups = Vec::<Vec<&Population>>::new();
    let mut indexes = HashMap::new();
    for row in rows {
        if row.source_key.trim().is_empty()
            || row.source_key.encode_utf16().count() > 200
            || !guid(&row.site_id)
            || row.site_label.trim().is_empty()
            || row.site_label.encode_utf16().count() > 300
            || !matches!(row.unit.as_str(), "people" | "workstations")
            || !(1..=1_000_000_000).contains(&row.count)
            || row.reference.encode_utf16().count() > 1000
            || !crate::analytics::date(&row.from_date)
            || !crate::analytics::date(&row.until_date)
            || row.from_date > row.until_date
            || row.unit_label.is_some()
        {
            return Err(BAD);
        }
        let (source, site, unit, _) = key(row);
        let index = *indexes.entry((source, site, unit)).or_insert_with(|| {
            groups.push(Vec::new());
            groups.len() - 1
        });
        groups[index].push(row);
    }
    // Preserve first-seen group order and the order of equal dates, which
    // determine the label in the first overlap reported by the original.
    for mut group in groups {
        group.sort_by(|a, b| a.from_date.cmp(&b.from_date));
        for pair in group.windows(2) {
            let next = pair[1];
            if pair[0].until_date >= next.from_date {
                *message = Some(format!(
                    "Périodes d’effectifs qui se chevauchent pour « {} » ({}).",
                    next.site_label,
                    label(next)
                ));
                return Err(OVERLAP);
            }
        }
    }
    Ok(())
}
fn bounded(value: &Value, depth: usize) -> bool {
    match value {
        Value::Array(a) => depth < 12 && a.iter().all(|v| bounded(v, depth + 1)),
        Value::Object(o) => depth < 12 && o.values().all(|v| bounded(v, depth + 1)),
        _ => true,
    }
}
pub(super) fn parse(bytes: &[u8], message: &mut Option<String>) -> Local<Vec<Population>> {
    if bytes.len() > MAX {
        return Err(LARGE);
    }
    let raw = crate::codec::decode(bytes, true).ok_or(FORMAT)?;
    let doc: Value = serde_json::from_str(&raw).map_err(|_| FORMAT)?;
    if !bounded(&doc, 0) || field(&doc, "version").and_then(Value::as_u64) != Some(1) {
        return Err(FORMAT);
    }
    let values = field(&doc, "entries")
        .and_then(Value::as_array)
        .ok_or(FORMAT)?;
    if values.len() > 10_000 {
        return Err(COUNT);
    }
    let rows: Vec<_> = values
        .iter()
        .map(|v| entry(v).map_err(|_| BAD))
        .collect::<Local<_>>()?;
    validate(&rows, message)?;
    Ok(rows)
}

#[derive(Serialize)]
struct Export<'a> {
    #[serde(flatten)]
    entry: &'a Population,
    #[serde(rename = "UnitLabel")]
    label: &'static str,
}
#[derive(Serialize)]
#[serde(rename_all = "PascalCase")]
struct File<'a> {
    version: u8,
    entries: Vec<Export<'a>>,
}

pub(super) fn write(rows: &[Population]) -> Local<Vec<u8>> {
    let entries = rows
        .iter()
        .map(|p| Export {
            entry: p,
            label: label(p),
        })
        .collect();
    // Bound the Windows file after indentation, CRLF and .NET escaping.
    let json = serde_json::to_string_pretty(&File {
        version: 1,
        entries,
    })
    .map_err(|_| BAD)?;
    if json.len() > MAX {
        return Err(LARGE);
    }
    let raw = RawValue::from_string(json.replace('\n', "\r\n")).map_err(|_| BAD)?;
    let bytes = team::wire(&raw, false)?;
    if bytes.len() > MAX {
        return Err(LARGE);
    }
    Ok(bytes)
}
pub(super) fn merge(
    current: &[Population],
    imported: &[Population],
    message: &mut Option<String>,
) -> Local<(Vec<Population>, usize, usize)> {
    // Inputs were each validated, so one key can identify at most one row.
    // Replacements move to the end; identical rows keep their original rank.
    let by_key: HashMap<_, _> = current.iter().map(|row| (key(row), row)).collect();
    let mut removed = HashSet::new();
    let mut append = Vec::new();
    let mut identical = 0;
    for row in imported {
        if let Some(old) = by_key.get(&key(row)) {
            if *old == row {
                identical += 1;
                continue;
            }
            removed.insert(key(row));
        }
        append.push(row);
    }
    let merged: Vec<_> = current
        .iter()
        .filter(|row| !removed.contains(&key(row)))
        .chain(append)
        .cloned()
        .collect();
    validate(&merged, message)?;
    Ok((merged, identical, removed.len()))
}
