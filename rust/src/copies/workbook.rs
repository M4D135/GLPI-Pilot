//! Value-only Excel pilot settings. Inspect first, apply to a copy after confirmation.
use super::office::book;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::collections::{BTreeSet, HashSet};
use unicode_normalization::UnicodeNormalization;
const MAX_WEATHER: usize = 48;
const MAX_SITES: usize = 2000;
const BAD: &str = "Les paramètres de pilotage dépassent les limites autorisées.";
fn fold(text: &str) -> String {
    static MARKS: std::sync::LazyLock<regex::Regex> =
        std::sync::LazyLock::new(|| regex::Regex::new(r"\p{M}").unwrap());
    let decomposed = text.nfd().collect::<String>();
    MARKS
        .replace_all(&decomposed, "")
        .split(|c: char| !c.is_alphanumeric())
        .filter(|w| !w.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
        .to_lowercase()
}
fn stable_id(kind: &str, value: &str) -> String {
    // Guid(byte[]) uses little endian for the first 3 groups.
    let mut bytes = Sha256::digest(format!("GLPI-Pilot/workbook/{kind}/{}", fold(value)));
    bytes[..4].reverse();
    bytes[4..6].reverse();
    bytes[6..8].reverse();
    format!(
        "{:032x}",
        u128::from_be_bytes(bytes[..16].try_into().unwrap())
    )
}
fn at(rows: &[Vec<String>], row: usize, col: usize) -> &str {
    rows.get(row - 1)
        .and_then(|r| r.get(col - 1))
        .map_or("", String::as_str)
}

fn find_first(
    rows: &[Vec<String>],
    mut pred: impl FnMut(&str, &str) -> bool,
) -> Option<(usize, usize)> {
    for (r, row) in rows.iter().enumerate() {
        for (c, cell) in row.iter().enumerate() {
            let next = row.get(c + 1).map_or("", String::as_str);
            if pred(cell, next) {
                return Some((r + 1, c + 1));
            }
        }
    }
    None
}

fn threshold(text: &str, row: usize) -> Result<Option<f64>, String> {
    let err = || {
        format!("Le seuil météo de la ligne {row} n’est pas un entier positif ou nul enregistré.")
    };
    if text.trim().is_empty() {
        return Ok(None);
    }
    let value: f64 = text.trim().parse().map_err(|_| err())?;
    if !value.is_finite() || !(0.0..=1_000_000_000.0).contains(&value) || value.fract() != 0.0 {
        return Err(err());
    }
    Ok(Some(value))
}

fn valid_text(value: &str) -> bool {
    !value.trim().is_empty()
        && value.encode_utf16().count() <= 120
        && !value.chars().any(char::is_control)
}
fn valid_terms(values: &[String]) -> bool {
    values.len() <= 12 && values.iter().all(|v| valid_text(v) && !fold(v).is_empty())
}
#[derive(Clone, serde::Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Rule {
    id: String,
    label: String,
    kind: String,
    source_key: String,
    values: Vec<String>,
    orange_above: Option<f64>,
    red_above: Option<f64>,
    visible: bool,
    weather_enabled: bool,
    include_descendants: bool,
    note: String,
}

impl Rule {
    fn to_json(&self) -> Value {
        json!({
            "id": self.id,
            "label": self.label,
            "kind": self.kind,
            "sourceKey": self.source_key,
            "values": self.values,
            "orangeAbove": self.orange_above.map(|x|x as u64),
            "redAbove": self.red_above.map(|x|x as u64),
            "visible": self.visible,
            "weatherEnabled": self.weather_enabled,
            "includeDescendants": self.include_descendants,
            "note": self.note,
        })
    }

    fn validate(&self) -> Result<(), String> {
        let err = || {
            "Une règle météo demande un nom, un périmètre et des seuils positifs ordonnés."
                .to_owned()
        };
        let orange_ok = self.orange_above.is_none_or(|v| v.is_finite() && v >= 0.0);
        let red_ok = self.red_above.is_none_or(|v| v.is_finite() && v >= 0.0);
        if self.id.trim().is_empty()
            || self.id.encode_utf16().count() > 96
            || self.label.trim().is_empty()
            || self.label.encode_utf16().count() > 180
            || !matches!(self.kind.as_str(), "metric" | "type" | "category" | "team")
            || self.source_key.trim().is_empty()
            || self.source_key.encode_utf16().count() > 120
            || self.values.len() > 32
            || self
                .values
                .iter()
                .any(|v| v.trim().is_empty() || v.encode_utf16().count() > 1000)
            || (self.kind != "metric" && self.values.is_empty())
            || self.note.encode_utf16().count() > 4000
            || !orange_ok
            || !red_ok
            || matches!((self.orange_above, self.red_above), (Some(o), Some(r)) if o > r)
        {
            return Err(err());
        }
        Ok(())
    }
}

#[derive(Clone)]
struct Site {
    id: String,
    name: String,
    aliases: Vec<String>,
}

impl Site {
    fn to_json(&self) -> Value {
        json!({"id":self.id,"name":self.name,"aliases":self.aliases,"cityId":"","address":"","latitude":null,"longitude":null,"openings":[],"closedDates":[],"contact":"","equipment":""})
    }
}

#[derive(Clone)]
struct Profile {
    parameter_sheet: String,
    weather_rules: Vec<Rule>,
    sites: Vec<Site>,
    notes: String,
    freshness_warning_hours: Option<i64>,
    warnings: Vec<String>,
}

impl Profile {
    fn to_json(&self) -> Value {
        json!({
            "parameterSheet": self.parameter_sheet,
            "weatherRules": self.weather_rules.iter().map(Rule::to_json).collect::<Vec<_>>(),
            "sites": self.sites.iter().map(Site::to_json).collect::<Vec<_>>(),
            "notes": self.notes,
            "freshnessWarningHours": self.freshness_warning_hours,
            "warnings": self.warnings,
        })
    }
}

fn parse_weather(rows: &[Vec<String>], hidden: &BTreeSet<usize>) -> Result<Vec<Rule>, String> {
    let mut rules = Vec::new();
    let Some((header_row, column)) = find_first(rows, |cell, next| {
        fold(cell) == "perimetre" && fold(next).contains("etiquette")
    }) else {
        return Ok(rules);
    };
    for row in header_row + 1..=header_row + 100 {
        let kind = fold(at(rows, row, column));
        if !matches!(kind.as_str(), "global" | "categorie" | "groupe" | "type") {
            break;
        }
        if rules.len() == MAX_WEATHER {
            return Err("Le profil dépasse 48 cartes météo.".to_owned());
        }
        let label = at(rows, row, column + 1).trim().to_owned();
        if label.is_empty() {
            return Err(format!("La carte de la ligne {row} n’a pas de libellé."));
        }
        let mut values = Vec::new();
        let mut seen = HashSet::new();
        for part in at(rows, row, column + 2).split('|') {
            let part = part.trim();
            if !part.is_empty() && seen.insert(part.to_owned()) {
                values.push(part.to_owned());
            }
        }
        let enabled = fold(at(rows, row, column + 3));
        if !matches!(
            enabled.as_str(),
            "oui" | "non" | "true" | "false" | "1" | "0"
        ) {
            return Err(format!(
                "L’activation météo de la ligne {row} est inconnue."
            ));
        }
        let orange = threshold(at(rows, row, column + 4), row)?;
        let red = threshold(at(rows, row, column + 5), row)?;
        if orange.is_some() != red.is_some()
            || matches!((orange, red), (Some(o), Some(r)) if r <= o)
        {
            return Err(format!(
                "La ligne {row} exige deux seuils entiers, avec le rouge supérieur à l’orange."
            ));
        }
        let rule = Rule {
            id: stable_id("weather", &format!("{kind} {label}")),
            label,
            kind: match kind.as_str() {
                "categorie" => "category",
                "groupe" => "team",
                "type" => "type",
                _ => "metric",
            }
            .to_owned(),
            source_key: "active".to_owned(),
            values: if kind == "global" { Vec::new() } else { values },
            orange_above: orange,
            red_above: red,
            visible: !hidden.contains(&row),
            weather_enabled: matches!(enabled.as_str(), "oui" | "true" | "1"),
            include_descendants: kind == "categorie",
            note: at(rows, row, column + 6).trim().to_owned(),
        };
        rule.validate()?;
        rules.push(rule);
    }
    Ok(rules)
}

fn parse_sites(rows: &[Vec<String>]) -> Result<Vec<Site>, String> {
    let mut sites = Vec::new();
    let Some((header_row, column)) = find_first(rows, |cell, next| {
        matches!(fold(cell).as_str(), "site affiche" | "nom du site")
            && fold(next).contains("reconnues")
    }) else {
        return Ok(sites);
    };
    let mut names = HashSet::new();
    for row in header_row + 1..=header_row + MAX_SITES {
        let name = at(rows, row, column).trim().to_owned();
        let raw_aliases = at(rows, row, column + 1).trim();
        if name.is_empty() && raw_aliases.is_empty() {
            break;
        }
        if !valid_text(&name) || !names.insert(fold(&name)) {
            return Err(format!(
                "Nom de site absent, invalide ou répété à la ligne {row}."
            ));
        }
        let mut aliases = Vec::new();
        let mut seen = HashSet::new();
        for part in raw_aliases.split([';', '|', '\n', '\r']) {
            let part = part.trim();
            if part.is_empty() || fold(part) == fold(&name) {
                continue;
            }
            if seen.insert(fold(part)) {
                aliases.push(part.to_owned());
            }
        }
        if !valid_terms(&aliases) {
            return Err(format!(
                "Les variantes du site de la ligne {row} dépassent les limites autorisées."
            ));
        }
        sites.push(Site {
            id: stable_id("site", &name),
            name,
            aliases,
        });
    }
    Ok(sites)
}

fn parse_sheet(
    name: &str,
    rows: &[Vec<String>],
    hidden: &BTreeSet<usize>,
) -> Result<Option<Profile>, String> {
    let mut profile = Profile {
        parameter_sheet: name.to_owned(),
        weather_rules: parse_weather(rows, hidden)?,
        sites: parse_sites(rows)?,
        notes: String::new(),
        freshness_warning_hours: Some(48),
        warnings: Vec::new(),
    };
    if profile.weather_rules.is_empty() && profile.sites.is_empty() {
        return Ok(None);
    }
    if let Some((row, column)) =
        find_first(rows, |cell, _| fold(cell).starts_with("analyse et actions"))
    {
        profile.notes = at(rows, row + 1, column + 1).trim().to_owned();
    }
    if profile.notes.encode_utf16().count() > 4000 {
        return Err("La note d’analyse dépasse 4 000 caractères.".to_owned());
    }
    if rows
        .iter()
        .flatten()
        .any(|value| fold(value).starts_with("parametres meteo"))
        && let Ok(hours) = at(rows, 6, 2).trim().parse::<i64>()
        && (1..=8760).contains(&hours)
    {
        profile.freshness_warning_hours = Some(hours);
    }
    Ok(Some(profile))
}
pub fn validate(business: &Value, sites: &Value) -> Result<(), String> {
    let rules = business["weatherRules"].as_array().ok_or(BAD)?;
    if rules.len() > 48
        || business["notes"]
            .as_str()
            .is_none_or(|s| s.encode_utf16().count() > 4000)
        || !business["freshnessWarningHours"].is_null()
            && !matches!(business["freshnessWarningHours"].as_u64(), Some(1..=8760))
        || !matches!(
            business["siteInterventionThreshold"].as_u64(),
            Some(1..=1000000)
        )
        || business["boardOverrides"]
            .as_array()
            .is_none_or(|a| a.len() > 16)
    {
        return Err(BAD.into());
    }
    let mut ids = HashSet::new();
    let mut teams = HashSet::new();
    for value in rules {
        let r: Rule = serde_json::from_value(value.clone()).map_err(|_| BAD)?;
        r.validate()?;
        if !ids.insert(r.id) {
            return Err("Deux règles météo portent le même identifiant.".into());
        }
        if r.kind == "team" {
            teams.extend(r.values);
        }
    }
    if teams.len() > 352 {
        return Err(
            "La priorité météo accepte au maximum 352 groupes répartis dans les équipes.".into(),
        );
    }
    let sites = sites.as_array().ok_or(BAD)?;
    if sites.len() > MAX_SITES {
        return Err(BAD.into());
    }
    ids.clear();
    for site in sites {
        let id = site["id"].as_str().ok_or(BAD)?;
        let name = site["name"].as_str().ok_or(BAD)?;
        let aliases: Vec<String> =
            serde_json::from_value(site["aliases"].clone()).map_err(|_| BAD)?;
        if id.is_empty()
            || id.len() > 96
            || !ids.insert(id.into())
            || !valid_text(name)
            || fold(name).is_empty()
            || !valid_terms(&aliases)
        {
            return Err("Site absent, invalide ou dupliqué.".into());
        }
    }
    Ok(())
}

fn merge(profile: &Profile, current: &Value) -> Result<Value, String> {
    let mut next = current.clone();
    let b = &mut next["dashboard"]["business"];
    if !profile.weather_rules.is_empty() {
        b["weatherRules"] = json!(
            profile
                .weather_rules
                .iter()
                .map(Rule::to_json)
                .collect::<Vec<_>>()
        );
        b["notes"] = json!(profile.notes);
        b["freshnessWarningHours"] = json!(profile.freshness_warning_hours);
        b["boardOverrides"]
            .as_array_mut()
            .ok_or(BAD)?
            .retain(|o| o["id"] != "business-weather");
    }
    let sites = next["cities"]["sites"].as_array_mut().ok_or(BAD)?;
    let mut ids = std::collections::BTreeMap::new();
    let mut names = std::collections::BTreeMap::new();
    for (i, s) in sites.iter().enumerate() {
        if ids
            .insert(s["id"].as_str().ok_or(BAD)?.to_owned(), i)
            .is_some()
        {
            return Err(BAD.into());
        }
        names
            .entry(fold(s["name"].as_str().ok_or(BAD)?))
            .and_modify(|v| *v = None)
            .or_insert(Some(i));
    }
    for imported in &profile.sites {
        let norm = fold(&imported.name);
        let index = match (ids.get(&imported.id), names.get(&norm)) {
            (Some(i), _) | (_, Some(Some(i))) => Some(*i),
            (None, Some(None)) => {
                return Err(format!(
                    "Plusieurs sites portent le nom « {} ». Résolvez ce doublon avant de reprendre le référentiel du classeur.",
                    imported.name
                ));
            }
            _ => None,
        };
        if let Some(i) = index {
            let existing = &mut sites[i];
            let mut aliases: Vec<String> =
                serde_json::from_value(existing["aliases"].clone()).map_err(|_| BAD)?;
            let mut seen = HashSet::from([fold(existing["name"].as_str().ok_or(BAD)?)]);
            aliases.extend(imported.aliases.iter().cloned());
            aliases.retain(|a| seen.insert(fold(a)));
            existing["aliases"] = json!(aliases);
        } else {
            sites.push(imported.to_json())
        }
    }
    validate(&next["dashboard"]["business"], &next["cities"]["sites"])?;
    Ok(next)
}
pub fn inspect(name: &str, bytes: &[u8], current: &Value) -> Result<(Value, Value), String> {
    let mut warnings = Vec::new();
    for sheet in book::parameters(bytes)? {
        let profile = match parse_sheet(&sheet.name, &sheet.rows, &sheet.hidden) {
            Ok(Some(p)) => p,
            Ok(None) => continue,
            Err(reason) => {
                warnings.push(format!(
                    "Paramètres de « {} » non repris : {reason}",
                    sheet.name
                ));
                continue;
            }
        };
        let next = merge(&profile, current)?;
        let added = next["cities"]["sites"].as_array().ok_or(BAD)?.len()
            - current["cities"]["sites"].as_array().ok_or(BAD)?.len();
        let mut summary = profile.to_json();
        summary["sourceFile"] = json!(name);
        summary["available"] = json!(true);
        summary["weatherRuleCount"] = json!(profile.weather_rules.len());
        summary["visibleWeatherRuleCount"] =
            json!(profile.weather_rules.iter().filter(|r| r.visible).count());
        summary["siteCount"] = json!(profile.sites.len());
        summary["aliasCount"] = json!(profile.sites.iter().map(|s| s.aliases.len()).sum::<usize>());
        return Ok((
            json!({"fileName":name,"profile":summary,"sitesAdded":added,"sitesUpdated":profile.sites.len()-added,
   "weatherReplaced":!profile.weather_rules.is_empty(),"warnings":warnings}),
            next,
        ));
    }
    Err(format!(
        "Aucun tableau de paramètres météo ou de sites reconnu dans ce classeur. {}",
        warnings.join(" ")
    ))
}

#[cfg(test)]
mod tests {
    use super::*;
    fn grid(lines: &[&[&str]]) -> Vec<Vec<String>> {
        lines
            .iter()
            .map(|r| r.iter().map(|s| s.to_string()).collect())
            .collect()
    }
    #[test]
    fn workbook_rejects_equal_thresholds_duplicate_alias_and_too_many() {
        let expected: Value =
            serde_json::from_str(include_str!("../../parity/workbook.json")).unwrap();
        let mut table = grid(&[
            &["Paramètres météo"],
            &["Périmètre", "Étiquette"],
            &["Global", "Ouverts", "", "oui", "4", "4"],
        ]);
        let message = parse_weather(&table, &BTreeSet::new()).err().unwrap();
        assert_eq!(
            json!([format!(
                "Paramètres de « Paramètres » non repris : {message}"
            )]),
            expected["refused"]
        );
        table[2][5] = "20".into();
        table[2][4] = "1.5".into();
        assert!(parse_weather(&table, &BTreeSet::new()).is_err());
        table[2][4] = "10".into();
        let many = table[2].clone();
        table.extend(std::iter::repeat_n(many, 48));
        assert_eq!(
            parse_weather(&table, &BTreeSet::new()).err().unwrap(),
            "Le profil dépasse 48 cartes météo."
        );
        let sites = grid(&[
            &["Site affiché", "Variantes reconnues"],
            &["Épreuve", "Nord"],
            &["epreuve", "Sud"],
        ]);
        assert!(parse_sites(&sites).is_err());
    }
    #[test]
    fn workbook_only_sites_keeps_weather_ignores_unsigned_freshness() {
        let table = grid(&[
            &["Nom du site", "Variantes reconnues"],
            &["École", "primaire"],
            &[],
            &[],
            &[],
            &["", "450"],
        ]);
        let p = parse_sheet("Parameters", &table, &BTreeSet::new())
            .unwrap()
            .unwrap();
        assert_eq!(p.freshness_warning_hours, Some(48));
        let current = json!({"dashboard":{"business":{"boardOverrides":[],"weatherRules":[],"notes":"locale","freshnessWarningHours":24,"siteInterventionThreshold":5}},"cities":{"sites":[]}});
        let next = merge(&p, &current).unwrap();
        assert_eq!(current["dashboard"], next["dashboard"]);
        assert_eq!(next["cities"]["sites"][0]["aliases"][0], "primaire");
    }
}
