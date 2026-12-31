//! Display lists with their actual boundaries and Pascal-case typed fields.
//! Only the transport representation has the sites-v1 base64 prefixes.
use super::*;
use std::collections::{BTreeMap, BTreeSet};
use std::sync::OnceLock;
const SCHEMA: &str = "Utilisez le patch GLPI Pilot v1 exporté par le lanceur Admin : colonnes complètes et identifiants stables sont obligatoires.";
const HEADER: [&str; 21] = reference::CSV_COLUMNS;
const LONG: &str = "Le référentiel dépasse 1 000 villes, 2 000 sites, 5 000 bâtiments ou le nombre de colonnes prévu.";
const LINE: &str = "Chaque ligne du référentiel doit avoir exactement ses en-têtes.";

fn literal(v: &Value) -> Local<String> {
    String::from_utf8(team::wire(v, false)?).map_err(|_| INVALID)
}
fn decimal(n: f64) -> String {
    if n == 0.0 || n.abs() >= 0.0001 {
        return n.to_string();
    }
    let scientific = format!("{n:E}");
    match scientific.split_once('E') {
        Some((m, e)) => format!("{m}E{:03}", e.parse::<i32>().unwrap_or_default()),
        None => scientific,
    }
}
fn cells(data: &Value) -> Local<Vec<Vec<String>>> {
    entries::validate(data)?;
    let mut list = reference::table(data)?;
    let values = rows(data, "cities")?
        .iter()
        .chain(rows(data, "sites")?)
        .chain(rows(data, "buildings")?);
    for (row, item) in list.iter_mut().zip(values) {
        row[4] = literal(&item["aliases"])?;
        for (index, key) in [(10, "latitude"), (11, "longitude")] {
            if let Some(x) = item[key].as_f64() {
                row[index] = decimal(x);
            }
        }
        if row[0] == "Ville" {
            row[12] = literal(&item["excludedTerms"])?;
            row[13] = literal(&serde_json::from_str(&row[13]).map_err(|_| INVALID)?)?;
        } else if row[0] == "Site" {
            let hours = rows(item, "openings")?
                .iter()
                .map(|h| {
                    json!({
                        "Day":h["day"],"From":h["from"],"Until":h["until"]
                    })
                })
                .collect::<Vec<_>>();
            row[17] = literal(&Value::Array(hours))?;
            row[18] = literal(&item["closedDates"])?;
        }
    }
    Ok(list)
}

pub(super) fn export(data: &Value) -> Local<(Vec<u8>, usize)> {
    let list = cells(data)?;
    let mut body = String::from("\u{feff}");
    crate::history::csv_row(&mut body, &HEADER)?;
    for line in &list {
        let record = line
            .iter()
            .enumerate()
            .map(|(i, field)| {
                if matches!(i, 4 | 12 | 18) {
                    files64::aliases(if field.is_empty() {
                        b"[]"
                    } else {
                        field.as_bytes()
                    })
                } else {
                    files64::field(field)
                }
            })
            .collect::<Vec<_>>();
        crate::history::csv_row(
            &mut body,
            &record.iter().map(String::as_str).collect::<Vec<_>>(),
        )?;
        if body.len() > files64::MAX_BYTES {
            return Err(files64::LARGE);
        }
    }
    let bytes = body.into_bytes();
    // Verify the strict text decoding and every list element, without
    // flattening aliases containing semicolons or vertical bars.
    let parsed = files64::parse(&bytes)?;
    if parsed.len() != list.len() + 1 || parsed[0] != HEADER {
        return Err(SCHEMA);
    }
    for (record, expected) in parsed[1..].iter().zip(&list) {
        if record.len() != HEADER.len() {
            return Err(LINE);
        }
        for (i, (a, b)) in record.iter().zip(expected).enumerate() {
            if matches!(i, 4 | 12 | 18) {
                let decoded = files64::list(a)?;
                if b.is_empty() {
                    if !decoded.is_empty() {
                        return Err(SCHEMA);
                    }
                } else if literal(&json!(decoded))? != *b {
                    return Err(SCHEMA);
                }
            } else if a != b {
                return Err(SCHEMA);
            }
        }
    }
    Ok((bytes, list.len()))
}

// Like the editor, the bridge returns static errors. Never intern input
// strings. Only a bounded ordinal and one of the known messages appear.
fn error(row: usize, kind: usize) -> &'static str {
    const DESCRIPTIONS: [&str; 8] = [
        "la même ville apparaît plusieurs fois.",
        "site dupliqué.",
        "bâtiment dupliqué.",
        "Type doit être Ville, Site ou Bâtiment.",
        "ouvertures JSON invalides.",
        "coordonnée illisible, utilisez un point ou une virgule décimale.",
        "règles JSON invalides.",
        "règles trop longues.",
    ];
    static ERRORS: [OnceLock<Vec<OnceLock<String>>>; 8] = [const { OnceLock::new() }; 8];
    ERRORS[kind].get_or_init(|| vec![OnceLock::new(); 8000])[row]
        .get_or_init(|| format!("Ligne {} : {}", row + 2, DESCRIPTIONS[kind]))
}

fn slots(v: &str) -> Option<Value> {
    if v.is_empty() {
        return Some(json!([]));
    }
    let parsed: Value = serde_json::from_str(v).ok()?;
    if parsed.is_null() {
        return Some(json!([]));
    }
    let mut hours = vec![];
    for h in parsed.as_array()? {
        if h.as_object()?
            .keys()
            .any(|k| !matches!(k.as_str(), "Day" | "From" | "Until"))
        {
            return None;
        }
        hours.push(json!({"day":h.get("Day").cloned().unwrap_or(json!(0)),
            "from":h.get("From").cloned().unwrap_or(json!("08:00")),
            "until":h.get("Until").cloned().unwrap_or(json!("17:00"))}));
    }
    Some(Value::Array(hours))
}

pub(super) fn compare(data: &Value, body: &[u8]) -> Local<(Value, Vec<Value>)> {
    entries::validate(data)?;
    let mut table = files64::parse(body)?;
    let (header, lines) = table.split_first_mut().ok_or(SCHEMA)?;
    if header.as_slice() != HEADER
        || lines
            .iter()
            .any(|row| row.get(1).and_then(|id| entries::canonical(id)).is_none())
    {
        return Err(SCHEMA);
    }
    if lines.len() > 8000 {
        return Err(LONG);
    }
    if lines.is_empty() {
        return Ok((data.clone(), vec![]));
    }
    let mut seen = BTreeSet::new();
    for (i, row) in lines.iter_mut().enumerate() {
        if row.len() != HEADER.len() {
            return Err(LINE);
        }
        let family = match detect::phrase(&row[0]).replace(' ', "").as_str() {
            "" | "ville" => 0,
            "site" => 1,
            "batiment" => 2,
            _ => return Err(error(i, 3)),
        };
        if !seen.insert((family, row[1].trim().to_owned())) {
            return Err(error(i, family));
        }
        if family != 2 {
            for value in &row[10..=11] {
                let raw = value.trim();
                if raw.is_empty() {
                    continue;
                }
                let clean = raw.strip_prefix('\'').unwrap_or(raw).replace(',', ".");
                if !clean
                    .chars()
                    .all(|c| c.is_ascii_digit() || "+-.".contains(c))
                    || !clean.parse::<f64>().is_ok_and(f64::is_finite)
                {
                    return Err(error(i, 5));
                }
            }
        }
        if family == 1 {
            row[17] = slots(row[17].trim())
                .ok_or_else(|| error(i, 4))?
                .to_string();
        }
        if family == 0 {
            let rules = row[13].trim();
            if rules.encode_utf16().count() > 48000 {
                return Err(error(i, 7));
            }
            if !rules.is_empty() {
                let parsed: Value = serde_json::from_str(rules).map_err(|_| error(i, 6))?;
                if !parsed.as_array().is_some_and(|v| {
                    v.iter().all(|item| {
                        item.as_object().is_some_and(|obj| {
                            obj.keys().all(|k| {
                                matches!(
                                    k.as_str(),
                                    "Id" | "Term"
                                        | "RequiredTerms"
                                        | "ExcludedTerms"
                                        | "ContextColumn"
                                        | "Priority"
                                        | "Position"
                                        | "TokenPosition"
                                        | "TitlePattern"
                                )
                            })
                        })
                    })
                }) {
                    return Err(error(i, 6));
                }
            }
        }
    }
    let (candidate, mut changes) =
        reference::merge::with_lists(data, header, lines, &mut team::guid, files64::list)?;
    let mut next = entries::normalize(candidate)?;
    // 6.4 removes an existing item and appends the replacement in source
    // order. Unpublished items keep their original relative order.
    for (key, category) in [
        ("cities", "Ville"),
        ("sites", "Site"),
        ("buildings", "Bâtiment"),
    ] {
        let order: BTreeMap<_, _> = changes
            .iter()
            .enumerate()
            .filter(|(_, r)| r["type"] == category)
            .map(|(i, r)| (s(r, "id"), i + 1))
            .collect();
        next[key]
            .as_array_mut()
            .ok_or(INVALID)?
            .sort_by_key(|r| order.get(s(r, "id")).copied().unwrap_or(0));
    }
    let index = |v: &Value| -> Local<BTreeMap<(String, String), Vec<String>>> {
        Ok(cells(v)?
            .into_iter()
            .map(|r| ((r[0].clone(), r[1].clone()), r))
            .collect())
    };
    let before = index(data)?;
    let after = index(&next)?;
    for change in &mut changes {
        let key = (s(change, "type").to_owned(), s(change, "id").to_owned());
        let old = before.get(&key);
        let new = after.get(&key).ok_or(SCHEMA)?;
        let mut fields = vec![];
        for (i, name) in HEADER.iter().enumerate() {
            let previous = old.map_or("", |r| r[i].as_str());
            if new[i] != previous {
                fields.push(json!({"name":name,"before":previous,"after":new[i]}));
            }
        }
        change["fields"] = Value::Array(fields);
    }
    Ok((next, changes))
}
