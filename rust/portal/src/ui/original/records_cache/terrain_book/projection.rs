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
        let configured = s(data, "titleColumn");
        let title = if configured.is_empty() {
            title
        } else {
            let mut found = headers
                .iter()
                .enumerate()
                .filter(|(_, name)| name.as_str() == configured);
            let first = found.next().map(|(i, _)| i);
            if found.next().is_none() { first } else { None }
        };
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
