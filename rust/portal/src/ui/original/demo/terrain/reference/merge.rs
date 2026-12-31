//! Reviewable CSV merge into a copy of the draft, after
//! CityReferenceService.Preview of the C# 6.4 reference. Cities are merged
//! before sites and sites before buildings, whatever the order of the lines.
//! An absent column keeps the known value; `Fusion = Compléter` only fills
//! what is still empty. The current draft is never changed here.
use super::detect::{key, phrase};
use super::*;

/// Import instruction, not a field of the reference: absent from exports.
const FUSION: usize = 21;
/// C# spelling of an exported rule, then the spelling kept in the draft.
const RULE_KEYS: [(&str, &str); 9] = [
    ("Id", "id"),
    ("Term", "term"),
    ("RequiredTerms", "requiredTerms"),
    ("ExcludedTerms", "excludedTerms"),
    ("ContextColumn", "contextColumn"),
    ("Priority", "priority"),
    ("Position", "position"),
    ("TokenPosition", "tokenPosition"),
    ("TitlePattern", "titlePattern"),
];
type Fresh<'f> = &'f mut dyn FnMut() -> Local<String>;

fn split(text: &str) -> Vec<String> {
    text.split(['|', ';'])
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(str::to_owned)
        .collect()
}
fn list(v: &Value, k: &str) -> Vec<String> {
    v[k].as_array()
        .map(|a| {
            a.iter()
                .filter_map(|x| x.as_str().map(str::to_owned))
                .collect()
        })
        .unwrap_or_default()
}
fn name_key(v: &Value) -> String {
    key(v["name"].as_str().unwrap_or(""))
}
/// A decimal point or comma, an optional sign, and the apostrophe written by
/// the CSV export in front of a negative cell.
fn coordinate(text: &str) -> Local<Value> {
    if text.is_empty() {
        return Ok(Value::Null);
    }
    let text = text.strip_prefix('\'').unwrap_or(text).replace(',', ".");
    if text.is_empty()
        || !text
            .chars()
            .all(|c| c.is_ascii_digit() || "+-.".contains(c))
    {
        return Err(INVALID);
    }
    text.parse::<f64>()
        .ok()
        .filter(|n| n.is_finite())
        .map(|n| json!(n))
        .ok_or(INVALID)
}
fn pair(lat: &Value, lon: &Value) -> bool {
    lat.is_null() && lon.is_null()
        || lat.as_f64().is_some_and(|v| v.abs() <= 90.)
            && lon.as_f64().is_some_and(|v| v.abs() <= 180.)
}
fn locate(v: &mut Value, position: (Value, Value)) {
    if v["latitude"].as_f64() != position.0.as_f64() {
        v["latitude"] = position.0
    }
    if v["longitude"].as_f64() != position.1.as_f64() {
        v["longitude"] = position.1
    }
}
fn rename(v: &mut Value, name: &str) {
    if v["name"] != name {
        v["name"] = json!(name)
    }
}
/// Rules written by either engine. An unknown member refuses the whole line.
pub(super) fn rules_in(raw: &str, fresh: Fresh<'_>) -> Local<Value> {
    if raw.len() > 48_000 {
        return Err(INVALID);
    }
    if raw.is_empty() {
        return Ok(json!([]));
    }
    let parsed: Value = serde_json::from_str(raw).map_err(|_| INVALID)?;
    let mut out = vec![];
    for item in parsed.as_array().ok_or(INVALID)? {
        let mut rule = json!({"id":"","term":"","requiredTerms":[],"excludedTerms":[],"contextColumn":"","priority":0,"position":"any","tokenPosition":0,"titlePattern":""});
        let mut identified = false;
        for (name, value) in item.as_object().ok_or(INVALID)? {
            let target = RULE_KEYS
                .iter()
                .find(|k| k.0 == name.as_str() || k.1 == name.as_str())
                .ok_or(INVALID)?
                .1;
            identified |= target == "id";
            rule[target] = value.clone();
        }
        if !identified {
            rule["id"] = json!(fresh()?)
        }
        out.push(rule)
    }
    Ok(json!(out))
}
/// The members and order of the C# export.
pub(super) fn rules_out(rules: &Value) -> Local<String> {
    let mut out = vec![];
    for rule in rules.as_array().ok_or(INVALID)? {
        let mut item = serde_json::Map::new();
        for (name, k) in RULE_KEYS {
            item.insert(name.to_owned(), rule[k].clone());
        }
        out.push(Value::Object(item))
    }
    Ok(Value::Array(out).to_string())
}

struct Sheet {
    read_list: fn(&str) -> Local<Vec<String>>,
    cols: BTreeMap<usize, usize>,
}
impl Sheet {
    fn has(&self, c: usize) -> bool {
        self.cols.contains_key(&c)
    }
    fn cell<'r>(&self, row: &'r [String], c: usize) -> &'r str {
        self.cols.get(&c).map_or("", |&n| row[n].trim())
    }
    fn complete(&self, row: &[String]) -> bool {
        key(self.cell(row, FUSION)) == "completer"
    }
    fn family(&self, row: &[String]) -> Local<usize> {
        match key(self.cell(row, 0)).as_str() {
            "" | "ville" => Ok(0),
            "site" => Ok(1),
            "batiment" => Ok(2),
            _ => Err(INVALID),
        }
    }
    /// Replaces a text, unless Compléter finds one already there.
    fn text(&self, row: &[String], c: usize, v: &mut Value, complete: bool) {
        let k = CSV_KEYS[c];
        let previous = v[k].as_str().unwrap_or("").to_owned();
        if self.has(c) && (!complete || previous.trim().is_empty()) {
            let next = self.cell(row, c);
            if next != previous {
                v[k] = json!(next)
            }
        }
    }
    /// Replaces the variants, or adds the unknown ones with Compléter.
    fn terms(&self, row: &[String], c: usize, v: &mut Value, complete: bool) -> Local<()> {
        if !self.has(c) {
            return Ok(());
        }
        let k = CSV_KEYS[c];
        let previous = list(v, k);
        let mut next = (self.read_list)(self.cell(row, c))?;
        if complete {
            let mut keys: BTreeSet<String> = previous.iter().map(|t| phrase(t)).collect();
            let mut merged = previous.clone();
            for term in next {
                if keys.insert(phrase(&term)) {
                    merged.push(term)
                }
            }
            next = merged;
        }
        if next != previous {
            v[k] = json!(next)
        }
        Ok(())
    }
    /// Replaces a whole list, unless Compléter finds one already there.
    fn whole(&self, row: &[String], c: usize, v: &mut Value, complete: bool) -> Local<()> {
        let k = CSV_KEYS[c];
        let previous = list(v, k);
        if self.has(c) && (!complete || previous.is_empty()) {
            let next = (self.read_list)(self.cell(row, c))?;
            if next != previous {
                v[k] = json!(next)
            }
        }
        Ok(())
    }
    fn position(&self, row: &[String], v: &Value, complete: bool) -> Local<(Value, Value)> {
        let (lat, lon) = (v["latitude"].clone(), v["longitude"].clone());
        if !self.has(10) && !self.has(11) {
            return Ok((lat, lon));
        }
        let new_lat = if self.has(10) {
            coordinate(self.cell(row, 10))?
        } else {
            Value::Null
        };
        let new_lon = if self.has(11) {
            coordinate(self.cell(row, 11))?
        } else {
            Value::Null
        };
        if !complete {
            return Ok((
                if self.has(10) { new_lat } else { lat },
                if self.has(11) { new_lon } else { lon },
            ));
        }
        if !pair(&new_lat, &new_lon) {
            return Err(INVALID);
        }
        Ok(if lat.is_null() && lon.is_null() {
            (new_lat, new_lon)
        } else {
            (lat, lon)
        })
    }
}
fn store(next: &mut Value, k: &str, at: Option<usize>, v: Value) -> Local<()> {
    let items = next[k].as_array_mut().ok_or(INVALID)?;
    match at {
        Some(i) => items[i] = v,
        None => items.push(v),
    }
    Ok(())
}
fn verdict(before: &Option<Value>, after: &Value) -> &'static str {
    match before {
        None => "Ajout",
        Some(old) if old == after => "Identique",
        Some(_) => "Modification",
    }
}
fn kept(complete: bool) -> &'static str {
    if complete {
        "Complément : valeurs déjà renseignées conservées."
    } else {
        "Aucune modification."
    }
}
fn city_detail(before: &Value, after: &Value, complete: bool) -> String {
    let differs = |keys: &[&str]| keys.iter().any(|k| before[*k] != after[*k]);
    let mut fields = vec![];
    for (label, keys) in [
        ("nom", &["name"][..]),
        ("alias", &["aliases"][..]),
        ("hiérarchie libre", &["territoryPath"][..]),
        ("code postal", &["postalCode"][..]),
        ("hiérarchie", &["region", "department", "sector"][..]),
        ("coordonnées", &["latitude", "longitude"][..]),
        ("exclusions", &["excludedTerms"][..]),
        ("règles contextuelles", &["rules"][..]),
    ] {
        if differs(keys) {
            fields.push(label)
        }
    }
    format!(
        "Changements : {}.{}",
        fields.join(", "),
        if complete {
            " Valeurs déjà renseignées conservées."
        } else {
            ""
        }
    )
}

/// The merged copy and one reviewable change per line: cities, sites, buildings.
pub(super) fn merge(
    current: &Value,
    headers: &[String],
    lines: &[Vec<String>],
    fresh: Fresh<'_>,
) -> Local<(Value, Vec<Value>)> {
    let (next, changes) = proposed(current, headers, lines, fresh)?;
    validate(&next)?;
    Ok((next, changes))
}

// Native editing validates this candidate against the full CitySettings
// contract, while merge() keeps the smaller demonstration limits.
pub(in crate::ui::original) fn proposed(
    current: &Value,
    headers: &[String],
    lines: &[Vec<String>],
    fresh: Fresh<'_>,
) -> Local<(Value, Vec<Value>)> {
    with_lists(current, headers, lines, fresh, |text| Ok(split(text)))
}
// SitePatchFormat v1 stores each list as an independent JSON array. Do
// not split its elements at punctuation, including "|" inside an alias.
pub(in crate::ui::original) fn with_lists(
    current: &Value,
    headers: &[String],
    lines: &[Vec<String>],
    fresh: Fresh<'_>,
    read_list: fn(&str) -> Local<Vec<String>>,
) -> Local<(Value, Vec<Value>)> {
    if !(1..=8000).contains(&lines.len()) || headers.len() > CSV_COLUMNS.len() + 1 {
        return Err(INVALID);
    }
    let mut cols = BTreeMap::new();
    for (i, header) in headers.iter().enumerate() {
        let k = key(header);
        let col = CSV_COLUMNS
            .iter()
            .position(|c| key(c) == k)
            .or((k == "fusion").then_some(FUSION))
            .ok_or(INVALID)?;
        if cols.insert(col, i).is_some() {
            return Err(INVALID);
        }
    }
    let sheet = Sheet { cols, read_list };
    if !sheet.has(3) || lines.iter().any(|row| row.len() != headers.len()) {
        return Err(INVALID);
    }
    let mut families = Vec::with_capacity(lines.len());
    for row in lines {
        if !matches!(
            key(sheet.cell(row, FUSION)).as_str(),
            "" | "remplacer" | "completer"
        ) {
            return Err(INVALID);
        }
        families.push(sheet.family(row)?);
    }
    let mut next = current.clone();
    let mut changes = vec![];
    let mut seen = BTreeSet::new();
    for (row, family) in lines.iter().zip(&families) {
        if *family != 0 {
            continue;
        }
        let row = row.as_slice();
        let (given, name, complete) = (sheet.cell(row, 1), sheet.cell(row, 3), sheet.complete(row));
        let items = rows(&next, "cities")?;
        let same: Vec<usize> = (0..items.len())
            .filter(|&i| name_key(&items[i]) == key(name))
            .collect();
        if given.is_empty() && same.len() > 1 {
            return Err(INVALID);
        }
        let existing = if given.is_empty() {
            same.first().copied()
        } else {
            items.iter().position(|c| c["id"] == given)
        };
        // Compléter never duplicates a city known under another identifier.
        if complete && !given.is_empty() && existing.is_none() && !same.is_empty() {
            return Err(INVALID);
        }
        let before = existing.map(|i| items[i].clone());
        let id = match (&before, given) {
            (_, id) if !id.is_empty() => id.to_owned(),
            (Some(old), _) => old["id"].as_str().ok_or(INVALID)?.to_owned(),
            _ => fresh()?,
        };
        if !seen.insert(format!("city:{id}")) {
            return Err(INVALID);
        }
        let mut v = before.clone().unwrap_or_else(
            || json!({"id":id,"name":"","aliases":[],"rules":[],"excludedTerms":[]}),
        );
        if !complete || before.is_none() {
            rename(&mut v, name)
        }
        sheet.terms(row, 4, &mut v, complete)?;
        for c in [5, 6, 7, 8, 14] {
            sheet.text(row, c, &mut v, complete)
        }
        sheet.whole(row, 12, &mut v, complete)?;
        let position = sheet.position(row, &v, complete)?;
        locate(&mut v, position);
        if sheet.has(13) && (!complete || list_len(&v, "rules") == 0) {
            let rules = rules_in(sheet.cell(row, 13), &mut *fresh)?;
            if v["rules"] != rules {
                v["rules"] = rules
            }
        }
        let kind = verdict(&before, &v);
        let detail = match (&before, kind) {
            (None, _) => "Nouvelle ville de référence.".to_owned(),
            (Some(old), "Modification") => city_detail(old, &v, complete),
            _ => kept(complete).to_owned(),
        };
        store(&mut next, "cities", existing, v)?;
        changes.push(json!({"kind":kind,"type":"Ville","id":id,"name":name,"detail":detail}));
    }
    for (row, family) in lines.iter().zip(&families) {
        if *family != 1 {
            continue;
        }
        let row = row.as_slice();
        let (given, name, complete) = (sheet.cell(row, 1), sheet.cell(row, 3), sheet.complete(row));
        let parent = sheet.cell(row, 2);
        let owners: Vec<&Value> = if parent.is_empty() {
            vec![]
        } else {
            rows(&next, "cities")?
                .iter()
                .filter(|c| c["id"] == parent || name_key(c) == key(parent))
                .collect()
        };
        // VilleId is empty or names exactly one city, by identifier or by name.
        if !parent.is_empty() && owners.len() != 1 {
            return Err(INVALID);
        }
        let city_id = owners
            .first()
            .and_then(|c| c["id"].as_str())
            .unwrap_or("")
            .to_owned();
        let city_name = owners
            .first()
            .and_then(|c| c["name"].as_str())
            .unwrap_or("")
            .to_owned();
        let items = rows(&next, "sites")?;
        // An omitted VilleId keeps a known parent; an explicit empty one detaches.
        let scoped = |s: &Value| !sheet.has(2) || s["cityId"].as_str() == Some(city_id.as_str());
        let same: Vec<usize> = (0..items.len())
            .filter(|&i| scoped(&items[i]) && name_key(&items[i]) == key(name))
            .collect();
        if given.is_empty() && same.len() > 1 {
            return Err(INVALID);
        }
        let mut existing = if given.is_empty() {
            same.first().copied()
        } else {
            items.iter().position(|s| s["id"] == given)
        };
        if complete && existing.is_none() {
            if !given.is_empty() && !same.is_empty()
                || items.iter().any(|s| {
                    name_key(s) == key(name) && s["cityId"].as_str() != Some(city_id.as_str())
                })
            {
                return Err(INVALID);
            }
            if given.is_empty() {
                let aliases: Vec<usize> = (0..items.len())
                    .filter(|&i| {
                        scoped(&items[i])
                            && list(&items[i], "aliases")
                                .iter()
                                .any(|alias| key(alias) == key(name))
                    })
                    .collect();
                if aliases.len() > 1 {
                    return Err(INVALID);
                }
                existing = aliases.first().copied();
            }
        }
        let before = existing.map(|i| items[i].clone());
        let id = match (&before, given) {
            (_, id) if !id.is_empty() => id.to_owned(),
            (Some(old), _) => old["id"].as_str().ok_or(INVALID)?.to_owned(),
            _ => fresh()?,
        };
        if !seen.insert(format!("site:{id}")) {
            return Err(INVALID);
        }
        let mut v = before.clone().unwrap_or_else(
            || json!({"id":id,"cityId":"","name":"","aliases":[],"openings":[],"closedDates":[]}),
        );
        if (sheet.has(2) || before.is_none())
            && (!complete || v["cityId"].as_str().is_none_or(str::is_empty))
            && v["cityId"].as_str() != Some(city_id.as_str())
        {
            v["cityId"] = json!(city_id)
        }
        if !complete || before.is_none() {
            rename(&mut v, name)
        }
        sheet.terms(row, 4, &mut v, complete)?;
        let known = v["address"].as_str().unwrap_or("").to_owned();
        let mut address = if sheet.has(9) && (!complete || known.trim().is_empty()) {
            sheet.cell(row, 9).to_owned()
        } else {
            known.clone()
        };
        let position = sheet.position(row, &v, complete)?;
        if complete && known.trim().is_empty() && !v["latitude"].is_null() && !address.is_empty() {
            // A personalised point without address only takes the address of
            // a line that identifies the same point.
            let incoming = sheet.position(row, &Value::Null, true)?;
            if incoming.0.as_f64() != v["latitude"].as_f64()
                || incoming.1.as_f64() != v["longitude"].as_f64()
            {
                address = known.clone()
            }
        }
        if address != known {
            v["address"] = json!(address)
        }
        sheet.text(row, 19, &mut v, complete);
        sheet.text(row, 20, &mut v, complete);
        sheet.whole(row, 18, &mut v, complete)?;
        if sheet.has(17) && (!complete || list_len(&v, "openings") == 0) {
            let raw = sheet.cell(row, 17);
            let openings: Value = if raw.is_empty() {
                json!([])
            } else {
                serde_json::from_str(raw).map_err(|_| INVALID)?
            };
            if !openings.is_array() {
                return Err(INVALID);
            }
            if v["openings"] != openings {
                v["openings"] = openings
            }
        }
        // A destination address never takes the point of another address.
        if !complete
            || !sheet.has(9)
            || address.is_empty()
            || phrase(&address) == phrase(sheet.cell(row, 9))
        {
            locate(&mut v, position)
        }
        let kind = verdict(&before, &v);
        let detail = match (kind, complete) {
            ("Ajout", _) if city_id.is_empty() => {
                "Nouveau site · commune non renseignée.".to_owned()
            }
            ("Ajout", _) => format!("Nouveau site rattaché à {city_name}."),
            ("Modification", true) => {
                "Complément du site ; valeurs déjà renseignées conservées.".to_owned()
            }
            ("Modification", false) => {
                "Nom, commune, alias, adresse ou coordonnées du site modifiés.".to_owned()
            }
            _ => kept(complete).to_owned(),
        };
        store(&mut next, "sites", existing, v)?;
        changes.push(json!({"kind":kind,"type":"Site","id":id,"name":name,"detail":detail}));
    }
    for (row, family) in lines.iter().zip(&families) {
        if *family != 2 {
            continue;
        }
        let row = row.as_slice();
        let (given, name, complete) = (sheet.cell(row, 1), sheet.cell(row, 3), sheet.complete(row));
        let reference = sheet.cell(row, 15);
        let owners: Vec<&Value> = rows(&next, "sites")?
            .iter()
            .filter(|s| s["id"] == reference || name_key(s) == key(reference))
            .collect();
        if reference.is_empty() || owners.len() != 1 {
            return Err(INVALID);
        }
        let site_id = owners[0]["id"].as_str().ok_or(INVALID)?.to_owned();
        let site_name = owners[0]["name"].as_str().unwrap_or("").to_owned();
        let items = rows(&next, "buildings")?;
        let same: Vec<usize> = (0..items.len())
            .filter(|&i| {
                items[i]["siteId"].as_str() == Some(site_id.as_str())
                    && name_key(&items[i]) == key(name)
            })
            .collect();
        if given.is_empty() && same.len() > 1 {
            return Err(INVALID);
        }
        let existing = if given.is_empty() {
            same.first().copied()
        } else {
            items.iter().position(|b| b["id"] == given)
        };
        let before = existing.map(|i| items[i].clone());
        let id = match (&before, given) {
            (_, id) if !id.is_empty() => id.to_owned(),
            (Some(old), _) => old["id"].as_str().ok_or(INVALID)?.to_owned(),
            _ => fresh()?,
        };
        if !seen.insert(format!("building:{id}")) {
            return Err(INVALID);
        }
        let mut v = before
            .clone()
            .unwrap_or_else(|| json!({"id":id,"siteId":"","name":"","aliases":[]}));
        if !complete || before.is_none() {
            if v["siteId"].as_str() != Some(site_id.as_str()) {
                v["siteId"] = json!(site_id)
            }
            rename(&mut v, name)
        }
        sheet.terms(row, 4, &mut v, complete)?;
        sheet.text(row, 16, &mut v, complete);
        let kind = verdict(&before, &v);
        store(&mut next, "buildings", existing, v)?;
        changes.push(json!({"kind":kind,"type":"Bâtiment","id":id,"name":name,"detail":format!("Rattachement au site {site_name}.")}));
    }
    Ok((next, changes))
}
fn list_len(v: &Value, k: &str) -> usize {
    v[k].as_array().map_or(0, Vec::len)
}
