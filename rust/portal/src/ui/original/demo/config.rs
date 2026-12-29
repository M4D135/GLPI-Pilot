//! Configuration proposals created in this exercise only. No path, URL,
// login or connection setting is taken from the sending machine.
use super::super::preferences;
use super::{BAD, Demo, Local, Value, json, library::field, team};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, BTreeSet};

pub(in super::super) const OPS: &[&str] = &[
    "workspace.publishConfiguration",
    "workspace.configuration.preview",
    "configuration.apply",
];
const EXPIRED: &str = "L’aperçu d’import a expiré.";
const INVALID: &str = "Cette contribution ne contient pas de configuration d’équipe.";
const REFUSE: &str = "Le pilotage possède un seul ordre de priorité météo. Choisissez les paramètres actuels ou ceux du fichier.";
const MASK: u64 = 120;
const SCHEMA: &str = "glpi-pilot.configuration";
// The non-business defaults in the portable file come from the compiled reference.
const PORTABLE: &[&str] = &[
    "portalUrl",
    "browserChannel",
    "theme",
    "autoMode",
    "columnPreparationMode",
    "autoSaveXlsx",
    "readySelector",
    "nextSelector",
    "selectorOrigin",
    "timeoutSeconds",
    "downloadTimeoutSeconds",
    "listTimeoutSeconds",
    "detailTimeoutSeconds",
    "reconnectAttempts",
    "resumePagination",
    "checkpointMaximumAgeMinutes",
    "minimumFreeSpaceMb",
    "maxPages",
    "maxRows",
    "expectedTotal",
    "tableSelector",
    "tableHeaderFingerprint",
    "tableFrameOrigin",
    "tableFrameName",
    "tableTargetUrl",
    "nativeSelectorOrigin",
    "nativeMenuSelector",
    "nativeFormatSelector",
    "nativeFormatValue",
    "nativeScopeSelector",
    "nativeScopeValue",
    "nativeSubmitSelector",
    "ticketDetails",
    "dashboard",
    "cities",
    "queries",
    "sources",
];
const DASH: &[&str] = &[
    "columnMappings",
    "staleDays",
    "oldDays",
    "dueSoonHours",
    "dateCulture",
    "numberCulture",
    "sourceTimeZone",
    "multiValueSeparators",
    "valueDictionaries",
    "dueHorizonHours",
    "satisfactionScale",
    "historyCadenceHours",
    "layout",
    "business",
    "personalLayout",
    "weather",
    "assignmentCountingMode",
    "priorityRules",
];
const CITIES: &[&str] = &[
    "enabled",
    "titleColumn",
    "cities",
    "sites",
    "buildings",
    "locationColumn",
    "sourcePriority",
];
const LAYOUT: &[&str] = &["layout", "business", "personalLayout"];

fn properties(data: &Value, keys: &[&str]) -> Value {
    Value::Object(keys.iter().map(|&s| (s.into(), data[s].clone())).collect())
}
// Preserve user-defined mapping keys. Only model property names change case.
pub(super) fn convert(x: &Value, export: bool) -> Value {
    match x {
        Value::Array(a) => Value::Array(a.iter().map(|v| convert(v, export)).collect()),
        Value::Object(m) => Value::Object(
            m.iter()
                .map(|(key, v)| {
                    let mut k = key.clone();
                    if let Some(first) = k.get_mut(0..1) {
                        if export {
                            first.make_ascii_uppercase()
                        } else {
                            first.make_ascii_lowercase()
                        }
                    }
                    let child = if matches!(
                        key.as_str(),
                        "columnMappings"
                            | "ColumnMappings"
                            | "valueDictionaries"
                            | "ValueDictionaries"
                    ) {
                        v.clone()
                    } else {
                        convert(v, export)
                    };
                    (k, child)
                })
                .collect(),
        ),
        _ => x.clone(),
    }
}
fn project(s: &Value) -> Value {
    json!({"dashboard":properties(&s["dashboard"],DASH),"cities":properties(&s["cities"],CITIES),"queries":{"queries":s["queries"]["queries"]}})
}
fn publish(s: &Value, version: &str) -> Local<Value> {
    let mut portable = properties(&preferences::defaults(), PORTABLE);
    let public = project(s);
    for k in ["dashboard", "cities", "queries"] {
        portable[k] = public[k].clone()
    }
    let doc = json!({"Schema":SCHEMA,"SchemaVersion":1,"AppVersion":version,"Settings":convert(&portable,true)});
    if team::wire(&doc, false)?.len() > 16 * 1024 * 1024 {
        return Err(INVALID);
    }
    Ok(doc)
}
fn read(doc: &Value) -> Local<Value> {
    if doc["Schema"] != SCHEMA
        || doc["SchemaVersion"] != 1
        || doc["AppVersion"] != env!("CARGO_PKG_VERSION")
    {
        return Err(INVALID);
    }
    let view = project(&convert(&doc["Settings"], false));
    validate(&view)?;
    Ok(view)
}
fn list(v: &Value) -> &[Value] {
    v.as_array().map(Vec::as_slice).unwrap_or_default()
}
fn configured(b: &Value) -> bool {
    !list(&b["weatherRules"]).is_empty()
        || !list(&b["boardOverrides"]).is_empty()
        || b["notes"] != ""
        || b["freshnessWarningHours"] != 48
        || b["siteInterventionThreshold"] != 4
}
fn sections(a: &Value, b: &Value) -> Value {
    let info = |v: &Value| {
        let d = &v["dashboard"];
        [
            format!(
                "{} colonnes · {} · seuils {}/{} j",
                d["columnMappings"].as_object().map_or(0, |m| m.len()),
                d["dateCulture"].as_str().unwrap_or_default(),
                d["staleDays"],
                d["oldDays"]
            ),
            format!(
                "{} globaux / {} personnels · {} règles de pilotage",
                list(&d["layout"]["boards"]).len(),
                list(&d["personalLayout"]["boards"]).len(),
                list(&d["business"]["weatherRules"]).len()
            ),
            format!("{} requêtes", list(&v["queries"]["queries"]).len()),
            format!(
                "{} villes · {} sites",
                list(&v["cities"]["cities"]).len(),
                list(&v["cities"]["sites"]).len()
            ),
        ]
    };
    let (old, new) = (info(a), info(b));
    Value::Array(
        [
            "Indicateurs et règles",
            "Dashboards",
            "Requêtes",
            "Villes et sites",
        ]
        .iter()
        .enumerate()
        .map(|(i, title)| json!({"part":8<<i,"section":title,"current":old[i],"incoming":new[i]}))
        .collect(),
    )
}
fn order(items: &[Value]) -> Local<(Vec<String>, BTreeMap<String, &Value>)> {
    let mut keys = Vec::new();
    let mut map = BTreeMap::new();
    for (i, v) in items.iter().enumerate() {
        let k = v["Id"]
            .as_str()
            .map_or_else(|| i.to_string(), str::to_owned);
        if map.insert(k.clone(), v).is_some() {
            return Err("Des identifiants dupliqués empêchent le comparatif.");
        }
        keys.push(k);
    }
    Ok((keys, map))
}
fn walk(a: Option<&Value>, b: Option<&Value>, path: &str, out: &mut Vec<Value>) -> Local<()> {
    if a == b {
        return Ok(());
    }
    if out.len() >= 100_000 {
        return Err("Le comparatif dépasse 100 000 champs.");
    }
    match (a, b) {
        (Some(Value::Object(x)), Some(Value::Object(y))) => {
            for k in x.keys().chain(y.keys()).collect::<BTreeSet<_>>() {
                let p = if path.is_empty() {
                    k.clone()
                } else {
                    format!("{path}.{k}")
                };
                walk(x.get(k), y.get(k), &p, out)?;
            }
        }
        (Some(Value::Array(x)), Some(Value::Array(y))) => {
            let (left, x) = order(x)?;
            let (right, y) = order(y)?;
            if left != right && x.keys().eq(y.keys()) {
                out.push(json!({"path":format!("{path}.$ordre"),"change":"Réorganisation","current":left.join(" → "),"incoming":right.join(" → ")}));
            }
            for k in x.keys().chain(y.keys()).collect::<BTreeSet<_>>() {
                walk(
                    x.get(k).copied(),
                    y.get(k).copied(),
                    &format!("{path}[{k}]"),
                    out,
                )?;
            }
        }
        _ => {
            let label = |v: Option<&Value>| -> Local<String> {
                match v {
                    None => Ok("∅".into()),
                    Some(Value::String(s)) => Ok(s.clone()),
                    Some(v) => String::from_utf8(team::wire(v, false)?).map_err(|_| BAD),
                }
            };
            let change = if a.is_none() {
                "Ajout"
            } else if b.is_none() {
                "Suppression"
            } else {
                "Modification"
            };
            out.push(json!({"path":path,"change":change,"current":label(a)?,"incoming":label(b)?}));
        }
    }
    Ok(())
}

// section, JSON pointer, identity property, maximum number of entries
const COLLECTIONS: [(&str, &str, &str, usize); 8] = [
    ("queries", "/queries/queries", "id", 128),
    ("boards", "/dashboard/layout/boards", "id", 12),
    (
        "personal-boards",
        "/dashboard/personalLayout/boards",
        "id",
        12,
    ),
    ("presets", "/dashboard/layout/filterPresets", "name", 30),
    (
        "personal-presets",
        "/dashboard/personalLayout/filterPresets",
        "name",
        30,
    ),
    ("cities", "/cities/cities", "id", 1000),
    ("sites", "/cities/sites", "id", 2000),
    ("buildings", "/cities/buildings", "id", 5000),
];
fn validate(s: &Value) -> Local<()> {
    for (section, path, key, max) in COLLECTIONS {
        let rows = s.pointer(path).and_then(Value::as_array).ok_or(INVALID)?;
        let mut keys = BTreeSet::new();
        if rows.len() > max
            || section.ends_with("boards") && rows.is_empty()
            || rows.iter().any(|r| {
                r[key]
                    .as_str()
                    .is_none_or(|id| id.trim().is_empty() || !keys.insert(id))
                    || r["name"].as_str().is_none_or(|t| t.trim().is_empty())
            })
        {
            return Err(INVALID);
        }
    }
    let cities = &s["cities"];
    for (items, parent, target) in [
        ("sites", "cityId", "cities"),
        ("buildings", "siteId", "sites"),
    ] {
        let ids: BTreeSet<_> = list(&cities[target])
            .iter()
            .filter_map(|r| r["id"].as_str())
            .collect();
        if list(&cities[items]).iter().any(|r| {
            r[parent]
                .as_str()
                .is_none_or(|id| !id.is_empty() && !ids.contains(id))
        }) {
            return Err(INVALID);
        }
    }
    glpi_pilot::copies::workbook::validate(&s["dashboard"]["business"], &cities["sites"])
        .map_err(|_| INVALID)
}
fn review(s: &Value, proposed: &Value) -> Local<Value> {
    let current = project(s);
    validate(&current)?;
    validate(proposed)?;
    let mut fields = Vec::new();
    walk(
        Some(&convert(&current, true)),
        Some(&convert(proposed, true)),
        "",
        &mut fields,
    )?;
    let mut conflicts = Vec::new();
    for (section, path, k, _) in COLLECTIONS {
        if section == "cities" {
            let (a, b) = (
                &current["dashboard"]["business"],
                &proposed["dashboard"]["business"],
            );
            if configured(a) && configured(b) && a != b {
                conflicts.push(json!({"key":"pilot/profile","section":"pilot","name":"Paramètres du pilotage","choice":"current"}))
            }
        }
        let old = current
            .pointer(path)
            .and_then(Value::as_array)
            .ok_or(INVALID)?;
        let prior: BTreeMap<_, _> = old
            .iter()
            .map(|x| (x[k].as_str().unwrap_or_default(), x))
            .collect();
        for r in proposed
            .pointer(path)
            .and_then(Value::as_array)
            .ok_or(INVALID)?
        {
            let id = r[k].as_str().ok_or(INVALID)?;
            if prior.get(id).is_some_and(|&v| v != r) {
                conflicts.push(json!({"key":format!("{section}/{id}"),"section":section,"name":r["name"],"choice":"current"}))
            }
        }
    }
    Ok(json!({"sections":sections(&current,proposed),"fields":fields,"conflicts":conflicts}))
}
type Remap = BTreeMap<String, String>;
fn remap_key(s: &str, maps: &Remap) -> String {
    for p in ["query:", "query-group:"] {
        if let Some(suffix) = s.strip_prefix(p)
            && let Some(n) = maps.get(&format!("queries/{suffix}"))
        {
            return format!("{p}{n}");
        }
    }
    s.to_owned()
}
fn remap_board(x: &mut Value, maps: &Remap) {
    match x {
        Value::Array(a) => a.iter_mut().for_each(|v| remap_board(v, maps)),
        Value::Object(m) => {
            for (k, v) in m {
                if k == "sourceKey" {
                    if let Some(s) = v.as_str() {
                        *v = json!(remap_key(s, maps))
                    }
                } else if matches!(k.as_str(), "comparisonFilters" | "filters" | "widgets") {
                    remap_board(v, maps)
                }
            }
        }
        _ => (),
    }
}
fn variant(key: &str, row: &Value) -> Local<String> {
    // Guid(byte[]) uses little-endian data fields for the first 8 bytes.
    let mut h = Sha256::new();
    h.update(key.as_bytes());
    h.update(b"/");
    h.update(team::wire(&convert(row, true), false)?);
    let mut data = h.finalize();
    data[..4].reverse();
    data[4..6].reverse();
    data[6..8].reverse();
    Ok(format!(
        "{:032x}",
        u128::from_be_bytes(data[..16].try_into().map_err(|_| BAD)?)
    ))
}
fn combine(
    out: &mut Value,
    source: &Value,
    i: usize,
    choices: &Value,
    maps: &mut Remap,
) -> Local<()> {
    let (section, path, k, max) = COLLECTIONS[i];
    let rows = out
        .pointer_mut(path)
        .and_then(Value::as_array_mut)
        .ok_or(INVALID)?;
    for item in source
        .pointer(path)
        .and_then(Value::as_array)
        .ok_or(INVALID)?
    {
        let mut r = item.clone();
        match section {
            "sites" | "buildings" => {
                let (parent, prop) = if section == "sites" {
                    ("cities", "cityId")
                } else {
                    ("sites", "siteId")
                };
                if let Some(id) = r[prop].as_str()
                    && let Some(new) = maps.get(&format!("{parent}/{id}"))
                {
                    r[prop] = json!(new)
                }
            }
            "queries" | "cities" => (),
            _ => remap_board(&mut r, maps),
        }
        let id = r[k].as_str().ok_or(INVALID)?;
        let key = format!("{section}/{id}");
        if let Some(old) = rows.iter_mut().find(|old| old[k] == id) {
            if *old == r {
                continue;
            }
            match choices[&key].as_str().unwrap_or("current") {
                "current" => continue,
                "incoming" => {
                    *old = r;
                    continue;
                }
                "both" => {
                    if k == "id" {
                        r["id"] = json!(variant(&key, &r)?)
                    }
                    let name = r["name"].as_str().ok_or(INVALID)?;
                    let n: usize = name
                        .chars()
                        .scan(0, |t, c| {
                            *t += c.len_utf16();
                            (*t <= 105).then_some(c.len_utf8())
                        })
                        .sum();
                    r["name"] = json!(format!("{} (importé)", &name[..n]));
                    if rows.iter().any(|x| x[k] == r[k]) {
                        return Err(
                            "Le nom de la variante existe déjà. Renommez le contexte avant la fusion.",
                        );
                    }
                    maps.insert(key, r[k].as_str().ok_or(INVALID)?.to_string());
                }
                _ => return Err(BAD),
            }
        }
        if rows.len() >= max {
            return Err("La fusion dépasse la limite de la collection.");
        }
        rows.push(r)
    }
    Ok(())
}
fn apply(
    current: &Value,
    source: &Value,
    parts: u64,
    merge: bool,
    choices: &Value,
) -> Local<Value> {
    if parts == 0
        || parts & !MASK != 0
        || choices.as_object().is_none_or(|c| {
            c.values()
                .any(|v| !matches!(v.as_str(), Some("current" | "incoming" | "both")))
        })
    {
        return Err(BAD);
    }
    let mut out = current.clone();
    let mut maps = Remap::new();
    if parts & 8 != 0 {
        for &k in DASH.iter().filter(|k| !LAYOUT.contains(k)) {
            out["dashboard"][k] = source["dashboard"][k].clone()
        }
    }
    if parts & 32 != 0 {
        if merge {
            combine(&mut out, source, 0, choices, &mut maps)?
        } else {
            out["queries"] = source["queries"].clone()
        }
    }
    if parts & 16 != 0 {
        if merge {
            for i in 1..5 {
                combine(&mut out, source, i, choices, &mut maps)?
            }
            for layout in ["layout", "personalLayout"] {
                for (key, n) in [("catalogFavorites", 512), ("catalogRecent", 30)] {
                    let mut visited = BTreeSet::new();
                    let before = list(&current["dashboard"][layout][key])
                        .iter()
                        .filter_map(Value::as_str)
                        .map(str::to_owned);
                    let after = list(&source["dashboard"][layout][key])
                        .iter()
                        .filter_map(Value::as_str)
                        .map(|s| remap_key(s, &maps));
                    out["dashboard"][layout][key] = json!(
                        before
                            .chain(after)
                            .filter(|s| visited.insert(s.clone()))
                            .take(n)
                            .collect::<Vec<_>>()
                    );
                }
            }
            if choices["pilot/profile"] == "both" {
                return Err(REFUSE);
            }
            if choices["pilot/profile"] == "incoming"
                || !configured(&current["dashboard"]["business"])
            {
                out["dashboard"]["business"] = source["dashboard"]["business"].clone()
            }
        } else {
            for &k in LAYOUT {
                out["dashboard"][k] = source["dashboard"][k].clone()
            }
        }
    }
    if parts & 64 != 0 {
        if merge {
            for k in ["enabled", "titleColumn", "locationColumn", "sourcePriority"] {
                out["cities"][k] = source["cities"][k].clone()
            }
            for i in 5..8 {
                combine(&mut out, source, i, choices, &mut maps)?
            }
        } else {
            out["cities"] = source["cities"].clone()
        }
    }
    validate(&out)?;
    Ok(out)
}

pub(super) struct Draft {
    token: String,
    revision: u64,
    baseline: String,
    created: std::time::Instant,
    source: Option<(String, u64)>,
    view: Value,
}
impl Demo {
    pub(in super::super) fn config_bytes(&self, s: &Value) -> Local<Vec<u8>> {
        validate(s)?;
        team::wire(&publish(s, env!("CARGO_PKG_VERSION"))?, false)
    }
    pub(in super::super) fn config_read(
        &mut self,
        s: &Value,
        revision: u64,
        name: &str,
        bytes: &[u8],
    ) -> Local<Value> {
        if bytes.len() > 16 * 1024 * 1024 {
            return Err(INVALID);
        }
        let doc = serde_json::from_slice(bytes).map_err(|_| INVALID)?;
        let view = read(&doc)?;
        let mut result = review(s, &view)?;
        let token = team::guid()?;
        result["token"] = json!(token);
        result["name"] = json!(name);
        self.configuration_draft = Some(Draft {
            token,
            revision,
            baseline: crate::document::hash(s.to_string()),
            created: std::time::Instant::now(),
            source: None,
            view,
        });
        Ok(result)
    }
    pub(in super::super) fn configuration(
        &mut self,
        op: &str,
        args: &Value,
        settings: &mut Value,
        revision: u64,
    ) -> Local<Value> {
        match op {
            "workspace.publishConfiguration" => {
                let title = if args.get("title").is_some() {
                    field(args, "title", 300)?.trim()
                } else {
                    "Configuration de l’équipe"
                };
                let d = &settings["dashboard"];
                validate(settings)?;
                let body = format!(
                    "Configuration partagée\n\n{} tableaux de bord, {} correspondances de colonnes, {} requêtes, {} villes.\n\nSections : indicateurs, tableaux de bord, requêtes et villes. Examinez les différences avant de les appliquer sur ce poste.",
                    list(&d["layout"]["boards"]).len(),
                    d["columnMappings"].as_object().map_or(0, |m| m.len()),
                    list(&settings["queries"]["queries"]).len(),
                    list(&settings["cities"]["cities"]).len()
                );
                let doc = publish(settings, env!("CARGO_PKG_VERSION"))?;
                let item = team::Item::publication("configuration", title, &body, "", &doc)?;
                Ok(json!(self.space.save(item, None)?))
            }
            "workspace.configuration.preview" => {
                let id = field(args, "id", 80)?;
                let item = json!(self.space.get(id)?);
                if item["kind"] != "configuration" {
                    return Err(INVALID);
                }
                let view = read(&item["payload"])?;
                let mut result = review(settings, &view)?;
                let token = team::guid()?;
                result["token"] = json!(token);
                result["name"] = item["title"].clone();
                self.configuration_draft = Some(Draft {
                    token,
                    revision,
                    baseline: crate::document::hash(settings.to_string()),
                    created: std::time::Instant::now(),
                    source: Some((id.to_owned(), item["revision"].as_u64().ok_or(INVALID)?)),
                    view,
                });
                Ok(result)
            }
            "configuration.apply" => {
                let draft = self.configuration_draft.as_ref().ok_or(EXPIRED)?;
                if args["token"] != draft.token
                    || draft.revision != revision
                    || draft.created.elapsed().as_secs() >= 1200
                    || draft.baseline != crate::document::hash(settings.to_string())
                    || draft.source.as_ref().is_some_and(|(id, version)| {
                        self.space
                            .get(id)
                            .map_or(true, |row| json!(row)["revision"] != *version)
                    })
                {
                    return Err(EXPIRED);
                }
                let next = apply(
                    settings,
                    &draft.view,
                    args["parts"].as_u64().ok_or(BAD)?,
                    args.get("merge")
                        .map_or(Ok(true), |v| v.as_bool().ok_or(BAD))?,
                    args.get("choices").unwrap_or(&json!({})),
                )?;
                self.configuration_draft = None;
                *settings = next;
                Ok(settings.clone())
            }
            _ => Err(BAD),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn fixture() -> (Value, Value, Value) {
        let probe: Value =
            serde_json::from_str(include_str!("../../../../../parity/sharing.json")).unwrap();
        let mut current = preferences::defaults();
        current["dashboard"]["personalTechnician"] = json!("Fictif local");
        current["dashboard"]["openPersonalAfterExtraction"] = json!(true);
        current["dashboard"]["business"]["notes"] = json!("Plan local");
        current["cities"]["sites"] = probe["keep"]["sites"].clone();
        let mut other = current.clone();
        other["dashboard"]["personalTechnician"] = json!("Fictif privé");
        other["portalUrl"] = json!("https://fictif.invalid/");
        other["dashboard"]["business"]["notes"] = json!("Plan équipe");
        other["dashboard"]["staleDays"] = json!(12);
        other["cities"]["sites"][0]["name"] = json!("Nord");
        (probe, current, other)
    }
    #[test]
    fn configuration_reference_document_and_review() {
        let (r, s, p) = fixture();
        for (src, k) in [(&preferences::defaults(), "empty"), (&p, "payload")] {
            let doc = publish(src, "6.3.1").unwrap();
            assert!(!doc.to_string().contains("Fictif"));
            assert!(!doc.to_string().contains("fictif.invalid"));
            assert_eq!(doc["Schema"], r[k]["Schema"]);
            assert_eq!(doc["SchemaVersion"], r[k]["SchemaVersion"]);
            let expected = r[k]["Settings"].as_object().unwrap();
            assert_eq!(doc["Settings"].as_object().unwrap().len(), expected.len());
            for (name, v) in expected {
                assert_eq!(doc["Settings"][name], *v, "{name}")
            }
        }
        let doc = publish(&p, env!("CARGO_PKG_VERSION")).unwrap();
        let view = read(&doc).unwrap();
        let details = review(&s, &view).unwrap();
        for key in ["sections", "fields", "conflicts"] {
            assert_eq!(details[key], r[key], "{key}")
        }
    }
    #[test]
    fn configuration_choices_match_reference_and_keep_local() {
        let (r, s, p) = fixture();
        let p = project(&p);
        for (k, pilot, site) in [
            ("keep", "current", "current"),
            ("take", "incoming", "incoming"),
            ("both", "incoming", "both"),
        ] {
            let choices =
                json!({"pilot/profile":pilot,"sites/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa":site});
            let x = apply(&s, &p, MASK, true, &choices).unwrap();
            let d = &x["dashboard"];
            assert_eq!(
                json!({"personalTechnician":d["personalTechnician"],"openPersonalAfterExtraction":d["openPersonalAfterExtraction"],"staleDays":d["staleDays"],"notes":d["business"]["notes"],"sites":x["cities"]["sites"]}),
                r[k]
            );
            assert_eq!(x["portalUrl"], s["portalUrl"]);
            if k == "both" {
                assert!(apply(&x, &p, MASK, true, &choices).is_err())
            }
        }
        assert_eq!(
            r["refused"],
            apply(&s, &p, MASK, true, &json!({"pilot/profile":"both"})).unwrap_err()
        );
        let only = apply(&s, &p, 8, false, &json!({})).unwrap();
        assert_eq!(only["dashboard"]["staleDays"], 12);
        assert_eq!(only["cities"], s["cities"]);
        assert_eq!(only["dashboard"]["business"], s["dashboard"]["business"]);
        assert!(apply(&s, &p, 255, false, &json!({})).is_err());
        assert!(apply(&s, &p, 120, true, &json!({"pilot/profile":"unknown"})).is_err());
    }
    #[test]
    fn configuration_consent_replay_and_concurrent_changes() {
        let (_, mut s, mut p) = fixture();
        let mut d = Demo::open(s.clone()).unwrap();
        let record = d
            .configuration(
                OPS[0],
                &json!({"title":"Essai","payload":{"Settings":{"Theme":"autre"}}}),
                &mut p,
                1,
            )
            .unwrap();
        let select = json!({"id":record["id"]});
        let build = |d: &mut Demo, s: &mut Value| {
            let v = d.configuration(OPS[1], &select, s, 1).unwrap();
            json!({"token":v["token"],"parts":120,"choices":{"pilot/profile":"incoming"}})
        };
        let a = build(&mut d, &mut s);
        let b = build(&mut d, &mut s);
        assert_eq!(d.configuration(OPS[2], &a, &mut s, 1).unwrap_err(), EXPIRED);
        assert_eq!(d.configuration(OPS[2], &b, &mut s, 2).unwrap_err(), EXPIRED);
        s["theme"] = json!("changed");
        assert_eq!(d.configuration(OPS[2], &b, &mut s, 1).unwrap_err(), EXPIRED);
        let b = build(&mut d, &mut s);
        d.configuration(OPS[2], &b, &mut s, 1).unwrap();
        assert_eq!(s["dashboard"]["business"]["notes"], "Plan équipe");
        assert_eq!(s["theme"], "changed");
        assert_eq!(d.configuration(OPS[2], &b, &mut s, 1).unwrap_err(), EXPIRED);
        let b = build(&mut d, &mut s);
        d.space.remove(record["id"].as_str().unwrap(), 1).unwrap();
        assert_eq!(d.configuration(OPS[2], &b, &mut s, 1).unwrap_err(), EXPIRED);
    }
    #[test]
    fn configuration_remaps_children_and_detects_reordering() {
        let (_, s, mut p) = fixture();
        p["cities"]["buildings"] =
            json!([{"id":"building","siteId":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","name":"Salle"}]);
        let x = apply(
            &s,
            &p,
            64,
            true,
            &json!({"sites/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa":"both"}),
        )
        .unwrap();
        assert_eq!(
            x["cities"]["sites"][1]["id"],
            x["cities"]["buildings"][0]["siteId"]
        );
        let a = json!([{"Id":"a"},{"Id":"b"}]);
        let b = json!([{"Id":"b"},{"Id":"a"}]);
        let mut paths = Vec::new();
        walk(Some(&a), Some(&b), "Rows", &mut paths).unwrap();
        assert_eq!(paths[0]["path"], "Rows.$ordre");
        assert!(
            walk(
                Some(&a),
                Some(&json!([{"Id":"b"},{"Id":"b"}])),
                "Rows",
                &mut paths
            )
            .is_err()
        );
    }
}
