//! Strict CitySettings validation. Empty editor identifiers are assigned only
//! to new entries. Never repair a broken link by dropping it from the draft.
use super::*;
use std::collections::HashSet;
use std::sync::OnceLock;

const SITE: &str = "Chaque site doit avoir un identifiant unique et un nom ; sa commune est facultative mais doit exister si elle est renseignée. Vérifiez aussi ses horaires et coordonnées.";
const BUILDING: &str =
    "Chaque bâtiment doit avoir un identifiant unique, un site existant et un nom valide.";
const REGION: &str =
    "Région, département, secteur, exclusions ou règles contextuelles de ville invalides.";
const RULE: &str =
    "Une règle de ville est invalide : terme, contexte, priorité, position ou format à vérifier.";
const CITY_ERRORS: [&str; 6] = [
    "un identifiant GUID unique et non vide est nécessaire.",
    "renseignez un nom contenant des lettres ou chiffres, de 120 caractères au maximum.",
    "au maximum 12 variantes sont possibles.",
    "chaque variante doit contenir un mot et compter au maximum 120 caractères.",
    "le code postal doit compter au maximum 120 caractères.",
    "renseignez latitude et longitude ensemble, avec une latitude de −90 à 90 et une longitude de −180 à 180.",
];
fn city_error(index: usize, kind: usize) -> &'static str {
    // Bridge errors borrow static strings. The bounded set of translated
    // errors contains only ordinals, never input supplied by the page.
    static TEXT: [OnceLock<String>; 6000] = [const { OnceLock::new() }; 6000];
    TEXT[index * 6 + kind].get_or_init(|| format!("Ville {} : {}", index + 1, CITY_ERRORS[kind]))
}
pub(super) fn canonical(raw: &str) -> Option<String> {
    let s = raw.trim();
    let bare = s
        .strip_prefix('{')
        .and_then(|s| s.strip_suffix('}'))
        .or_else(|| s.strip_prefix('(').and_then(|s| s.strip_suffix(')')))
        .unwrap_or(s);
    if bare.len() != 32
        && !(bare.len() == 36 && [8, 13, 18, 23].iter().all(|&i| bare.as_bytes()[i] == b'-'))
    {
        return None;
    }
    let id = bare.replace('-', "").to_ascii_lowercase();
    crate::analytics::guid(&id).then_some(id)
}
pub(super) fn valid(s: &str, empty: bool) -> bool {
    (empty || !s.trim().is_empty())
        && s.encode_utf16().count() <= 120
        && !s.chars().any(char::is_control)
}
fn short(v: &Value) -> bool {
    v.as_str().is_some_and(|s| valid(s, true))
}
fn term(v: &Value) -> bool {
    v.as_str()
        .is_some_and(|s| valid(s, false) && !detect::phrase(s).is_empty())
}
fn terms(v: &Value) -> bool {
    v.as_array()
        .is_some_and(|a| a.len() <= 12 && a.iter().all(term))
}
fn coords(v: &Value) -> bool {
    let (a, b) = (&v["latitude"], &v["longitude"]);
    a.is_null() && b.is_null()
        || a.as_f64().is_some_and(|n| n.abs() <= 90.) && b.as_f64().is_some_and(|n| n.abs() <= 180.)
}
fn openings(site: &Value) -> bool {
    fn time(v: &Value) -> Option<chrono::NaiveTime> {
        let v = v.as_str().filter(|v| v.len() == 5)?;
        chrono::NaiveTime::parse_from_str(v, "%H:%M").ok()
    }
    site["openings"].as_array().is_some_and(|hours| {
        hours.len() <= 28
            && hours.iter().all(|slot| {
                matches!(slot["day"].as_u64(), Some(0..=6))
                    && time(&slot["from"])
                        .zip(time(&slot["until"]))
                        .is_some_and(|(a, b)| a < b)
            })
    }) && site["closedDates"].as_array().is_some_and(|dates| {
        dates.len() <= 366
            && dates.iter().all(|d| {
                d.as_str().is_some_and(|s| {
                    s.len() == 10
                        && s.as_bytes()[..4] != *b"0000"
                        && chrono::NaiveDate::parse_from_str(s, "%Y-%m-%d").is_ok()
                })
            })
    })
}
fn advanced(v: &Value) -> Local<()> {
    if !["region", "department", "sector"]
        .iter()
        .all(|&k| short(&v[k]))
        || !v["territoryPath"].as_str().is_some_and(|s| {
            s.encode_utf16().count() <= 1500
                && s.split('/').count() <= 12
                && s.split('/').all(|part| valid(part.trim(), true))
        })
        || !terms(&v["excludedTerms"])
    {
        return Err(REGION);
    }
    let mut ids = HashSet::new();
    for rule in v["rules"]
        .as_array()
        .filter(|a| a.len() <= 16)
        .ok_or(REGION)?
    {
        let pattern = rule["titlePattern"]
            .as_str()
            .filter(|s| s.encode_utf16().count() <= 500)
            .ok_or(RULE)?;
        if !ids.insert(canonical(s(rule, "id")).ok_or(RULE)?)
            || !term(&rule["term"])
            || !terms(&rule["requiredTerms"])
            || !terms(&rule["excludedTerms"])
            || !short(&rule["contextColumn"])
            || !matches!(rule["priority"].as_u64(), Some(0..=100))
            || !matches!(s(rule, "position"), "any" | "start" | "end" | "token")
            || !matches!(rule["tokenPosition"].as_u64(), Some(0..=10_000))
            || rule["position"] == "token" && rule["tokenPosition"] == 0
        {
            return Err(RULE);
        }
        if !pattern.is_empty() {
            detect::title_format(pattern)?;
        }
    }
    Ok(())
}
pub(super) fn validate(data: &Value) -> Local<()> {
    let priority = data["sourcePriority"].as_array().ok_or(INVALID)?;
    if !data["enabled"].is_boolean()
        || !short(&data["titleColumn"])
        || !short(&data["locationColumn"])
        || !(1..=6).contains(&priority.len())
        || priority
            .iter()
            .filter_map(Value::as_str)
            .collect::<HashSet<_>>()
            .len()
            != priority.len()
        || priority.iter().any(|v| {
            !matches!(
                v.as_str(),
                Some("manual" | "combined" | "title" | "location" | "site" | "building")
            )
        })
        || rows(data, "cities")?.len() > 1000
        || rows(data, "sites")?.len() > 2000
        || rows(data, "buildings")?.len() > 5000
    {
        return Err(INVALID);
    }
    let mut canonical_cities = HashSet::new();
    let mut cities = HashSet::new();
    for (i, c) in rows(data, "cities")?.iter().enumerate() {
        if !canonical_cities.insert(canonical(s(c, "id")).ok_or_else(|| city_error(i, 0))?) {
            return Err(city_error(i, 0));
        }
        if !term(&c["name"]) {
            return Err(city_error(i, 1));
        }
        if c["aliases"].as_array().is_none_or(|a| a.len() > 12) {
            return Err(city_error(i, 2));
        }
        if !terms(&c["aliases"]) {
            return Err(city_error(i, 3));
        }
        if !short(&c["postalCode"]) {
            return Err(city_error(i, 4));
        }
        if !coords(c) {
            return Err(city_error(i, 5));
        }
        advanced(c)?;
        cities.insert(s(c, "id"));
    }
    let mut sites = HashSet::new();
    let mut canonical_sites = HashSet::new();
    for site in rows(data, "sites")? {
        let city = site["cityId"].as_str().ok_or(SITE)?;
        if !canonical_sites.insert(canonical(s(site, "id")).ok_or(SITE)?)
            || (!city.is_empty() && !cities.contains(city))
            || !term(&site["name"])
            || !terms(&site["aliases"])
            || !coords(site)
            || !["address", "contact", "equipment"]
                .iter()
                .all(|&k| short(&site[k]))
            || !openings(site)
        {
            return Err(SITE);
        }
        sites.insert(s(site, "id"));
    }
    let mut buildings = HashSet::new();
    for b in rows(data, "buildings")? {
        if canonical(s(b, "id")).is_none()
            || !buildings.insert(s(b, "id"))
            || !sites.contains(s(b, "siteId"))
            || !term(&b["name"])
            || !terms(&b["aliases"])
            || !short(&b["floor"])
        {
            return Err(BUILDING);
        }
    }
    Ok(())
}
fn copy_fields(from: &Value, mut defaults: Value) -> Local<Value> {
    let obj = defaults.as_object_mut().ok_or(INVALID)?;
    for (k, v) in from.as_object().ok_or(INVALID)? {
        if let Some((_, entry)) = obj.iter_mut().find(|(key, _)| key.eq_ignore_ascii_case(k)) {
            *entry = v.clone();
        }
    }
    Ok(defaults)
}
fn entry(kind: &str, raw: &Value) -> Local<Value> {
    let default = match kind {
        "cities" => {
            json!({"id":"","name":"","aliases":[],"postalCode":"","latitude":null,"longitude":null,"region":"","department":"",
            "sector":"","territoryPath":"","excludedTerms":[],"rules":[]})
        }
        "sites" => {
            json!({"id":"","cityId":"","name":"","aliases":[],"address":"","latitude":null,"longitude":null,
            "openings":[],"closedDates":[],"contact":"","equipment":""})
        }
        "buildings" => json!({"id":"","siteId":"","name":"","aliases":[],"floor":""}),
        _ => return Err(KIND),
    };
    let mut item = copy_fields(raw, default)?;
    if item["id"] == "" {
        item["id"] = json!(team::guid()?)
    }
    if let Some(rules) = item.get_mut("rules").and_then(Value::as_array_mut) {
        for rule in rules {
            let omitted = rule
                .as_object()
                .is_some_and(|fields| !fields.keys().any(|k| k.eq_ignore_ascii_case("id")));
            *rule = copy_fields(
                rule,
                json!({"id":"","term":"","requiredTerms":[],"excludedTerms":[],
                "contextColumn":"","priority":0,"position":"any","tokenPosition":0,"titlePattern":""}),
            )?;
            if omitted {
                rule["id"] = json!(team::guid()?);
            }
        }
    }
    if let Some(hours) = item.get_mut("openings").and_then(Value::as_array_mut) {
        for hour in hours {
            *hour = copy_fields(hour, json!({"day":0,"from":"08:00","until":"17:00"}))?;
        }
    }
    Ok(item)
}
pub(super) fn normalize(mut data: Value) -> Local<Value> {
    // Imports can be sparse. Populate the reference defaults exactly once,
    // before validation, never by erasing or repairing a malformed field.
    for key in ["cities", "sites", "buildings"] {
        for row in data[key].as_array_mut().ok_or(INVALID)? {
            if row["id"].as_str().is_none_or(str::is_empty) {
                return Err(INVALID);
            }
            *row = entry(key, row)?;
        }
    }
    validate(&data)?;
    for field in ["titleColumn", "locationColumn"] {
        if let Some(t) = data[field].as_str()
            && t.trim().is_empty()
        {
            data[field] = json!("")
        }
    }
    for city in data["cities"].as_array_mut().ok_or(INVALID)? {
        for field in ["id", "name", "postalCode"] {
            city[field] = json!(s(city, field).trim().replace('\u{fffd}', " "));
        }
        let mut seen = HashSet::new();
        city["aliases"]
            .as_array_mut()
            .ok_or(INVALID)?
            .retain_mut(|alias| {
                let value = alias.as_str().unwrap_or("").trim().replace('\u{fffd}', " ");
                if !seen.insert(detect::phrase(&value)) {
                    return false;
                }
                *alias = json!(value);
                true
            });
    }
    validate(&data)?;
    Ok(data)
}
pub(super) fn edit(mut d: Value, op: &str, a: &Value) -> Local<Value> {
    match op {
        "configure" => {
            d["enabled"] = json!(flag(a, "enabled", true)?);
            d["titleColumn"] = json!(text(a, "titleColumn", 120)?);
            d["locationColumn"] = json!(text(a, "locationColumn", 120)?);
            if !a["sourcePriority"].is_array()
                || team::wire(&a["sourcePriority"], false)?.len() > 200
            {
                return Err("Données absentes ou trop volumineuses : sourcePriority");
            }
            d["sourcePriority"] = a["sourcePriority"].clone();
        }
        "upsert" => {
            let kind = kind(a, false)?;
            if !a["entry"].is_object() || team::wire(&a["entry"], false)?.len() > 128 * 1024 {
                return Err("Données absentes ou trop volumineuses : entry");
            }
            let v = entry(kind, &a["entry"])?;
            let group = d[kind].as_array_mut().ok_or(INVALID)?;
            group.retain(|row| row["id"] != v["id"]);
            group.push(v);
        }
        "delete" => {
            let id = text(a, "id", 40)?;
            let k = text(a, "kind", 20)?;
            if k == "city" && rows(&d, "sites")?.iter().any(|v| v["cityId"] == id) {
                return Err(
                    "Déplacez ou retirez les sites rattachés avant de supprimer cette ville.",
                );
            }
            if k == "site" && rows(&d, "buildings")?.iter().any(|v| v["siteId"] == id) {
                return Err(
                    "Déplacez ou retirez les bâtiments rattachés avant de supprimer ce site.",
                );
            }
            let missing = "La référence à retirer n’existe plus.";
            let group = d[kind(a, false).map_err(|_| missing)?]
                .as_array_mut()
                .ok_or(INVALID)?;
            let old = group.len();
            group.retain(|r| r["id"] != id);
            if old != group.len() + 1 {
                return Err(missing);
            }
        }
        "promote" => {
            let city_id = text(a, "cityId", 40)?;
            let term = text(a, "term", 120)?.trim();
            let condition = text(a, "requiredContext", 120)?;
            let column = text(a, "contextColumn", 120)?.trim();
            let city = d["cities"]
                .as_array_mut()
                .ok_or(INVALID)?
                .iter_mut()
                .find(|c| c["id"] == city_id)
                .ok_or("La ville sélectionnée n’existe plus.")?;
            city["rules"].as_array_mut().ok_or(RULE)?.push(
                json!({"id":team::guid()?,"term":term,"contextColumn":column,
                "requiredTerms":if condition.is_empty(){vec![]} else{vec![condition.trim()]}}),
            );
        }
        _ => return Err(INVALID),
    }
    normalize(d)
}
