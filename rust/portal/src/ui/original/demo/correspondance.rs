//! In-memory column mapping, validation and cell interpretation for private imports and exercises.
//! Enforces unique role assignment, culture-aware date/number parsing, and revision checks.
use super::{BAD, Demo, Local};
use chrono::NaiveDateTime;
use glpi_pilot::copies::lists::mapping::{self, ROLES};
mod values;
use glpi_pilot::context::plain;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(in crate::ui::original) const OPS: &[&str] =
    &["mapping.get", "mapping.preview", "mapping.save"];

const DATE_CULTURES: &[&str] = &["fr-FR", "en-GB", "en-US", "invariant"];
const NUMBER_CULTURES: &[&str] = &["fr-FR", "en-GB", "en-US", "de-DE", "invariant"];
const MAX_DUE_SOON_HOURS: u32 = 720;

const STALE_REV: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const ERR_THRESHOLDS: &str = "Tableau de bord : seuils de 1 à 3 650 jours, âge ancien ≥ inactivité, échéance de 1 à 720 heures.";
const ERR_DATE_CULTURE: &str = "Tableau de bord : format de dates non reconnu.";
const ERR_NUM_CULTURE: &str = "Le format numérique de la source n’est pas reconnu.";
const ERR_TIMEZONE: &str = "Le fuseau horaire de la source n’est pas reconnu.";
const ERR_MAPPINGS: &str = "Tableau de bord : correspondances de colonnes invalides.";
const ERR_DUPLICATE_COL: &str = "Une même colonne ne peut pas être affectée à plusieurs rôles.";
const ERR_DICTIONARY: &str = "Tableau de bord : dictionnaire de valeurs invalide.";

#[derive(Clone, Default)]
pub(in crate::ui::original) struct State {
    settings: MappingSettings,
}

#[derive(Clone)]
struct MappingSettings {
    date_culture: String,
    number_culture: String,
    source_time_zone: String,
    multi_value_separators: String,
    stale_days: u32,
    old_days: u32,
    due_soon_hours: u32,
    column_mappings: BTreeMap<String, String>,
    value_dictionaries: BTreeMap<String, BTreeMap<String, String>>,
}

impl Default for MappingSettings {
    fn default() -> Self {
        Self {
            date_culture: "fr-FR".to_owned(),
            number_culture: "fr-FR".to_owned(),
            source_time_zone: String::new(),
            multi_value_separators: ";\n|".to_owned(),
            stale_days: 7,
            old_days: 30,
            due_soon_hours: 24,
            column_mappings: BTreeMap::new(),
            value_dictionaries: BTreeMap::new(),
        }
    }
}

fn check_revision(a: &Value, rev: u64) -> Local<()> {
    match a.get("revision").and_then(Value::as_u64) {
        Some(r) if r == rev => Ok(()),
        _ => Err(STALE_REV),
    }
}

fn canonical_role(key: &str) -> Option<&'static str> {
    ROLES
        .iter()
        .find(|r| r.key.eq_ignore_ascii_case(key))
        .map(|r| r.key.as_str())
}

fn settings_json(s: &MappingSettings) -> Value {
    json!({
        "dateCulture": s.date_culture,
        "numberCulture": s.number_culture,
        "sourceTimeZone": s.source_time_zone,
        "multiValueSeparators": s.multi_value_separators,
        "staleDays": s.stale_days,
        "oldDays": s.old_days,
        "dueSoonHours": s.due_soon_hours,
        "columnMappings": s.column_mappings,
        "valueDictionaries": s.value_dictionaries
    })
}

fn parse_and_validate_settings(v: &Value, current: &MappingSettings) -> Local<MappingSettings> {
    let obj = v.as_object().ok_or(BAD)?;

    let date_culture = match obj.get("dateCulture") {
        None | Some(Value::Null) => current.date_culture.clone(),
        Some(Value::String(s)) if DATE_CULTURES.contains(&s.as_str()) => s.clone(),
        _ => return Err(ERR_DATE_CULTURE),
    };
    let number_culture = match obj.get("numberCulture") {
        None | Some(Value::Null) => current.number_culture.clone(),
        Some(Value::String(s)) if NUMBER_CULTURES.contains(&s.as_str()) => s.clone(),
        _ => return Err(ERR_NUM_CULTURE),
    };
    let source_time_zone = match obj.get("sourceTimeZone") {
        None | Some(Value::Null) => current.source_time_zone.clone(),
        Some(Value::String(s)) => {
            let trimmed = s.trim();
            if trimmed.encode_utf16().count() > 120 || trimmed.contains('\0') {
                return Err(ERR_TIMEZONE);
            }
            if !trimmed.is_empty() && trimmed.parse::<chrono_tz::Tz>().is_err() {
                return Err(ERR_TIMEZONE);
            }
            trimmed.to_owned()
        }
        _ => return Err(ERR_TIMEZONE),
    };
    let multi_value_separators = match obj.get("multiValueSeparators") {
        None | Some(Value::Null) => current.multi_value_separators.clone(),
        Some(Value::String(s)) if s.encode_utf16().count() <= 32 && !s.contains('\0') => s.clone(),
        _ => return Err(BAD),
    };

    let read_u32 = |k: &str, default: u32| -> Local<u32> {
        match obj.get(k) {
            None | Some(Value::Null) => Ok(default),
            Some(n) => u32::try_from(n.as_u64().ok_or(ERR_THRESHOLDS)?).map_err(|_| ERR_THRESHOLDS),
        }
    };
    let stale_days = read_u32("staleDays", current.stale_days)?;
    let old_days = read_u32("oldDays", current.old_days)?;
    let due_soon_hours = read_u32("dueSoonHours", current.due_soon_hours)?;
    if !(1..=3650).contains(&stale_days)
        || old_days < stale_days
        || old_days > 3650
        || !(1..=MAX_DUE_SOON_HOURS).contains(&due_soon_hours)
    {
        return Err(ERR_THRESHOLDS);
    }

    let mut column_mappings = BTreeMap::new();
    let mut used_headers = BTreeSet::new();
    if let Some(raw_map) = obj.get("columnMappings") {
        let map = raw_map.as_object().ok_or(ERR_MAPPINGS)?;
        for (k, val) in map {
            let role = canonical_role(k).ok_or(ERR_MAPPINGS)?;
            let header = val.as_str().ok_or(ERR_MAPPINGS)?.trim();
            if header.encode_utf16().count() > 512 || header.contains('\0') {
                return Err(ERR_MAPPINGS);
            }
            if header.is_empty() {
                continue;
            }
            let norm = plain(header);
            if !used_headers.insert(norm) {
                return Err(ERR_DUPLICATE_COL);
            }
            column_mappings.insert(role.to_owned(), header.to_owned());
        }
    }

    let mut value_dictionaries = BTreeMap::new();
    if let Some(raw_dicts) = obj.get("valueDictionaries") {
        let outer = raw_dicts.as_object().ok_or(ERR_DICTIONARY)?;
        for (role_k, entries_v) in outer {
            let role = canonical_role(role_k).ok_or(ERR_DICTIONARY)?;
            let inner = entries_v.as_object().ok_or(ERR_DICTIONARY)?;
            if inner.len() > 200 {
                return Err(ERR_DICTIONARY);
            }
            let mut clean_inner = BTreeMap::new();
            for (from, to_v) in inner {
                let to = to_v.as_str().ok_or(ERR_DICTIONARY)?;
                if from.encode_utf16().count() > 300
                    || to.encode_utf16().count() > 300
                    || from.contains('\0')
                    || to.contains('\0')
                {
                    return Err(ERR_DICTIONARY);
                }
                clean_inner.insert(from.clone(), to.to_owned());
            }
            if !clean_inner.is_empty() {
                value_dictionaries.insert(role.to_owned(), clean_inner);
            }
        }
    }

    Ok(MappingSettings {
        date_culture,
        number_culture,
        source_time_zone,
        multi_value_separators,
        stale_days,
        old_days,
        due_soon_hours,
        column_mappings,
        value_dictionaries,
    })
}

fn resolve_columns(headers: &[String], settings: &MappingSettings) -> Vec<mapping::Binding> {
    mapping::resolve(headers, &settings.column_mappings)
}

impl Demo {
    pub(in crate::ui::original) fn correspondance(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        let dest = if self.archive_id.is_some() {
            Target::Archive
        } else {
            Target::Local
        };
        self.correspondance
            .answer(Some(&self.table), None, dest, op, a, rev)
    }
}
impl State {
    pub(in crate::ui::original) fn restored(value: &Value) -> Local<Self> {
        Ok(Self {
            settings: parse_and_validate_settings(value, &MappingSettings::default())?,
        })
    }
    pub(in crate::ui::original) fn interpretation(&self) -> Value {
        settings_json(&self.settings)
    }
    pub(in crate::ui::original) fn bindings(&self, headers: &[String]) -> Vec<mapping::Binding> {
        resolve_columns(headers, &self.settings)
    }
    pub(in crate::ui::original) fn quality_dates(&self) -> Self {
        // DataQualityService.TryDate takes the extraction offset and culture only.
        let mut settings = MappingSettings::default();
        settings
            .date_culture
            .clone_from(&self.settings.date_culture);
        Self { settings }
    }
    pub(in crate::ui::original) fn date_at(
        &self,
        raw: &str,
        offset: chrono::FixedOffset,
    ) -> Option<NaiveDateTime> {
        values::date(raw, &self.settings, offset)
    }
    pub(in crate::ui::original) fn indices(
        &self,
        headers: &[String],
    ) -> BTreeMap<&'static str, usize> {
        self.bindings(headers)
            .into_iter()
            .filter_map(|r| Some((r.key, r.index?)))
            .collect()
    }
    pub(in crate::ui::original) fn interpret(&self, role: &str, raw: &str, date: &Value) -> String {
        let offset = date
            .as_str()
            .and_then(|v| chrono::DateTime::parse_from_rfc3339(v).ok())
            .map(|dt| *dt.offset())
            .unwrap_or_else(|| chrono::Offset::fix(&chrono::Utc));
        values::interpret(raw, role, &self.settings, offset)
    }
    pub(in crate::ui::original) fn normalize<'a>(&'a self, role: &str, raw: &'a str) -> &'a str {
        self.settings
            .value_dictionaries
            .get(role)
            .and_then(|dict| dict.get(raw))
            .map_or(raw, String::as_str)
    }
    // Dashboard query cells use case-insensitive value dictionaries. The live
    // import settings validate dictionary keys before the query is bound.
    pub(in crate::ui::original) fn query_value<'a>(&'a self, role: &str, raw: &'a str) -> &'a str {
        let text = raw.trim();
        let Some(map) = self.settings.value_dictionaries.get(role) else {
            return text;
        };
        if let Some(value) = map.get(text) {
            return value;
        }
        let key = text.to_uppercase();
        map.iter()
            .find(|(k, _)| k.to_uppercase() == key)
            .map_or(text, |(_, v)| v.as_str())
    }
    pub(in crate::ui::original) fn query_members(&self, text: &str) -> Vec<String> {
        values::members(text, self.separators())
    }
    pub(super) fn query_hours(&self) -> i64 {
        i64::from(self.settings.due_soon_hours)
    }
    pub(super) fn query_number(n: f64) -> String {
        values::display(n)
    }
    pub(in crate::ui::original) fn source_number(&self, raw: &str) -> Option<f64> {
        values::number(raw, &self.settings.number_culture)
    }
    pub(in crate::ui::original) fn preview_number(&self, raw: &str) -> Option<f64> {
        if raw.contains(['e', 'E']) {
            return None;
        }
        let compact = raw.replace(char::is_whitespace, "");
        if self.settings.date_culture == "fr-FR" && compact.contains('.') {
            return None;
        }
        let value = if compact.len() > 1 && compact.ends_with(['+', '-']) {
            let (s, sign) = compact.split_at(compact.len() - 1);
            format!("{sign}{s}")
        } else {
            compact
        };
        values::number(&value, &self.settings.date_culture)
            .filter(|v| v.abs() <= 7.922816251426434e28)
    }
    pub(in crate::ui::original) fn date(&self, raw: &str) -> Option<NaiveDateTime> {
        self.date_at(raw, chrono::Offset::fix(&chrono::Utc))
    }
    pub(in crate::ui::original) fn days(&self, old: bool) -> i64 {
        i64::from(if old {
            self.settings.old_days
        } else {
            self.settings.stale_days
        })
    }
    pub(in crate::ui::original) fn names(&self, role: &str, raw: &str) -> Vec<String> {
        values::members(self.normalize(role, raw), self.separators())
    }
    pub(in crate::ui::original) fn separators(&self) -> &str {
        &self.settings.multi_value_separators
    }
    #[cfg(test)]
    pub(in crate::ui::original) fn request(
        &mut self,
        table: &super::List,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        self.answer(Some(table), None, Target::Local, op, a, rev)
    }
    pub(in crate::ui::original) fn answer(
        &mut self,
        table: Option<&super::List>,
        stamp: Option<&str>,
        target: Target,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        let offset = stamp
            .and_then(|v| chrono::DateTime::parse_from_rfc3339(v).ok())
            .map(|dt| *dt.offset())
            .unwrap_or_else(|| chrono::Offset::fix(&chrono::Utc));
        let headers = table.map_or(&[][..], |v| v.headers.as_slice());
        let next = match op {
            "mapping.get" => None,
            "mapping.preview" | "mapping.save" => {
                check_revision(a, rev)?;
                Some(parse_and_validate_settings(
                    a.get("settings").ok_or(BAD)?,
                    &MappingSettings::default(),
                )?)
            }
            _ => return Err(BAD),
        };
        let settings = next.as_ref().unwrap_or(&self.settings);
        let columns = resolve_columns(headers, settings);
        let mut preview = Vec::new();
        if let Some(table) = table {
            for c in &columns {
                let Some(i) = c.index else { continue };
                for (n, row) in table.rows().iter().take(6).enumerate() {
                    let raw = row.get(i).map_or("", String::as_str);
                    preview.push(
                        json!({"row":n,"role":c.key,"label":c.label,"header":c.header,
                        "raw":raw,"interpreted":values::interpret(raw,c.key,settings,offset)}),
                    );
                }
            }
        }
        if op == "mapping.preview" {
            return Ok(Value::Array(preview));
        }
        let revision = if let Some(settings) = next {
            if matches!(target, Target::Unavailable | Target::Archive) {
                return Err("Ces correspondances ne peuvent pas modifier la source actuelle.");
            }
            let revision = rev.checked_add(1).ok_or(STALE_REV)?;
            self.settings = settings;
            revision
        } else {
            rev
        };
        let roles: Vec<Value> = columns.iter().map(|c| {
            let label = state_label(c.state);
            json!({"role":c.key,"label":c.label,"index":c.index,"header":c.header,"state":c.state,"stateLabel":label})
        }).collect();
        Ok(json!({
            "revision":revision, "dateCultures":DATE_CULTURES, "maximumDueSoonHours":MAX_DUE_SOON_HOURS,
            "target":target.name(), "settings":self.interpretation(), "headers":headers, "roles":roles,"preview":preview
        }))
    }
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub(in crate::ui::original) enum Target {
    Current,
    Local,
    Archive,
    Unavailable,
}
impl Target {
    fn name(self) -> &'static str {
        match self {
            Self::Current => "CurrentConfiguration",
            Self::Local => "LocalResult",
            Self::Archive => "ArchiveReadOnly",
            Self::Unavailable => "Unavailable",
        }
    }
}

pub(in crate::ui::original) fn state_label(state: &str) -> &'static str {
    match state {
        "auto" => "Reconnue automatiquement",
        "configured" => "Définie manuellement",
        "configured-normalized" => "Libellé configuré normalisé",
        "configured-alias" => "Libellé GLPI équivalent reconnu",
        "ambiguous" => "Plusieurs colonnes possibles",
        "missing-override" => "Colonne configurée absente",
        "missing" => "Aucune colonne reconnue",
        _ => "Correspondance non déterminée",
    }
}

#[cfg(test)]
mod tests {
    use super::super::time;
    use super::*;

    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    #[test]
    fn missing_fields_on_save_use_fresh_640_defaults() {
        let mut d = demo();
        d.correspondance(
            "mapping.save",
            &json!({"revision":1,"settings":{"staleDays":14,"oldDays":40,"dueSoonHours":72}}),
            1,
        )
        .unwrap();
        let cleared = d
            .correspondance("mapping.save", &json!({"revision":2,"settings":{}}), 2)
            .unwrap();
        assert_eq!(cleared["settings"], State::default().interpretation());
    }
    #[test]
    fn mapping_get_detects_demo_columns_and_interprets_preview() {
        let mut d = demo();
        let state = d.correspondance("mapping.get", &json!({}), 4).unwrap();
        assert_eq!(state["revision"], 4);
        assert_eq!(state["target"], "LocalResult");
        assert_eq!(state["maximumDueSoonHours"], 720);
        let roles = state["roles"].as_array().unwrap();
        let id_role = roles.iter().find(|r| r["role"] == "id").unwrap();
        assert_eq!(id_role["index"], 0);
        assert_eq!(id_role["state"], "auto");

        // Preview has interpreted ISO dates for created column.
        let preview = state["preview"].as_array().unwrap();
        let created = preview.iter().find(|p| p["role"] == "created").unwrap();
        assert!(
            created["interpreted"]
                .as_str()
                .unwrap()
                .starts_with("2024-")
        );
    }

    #[test]
    fn mapping_rejects_duplicate_column_assignment_stale_revision_and_bad_thresholds() {
        let mut d = demo();
        let h0 = d.table.headers[0].clone();

        // Stale revision rejected.
        assert_eq!(
            d.correspondance(
                "mapping.preview",
                &json!({ "revision": 3, "settings": {} }),
                4
            )
            .unwrap_err(),
            STALE_REV
        );

        // Two roles mapped to the same column rejected.
        assert_eq!(
            d.correspondance(
                "mapping.save",
                &json!({
                    "revision": 4,
                    "settings": { "columnMappings": { "id": h0, "title": h0 } }
                }),
                4
            )
            .unwrap_err(),
            ERR_DUPLICATE_COL
        );

        // oldDays < staleDays rejected.
        assert_eq!(
            d.correspondance(
                "mapping.save",
                &json!({
                    "revision": 4,
                    "settings": { "staleDays": 20, "oldDays": 10 }
                }),
                4
            )
            .unwrap_err(),
            ERR_THRESHOLDS
        );

        // Unknown timezone rejected.
        assert_eq!(
            d.correspondance(
                "mapping.save",
                &json!({
                    "revision": 4,
                    "settings": { "sourceTimeZone": "Mars/Olympus" }
                }),
                4
            )
            .unwrap_err(),
            ERR_TIMEZONE
        );
    }

    #[test]
    fn mapping_preview_and_save_apply_value_dictionaries_without_mutating_on_preview() {
        let mut d = demo();
        let first_status = d.table.rows()[0][2].clone();
        let settings = json!({
            "dateCulture": "fr-FR",
            "numberCulture": "fr-FR",
            "sourceTimeZone": "Europe/Paris",
            "staleDays": 10,
            "oldDays": 45,
            "dueSoonHours": 48,
            "columnMappings": {},
            "valueDictionaries": {
                "status": { first_status.clone(): "Statut normalisé" }
            }
        });

        let prev = d
            .correspondance(
                "mapping.preview",
                &json!({ "revision": 4, "settings": settings }),
                4,
            )
            .unwrap();
        let row0 = prev
            .as_array()
            .unwrap()
            .iter()
            .find(|p| p["role"] == "status" && p["row"] == 0)
            .unwrap();
        assert_eq!(row0["interpreted"], "Statut normalisé");

        // Preview did not mutate stored settings.
        assert_eq!(d.correspondance.settings.stale_days, 7);

        // Save persists in memory only.
        let saved = d
            .correspondance(
                "mapping.save",
                &json!({ "revision": 4, "settings": settings }),
                4,
            )
            .unwrap();
        assert_eq!(saved["settings"]["staleDays"], 10);
        assert_eq!(saved["settings"]["oldDays"], 45);
    }
}
