//! Compare only original columns. Reapplying a reference must not append a
//! second generation of the derived columns, or alter the saved observation.
use super::*;
use std::collections::{BTreeSet, HashMap};

const STATES: [&str; 5] = [
    "Matched",
    "Unmatched",
    "Ambiguous",
    "TitleUnavailable",
    "SiteOnly",
];
const LABELS: [&str; 5] = [
    "Reconnue",
    "Non repérée",
    "Ambiguë",
    "Titre indisponible",
    "Commune non renseignée",
];
const EXTRAS: [(&str, &str); 8] = [
    ("cityName", "Ville détectée"),
    ("state", "Repérage ville"),
    ("siteName", "Site détecté"),
    ("region", "Région de la ville"),
    ("department", "Département de la ville"),
    ("sector", "Secteur de la ville"),
    ("buildingName", "Bâtiment détecté"),
    ("territoryPath", "Hiérarchie territoriale"),
];

struct Detection<'a> {
    data: &'a Value,
    matcher: detect::Matcher<'a>,
    title: Option<usize>,
    cities: HashMap<&'a str, &'a Value>,
}
impl<'a> Detection<'a> {
    fn new(data: &'a Value, headers: &[String], title: Option<usize>) -> Local<Option<Self>> {
        if data["enabled"] != true
            || rows(data, "cities")?.is_empty() && rows(data, "sites")?.is_empty()
        {
            return Ok(None);
        }
        let (title, _) = resolve_title(data, headers, title);
        let cities = rows(data, "cities")?
            .iter()
            .map(|v| (s(v, "id"), v))
            .collect();
        Ok(Some(Self {
            data,
            matcher: detect::Matcher::new(data)?,
            title,
            cities,
        }))
    }
    fn find(&self, row: &[String], fields: &Value) -> Local<Value> {
        let title = self
            .title
            .and_then(|i| row.get(i))
            .map_or("", String::as_str);
        reference::decision(self.data, &self.matcher, title, fields, None)
    }
    fn extra(&self, key: &str) -> bool {
        match key {
            "cityName" | "state" => true,
            "siteName" => self.data["sites"].as_array().is_some_and(|v| !v.is_empty()),
            "buildingName" => self.data["buildings"]
                .as_array()
                .is_some_and(|v| !v.is_empty()),
            _ => self.cities.values().any(|city| !s(city, key).is_empty()),
        }
    }
    fn cell(&self, found: &Value, key: &str) -> Local<String> {
        Ok(match key {
            "cityName" | "siteName" | "buildingName" => s(found, key),
            "state" => LABELS[state(found)?],
            _ => self
                .cities
                .get(s(found, "cityId"))
                .map_or("", |city| s(city, key)),
        }
        .to_owned())
    }
}
fn state(found: &Value) -> Local<usize> {
    found["state"]
        .as_u64()
        .filter(|&n| n < 5)
        .map(|n| n as usize)
        .ok_or(INVALID)
}
fn status(found: &Value) -> Local<&'static str> {
    if found.is_null() {
        Ok("Désactivé")
    } else {
        Ok(STATES[state(found)?])
    }
}
fn place(found: &Value) -> String {
    if found.is_null() {
        return "—".into();
    }
    ["cityName", "siteName", "buildingName"]
        .iter()
        .map(|k| s(found, k))
        .filter(|n| !n.trim().is_empty())
        .collect::<Vec<_>>()
        .join(" / ")
}
fn unique(names: &mut BTreeSet<String>, label: &str) -> String {
    let mut name = label.to_owned();
    let mut n = 2;
    while !names.insert(detect::phrase(&name)) {
        name = format!("{label} ({n})");
        n += 1;
    }
    name
}
#[derive(Default)]
pub(super) struct Report {
    pub total: usize,
    pub changed: usize,
    pub changes: Vec<Value>,
    headers: Vec<String>,
    columns: Vec<Vec<String>>,
}
impl Report {
    pub fn preview(ctx: &Context<'_>, draft: &Value) -> Local<Self> {
        let Some(file) = ctx.file.filter(|_| ctx.current()) else {
            return Ok(Self::default());
        };
        let native = native(file)?;
        let title = file.mapping.indices(native).get("title").copied();
        let old = configured(ctx.saved);
        let new = configured(draft);
        let before = Detection::new(&old, native, title)?;
        let after = Detection::new(&new, native, title)?;
        let mut names = native
            .iter()
            .map(|s| detect::phrase(s))
            .collect::<BTreeSet<_>>();
        let mut extra = vec![];
        let mut result = Self {
            total: file.table.rows().len(),
            ..Default::default()
        };
        if let Some(after) = &after {
            for (key, label) in EXTRAS {
                if after.extra(key) {
                    result.headers.push(unique(&mut names, label));
                    extra.push(key);
                }
            }
        }
        let count = native.len() + extra.len();
        if count > 256 || count.saturating_mul(result.total) > 1_000_000 {
            return Err("Le relevé enrichi dépasse les limites de la grille locale.");
        }
        // Only explicitly referenced columns are needed by contextual rules.
        let mut wanted = BTreeSet::new();
        for dictionary in [&old, &new] {
            wanted.insert(s(dictionary, "locationColumn"));
            for city in rows(dictionary, "cities")? {
                for rule in rows(city, "rules")? {
                    wanted.insert(s(rule, "contextColumn"));
                }
            }
        }
        wanted.remove("");
        let indices = native
            .iter()
            .enumerate()
            .filter(|(_, header)| wanted.contains(header.as_str()))
            .collect::<Vec<_>>();
        let detect = |m: &Option<Detection<'_>>, row: &[String], fields: &Value| {
            m.as_ref().map_or(Ok(Value::Null), |m| m.find(row, fields))
        };
        for (i, row) in file.table.rows().iter().enumerate() {
            let mut fields = json!({});
            for &(col, header) in &indices {
                fields[header.as_str()] = json!(row[col]);
            }
            let prior = detect(&before, row, &fields)?;
            let found = detect(&after, row, &fields)?;
            if ["state", "cityId", "siteId", "buildingId"]
                .iter()
                .any(|&key| prior[key] != found[key])
            {
                result.changed += 1;
                if result.changes.len() < 1000 {
                    result.changes.push(json!({"rowIndex":i,"before":place(&prior),"after":place(&found),
                        "stateBefore":status(&prior)?,"stateAfter":status(&found)?,
                        "explanation":found["explanation"].as_str().unwrap_or("Détection désactivée dans le brouillon.")}));
                }
            }
            if let Some(after) = &after {
                result.columns.push(
                    extra
                        .iter()
                        .map(|key| after.cell(&found, key))
                        .collect::<Local<Vec<_>>>()?,
                );
            }
        }
        Ok(result)
    }
    pub fn materialize(&self, file: &LocalFileState) -> Local<List> {
        let native = native(file)?;
        let mut headers = native.to_vec();
        headers.extend(self.headers.iter().cloned());
        let mut rows = Vec::with_capacity(file.table.rows().len());
        for (i, original) in file.table.rows().iter().enumerate() {
            let mut row = original[..native.len()].to_vec();
            if !self.headers.is_empty() {
                row.extend(self.columns.get(i).ok_or(STALE)?.iter().cloned());
            }
            rows.push(row);
        }
        let mut table = List::from_snapshot(headers, rows)?;
        table.add(&file.table.basket().iter().copied().collect::<Vec<_>>())?;
        Ok(table)
    }
}
pub(super) fn simulate(d: &Value, a: &Value, version: u64) -> Local<Value> {
    let title = text(a, "title", 20000)?;
    let mut context = json!({});
    if let Some(ctx) = a.get("context") {
        if !ctx.is_object() || team::wire(ctx, false)?.len() > 64000 {
            return Err("Données absentes ou trop volumineuses : context");
        }
        let map = ctx.as_object().ok_or(INVALID)?;
        if map.len() > 32
            || map.iter().any(|(k, v)| {
                !entries::valid(k, false)
                    || v.as_str().is_none_or(|v| v.encode_utf16().count() > 2000)
            })
        {
            return Err("Le test accepte 32 colonnes de contexte de 2 000 caractères au maximum.");
        }
        context = ctx.clone()
    }
    let mut found = detect::explain(&configured(d), title, &context)?;
    found["rowIndex"] = json!(0);
    for field in ["cityId", "cityName", "siteId", "buildingId"] {
        if found[field] == "" {
            found[field] = Value::Null;
        }
    }
    Ok(
        json!({"title":title,"match":found,"highlights":detect::highlights(title,&found),"draftVersion":version}),
    )
}

pub(super) fn resolve_title(
    dict: &Value,
    headers: &[String],
    mapped: Option<usize>,
) -> (Option<usize>, &'static str) {
    let configured = s(dict, "titleColumn");
    if !configured.is_empty() {
        let mut found = headers
            .iter()
            .enumerate()
            .filter(|(_, name)| name.as_str() == configured);
        let first = found.next().map(|(i, _)| i);
        if found.next().is_none() {
            (
                first,
                if first.is_some() {
                    "configured"
                } else {
                    "missing-override"
                },
            )
        } else {
            (None, "ambiguous")
        }
    } else if mapped.is_some() {
        (mapped, "mapped")
    } else {
        (None, "missing")
    }
}

pub(super) struct Enrichment {
    pub matches: Vec<Value>,
    pub applied: bool,
    pub message: String,
}

// Only tickets with a recorded correction need a count, but a duplicate
// outside the requested page must still suppress the manual decision.
fn id_counts(
    file: &LocalFileState,
    id_idx: Option<usize>,
    local: &BTreeMap<&str, &Value>,
) -> BTreeMap<String, usize> {
    let mut counts = BTreeMap::new();
    if let Some(column) = id_idx
        && !local.is_empty()
    {
        for row in file.table.rows() {
            let id = row.get(column).map_or("", String::as_str).trim();
            if !id.is_empty() && local.contains_key(id) {
                *counts.entry(id.to_owned()).or_default() += 1;
            }
        }
    }
    counts
}

fn manual_for<'a>(
    row: &[String],
    id_idx: Option<usize>,
    id_counts: &BTreeMap<String, usize>,
    local: &BTreeMap<&str, &'a Value>,
    dict: &Value,
) -> Option<&'a Value> {
    let id = id_idx
        .and_then(|i| row.get(i))
        .map_or("", String::as_str)
        .trim();
    if id.is_empty() || id_counts.get(id) != Some(&1) {
        return None;
    }
    let c = local.get(id)?;
    if dict["enabled"] == true || c["explicit"] == true {
        Some(*c)
    } else {
        None
    }
}

fn message_for(dict: &Value, title_state: &str, matches: &[Value]) -> String {
    let count = |state: u64| {
        matches
            .iter()
            .filter(|m| m["state"].as_u64() == Some(state))
            .count()
    };
    let (matched, unmatched, ambiguous, no_title, site_only) =
        (count(0), count(1), count(2), count(3), count(4));
    let priorities: Vec<&str> = rows(dict, "sourcePriority")
        .unwrap_or(&[])
        .iter()
        .filter_map(Value::as_str)
        .collect();
    let mut message = if priorities.contains(&"location")
        || matches.iter().any(|m| m["isOverride"] == true)
    {
        format!(
            "Localisation selon l’ordre configuré : {matched} lignes reconnues, {unmatched} sans correspondance, {ambiguous} ambiguës, {no_title} sans source exploitable."
        )
    } else if matches!(title_state, "configured" | "mapped") {
        format!(
            "Villes déduites des titres : {matched} lignes reconnues, {unmatched} sans correspondance, {ambiguous} ambiguës, {no_title} sans titre exploitable."
        )
    } else if title_state == "ambiguous" {
        "Repérage des villes suspendu : plusieurs colonnes de titre sont possibles. Choisissez la colonne exacte dans les options Villes.".to_owned()
    } else if title_state == "missing-override" {
        "Repérage des villes suspendu : la colonne de titre configurée est absente. Vérifiez les options Villes et les correspondances du dashboard.".to_owned()
    } else {
        "Repérage des villes suspendu : aucune colonne de titre n’est reconnue. Choisissez la colonne exacte dans les options Villes.".to_owned()
    };
    if site_only > 0 {
        message = format!(
            "Localisation : {matched} lignes avec commune reconnue, {site_only} lignes avec site reconnu sans commune renseignée, {unmatched} sans correspondance, {ambiguous} ambiguës, {no_title} sans source exploitable."
        );
    }
    message
}

pub(super) fn enrich(
    file: &LocalFileState,
    dict: &Value,
    source_key: &str,
    store: &Value,
) -> Local<Enrichment> {
    enrich_rows(file, dict, source_key, store, None)
}

pub(super) fn enrich_rows(
    file: &LocalFileState,
    dict: &Value,
    source_key: &str,
    store: &Value,
    page: Option<&BTreeSet<usize>>,
) -> Local<Enrichment> {
    let wanted = |i: usize| page.is_none_or(|rows| rows.contains(&i));
    let native = native(file)?;
    let mapped_title = file.mapping.indices(native).get("title").copied();
    let (_, title_state) = resolve_title(dict, native, mapped_title);
    let entries: &[Value] = store["overrides"]
        .as_array()
        .map(Vec::as_slice)
        .ok_or("Le fichier des corrections locales est invalide.")?;
    let mut counts: BTreeMap<&str, usize> = BTreeMap::new();
    for e in entries
        .iter()
        .filter(|e| !source_key.is_empty() && s(e, "sourceKey") == source_key)
    {
        *counts.entry(s(e, "ticketId")).or_default() += 1;
    }
    let local: BTreeMap<&str, &Value> = entries
        .iter()
        .filter(|e| s(e, "sourceKey") == source_key && counts.get(s(e, "ticketId")) == Some(&1))
        .map(|e| (s(e, "ticketId"), e))
        .collect();
    let explicit = entries.iter().any(|e| {
        s(e, "sourceKey") == source_key && !source_key.is_empty() && e["explicit"] == true
    });
    let matcher_data = configured(dict);
    let Some(detection) = Detection::new(&matcher_data, native, mapped_title)? else {
        if !explicit {
            return Ok(Enrichment {
                matches: vec![],
                applied: false,
                message: if dict["enabled"] != true {
                    "Le repérage des villes est désactivé dans les options.".into()
                } else {
                    "Ajoutez une ville ou un site et ses variantes dans le référentiel pour activer le repérage.".into()
                },
            });
        }
        let id_idx = file.mapping.indices(native).get("id").copied();
        let id_counts = id_counts(file, id_idx, &local);
        let matches: Vec<Value> = file.table.rows().iter().enumerate().filter(|(i,_)|wanted(*i)).map(|(i, row)| {
            let mut m = json!({"state":3,"cityId":"","cityName":"","siteId":"","siteName":"","buildingId":"","buildingName":"","siteState":"unmatched","candidateIds":[],"isOverride":false,"confidence":"none","explanation":"Aucune source de localisation configurée n’a fourni de lieu.","evidence":[]});
            m["rowIndex"] = json!(i);
            if let Some(c) = manual_for(row, id_idx, &id_counts, &local, dict) { m = apply_correction(m, c, dict); }
            m
        }).collect();
        return Ok(Enrichment {
            applied: true,
            message: message_for(dict, title_state, &matches),
            matches,
        });
    };
    let id_idx = file.mapping.indices(native).get("id").copied();
    let id_counts = id_counts(file, id_idx, &local);
    let mut matches = Vec::with_capacity(page.map_or(file.table.rows().len(), BTreeSet::len));
    for (i, row) in file
        .table
        .rows()
        .iter()
        .enumerate()
        .filter(|(i, _)| wanted(*i))
    {
        let mut fields = json!({});
        for (col, header) in native.iter().enumerate() {
            fields[header.as_str()] = json!(row.get(col).map_or("", String::as_str));
        }
        let mut m = detection.find(row, &fields)?;
        m["rowIndex"] = json!(i);
        if let Some(c) = manual_for(row, id_idx, &id_counts, &local, dict) {
            m = apply_correction(m, c, dict);
        }
        matches.push(m);
    }
    for item in &mut matches {
        for field in ["cityId", "cityName", "siteId", "buildingId"] {
            if item[field] == "" {
                item[field] = Value::Null
            }
        }
    }
    let message = message_for(dict, title_state, &matches);
    Ok(Enrichment {
        applied: true,
        message,
        matches,
    })
}

fn apply_correction(base: Value, correction: &Value, dict: &Value) -> Value {
    let cities: &[Value] = rows(dict, "cities").unwrap_or(&[]);
    let sites: &[Value] = rows(dict, "sites").unwrap_or(&[]);
    let city_id = s(correction, "cityId");
    let site_id = s(correction, "siteId");
    let city = if city_id.is_empty() {
        None
    } else {
        cities.iter().find(|c| s(c, "id") == city_id)
    };
    let site = if site_id.is_empty() {
        None
    } else {
        sites
            .iter()
            .find(|site| s(site, "id") == site_id && s(site, "cityId") == city_id)
    };
    let mut m = base;
    // A manual decision replaces the complete automatic explanation.
    m["evidence"] = json!([]);
    m["candidateIds"] = json!([]);
    if (!city_id.is_empty() && city.is_none())
        || (!site_id.is_empty() && site.is_none())
        || (city.is_none() && site.is_none())
    {
        m["cityId"] = json!("");
        m["cityName"] = json!("");
        m["siteId"] = json!("");
        m["siteName"] = json!("");
        m["siteState"] = json!("unmatched");
        m["buildingId"] = json!("");
        m["buildingName"] = json!("");
        m["state"] = json!(2);
        m["isOverride"] = json!(true);
        m["confidence"] = json!("manual-invalid");
        m["explanation"] = json!(
            "La correction locale fait référence à une ville ou un site retiré du dictionnaire. Revoyez cette correction."
        );
        return m;
    }
    m["cityId"] = json!(city.map(|c| s(c, "id")).unwrap_or(""));
    m["cityName"] = json!(city.map(|c| s(c, "name")).unwrap_or(""));
    m["siteId"] = json!(site.map(|site| s(site, "id")).unwrap_or(""));
    m["siteName"] = json!(site.map(|site| s(site, "name")).unwrap_or(""));
    m["siteState"] = json!(if site.is_some() {
        "matched"
    } else {
        "unmatched"
    });
    m["buildingId"] = json!("");
    m["buildingName"] = json!("");
    m["state"] = json!(if city.is_some() { 0 } else { 4 });
    m["candidateIds"] = json!(city.map(|c| vec![json!(s(c, "id"))]).unwrap_or_default());
    m["isOverride"] = json!(true);
    m["confidence"] = json!("manual");
    let reason = s(correction, "reason");
    m["explanation"] = json!(format!(
        "Correction locale explicite du ticket, {}. Motif : {}. Les cellules GLPI sont conservées.",
        fmt_updated(s(correction, "updatedUtc"))
            .map(|d| format!("enregistrée le {d}"))
            .unwrap_or_else(|| "date non renseignée".into()),
        if reason.is_empty() {
            "non précisé"
        } else {
            reason
        }
    ));
    m
}

fn fmt_updated(stamp: &str) -> Option<String> {
    let when = chrono::DateTime::parse_from_rfc3339(stamp).ok()?;
    Some(
        crate::schedule::local_time(when.timestamp())?
            .format("%d/%m/%Y %H:%M")
            .to_string(),
    )
}
pub(super) fn project(file: &LocalFileState, dict: &Value, matches: &[Value]) -> Local<List> {
    let native = native(file)?;
    let mapped_title = file.mapping.indices(native).get("title").copied();
    let Some(detection) = Detection::new(dict, native, mapped_title)? else {
        let mut table = List::from_snapshot(
            native.to_vec(),
            file.table
                .rows()
                .iter()
                .map(|r| r[..native.len()].to_vec())
                .collect(),
        )?;
        table.add(&file.table.basket().iter().copied().collect::<Vec<_>>())?;
        return Ok(table);
    };
    if matches.len() != file.table.rows().len() {
        return Err(STALE);
    }
    let mut names: BTreeSet<String> = native.iter().map(|s| detect::phrase(s)).collect();
    let mut headers = native.to_vec();
    let mut extra: Vec<&str> = vec![];
    for (key, label) in EXTRAS {
        if detection.extra(key) {
            headers.push(unique(&mut names, label));
            extra.push(key);
        }
    }
    let mut rows_out = Vec::with_capacity(file.table.rows().len());
    for (i, original) in file.table.rows().iter().enumerate() {
        let mut row = original[..native.len()].to_vec();
        row.extend(
            extra
                .iter()
                .map(|key| detection.cell(&matches[i], key))
                .collect::<Local<Vec<_>>>()?,
        );
        rows_out.push(row);
    }
    let mut table = List::from_snapshot(headers, rows_out)?;
    table.add(&file.table.basket().iter().copied().collect::<Vec<_>>())?;
    Ok(table)
}
