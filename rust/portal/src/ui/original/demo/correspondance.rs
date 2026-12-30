//! In-memory column mapping, validation and cell interpretation for private imports and exercises.
//! Enforces unique role assignment, culture-aware date/number parsing, and revision checks.
use super::{BAD, Demo, Local};
use chrono::{NaiveDate, NaiveDateTime};
use glpi_pilot::context::plain;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(in crate::ui::original) const OPS: &[&str] =
    &["mapping.get", "mapping.preview", "mapping.save"];

const DATE_CULTURES: &[&str] = &["fr-FR", "en-GB", "en-US", "invariant"];
const NUMBER_CULTURES: &[&str] = &["fr-FR", "en-GB", "en-US", "de-DE"];
const MAX_DUE_SOON_HOURS: u32 = 720;

const STALE_REV: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const ERR_THRESHOLDS: &str = "Tableau de bord : seuils de 1 à 3 650 jours, âge ancien ≥ inactivité, échéance de 1 à 720 heures.";
const ERR_DATE_CULTURE: &str = "Tableau de bord : format de dates non reconnu.";
const ERR_NUM_CULTURE: &str = "Tableau de bord : format de nombres non reconnu.";
const ERR_TIMEZONE: &str = "Tableau de bord : fuseau horaire de la source non reconnu.";
const ERR_MAPPINGS: &str = "Tableau de bord : correspondances de colonnes invalides.";
const ERR_DUPLICATE_COL: &str = "Une même colonne ne peut pas être affectée à plusieurs rôles.";
const ERR_DICTIONARY: &str = "Tableau de bord : dictionnaire de valeurs invalide.";

struct RoleDef {
    key: &'static str,
    label: &'static str,
    aliases: &'static [&'static str],
}

const ROLES: &[RoleDef] = &[
    RoleDef {
        key: "id",
        label: "Identifiant du ticket",
        aliases: &[
            "ID",
            "Identifiant",
            "Ticket ID",
            "ID du ticket",
            "Numéro du ticket",
        ],
    },
    RoleDef {
        key: "title",
        label: "Titre",
        aliases: &["Titre", "Title", "Objet", "Sujet", "Ticket title"],
    },
    RoleDef {
        key: "status",
        label: "Statut",
        aliases: &["Statut", "Status", "État", "État du ticket"],
    },
    RoleDef {
        key: "priority",
        label: "Priorité",
        aliases: &["Priorité", "Priority"],
    },
    RoleDef {
        key: "urgency",
        label: "Urgence",
        aliases: &["Urgence", "Urgency", "Niveau d'urgence"],
    },
    RoleDef {
        key: "impact",
        label: "Impact",
        aliases: &["Impact", "Niveau d'impact"],
    },
    RoleDef {
        key: "type",
        label: "Type",
        aliases: &["Type", "Type de ticket", "Ticket type"],
    },
    RoleDef {
        key: "created",
        label: "Date d’ouverture",
        aliases: &[
            "Date d'ouverture",
            "Date d’ouverture",
            "Date d'ouverture du ticket",
            "Ouverture",
            "Date de création",
            "Opening date",
            "Creation date",
            "Created",
            "Created at",
        ],
    },
    RoleDef {
        key: "updated",
        label: "Dernière modification",
        aliases: &[
            "Dernière modification",
            "Dernière modif",
            "Date de modification",
            "Date de dernière modification",
            "Last update",
            "Last modification",
            "Modification date",
            "Updated at",
        ],
    },
    RoleDef {
        key: "resolved",
        label: "Date de résolution",
        aliases: &[
            "Date de résolution",
            "Date de resolution",
            "Resolution date",
            "Date de solution",
            "Solved date",
            "Solved at",
            "Resolved at",
        ],
    },
    RoleDef {
        key: "closed",
        label: "Date de clôture",
        aliases: &[
            "Date de clôture",
            "Closing date",
            "Closed date",
            "Closed at",
        ],
    },
    RoleDef {
        key: "due",
        label: "Échéance de résolution",
        aliases: &[
            "Temps de résolution",
            "Date limite de résolution",
            "Échéance de résolution",
            "Échéance",
            "Time to resolve",
            "Resolution due date",
            "Due date",
            "Date d'échéance",
            "TTR",
        ],
    },
    RoleDef {
        key: "assignee",
        label: "Technicien attribué",
        aliases: &[
            "Attribué à - Technicien",
            "Attribué à - Techniciens",
            "Assigned to - Technician",
            "Assigned to - Technicians",
            "Technicien",
            "Techniciens",
            "Assigned technician",
            "Assignee",
        ],
    },
    RoleDef {
        key: "group",
        label: "Groupe attribué",
        aliases: &[
            "Attribué à - Groupe de techniciens",
            "Attribué à - Groupes de techniciens",
            "Attribué à - Groupe",
            "Assigned to - Technician group",
            "Assigned to - Group",
            "Groupe de techniciens",
            "Groupe attribué",
            "Groupe",
            "Assignment group",
        ],
    },
    RoleDef {
        key: "requester",
        label: "Demandeur",
        aliases: &[
            "Demandeur",
            "Demandeur - Demandeur",
            "Demandeur - Utilisateur",
            "Demandeurs",
            "Requester",
            "Requester - Requester",
            "Requester - User",
        ],
    },
    RoleDef {
        key: "category",
        label: "Catégorie",
        aliases: &["Catégorie", "Catégorie ITIL", "Category", "ITIL category"],
    },
    RoleDef {
        key: "entity",
        label: "Entité",
        aliases: &["Entité", "Entités", "Entity", "Entities"],
    },
    RoleDef {
        key: "location",
        label: "Lieu",
        aliases: &["Lieu", "Localisation", "Location"],
    },
    RoleDef {
        key: "city",
        label: "Ville",
        aliases: &["Ville", "City", "Town"],
    },
    RoleDef {
        key: "postal",
        label: "Code postal",
        aliases: &["Code postal", "Postal code", "Postcode", "ZIP code"],
    },
    RoleDef {
        key: "source",
        label: "Origine de la demande",
        aliases: &[
            "Source de la demande",
            "Origine de la demande",
            "Source de demande",
            "Request source",
            "Source",
        ],
    },
    RoleDef {
        key: "updatedBy",
        label: "Dernière modification par",
        aliases: &[
            "Dernière modification par",
            "Last update by",
            "Last edited by",
            "Updated by",
        ],
    },
    RoleDef {
        key: "satisfaction",
        label: "Note de satisfaction",
        aliases: &[
            "Satisfaction",
            "Note de satisfaction",
            "Satisfaction score",
            "Satisfaction - Note",
        ],
    },
    RoleDef {
        key: "satisfaction-invited",
        label: "Invitation à l’enquête de satisfaction",
        aliases: &[
            "Date d'envoi de l'enquête",
            "Enquête envoyée",
            "Satisfaction - Date d'envoi",
            "Survey sent",
        ],
    },
    RoleDef {
        key: "solution",
        label: "Solution",
        aliases: &[
            "Solution",
            "Solution - Description",
            "Solutions - Description",
            "Solution description",
        ],
    },
    RoleDef {
        key: "followupAuthor",
        label: "Rédacteur de suivi · source",
        aliases: &[
            "Suivis - Rédacteur",
            "Suivi - Rédacteur",
            "Suivis - Rédacteurs",
            "Suivis - Auteur",
        ],
    },
    RoleDef {
        key: "taskAuthor",
        label: "Rédacteur de tâche · source",
        aliases: &[
            "Tâches - Rédacteur",
            "Tâche - Rédacteur",
            "Tâches - Rédacteurs",
            "Tâches - Auteur",
        ],
    },
    RoleDef {
        key: "ttrProgress",
        label: "TTR et progression · source",
        aliases: &["TTR + Progression", "TTR - Progression"],
    },
    RoleDef {
        key: "takeIntoAccount",
        label: "Délai de prise en compte · source",
        aliases: &[
            "Statistiques - Délai de prise en compte",
            "Délai de prise en compte",
            "Délai prise en compte",
        ],
    },
    RoleDef {
        key: "reportedAge",
        label: "Âge déclaré · source",
        aliases: &["Âge (jours)", "Âge en jours", "Âge"],
    },
    RoleDef {
        key: "reportedGroupCount",
        label: "Nombre de groupes déclaré · source",
        aliases: &["Nombre de groupes", "Nb groupes"],
    },
    RoleDef {
        key: "reportedAuthorCount",
        label: "Nombre de rédacteurs déclaré · source",
        aliases: &["Nombre de rédacteurs", "Nb rédacteurs"],
    },
    RoleDef {
        key: "description",
        label: "Description du ticket",
        aliases: &["Description", "Description du ticket", "Ticket description"],
    },
];

#[derive(Default)]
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
            multi_value_separators: ";,".to_owned(),
            stale_days: 7,
            old_days: 30,
            due_soon_hours: 24,
            column_mappings: BTreeMap::new(),
            value_dictionaries: BTreeMap::new(),
        }
    }
}

struct ResolvedColumn {
    role: &'static str,
    label: &'static str,
    index: Option<usize>,
    header: String,
    state: &'static str,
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
        .map(|r| r.key)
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

fn resolve_columns(headers: &[String], settings: &MappingSettings) -> Vec<ResolvedColumn> {
    let norm_headers: Vec<String> = headers.iter().map(|h| plain(h)).collect();
    let mut claimed = BTreeSet::new();
    let mut resolved = Vec::with_capacity(ROLES.len());

    // First pass: explicit overrides claim their columns first.
    let mut explicit: BTreeMap<&'static str, (Option<usize>, String, &'static str)> =
        BTreeMap::new();
    for role in ROLES {
        if let Some(configured) = settings.column_mappings.get(role.key) {
            if let Some(idx) = headers.iter().position(|h| h == configured) {
                claimed.insert(idx);
                explicit.insert(role.key, (Some(idx), headers[idx].clone(), "configured"));
            } else {
                let target = plain(configured);
                let matches: Vec<usize> = norm_headers
                    .iter()
                    .enumerate()
                    .filter(|(i, h)| !claimed.contains(i) && **h == target)
                    .map(|(i, _)| i)
                    .collect();
                if matches.len() == 1 {
                    let idx = matches[0];
                    claimed.insert(idx);
                    explicit.insert(
                        role.key,
                        (Some(idx), headers[idx].clone(), "configured-normalized"),
                    );
                } else {
                    explicit.insert(role.key, (None, String::new(), "missing-override"));
                }
            }
        }
    }

    for role in ROLES {
        if let Some((index, header, state)) = explicit.remove(role.key) {
            resolved.push(ResolvedColumn {
                role: role.key,
                label: role.label,
                index,
                header,
                state,
            });
            continue;
        }
        let aliases: Vec<String> = role.aliases.iter().map(|a| plain(a)).collect();
        let matches: Vec<usize> = norm_headers
            .iter()
            .enumerate()
            .filter(|(i, h)| !claimed.contains(i) && aliases.iter().any(|a| a == *h))
            .map(|(i, _)| i)
            .collect();
        match matches.len() {
            0 => resolved.push(ResolvedColumn {
                role: role.key,
                label: role.label,
                index: None,
                header: String::new(),
                state: "missing",
            }),
            1 => {
                let idx = matches[0];
                claimed.insert(idx);
                resolved.push(ResolvedColumn {
                    role: role.key,
                    label: role.label,
                    index: Some(idx),
                    header: headers[idx].clone(),
                    state: "detected",
                });
            }
            _ => resolved.push(ResolvedColumn {
                role: role.key,
                label: role.label,
                index: None,
                header: String::new(),
                state: "ambiguous",
            }),
        }
    }
    resolved
}

fn parse_source_date(raw: &str, culture: &str) -> Option<NaiveDateTime> {
    let s = raw.trim();
    let fmts: &[&str] = match culture {
        "en-US" | "invariant" => &[
            "%m/%d/%Y %H:%M:%S",
            "%m/%d/%Y %H:%M",
            "%Y-%m-%d %H:%M:%S",
            "%Y-%m-%d %H:%M",
            "%Y-%m-%dT%H:%M:%S",
        ],
        _ => &[
            "%d/%m/%Y %H:%M:%S",
            "%d/%m/%Y %H:%M",
            "%Y-%m-%d %H:%M:%S",
            "%Y-%m-%d %H:%M",
            "%Y-%m-%dT%H:%M:%S",
        ],
    };
    for fmt in fmts {
        if let Ok(dt) = NaiveDateTime::parse_from_str(s, fmt) {
            return Some(dt);
        }
    }
    let date_fmts: &[&str] = match culture {
        "en-US" | "invariant" => &["%m/%d/%Y", "%Y-%m-%d"],
        _ => &["%d/%m/%Y", "%Y-%m-%d"],
    };
    for fmt in date_fmts {
        if let Ok(d) = NaiveDate::parse_from_str(s, fmt) {
            return d.and_hms_opt(0, 0, 0);
        }
    }
    None
}

fn parse_source_number(raw: &str, culture: &str) -> Option<f64> {
    let cleaned: String = raw
        .trim()
        .chars()
        .filter(|c| !matches!(c, ' ' | '\u{00a0}' | '\u{202f}'))
        .collect();
    let normalized = match culture {
        "fr-FR" => cleaned.replace(',', "."),
        "de-DE" => cleaned.replace('.', "").replace(',', "."),
        _ => cleaned.replace(',', ""),
    };
    normalized.parse::<f64>().ok().filter(|n| n.is_finite())
}

fn interpret_cell(raw: &str, role: &str, settings: &MappingSettings) -> String {
    if raw.is_empty() {
        return "Non renseigné".to_owned();
    }
    if matches!(role, "created" | "updated" | "resolved" | "closed" | "due") {
        return match parse_source_date(raw, &settings.date_culture) {
            Some(dt) => dt.format("%Y-%m-%d %H:%M:%S").to_string(),
            None => "Date non interprétable".to_owned(),
        };
    }
    let normalized = settings
        .value_dictionaries
        .get(role)
        .and_then(|dict| dict.get(raw))
        .map_or(raw, String::as_str);
    if matches!(role, "assignee" | "group") {
        let seps = &settings.multi_value_separators;
        let parts: Vec<&str> = normalized
            .split(|c: char| c == '\n' || c == '\r' || seps.contains(c))
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .collect();
        return parts.join(" | ");
    }
    if role == "satisfaction" {
        return match parse_source_number(normalized, &settings.number_culture) {
            Some(n) => format!("{n}"),
            None => "Nombre non interprétable".to_owned(),
        };
    }
    normalized.to_owned()
}

impl Demo {
    pub(in crate::ui::original) fn correspondance(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        self.correspondance.request(&self.table, op, a, rev)
    }
}
impl State {
    pub(in crate::ui::original) fn indices(
        &self,
        headers: &[String],
    ) -> BTreeMap<&'static str, usize> {
        resolve_columns(headers, &self.settings)
            .into_iter()
            .filter_map(|r| Some((r.role, r.index?)))
            .collect()
    }
    pub(in crate::ui::original) fn interpret(&self, role: &str, raw: &str) -> String {
        interpret_cell(raw, role, &self.settings)
    }
    pub(in crate::ui::original) fn normalize<'a>(&'a self, role: &str, raw: &'a str) -> &'a str {
        self.settings
            .value_dictionaries
            .get(role)
            .and_then(|dict| dict.get(raw))
            .map_or(raw, String::as_str)
    }
    pub(in crate::ui::original) fn date(&self, raw: &str) -> Option<NaiveDateTime> {
        parse_source_date(raw, &self.settings.date_culture)
    }
    pub(in crate::ui::original) fn days(&self, old: bool) -> i64 {
        i64::from(if old {
            self.settings.old_days
        } else {
            self.settings.stale_days
        })
    }
    pub(in crate::ui::original) fn separators(&self) -> &str {
        &self.settings.multi_value_separators
    }
    pub(in crate::ui::original) fn request(
        &mut self,
        table: &super::List,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        match op {
            "mapping.get" => Ok(self.mapping_state(table, rev)),
            "mapping.preview" => self.mapping_preview_op(table, a, rev),
            "mapping.save" => self.mapping_save_op(table, a, rev),
            _ => Err(BAD),
        }
    }

    fn build_preview(&self, table: &super::List, settings: &MappingSettings) -> Vec<Value> {
        let cols = resolve_columns(&table.headers, settings);
        let mut out = Vec::new();
        for col in cols.into_iter().filter(|c| c.index.is_some()) {
            let idx = col.index.unwrap_or(0);
            for (row_idx, row) in table.rows().iter().take(6).enumerate() {
                let raw = row.get(idx).map_or("", String::as_str);
                out.push(json!({
                    "row": row_idx,
                    "role": col.role,
                    "label": col.label,
                    "header": col.header,
                    "raw": raw,
                    "interpreted": interpret_cell(raw, col.role, settings)
                }));
            }
        }
        out
    }

    fn mapping_state(&self, table: &super::List, rev: u64) -> Value {
        let settings = &self.settings;
        let roles: Vec<Value> = resolve_columns(&table.headers, settings)
            .into_iter()
            .map(|c| {
                json!({
                    "role": c.role,
                    "label": c.label,
                    "index": c.index,
                    "header": c.header,
                    "state": c.state
                })
            })
            .collect();
        json!({
            "revision": rev,
            "dateCultures": DATE_CULTURES,
            "maximumDueSoonHours": MAX_DUE_SOON_HOURS,
            "target": "LocalResult",
            "settings": settings_json(settings),
            "headers": table.headers,
            "roles": roles,
            "preview": self.build_preview(table,settings)
        })
    }

    fn mapping_preview_op(&self, table: &super::List, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let raw_settings = a.get("settings").ok_or(BAD)?;
        let candidate = parse_and_validate_settings(raw_settings, &self.settings)?;
        Ok(Value::Array(self.build_preview(table, &candidate)))
    }

    fn mapping_save_op(&mut self, table: &super::List, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let raw_settings = a.get("settings").ok_or(BAD)?;
        let next = parse_and_validate_settings(raw_settings, &self.settings)?;
        self.settings = next;
        Ok(self.mapping_state(table, rev))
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
    fn mapping_get_detects_demo_columns_and_interprets_preview() {
        let mut d = demo();
        let state = d.correspondance("mapping.get", &json!({}), 4).unwrap();
        assert_eq!(state["revision"], 4);
        assert_eq!(state["target"], "LocalResult");
        assert_eq!(state["maximumDueSoonHours"], 720);
        let roles = state["roles"].as_array().unwrap();
        let id_role = roles.iter().find(|r| r["role"] == "id").unwrap();
        assert_eq!(id_role["index"], 0);
        assert_eq!(id_role["state"], "detected");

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
