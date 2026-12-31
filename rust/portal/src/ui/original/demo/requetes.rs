mod cohort;
mod criteria;
#[cfg(test)]
mod desk;
mod groups;
mod native;
mod packs;
mod source;
use super::super::quality::EMPTY;
use super::{BAD, Demo, Local, Value, json};
use chrono::{Datelike, Duration, NaiveDateTime};
use source::{catalog, fields};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "queries.list",
    "queries.fields",
    "queries.get",
    "queries.save",
    "queries.delete",
    "queries.explain",
    "queries.preview",
    "queries.results",
    "queries.rows",
];

pub(in crate::ui::original) fn changes(op: &str) -> &'static [&'static str] {
    match op {
        "queries.save" | "queries.delete" | "queries.import.commit" => {
            &["session.changed", "settings.changed"]
        }
        _ => &[],
    }
}
pub(in crate::ui::original) fn revision(op: &str, rev: u64) -> Local<u64> {
    rev.checked_add(u64::from(!changes(op).is_empty()))
        .ok_or(BAD)
}
const MAX_QUERIES: usize = 128;
const STALE_RUN: &str = "Cette prévisualisation est périmée. Relancez la requête.";
const AGGREGATES: &[&str] = &[
    "average",
    "count",
    "distinct",
    "max",
    "median",
    "min",
    "percent",
    "percentile",
    "sum",
];
const OPERATORS: &[&str] = &[
    "age-at-least",
    "contains",
    "date-after",
    "date-before",
    "date-between",
    "date-outside",
    "empty",
    "ends-with",
    "equals",
    "in",
    "last-days",
    "next-days",
    "not-contains",
    "not-empty",
    "not-equals",
    "not-in",
    "number-between",
    "number-eq",
    "number-gt",
    "number-gte",
    "number-lt",
    "number-lte",
    "number-outside",
    "starts-with",
];
const FUNCTIONS: &[&str] = &[
    "add",
    "age-days",
    "coalesce",
    "concat",
    "days-between",
    "divide",
    "length",
    "lower",
    "multiply",
    "subtract",
];
const DATE_BUCKETS: &[&str] = &["day", "month", "none", "quarter", "week", "year"];
const BASES: &[(&str, &str)] = &[
    ("total", "Toutes les lignes du périmètre"),
    ("active", "Actifs reconnus"),
    ("new", "Nouveaux"),
    ("processing", "En cours"),
    ("pending", "En attente"),
    ("resolved", "Résolus"),
    ("closed", "Clos"),
    ("unknown-status", "Statuts non classés"),
    ("high", "Priorités hautes actives"),
    ("major", "Priorités majeures actives"),
    ("unassigned", "Actifs sans affectation disponible"),
    ("without-technician", "Actifs sans technicien"),
    ("multi-technician", "Actifs avec plusieurs techniciens"),
    ("overdue", "Actifs à échéance dépassée"),
    ("overdue-pending", "En attente et en retard"),
    ("soon", "Actifs à échéance proche"),
    ("stale", "Actifs sans modification récente"),
    ("old", "Actifs anciens"),
    ("active-no-due", "Actifs sans échéance renseignée"),
    ("due-today", "Échéances aujourd’hui"),
    ("due-tomorrow", "Échéances demain"),
    ("due-week", "Échéances restantes de la semaine"),
    ("new-unassigned", "Nouveaux sans technicien ni groupe"),
    ("high-overdue", "Hautes priorités à échéance dépassée"),
    ("high-stale", "Hautes priorités sans modification récente"),
    ("pending-old", "En attente · tickets anciens"),
    ("pending-stale", "En attente · sans modification récente"),
    ("new-stale", "Nouveaux sans modification récente"),
    (
        "high-without-technician",
        "Hautes priorités sans technicien",
    ),
    ("overdue-without-technician", "Retards sans technicien"),
    ("old-without-technician", "Tickets anciens sans technicien"),
    ("high-incidents", "Incidents actifs en priorité haute"),
    ("duplicate", "Identifiants de ticket répétés"),
    ("missing-id", "Identifiant inexploitable"),
    ("invalid-dates", "Dates illisibles"),
    ("future-dates", "Dates historiques futures"),
    ("inconsistent-dates", "Chronologies incohérentes"),
    ("active-incidents", "Incidents actifs"),
    ("active-requests", "Demandes actives"),
];
const ROLES: &[(&str, usize, &str)] = &[
    ("id", 0, "Identifiant"),
    ("title", 1, "Titre"),
    ("status", 2, "Statut"),
    ("modified", 3, "Modification"),
    ("created", 4, "Création"),
    ("priority", 5, "Priorité"),
    ("assignee", 7, "Technicien"),
    ("type", 13, "Type"),
    ("location", 19, "Lieu"),
    ("due", 21, "Échéance"),
];

fn role_index(key: &str) -> Option<usize> {
    ROLES.iter().find(|(k, _, _)| *k == key).map(|(_, i, _)| *i)
}
fn utf16_len(s: &str) -> usize {
    s.encode_utf16().count()
}
fn guid_id(s: &str) -> bool {
    s.len() == 32 && s.chars().all(|c| c.is_ascii_hexdigit()) && !s.chars().all(|c| c == '0')
}
fn identifier(s: &str) -> bool {
    let mut chars = s.chars();
    let Some(first) = chars.next() else {
        return false;
    };
    (first.is_ascii_alphabetic() || first == '_')
        && s.len() <= 40
        && chars.all(|c| c.is_ascii_alphanumeric() || c == '_')
}
fn valid_text(s: &str, maximum: usize, allow_empty: bool, allow_lines: bool) -> bool {
    if utf16_len(s) > maximum || (!allow_empty && s.trim().is_empty()) {
        return false;
    }
    !s.chars()
        .any(|c| c.is_control() && !(allow_lines && matches!(c, '\r' | '\n' | '\t')))
}
// The demo vocabulary was also accepted by earlier Rust builds. Preserve
// access to those libraries so the user can repair or delete old entries.
// New queries against real records must use the 6.4 published vocabulary.
#[derive(Clone, Copy)]
enum Vocabulary {
    Published,
    Compatible,
}
impl Vocabulary {
    fn for_source(has_mapping: bool) -> Self {
        if has_mapping {
            Self::Published
        } else {
            Self::Compatible
        }
    }
    fn base(self, key: &str) -> bool {
        (matches!(self, Self::Compatible) && BASES.iter().any(|(k, _)| *k == key))
            || catalog()["bases"]
                .as_array()
                .is_some_and(|b| b.iter().any(|v| v["key"] == key))
    }
    fn field(self, s: &str, allow_empty: bool) -> bool {
        if s.is_empty() {
            return allow_empty;
        }
        if !valid_text(s, 512, false, true) {
            return false;
        }
        if let Some(role) = s.strip_prefix("role:") {
            (matches!(self, Self::Compatible) && role_index(role).is_some())
                || glpi_pilot::copies::lists::mapping::ROLES
                    .iter()
                    .any(|b| b.key == role)
        } else if let Some(calc) = s.strip_prefix("calc:") {
            identifier(calc)
        } else if let Some(column) = s.strip_prefix("column:") {
            !column.trim().is_empty()
        } else {
            false
        }
    }
}
fn parse_number(raw: &str) -> Option<f64> {
    let text = raw.trim().replace(['\u{a0}', '\u{202f}'], " ");
    if text.is_empty() || utf16_len(raw) > 200 {
        return None;
    }
    let (sign, text) = match text.as_bytes()[0] {
        b'+' => ("", &text[1..]),
        b'-' => ("-", &text[1..]),
        _ => ("", text.as_ref()),
    };
    if text.is_empty() {
        return None;
    }
    let separator = text.chars().filter(|c| matches!(c, '.' | ',')).count();
    if separator > 1 {
        return None;
    }
    let (integer, fraction) = match text.find(['.', ',']) {
        Some(at) => (&text[..at], &text[at + 1..]),
        None => (text, ""),
    };
    if separator == 1 && (fraction.is_empty() || !fraction.chars().all(|c| c.is_ascii_digit())) {
        return None;
    }
    let integer = if integer.is_empty() { "0" } else { integer };
    let groups: Vec<&str> = integer.split(' ').collect();
    if groups
        .iter()
        .any(|g| g.is_empty() || !g.chars().all(|c| c.is_ascii_digit()))
        || (groups.len() > 1
            && ((groups[0].is_empty() || groups[0].len() > 3)
                || groups[1..].iter().any(|g| g.len() != 3)))
    {
        return None;
    }
    let normalized = format!("{}{}.{}", sign, groups.concat(), fraction);
    let normalized = if separator == 1 {
        normalized
    } else {
        format!("{}{}", sign, groups.concat())
    };
    normalized.parse::<f64>().ok().filter(|v| v.is_finite())
}
fn parse_date(s: &str) -> Option<NaiveDateTime> {
    let text = s.trim();
    if text.is_empty() {
        return None;
    }
    for format in [
        "%d/%m/%Y %H:%M:%S",
        "%d/%m/%Y %H:%M",
        "%d/%m/%Y",
        "%Y-%m-%dT%H:%M:%S",
        "%Y-%m-%d %H:%M:%S",
        "%Y-%m-%d %H:%M",
        "%Y-%m-%d",
    ] {
        if let Ok(value) = NaiveDateTime::parse_from_str(text, format) {
            return Some(value);
        }
        if let Ok(value) = chrono::NaiveDate::parse_from_str(text, format) {
            return value.and_hms_opt(0, 0, 0);
        }
    }
    chrono::DateTime::parse_from_rfc3339(text)
        .ok()
        .map(|value| value.naive_utc())
}
fn col(row: &[String], index: usize) -> &str {
    row.get(index).map(String::as_str).unwrap_or("")
}
fn is_active(row: &[String]) -> bool {
    !matches!(col(row, 2), "Résolu" | "Clos")
}
fn is_high(row: &[String]) -> bool {
    is_active(row) && matches!(col(row, 5), "Haute" | "Très haute" | "Majeure")
}
fn created_dt(row: &[String]) -> Option<NaiveDateTime> {
    parse_date(col(row, 4))
}
fn modified_dt(row: &[String]) -> Option<NaiveDateTime> {
    parse_date(col(row, 3))
}
fn due_dt(row: &[String]) -> Option<NaiveDateTime> {
    parse_date(col(row, 21))
}

fn check_rev(a: &Value, rev: u64) -> Local<()> {
    if let Some(value) = a.get("revision")
        && value.as_u64() != Some(rev)
    {
        return Err("La révision du relevé a changé.");
    }
    Ok(())
}
fn flag(a: &Value, key: &str) -> Local<bool> {
    match a.get(key) {
        None => Ok(false),
        Some(Value::Bool(value)) => Ok(*value),
        Some(_) => Err(match key {
            "hierarchy" => "Choix invalide : hierarchy",
            "contributors" => "Choix invalide : contributors",
            "compareSaved" => "Choix invalide : compareSaved",
            _ => BAD,
        }),
    }
}
fn int_arg(a: &Value, key: &str, default: i64, minimum: i64, maximum: i64) -> Local<i64> {
    match a.get(key) {
        None => Ok(default),
        Some(value) => value
            .as_i64()
            .filter(|n| (minimum..=maximum).contains(n))
            .ok_or(match key {
                "limit" => "Valeur numérique hors limites : limit",
                "offset" => "Valeur numérique hors limites : offset",
                "columnOffset" => "Valeur numérique hors limites : columnOffset",
                _ => BAD,
            }),
    }
}
fn text_arg<'a>(a: &'a Value, key: &str, maximum: usize) -> Local<Option<&'a str>> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(None),
        Some(Value::String(value)) if utf16_len(value) <= maximum => Ok(Some(value.as_str())),
        Some(_) => Err(match key {
            "search" => "Champ texte invalide : search",
            "id" => "Champ texte invalide : id",
            "previewId" => "Champ texte invalide : previewId",
            "runId" => "Champ texte invalide : runId",
            "difference" => "Champ texte invalide : difference",
            _ => BAD,
        }),
    }
}
fn canon(value: &Value) -> String {
    match value {
        Value::Null => "null".into(),
        Value::Bool(value) => value.to_string(),
        Value::Number(value) => value.to_string(),
        Value::String(value) => serde_json::to_string(value).unwrap_or_default(),
        Value::Array(values) => {
            format!(
                "[{}]",
                values.iter().map(canon).collect::<Vec<_>>().join(",")
            )
        }
        Value::Object(map) => {
            let mut entries: Vec<(&String, &Value)> = map.iter().collect();
            entries.sort_by(|a, b| a.0.cmp(b.0));
            format!(
                "{{{}}}",
                entries
                    .iter()
                    .map(|(key, item)| format!(
                        "{}:{}",
                        serde_json::to_string(key).unwrap_or_default(),
                        canon(item)
                    ))
                    .collect::<Vec<_>>()
                    .join(",")
            )
        }
    }
}

#[derive(Clone, Debug)]
struct ParamDef {
    key: String,
    label: String,
    typ: String,
    default_value: String,
}
#[derive(Clone, Debug)]
struct ComputedDef {
    key: String,
    label: String,
    function: String,
    field: String,
    other_field: String,
    constant: String,
    unit: String,
}
#[derive(Clone, Debug)]
struct ConditionDef {
    field: String,
    operator: String,
    value: String,
    value2: String,
    value_source: String,
    value2_source: String,
}
#[derive(Clone)]
struct QueryDef {
    offset: chrono::FixedOffset,
    overflow: std::cell::Cell<bool>,
    literals: Option<super::correspondance::State>,
    mapping: Option<super::correspondance::State>,
    grain: &'static str,
    bindings: Option<BTreeMap<&'static str, usize>>,
    cohort: Option<Vec<usize>>,
    id: String,
    name: String,
    description: String,
    category: String,
    base_probe: String,
    match_mode: String,
    aggregate: String,
    aggregate_field: String,
    group_by: String,
    favorite: bool,
    condition_expression: String,
    parameters: Vec<ParamDef>,
    computed_fields: Vec<ComputedDef>,
    group_by_secondary: String,
    group_by_tertiary: String,
    group_date_bucket: String,
    secondary_date_bucket: String,
    tertiary_date_bucket: String,
    percentile: f64,
    conditions: Vec<ConditionDef>,
}

fn q_str(value: &Value, key: &str, default: &str) -> Local<String> {
    match value.get(key) {
        None => Ok(default.into()),
        Some(Value::String(text)) => Ok(text.clone()),
        Some(_) => Err(BAD),
    }
}
fn q_bool(value: &Value, key: &str, default: bool) -> Local<bool> {
    match value.get(key) {
        None => Ok(default),
        Some(Value::Bool(flag)) => Ok(*flag),
        Some(_) => Err(BAD),
    }
}
fn q_number(value: &Value, key: &str, default: f64) -> Local<f64> {
    match value.get(key) {
        None => Ok(default),
        Some(number) => number.as_f64().ok_or(BAD),
    }
}
fn q_array(value: &Value, key: &str) -> Local<Vec<Value>> {
    match value.get(key) {
        None => Ok(Vec::new()),
        Some(Value::Array(items)) => Ok(items.clone()),
        Some(Value::Null) if key == "conditions" => {
            Err("Une requête contient au maximum 20 conditions.")
        }
        Some(Value::Null) => {
            Err("Une requête accepte au maximum 12 paramètres et 12 champs calculés.")
        }
        Some(_) => Err(BAD),
    }
}
fn parse_query(value: &Value) -> Local<QueryDef> {
    if !value.is_object() {
        return Err(BAD);
    }
    let mut parameters = Vec::new();
    for item in q_array(value, "parameters")? {
        if item.is_null() {
            return Err(
                "Paramètre invalide : identifiant unique, libellé et type texte/nombre/date requis.",
            );
        }
        if !item.is_object() {
            return Err(BAD);
        }
        parameters.push(ParamDef {
            key: q_str(&item, "key", "parametre")?,
            label: q_str(&item, "label", "Paramètre")?,
            typ: q_str(&item, "type", "text")?,
            default_value: q_str(&item, "defaultValue", "")?,
        });
    }
    let mut computed_fields = Vec::new();
    for item in q_array(value, "computedFields")? {
        if item.is_null() {
            return Err(
                "Champ calculé invalide : nom unique, fonction autorisée et champs d’entrée requis.",
            );
        }
        if !item.is_object() {
            return Err(BAD);
        }
        computed_fields.push(ComputedDef {
            key: q_str(&item, "key", "calcul")?,
            label: q_str(&item, "label", "Champ calculé")?,
            function: q_str(&item, "function", "age-days")?,
            field: q_str(&item, "field", "role:created")?,
            other_field: q_str(&item, "otherField", "")?,
            constant: q_str(&item, "constant", "")?,
            unit: q_str(&item, "unit", "")?,
        });
    }
    let mut conditions = Vec::new();
    for mut item in q_array(value, "conditions")? {
        // Preserve the position of a missing entry for validation. An
        // empty field is always refused and is never an implicit filter.
        if item.is_null() {
            item = json!({"field":""});
        }
        if !item.is_object() {
            return Err(BAD);
        }
        conditions.push(ConditionDef {
            field: q_str(&item, "field", "role:title")?,
            operator: q_str(&item, "operator", "contains")?,
            value: q_str(&item, "value", "")?,
            value2: q_str(&item, "value2", "")?,
            value_source: q_str(&item, "valueSource", "literal")?,
            value2_source: q_str(&item, "value2Source", "literal")?,
        });
    }
    Ok(QueryDef {
        offset: chrono::Offset::fix(&chrono::Utc),
        overflow: std::cell::Cell::new(false),
        literals: None,
        mapping: None,
        grain: "tickets",
        bindings: None,
        cohort: None,
        id: if value.get("id").is_some_and(Value::is_null) {
            String::new()
        } else {
            q_str(value, "id", "")?
        },
        name: q_str(value, "name", "Nouvelle requête")?,
        description: q_str(value, "description", "")?,
        category: q_str(value, "category", "Personnalisées")?,
        base_probe: q_str(value, "baseProbe", "total")?,
        match_mode: q_str(value, "match", "all")?,
        aggregate: q_str(value, "aggregate", "count")?,
        aggregate_field: q_str(value, "aggregateField", "")?,
        group_by: q_str(value, "groupBy", "")?,
        favorite: q_bool(value, "favorite", false)?,
        condition_expression: q_str(value, "conditionExpression", "")?,
        parameters,
        computed_fields,
        group_by_secondary: q_str(value, "groupBySecondary", "")?,
        group_by_tertiary: q_str(value, "groupByTertiary", "")?,
        group_date_bucket: q_str(value, "groupDateBucket", "none")?,
        secondary_date_bucket: q_str(value, "secondaryDateBucket", "none")?,
        tertiary_date_bucket: q_str(value, "tertiaryDateBucket", "none")?,
        percentile: q_number(value, "percentile", 90.0)?,
        conditions,
    })
}
fn input_definition(value: &Value) -> Local<QueryDef> {
    if value.is_null() {
        return Err("Données absentes ou illisibles.");
    }
    let mut def = parse_query(value)?;
    if value.get("id").is_none() {
        def.id = super::team::guid()?;
    }
    Ok(def)
}
impl QueryDef {
    fn clean_labels(&mut self) -> Local<()> {
        for text in [&mut self.name, &mut self.category, &mut self.description] {
            *text = text.replace('\u{fffd}', " ").trim().to_owned();
        }
        // Never allow a cleaned empty name to discard the stored model.
        validate_query(self)
    }
    fn to_value(&self) -> Value {
        json!({
            "id": self.id,
            "name": self.name,
            "description": self.description,
            "category": self.category,
            "baseProbe": self.base_probe,
            "match": self.match_mode,
            "aggregate": self.aggregate,
            "aggregateField": self.aggregate_field,
            "groupBy": self.group_by,
            "favorite": self.favorite,
            "conditionExpression": self.condition_expression,
            "parameters": self.parameters.iter().map(|item| json!({
                "key": item.key,
                "label": item.label,
                "type": item.typ,
                "defaultValue": item.default_value
            })).collect::<Vec<_>>(),
            "computedFields": self.computed_fields.iter().map(|item| json!({
                "key": item.key,
                "label": item.label,
                "function": item.function,
                "field": item.field,
                "otherField": item.other_field,
                "constant": item.constant,
                "unit": item.unit
            })).collect::<Vec<_>>(),
            "groupBySecondary": self.group_by_secondary,
            "groupByTertiary": self.group_by_tertiary,
            "groupDateBucket": self.group_date_bucket,
            "secondaryDateBucket": self.secondary_date_bucket,
            "tertiaryDateBucket": self.tertiary_date_bucket,
            "percentile": self.percentile,
            "conditions": self.conditions.iter().map(|item| json!({
                "field": item.field,
                "operator": item.operator,
                "value": item.value,
                "value2": item.value2,
                "valueSource": item.value_source,
                "value2Source": item.value2_source
            })).collect::<Vec<_>>()
        })
    }
    fn default_parameters(&self) -> BTreeMap<String, String> {
        self.parameters
            .iter()
            .map(|item| (item.key.clone(), item.default_value.clone()))
            .collect()
    }
}

// The gate keeps returning static refusal codes. An owned, single-use message
// lives only in the calling window; never leak definitions into static memory.
const FORMULA: &str = "La définition de la requête est invalide.";
#[derive(Default)]
struct Diagnostic(Option<String>);
impl Diagnostic {
    fn reject<T>(&mut self, text: String) -> Local<T> {
        self.0 = Some(text);
        Err(FORMULA)
    }
    fn missing<T>(&mut self, key: &str) -> Local<T> {
        self.reject(format!(
            "Le champ calculé « {key} » n’est pas défini dans cette requête."
        ))
    }
    fn condition<T>(&mut self, index: usize, reason: &str) -> Local<T> {
        self.reject(format!("Condition {} : {reason}", index + 1))
    }
}
fn check_operand(
    vocabulary: Vocabulary,
    note: &mut Diagnostic,
    index: usize,
    source: &str,
    value: &str,
    parameters: &HashSet<String>,
    computed: &HashSet<String>,
) -> Local<()> {
    if value.trim().is_empty() {
        return note.condition(index, "une valeur est nécessaire.");
    }
    if source == "field" {
        if !vocabulary.field(value, false) {
            return note.condition(index, "le champ de comparaison est invalide.");
        }
        if let Some(key) = value.strip_prefix("calc:")
            && !computed.contains(key)
        {
            return note.missing(key);
        }
    }
    if source == "parameter" && !parameters.contains(value) {
        return note.condition(index, &format!("paramètre « {value} » non défini."));
    }
    Ok(())
}
// Resolve dependencies in their declared order, including every second
// operand. Cache completed depths, never a partially visited node.
fn check_computed_dependencies(fields: &[ComputedDef], note: &mut Diagnostic) -> Local<()> {
    const CYCLE: &str =
        "Les champs calculés contiennent un cycle ou plus de 8 niveaux de dépendances.";
    fn visit(
        i: usize,
        fields: &[ComputedDef],
        depths: &mut [Option<usize>],
        note: &mut Diagnostic,
    ) -> Local<usize> {
        if let Some(depth) = depths[i] {
            return if depth == 0 { Err(CYCLE) } else { Ok(depth) };
        }
        depths[i] = Some(0);
        let mut depth = 1;
        let field = &fields[i];
        for value in [&field.field, &field.other_field] {
            if let Some(key) = value.strip_prefix("calc:") {
                let Some(child) = fields.iter().position(|f| f.key == key) else {
                    return note.missing(key);
                };
                depth = depth.max(1 + visit(child, fields, depths, note)?);
            }
        }
        if depth > 8 {
            return Err(CYCLE);
        }
        depths[i] = Some(depth);
        Ok(depth)
    }
    let mut depths = vec![None; fields.len()];
    for i in 0..fields.len() {
        visit(i, fields, &mut depths, note)?;
    }
    Ok(())
}
fn validate_query(def: &QueryDef) -> Local<()> {
    validate_definition(def, &mut Diagnostic::default(), Vocabulary::Compatible)
}
fn validate_definition(def: &QueryDef, note: &mut Diagnostic, vocabulary: Vocabulary) -> Local<()> {
    if !guid_id(&def.id) {
        return Err("La requête doit avoir un identifiant GUID de 32 caractères, non vide.");
    }
    if !valid_text(&def.name, 120, false, false)
        || !valid_text(&def.description, 1200, true, true)
        || !valid_text(&def.category, 80, true, false)
    {
        return Err(
            "La requête doit avoir un nom de 120 caractères au maximum, une description de 1200 et une catégorie de 80.",
        );
    }
    if !vocabulary.base(&def.base_probe) {
        return Err(
            "La base de la requête doit être une cohorte native de lignes, jamais une autre requête.",
        );
    }
    if !matches!(def.match_mode.as_str(), "all" | "any")
        || !AGGREGATES.contains(&def.aggregate.as_str())
    {
        return Err("Le mode de combinaison ou l’agrégat de la requête n’est pas reconnu.");
    }
    if !def.percentile.is_finite() || !(0.0..=100.0).contains(&def.percentile) {
        return Err("Le percentile doit être compris entre 0 et 100.");
    }
    if !vocabulary.field(
        &def.aggregate_field,
        matches!(def.aggregate.as_str(), "count" | "percent"),
    ) || !vocabulary.field(&def.group_by, true)
        || !vocabulary.field(&def.group_by_secondary, true)
        || !vocabulary.field(&def.group_by_tertiary, true)
    {
        return Err(
            "Les champs de calcul et regroupement doivent désigner un rôle, une colonne exacte ou un champ calculé.",
        );
    }
    if (def.group_by.is_empty()
        && (!def.group_by_secondary.is_empty() || !def.group_by_tertiary.is_empty()))
        || (def.group_by_secondary.is_empty() && !def.group_by_tertiary.is_empty())
    {
        return Err(
            "Les regroupements doivent être renseignés dans l’ordre : premier, deuxième, troisième.",
        );
    }
    if [
        &def.group_date_bucket,
        &def.secondary_date_bucket,
        &def.tertiary_date_bucket,
    ]
    .iter()
    .any(|bucket| !DATE_BUCKETS.contains(&bucket.as_str()))
    {
        return Err("Une période de regroupement n’est pas reconnue.");
    }
    let group_fields = [
        &def.group_by,
        &def.group_by_secondary,
        &def.group_by_tertiary,
    ]
    .into_iter()
    .filter(|field| !field.is_empty())
    .collect::<Vec<_>>();
    if HashSet::<_>::from_iter(group_fields.iter()).len() != group_fields.len() {
        return Err("Un champ ne peut apparaître qu’une fois dans les niveaux de regroupement.");
    }
    if def.parameters.len() > 12 || def.computed_fields.len() > 12 {
        return Err("Une requête accepte au maximum 12 paramètres et 12 champs calculés.");
    }
    let mut parameter_keys = HashSet::new();
    for parameter in &def.parameters {
        if !identifier(&parameter.key)
            || !parameter_keys.insert(parameter.key.clone())
            || !valid_text(&parameter.label, 120, true, false)
            || !valid_text(&parameter.default_value, 500, true, true)
            || !matches!(parameter.typ.as_str(), "text" | "number" | "date")
        {
            return Err(
                "Paramètre invalide : identifiant unique, libellé et type texte/nombre/date requis.",
            );
        }
        if !parameter.default_value.is_empty()
            && parameter.typ == "number"
            && parse_number(&parameter.default_value).is_none()
        {
            return note.reject(format!(
                "La valeur par défaut du paramètre « {} » doit être un nombre fini.",
                parameter.key
            ));
        }
    }
    let mut computed_keys = HashSet::new();
    for field in &def.computed_fields {
        if !identifier(&field.key)
            || !computed_keys.insert(field.key.clone())
            || !valid_text(&field.label, 120, false, false)
            || !valid_text(&field.constant, 500, true, true)
            || !valid_text(&field.unit, 40, true, false)
            || !FUNCTIONS.contains(&field.function.as_str())
            || !vocabulary.field(&field.field, false)
            || !vocabulary.field(&field.other_field, true)
        {
            return Err(
                "Champ calculé invalide : nom unique, fonction autorisée et champs d’entrée requis.",
            );
        }
        if matches!(field.function.as_str(), "days-between" | "concat")
            && field.other_field.is_empty()
        {
            return note.reject(format!(
                "La fonction « {} » exige deux champs.",
                field.function
            ));
        }
        if matches!(
            field.function.as_str(),
            "add" | "subtract" | "multiply" | "divide"
        ) && field.other_field.is_empty()
            && parse_number(&field.constant).is_none()
        {
            return Err(
                "Un calcul numérique exige un second champ ou une constante numérique finie.",
            );
        }
    }
    for field in [
        &def.aggregate_field,
        &def.group_by,
        &def.group_by_secondary,
        &def.group_by_tertiary,
    ] {
        if let Some(key) = field.strip_prefix("calc:")
            && !computed_keys.contains(key)
        {
            return note.missing(key);
        }
    }
    check_computed_dependencies(&def.computed_fields, note)?;
    if def.conditions.len() > 20 {
        return Err("Une requête contient au maximum 20 conditions.");
    }
    for (index, condition) in def.conditions.iter().enumerate() {
        if !vocabulary.field(&condition.field, false)
            || !OPERATORS.contains(&condition.operator.as_str())
            || !valid_text(&condition.value, 500, true, true)
            || !valid_text(&condition.value2, 500, true, true)
            || !matches!(
                condition.value_source.as_str(),
                "literal" | "field" | "parameter"
            )
            || !matches!(
                condition.value2_source.as_str(),
                "literal" | "field" | "parameter"
            )
        {
            return note.condition(index, "champ, opérateur, source ou valeur invalide.");
        }
        if let Some(key) = condition.field.strip_prefix("calc:")
            && !computed_keys.contains(key)
        {
            return note.missing(key);
        }
        if matches!(condition.operator.as_str(), "empty" | "not-empty") {
            continue;
        }
        check_operand(
            vocabulary,
            note,
            index,
            &condition.value_source,
            &condition.value,
            &parameter_keys,
            &computed_keys,
        )?;
        let range = matches!(
            condition.operator.as_str(),
            "number-between" | "number-outside" | "date-between" | "date-outside"
        );
        if range {
            check_operand(
                vocabulary,
                note,
                index,
                &condition.value2_source,
                &condition.value2,
                &parameter_keys,
                &computed_keys,
            )?;
        }
        if condition.operator.starts_with("number-")
            && (condition.value_source == "literal" && parse_number(&condition.value).is_none()
                || range
                    && condition.value2_source == "literal"
                    && parse_number(&condition.value2).is_none())
        {
            return note.condition(
                index,
                "utilisez un nombre fini, avec virgule ou point décimal.",
            );
        }
        if matches!(
            condition.operator.as_str(),
            "last-days" | "next-days" | "age-at-least"
        ) && condition.value_source == "literal"
            && parse_number(&condition.value)
                .filter(|days| (0.0..=36500.0).contains(days))
                .is_none()
        {
            return note.condition(
                index,
                "le nombre de jours doit être compris entre 0 et 36 500.",
            );
        }
    }
    logic_with_detail(
        &def.condition_expression,
        def.conditions.len(),
        &def.match_mode,
        note,
    )?;
    Ok(())
}

#[derive(Clone, Debug)]
enum Node {
    Leaf(usize),
    Not(Box<Node>),
    All(Vec<Node>),
    Any(Vec<Node>),
}
impl Node {
    fn describe(&self) -> String {
        match self {
            Node::Leaf(index) => (index + 1).to_string(),
            Node::Not(child) => format!("NON ({})", child.describe()),
            Node::All(children) => {
                if children.is_empty() {
                    "Toutes les lignes".into()
                } else {
                    format!(
                        "({})",
                        children
                            .iter()
                            .map(Node::describe)
                            .collect::<Vec<_>>()
                            .join(" ET ")
                    )
                }
            }
            Node::Any(children) => {
                if children.is_empty() {
                    "Toutes les lignes".into()
                } else {
                    format!(
                        "({})",
                        children
                            .iter()
                            .map(Node::describe)
                            .collect::<Vec<_>>()
                            .join(" OU ")
                    )
                }
            }
        }
    }
    fn evaluate(&self, values: &[Option<bool>]) -> Option<bool> {
        match self {
            Node::Leaf(index) => values.get(*index).copied().unwrap_or(None),
            Node::Not(child) => child.evaluate(values).map(|value| !value),
            Node::All(children) => {
                if children.is_empty() {
                    return Some(true);
                }
                let mut unknown = false;
                for child in children {
                    match child.evaluate(values) {
                        Some(false) => return Some(false),
                        Some(true) => {}
                        None => unknown = true,
                    }
                }
                if unknown { None } else { Some(true) }
            }
            Node::Any(children) => {
                if children.is_empty() {
                    return Some(true);
                }
                let mut unknown = false;
                for child in children {
                    match child.evaluate(values) {
                        Some(true) => return Some(true),
                        Some(false) => {}
                        None => unknown = true,
                    }
                }
                if unknown { None } else { Some(false) }
            }
        }
    }
}
struct LogicParser<'a> {
    note: &'a mut Diagnostic,
    tokens: Vec<String>,
    position: usize,
    used: HashSet<usize>,
    nodes: usize,
    count: usize,
}
impl LogicParser<'_> {
    fn error<T>(&mut self, reason: &str) -> Local<T> {
        self.note.reject(format!(
            "{reason} dans l’expression logique (élément {}).",
            self.position + 1
        ))
    }
    fn count_node(&mut self) -> Local<()> {
        self.nodes += 1;
        if self.nodes > 128 {
            return Err("L’expression logique contient trop de branches.");
        }
        Ok(())
    }
    fn parse(mut self) -> Local<Node> {
        let node = self.or(0)?;
        if self.position != self.tokens.len() {
            return self.error("Élément inattendu");
        }
        let missing: Vec<usize> = (0..self.count)
            .filter(|index| !self.used.contains(index))
            .collect();
        if !missing.is_empty() {
            let numbers = missing
                .iter()
                .map(|n| (n + 1).to_string())
                .collect::<Vec<_>>()
                .join(", ");
            return self.note.reject(format!("L’expression n’utilise pas les conditions {numbers}. Ajoutez-les à l’expression ou retirez-les de la liste."));
        }
        Ok(node)
    }
    fn or(&mut self, depth: usize) -> Local<Node> {
        let mut nodes = vec![self.and(depth)?];
        while self.take("OU") {
            nodes.push(self.and(depth)?);
        }
        if nodes.len() == 1 {
            Ok(nodes.into_iter().next().unwrap())
        } else {
            self.make("any", nodes)
        }
    }
    fn and(&mut self, depth: usize) -> Local<Node> {
        let mut nodes = vec![self.unary(depth)?];
        while self.take("ET") {
            nodes.push(self.unary(depth)?);
        }
        if nodes.len() == 1 {
            Ok(nodes.into_iter().next().unwrap())
        } else {
            self.make("all", nodes)
        }
    }
    fn unary(&mut self, depth: usize) -> Local<Node> {
        if depth > 8 {
            return Err(
                "L’expression logique est limitée à huit niveaux de parenthèses ou de négations.",
            );
        }
        if self.take("NON") {
            let child = self.unary(depth + 1)?;
            self.count_node()?;
            return Ok(Node::Not(Box::new(child)));
        }
        if self.take("(") {
            let node = self.or(depth + 1)?;
            if !self.take(")") {
                return self.error("Parenthèse fermante attendue");
            }
            return Ok(node);
        }
        let number = self.tokens.get(self.position).and_then(|token| {
            self.position += 1;
            token.parse::<usize>().ok()
        });
        let Some(number) = number.filter(|n| (1..=self.count).contains(n)) else {
            return self.error("Numéro de condition absent ou hors limites");
        };
        self.count_node()?;
        self.used.insert(number - 1);
        Ok(Node::Leaf(number - 1))
    }
    fn take(&mut self, token: &str) -> bool {
        if self.position < self.tokens.len() && self.tokens[self.position] == token {
            self.position += 1;
            true
        } else {
            false
        }
    }
    fn make(&mut self, kind: &str, children: Vec<Node>) -> Local<Node> {
        self.count_node()?;
        Ok(if kind == "all" {
            Node::All(children)
        } else {
            Node::Any(children)
        })
    }
}
fn parse_logic(expression: &str, count: usize, fallback: &str) -> Local<Node> {
    logic_with_detail(expression, count, fallback, &mut Diagnostic::default())
}
fn logic_with_detail(
    expression: &str,
    count: usize,
    fallback: &str,
    note: &mut Diagnostic,
) -> Local<Node> {
    if count > 20 || !matches!(fallback, "all" | "any") {
        return Err("La combinaison des conditions est invalide.");
    }
    if utf16_len(expression) > 1024
        || expression
            .chars()
            .any(|c| c.is_control() && !c.is_whitespace())
    {
        return Err("L’expression logique doit contenir au maximum 1 024 caractères.");
    }
    if expression.trim().is_empty() {
        let children = (0..count).map(Node::Leaf).collect();
        return Ok(if fallback == "all" {
            Node::All(children)
        } else {
            Node::Any(children)
        });
    }
    let chars: Vec<char> = expression.chars().collect();
    let mut tokens = Vec::new();
    let mut index = 0;
    while index < chars.len() {
        let char = chars[index];
        if char.is_whitespace() {
            index += 1;
        } else if char == '(' || char == ')' {
            tokens.push(char.to_string());
            index += 1;
        } else if char.is_ascii_digit() {
            let start = index;
            while index < chars.len() && chars[index].is_ascii_digit() {
                index += 1;
            }
            tokens.push(chars[start..index].iter().collect());
        } else if char.is_ascii_alphabetic() {
            let start = index;
            while index < chars.len() && chars[index].is_ascii_alphabetic() {
                index += 1;
            }
            let word: String = chars[start..index].iter().collect();
            tokens.push(match word.to_ascii_uppercase().as_str() {
                "AND" => "ET".into(),
                "OR" => "OU".into(),
                "NOT" => "NON".into(),
                other => other.to_string(),
            });
        } else {
            return Err(
                "L’expression accepte les numéros de conditions, ET, OU, NON et les parenthèses uniquement.",
            );
        }
        if tokens.len() > 192 {
            return Err("L’expression logique contient trop d’éléments.");
        }
    }
    LogicParser {
        note,
        tokens,
        position: 0,
        used: HashSet::new(),
        nodes: 0,
        count,
    }
    .parse()
}

#[derive(Clone, Debug)]
enum Cell {
    Txt(String),
    Num(f64),
}
impl Cell {
    fn text(&self) -> String {
        match self {
            Cell::Txt(value) => value.clone(),
            Cell::Num(value) => super::correspondance::State::query_number(*value),
        }
    }
    fn number(&self) -> Option<f64> {
        match self {
            Cell::Num(value) => Some(*value),
            Cell::Txt(value) => parse_number(value),
        }
    }
    fn date(&self) -> Option<NaiveDateTime> {
        match self {
            Cell::Txt(value) => parse_date(value),
            Cell::Num(_) => None,
        }
    }
}
fn eval_computed(
    key: &str,
    row: &[String],
    headers: &[String],
    def: &QueryDef,
    at: NaiveDateTime,
    stack: &mut Vec<String>,
) -> Option<Cell> {
    if stack.contains(&key.to_string()) || stack.len() >= 8 {
        return None;
    }
    let field = def
        .computed_fields
        .iter()
        .find(|item| item.key == key)?
        .clone();
    stack.push(key.to_string());
    let result = compute_computed(&field, row, headers, def, at, stack);
    stack.pop();
    result
}
fn compute_computed(
    field: &ComputedDef,
    row: &[String],
    headers: &[String],
    def: &QueryDef,
    at: NaiveDateTime,
    stack: &mut Vec<String>,
) -> Option<Cell> {
    match field.function.as_str() {
        "add" | "subtract" | "multiply" | "divide" => {
            let left =
                def.source_number(&resolve_field(&field.field, row, headers, def, at, stack)?)?;
            let right = if !field.other_field.is_empty() {
                def.source_number(&resolve_field(
                    &field.other_field,
                    row,
                    headers,
                    def,
                    at,
                    stack,
                )?)?
            } else {
                parse_number(&field.constant)?
            };
            let n = match field.function.as_str() {
                "add" => left + right,
                "subtract" => left - right,
                "multiply" => left * right,
                _ => {
                    if right == 0.0 {
                        return None;
                    } else {
                        left / right
                    }
                }
            };
            n.is_finite().then_some(Cell::Num(n))
        }
        "days-between" => {
            let left = def
                .source_date(&resolve_field(&field.field, row, headers, def, at, stack)?.text())?;
            let right = def.source_date(
                &resolve_field(&field.other_field, row, headers, def, at, stack)?.text(),
            )?;
            Some(Cell::Num(
                (right - left).num_milliseconds() as f64 / 86_400_000.0,
            ))
        }
        "age-days" => {
            let date = def
                .source_date(&resolve_field(&field.field, row, headers, def, at, stack)?.text())?;
            Some(Cell::Num(
                (at - date).num_milliseconds() as f64 / 86_400_000.0,
            ))
        }
        "length" => Some(Cell::Num(
            resolve_field(&field.field, row, headers, def, at, stack)?
                .text()
                .chars()
                .count() as f64,
        )),
        "lower" => Some(Cell::Txt(
            resolve_field(&field.field, row, headers, def, at, stack)?
                .text()
                .to_lowercase(),
        )),
        "concat" => {
            let left = resolve_field(&field.field, row, headers, def, at, stack)?.text();
            let right = if field.other_field.is_empty() {
                String::new()
            } else {
                resolve_field(&field.other_field, row, headers, def, at, stack)?.text()
            };
            if utf16_len(&left) + utf16_len(&field.constant) + utf16_len(&right) > 100_000 {
                def.overflow.set(true);
                return None;
            }
            Some(Cell::Txt(format!("{left}{}{right}", field.constant)))
        }
        "coalesce" => {
            if let Some(cell) = resolve_field(&field.field, row, headers, def, at, stack)
                && !cell.text().trim().is_empty()
            {
                return Some(cell);
            }
            if def.mapping.is_some() {
                return Some(Cell::Txt(field.constant.clone()));
            }
            if !field.other_field.is_empty()
                && let Some(cell) = resolve_field(&field.other_field, row, headers, def, at, stack)
                && !cell.text().trim().is_empty()
            {
                return Some(cell);
            }
            if !field.constant.trim().is_empty() {
                Some(Cell::Txt(field.constant.clone()))
            } else {
                None
            }
        }
        _ => None,
    }
}
// Bind every field before scanning. Even a zero-row population cannot make
// a missing condition, aggregate or grouping column measurable.
impl QueryDef {
    fn has_inputs(&self, headers: &[String]) -> bool {
        fn present(
            def: &QueryDef,
            headers: &[String],
            field: &str,
            stack: &mut HashSet<String>,
        ) -> bool {
            if let Some(role) = field.strip_prefix("role:") {
                return def
                    .bindings
                    .as_ref()
                    .and_then(|b| b.get(role))
                    .is_some_and(|&i| i < headers.len());
            }
            if let Some(name) = field.strip_prefix("column:") {
                return headers.iter().filter(|s| s.as_str() == name).count() == 1;
            }
            let Some(name) = field.strip_prefix("calc:") else {
                return false;
            };
            let Some(calc) = def.computed_fields.iter().find(|f| f.key == name) else {
                return false;
            };
            if !stack.insert(name.to_owned()) {
                return false;
            }
            let ok = present(def, headers, &calc.field, stack)
                && (calc.other_field.is_empty() || present(def, headers, &calc.other_field, stack));
            stack.remove(name);
            ok
        }
        let bound = |field: &str| present(self, headers, field, &mut HashSet::new());
        self.conditions.iter().all(|c| {
            let first = !matches!(c.operator.as_str(), "empty" | "not-empty");
            let second = matches!(
                c.operator.as_str(),
                "number-between" | "number-outside" | "date-between" | "date-outside"
            );
            bound(&c.field)
                && (!first || c.value_source != "field" || bound(&c.value))
                && (!second || c.value2_source != "field" || bound(&c.value2))
        }) && (matches!(self.aggregate.as_str(), "count" | "percent")
            || bound(&self.aggregate_field))
            && [
                &self.group_by,
                &self.group_by_secondary,
                &self.group_by_tertiary,
            ]
            .iter()
            .all(|f| f.is_empty() || bound(f))
    }
}

fn resolve_field(
    field: &str,
    row: &[String],
    headers: &[String],
    def: &QueryDef,
    at: NaiveDateTime,
    stack: &mut Vec<String>,
) -> Option<Cell> {
    if let Some(role) = field.strip_prefix("role:") {
        let index = match &def.bindings {
            Some(keys) => *keys.get(role)?,
            None => role_index(role)?,
        };
        row.get(index).map(|value| {
            Cell::Txt(match &def.mapping {
                Some(m) => m.query_value(role, value).to_owned(),
                None => value.clone(),
            })
        })
    } else if let Some(column) = field.strip_prefix("column:") {
        if def.bindings.is_none()
            && let Ok(index) = column.parse::<usize>()
            && index < row.len()
        {
            return Some(Cell::Txt(row[index].clone()));
        }
        headers
            .iter()
            .position(|header| header == column)
            .and_then(|index| row.get(index))
            .map(|value| {
                Cell::Txt(if let Some(m) = &def.mapping {
                    m.query_value(column, value).to_owned()
                } else {
                    value.clone()
                })
            })
    } else if let Some(key) = field.strip_prefix("calc:") {
        eval_computed(key, row, headers, def, at, stack)
    } else {
        None
    }
}
fn resolve_operand(
    source: &str,
    value: &str,
    row: &[String],
    headers: &[String],
    def: &QueryDef,
    at: NaiveDateTime,
    parameters: &BTreeMap<String, String>,
) -> Option<Cell> {
    match source {
        "literal" => Some(Cell::Txt(value.trim().to_string())),
        "field" => resolve_field(value, row, headers, def, at, &mut Vec::new()),
        "parameter" => parameters
            .get(value)
            .filter(|item| !item.trim().is_empty())
            .map(|item| Cell::Txt(item.trim().to_owned())),
        _ => None,
    }
}
fn in_list(left: &str, right: &str) -> bool {
    right
        .split([';', ',', '\n', '|'])
        .filter(|item| !item.trim().is_empty())
        .any(|item| left.eq_ignore_ascii_case(item.trim()))
}
fn eval_condition(
    condition: &ConditionDef,
    row: &[String],
    headers: &[String],
    def: &QueryDef,
    at: NaiveDateTime,
    parameters: &BTreeMap<String, String>,
) -> Option<bool> {
    if def.mapping.is_some() {
        return def.test_condition(condition, row, headers, at, parameters);
    }
    let left = resolve_field(&condition.field, row, headers, def, at, &mut Vec::new())?;
    let left_text = left.text();
    if condition.operator == "empty" {
        return Some(left_text.trim().is_empty());
    }
    if condition.operator == "not-empty" {
        return Some(!left_text.trim().is_empty());
    }
    let right = resolve_operand(
        &condition.value_source,
        &condition.value,
        row,
        headers,
        def,
        at,
        parameters,
    )?;
    let right_text = right.text();
    match condition.operator.as_str() {
        "contains" => Some(
            left_text
                .to_lowercase()
                .contains(&right_text.to_lowercase()),
        ),
        "not-contains" => Some(
            !left_text
                .to_lowercase()
                .contains(&right_text.to_lowercase()),
        ),
        "equals" => Some(left_text.eq_ignore_ascii_case(&right_text)),
        "not-equals" => Some(!left_text.eq_ignore_ascii_case(&right_text)),
        "starts-with" => Some(
            left_text
                .to_lowercase()
                .starts_with(&right_text.to_lowercase()),
        ),
        "ends-with" => Some(
            left_text
                .to_lowercase()
                .ends_with(&right_text.to_lowercase()),
        ),
        "in" => Some(in_list(&left_text, &right_text)),
        "not-in" => Some(!in_list(&left_text, &right_text)),
        "number-eq" => Some(left.number()? == right.number()?),
        "number-gt" => Some(left.number()? > right.number()?),
        "number-gte" => Some(left.number()? >= right.number()?),
        "number-lt" => Some(left.number()? < right.number()?),
        "number-lte" => Some(left.number()? <= right.number()?),
        "number-between" => {
            let high = resolve_operand(
                &condition.value2_source,
                &condition.value2,
                row,
                headers,
                def,
                at,
                parameters,
            )?;
            Some(left.number()? >= right.number()? && left.number()? <= high.number()?)
        }
        "number-outside" => {
            let high = resolve_operand(
                &condition.value2_source,
                &condition.value2,
                row,
                headers,
                def,
                at,
                parameters,
            )?;
            Some(left.number()? < right.number()? || left.number()? > high.number()?)
        }
        "date-before" => Some(left.date()? < right.date()?),
        "date-after" => Some(left.date()? > right.date()?),
        "date-between" => {
            let high = resolve_operand(
                &condition.value2_source,
                &condition.value2,
                row,
                headers,
                def,
                at,
                parameters,
            )?;
            Some(left.date()? >= right.date()? && left.date()? <= high.date()?)
        }
        "date-outside" => {
            let high = resolve_operand(
                &condition.value2_source,
                &condition.value2,
                row,
                headers,
                def,
                at,
                parameters,
            )?;
            Some(left.date()? < right.date()? || left.date()? > high.date()?)
        }
        "last-days" => {
            let days = right.number()?;
            if !(0.0..=36500.0).contains(&days) {
                return None;
            }
            let date = left.date()?;
            Some(date >= at - Duration::seconds((days * 86400.0) as i64) && date <= at)
        }
        "next-days" => {
            let days = right.number()?;
            if !(0.0..=36500.0).contains(&days) {
                return None;
            }
            let date = left.date()?;
            Some(date >= at && date <= at + Duration::seconds((days * 86400.0) as i64))
        }
        "age-at-least" => {
            let days = right.number()?;
            Some((at - left.date()?).num_seconds() as f64 >= days * 86400.0)
        }
        _ => None,
    }
}

fn base_rows(probe: &str, rows: &[Vec<String>], at: NaiveDateTime) -> Local<Vec<usize>> {
    let mut duplicates: BTreeMap<&str, usize> = BTreeMap::new();
    for row in rows {
        *duplicates.entry(col(row, 0)).or_default() += 1;
    }
    let overdue = |row: &[String]| {
        is_active(row) && col(row, 2) != "En attente" && due_dt(row).is_some_and(|date| date < at)
    };
    let stale = |row: &[String]| {
        is_active(row) && modified_dt(row).is_some_and(|date| (at - date).num_days() >= 7)
    };
    let old = |row: &[String]| {
        is_active(row) && created_dt(row).is_some_and(|date| (at - date).num_days() >= 30)
    };
    Ok(match probe {
        "total" | "active" | "new" | "processing" | "pending" | "resolved" | "closed"
        | "unknown-status" | "high" | "overdue-pending" | "unassigned" | "without-technician"
        | "old" | "overdue" | "stale" | "active-incidents" | "active-requests" => {
            let mut found = Vec::new();
            for (i, row) in rows.iter().enumerate() {
                if super::tableaux::row_metric(row, at, probe)? {
                    found.push(i);
                }
            }
            found
        }
        "major" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| is_active(row) && col(row, 5) == "Majeure")
            .map(|(index, _)| index)
            .collect(),
        "multi-technician" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                is_active(row)
                    && (col(row, 7)
                        .lines()
                        .filter(|item| !item.trim().is_empty())
                        .count()
                        > 1
                        || col(row, 7)
                            .split(';')
                            .filter(|item| !item.trim().is_empty())
                            .count()
                            > 1)
            })
            .map(|(index, _)| index)
            .collect(),
        "soon" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                is_active(row)
                    && due_dt(row).is_some_and(|date| date >= at && date <= at + Duration::days(7))
            })
            .map(|(index, _)| index)
            .collect(),
        "active-no-due" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| is_active(row) && col(row, 21).trim().is_empty())
            .map(|(index, _)| index)
            .collect(),
        "due-today" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                is_active(row) && due_dt(row).is_some_and(|date| date.date() == at.date())
            })
            .map(|(index, _)| index)
            .collect(),
        "due-tomorrow" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                is_active(row)
                    && due_dt(row)
                        .is_some_and(|date| date.date() == (at + Duration::days(1)).date())
            })
            .map(|(index, _)| index)
            .collect(),
        "due-week" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                is_active(row)
                    && due_dt(row).is_some_and(|date| {
                        date.date() > at.date() && date.date() <= (at + Duration::days(7)).date()
                    })
            })
            .map(|(index, _)| index)
            .collect(),
        "new-unassigned" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                col(row, 2) == "Nouveau" && col(row, 7).trim().is_empty() && col(row, 14).is_empty()
            })
            .map(|(index, _)| index)
            .collect(),
        "high-overdue" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| is_high(row) && overdue(row))
            .map(|(index, _)| index)
            .collect(),
        "high-stale" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| is_high(row) && stale(row))
            .map(|(index, _)| index)
            .collect(),
        "pending-old" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                col(row, 2) == "En attente"
                    && created_dt(row).is_some_and(|date| (at - date).num_days() >= 30)
            })
            .map(|(index, _)| index)
            .collect(),
        "pending-stale" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                col(row, 2) == "En attente"
                    && modified_dt(row).is_some_and(|date| (at - date).num_days() >= 7)
            })
            .map(|(index, _)| index)
            .collect(),
        "new-stale" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                col(row, 2) == "Nouveau"
                    && modified_dt(row).is_some_and(|date| (at - date).num_days() >= 7)
            })
            .map(|(index, _)| index)
            .collect(),
        "high-without-technician" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| is_high(row) && col(row, 7).trim().is_empty())
            .map(|(index, _)| index)
            .collect(),
        "overdue-without-technician" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| overdue(row) && col(row, 7).trim().is_empty())
            .map(|(index, _)| index)
            .collect(),
        "old-without-technician" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| old(row) && col(row, 7).trim().is_empty())
            .map(|(index, _)| index)
            .collect(),
        "high-incidents" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| is_high(row) && col(row, 13) == "Incident")
            .map(|(index, _)| index)
            .collect(),
        "duplicate" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| duplicates.get(col(row, 0)).copied().unwrap_or(0) > 1)
            .map(|(index, _)| index)
            .collect(),
        "missing-id" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                col(row, 0).trim().is_empty()
                    || !col(row, 0).trim().chars().all(|char| char.is_ascii_digit())
            })
            .map(|(index, _)| index)
            .collect(),
        "invalid-dates" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                [3, 4, 21].iter().any(|index| {
                    !col(row, *index).trim().is_empty() && parse_date(col(row, *index)).is_none()
                })
            })
            .map(|(index, _)| index)
            .collect(),
        "future-dates" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                [3, 4, 21]
                    .iter()
                    .any(|index| parse_date(col(row, *index)).is_some_and(|date| date > at))
            })
            .map(|(index, _)| index)
            .collect(),
        "inconsistent-dates" => rows
            .iter()
            .enumerate()
            .filter(|(_, row)| {
                (modified_dt(row)
                    .zip(created_dt(row))
                    .is_some_and(|(modified, created)| modified < created))
                    || due_dt(row)
                        .zip(created_dt(row))
                        .is_some_and(|(due, created)| due < created)
            })
            .map(|(index, _)| index)
            .collect(),
        _ => return Err("Base de requête non prise en charge."),
    })
}

#[derive(Clone, Debug)]
struct AggOutcome {
    value: Option<f64>,
    unit: String,
    sample: usize,
    available: bool,
    message: String,
    contributions: Vec<usize>,
    denominator: usize,
}
fn percentile_value(values: &[f64], percentile: f64) -> Option<f64> {
    if values.is_empty() {
        return None;
    }
    let mut sorted = values.to_vec();
    sorted.sort_by(|a, b| a.partial_cmp(b).unwrap_or(std::cmp::Ordering::Equal));
    let position = (sorted.len() - 1) as f64 * percentile / 100.0;
    let low = position.floor() as usize;
    let high = position.ceil() as usize;
    if low == high {
        Some(sorted[low])
    } else {
        let fraction = position - low as f64;
        Some(sorted[low] * (1.0 - fraction) + sorted[high] * fraction)
    }
}
fn compute_agg(
    def: &QueryDef,
    indices: &[usize],
    rows: &[Vec<String>],
    headers: &[String],
    at: NaiveDateTime,
    base_len: usize,
) -> AggOutcome {
    if def.mapping.is_some() {
        return native::aggregate(def, indices, rows, headers, at, base_len);
    }
    match def.aggregate.as_str() {
        "count" => AggOutcome {
            value: Some(indices.len() as f64),
            unit: "tickets".into(),
            sample: indices.len(),
            available: true,
            message: String::new(),
            contributions: indices.to_vec(),
            denominator: indices.len(),
        },
        "percent" => {
            if base_len == 0 {
                AggOutcome {
                    value: None,
                    unit: "%".into(),
                    sample: indices.len(),
                    available: false,
                    message: "Base de départ vide.".into(),
                    contributions: Vec::new(),
                    denominator: 0,
                }
            } else {
                AggOutcome {
                    value: Some(100.0 * indices.len() as f64 / base_len as f64),
                    unit: "%".into(),
                    sample: indices.len(),
                    available: true,
                    message: String::new(),
                    contributions: indices.to_vec(),
                    denominator: base_len,
                }
            }
        }
        _ => {
            let mut values = Vec::new();
            let mut contributions = Vec::new();
            for &index in indices {
                if let Some(cell) = resolve_field(
                    &def.aggregate_field,
                    &rows[index],
                    headers,
                    def,
                    at,
                    &mut Vec::new(),
                ) && let Some(number) = cell.number()
                {
                    values.push(number);
                    contributions.push(index);
                }
            }
            if values.is_empty() {
                return AggOutcome {
                    value: None,
                    unit: String::new(),
                    sample: 0,
                    available: false,
                    message: "Aucune valeur numérique exploitable pour l’agrégat.".into(),
                    contributions: Vec::new(),
                    denominator: indices.len(),
                };
            }
            let unit = def
                .aggregate_field
                .strip_prefix("calc:")
                .and_then(|key| def.computed_fields.iter().find(|field| field.key == key))
                .map(|field| field.unit.clone())
                .unwrap_or_default();
            let value = match def.aggregate.as_str() {
                "distinct" => Some(
                    BTreeSet::from_iter(values.iter().map(|value| value.to_bits())).len() as f64,
                ),
                "sum" => Some(values.iter().sum()),
                "average" => Some(values.iter().sum::<f64>() / values.len() as f64),
                "min" => values.iter().copied().fold(f64::INFINITY, f64::min).into(),
                "max" => values
                    .iter()
                    .copied()
                    .fold(f64::NEG_INFINITY, f64::max)
                    .into(),
                "median" => percentile_value(&values, 50.0),
                "percentile" => percentile_value(&values, def.percentile),
                _ => None,
            };
            AggOutcome {
                value,
                unit,
                sample: values.len(),
                available: value.is_some(),
                message: if value.is_some() {
                    String::new()
                } else {
                    "Agrégat non pris en charge.".into()
                },
                contributions,
                denominator: indices.len(),
            }
        }
    }
}
#[derive(Clone, Debug)]
struct Group {
    label: String,
    path: Vec<String>,
    count: usize,
    value: Option<f64>,
    unit: String,
    sample: usize,
    denominator: usize,
    missing_sample: usize,
    rows: Vec<usize>,
    contribution_rows: Vec<usize>,
}
fn make_group(
    path: Vec<String>,
    indices: Vec<usize>,
    def: &QueryDef,
    rows: &[Vec<String>],
    headers: &[String],
    at: NaiveDateTime,
    base_len: usize,
) -> Group {
    let outcome = compute_agg(def, &indices, rows, headers, at, base_len);
    Group {
        label: path.last().cloned().unwrap_or_default(),
        path,
        count: indices.len(),
        value: outcome.value,
        unit: outcome.unit,
        sample: outcome.sample,
        denominator: outcome.denominator,
        missing_sample: if matches!(def.aggregate.as_str(), "count" | "percent") {
            0
        } else {
            indices.len().saturating_sub(outcome.sample)
        },
        rows: indices.clone(),
        contribution_rows: outcome.contributions,
    }
}
fn group_key(
    field: &str,
    bucket: &str,
    row: &[String],
    headers: &[String],
    def: &QueryDef,
    at: NaiveDateTime,
) -> String {
    let Some(cell) = resolve_field(field, row, headers, def, at, &mut Vec::new()) else {
        return "Non renseigné".into();
    };
    let text = cell.text();
    if bucket != "none" {
        if let Some(date) = cell.date() {
            return match bucket {
                "day" => date.format("%Y-%m-%d").to_string(),
                "week" => format!("{}-W{:02}", date.iso_week().year(), date.iso_week().week()),
                "month" => date.format("%Y-%m").to_string(),
                "quarter" => format!("{}-T{}", date.year(), (date.month() - 1) / 3 + 1),
                "year" => format!("{}", date.year()),
                _ => text,
            };
        }
        if text.trim().is_empty() {
            return "Non renseigné".into();
        }
        return text;
    }
    if text.trim().is_empty() {
        "Non renseigné".into()
    } else {
        text
    }
}
#[derive(Clone, Debug)]
struct ResultData {
    invalid: usize,
    excluded: usize,
    contributions: usize,
    available: bool,
    message: String,
    metric_value: Option<f64>,
    metric_unit: String,
    metric_sample: usize,
    unknown_rows: usize,
    rows: Vec<usize>,
    groups: Vec<Group>,
    hierarchy: Vec<Group>,
    base_len: usize,
}
// DashboardService + AppendDashboardQueries evaluate against the unfiltered
// native population, without copying ticket cells into another table.
// The metric contains only contributing rows. Query drilldown still returns
// all selected rows, including those with unreadable numeric values.
pub(in crate::ui::original) struct AlertMetric {
    pub value: Option<f64>,
    pub unit: String,
    pub sample: usize,
    pub rows: Vec<usize>,
}
pub(in crate::ui::original) fn alert_metric(
    source: &super::tableaux::Source<'_>,
    query: &Value,
    population: &[usize],
    grain: &'static str,
    offset: chrono::FixedOffset,
) -> Option<AlertMetric> {
    let table = source.table;
    let mapping = source.mapping?;
    let mut def = parse_query(query).ok()?;
    validate_definition(&def, &mut Diagnostic::default(), Vocabulary::Published).ok()?;
    if population.iter().any(|&i| i >= table.rows().len()) {
        return None;
    }
    def.offset = offset;
    def.mapping = Some(mapping.clone());
    def.bindings = Some(mapping.indices(&table.headers));
    def.literals = Some(mapping.quality_dates());
    def.grain = grain;
    def.cohort = Some(population.to_vec());
    let parameters = def.default_parameters();
    def.check_inputs(&table.headers, &parameters).ok()?;
    let (result, rows) = evaluate_with_contributors(
        &def,
        &parameters,
        table.rows(),
        &table.headers,
        source.opened,
    )
    .ok()?;
    result.available.then_some(AlertMetric {
        value: result.metric_value,
        unit: result.metric_unit,
        sample: result.metric_sample,
        rows,
    })
}
fn evaluate_query(
    def: &QueryDef,
    parameters: &BTreeMap<String, String>,
    rows: &[Vec<String>],
    headers: &[String],
    at: NaiveDateTime,
) -> Local<ResultData> {
    evaluate_with_contributors(def, parameters, rows, headers, at).map(|(data, _)| data)
}
fn evaluate_with_contributors(
    def: &QueryDef,
    parameters: &BTreeMap<String, String>,
    rows: &[Vec<String>],
    headers: &[String],
    at: NaiveDateTime,
) -> Local<(ResultData, Vec<usize>)> {
    let base = match &def.cohort {
        Some(v) => v.clone(),
        None => base_rows(&def.base_probe, rows, at)?,
    };
    let logic = parse_logic(
        &def.condition_expression,
        def.conditions.len(),
        &def.match_mode,
    )?;
    let mut retained = Vec::new();
    let mut unknown = BTreeSet::new();
    let (mut invalid, mut excluded) = (0, 0);
    for &index in &base {
        let values = def
            .conditions
            .iter()
            .map(|condition| eval_condition(condition, &rows[index], headers, def, at, parameters))
            .collect::<Vec<_>>();
        let decision = logic.evaluate(&values);
        if values.iter().any(Option::is_none) {
            invalid += 1;
            excluded += usize::from(decision != Some(true));
        }
        match decision {
            Some(true) => retained.push(index),
            Some(false) => {}
            None => {
                unknown.insert(index);
            }
        }
    }
    let outcome = compute_agg(def, &retained, rows, headers, at, base.len());
    let levels: Vec<(&str, &str)> = [
        (&def.group_by, &def.group_date_bucket),
        (&def.group_by_secondary, &def.secondary_date_bucket),
        (&def.group_by_tertiary, &def.tertiary_date_bucket),
    ]
    .into_iter()
    .map(|(f, b)| (f.as_str(), b.as_str()))
    .filter(|(field, _)| !field.is_empty())
    .collect();
    let (groups, hierarchy) = if levels.is_empty() {
        (Vec::new(), Vec::new())
    } else if def.bindings.is_some() {
        groups::grouped(def, rows, headers, at, &base, &retained, &unknown)?
    } else {
        let mut leaf: BTreeMap<Vec<String>, Vec<usize>> = BTreeMap::new();
        let mut hier: BTreeMap<Vec<String>, Vec<usize>> = BTreeMap::new();
        for &index in &retained {
            let keys = levels
                .iter()
                .map(|(field, bucket)| group_key(field, bucket, &rows[index], headers, def, at))
                .collect::<Vec<_>>();
            leaf.entry(keys.clone()).or_default().push(index);
            for size in 1..=keys.len() {
                hier.entry(keys[..size].to_vec()).or_default().push(index);
            }
        }
        let groups = leaf
            .into_iter()
            .map(|(path, indices)| make_group(path, indices, def, rows, headers, at, base.len()))
            .collect::<Vec<_>>();
        let mut entries: Vec<(Vec<String>, Vec<usize>)> = hier.into_iter().collect();
        entries.sort_by(|a, b| a.0.len().cmp(&b.0.len()).then_with(|| a.0.cmp(&b.0)));
        let hierarchy = entries
            .into_iter()
            .map(|(path, indices)| make_group(path, indices, def, rows, headers, at, base.len()))
            .collect::<Vec<_>>();
        (groups, hierarchy)
    };
    if def.overflow.get() {
        return Err(native::TOO_LONG);
    }
    Ok((
        ResultData {
            invalid,
            excluded,
            contributions: outcome.contributions.len(),
            available: outcome.available,
            message: outcome.message,
            metric_value: outcome.value,
            metric_unit: outcome.unit,
            metric_sample: outcome.sample,
            unknown_rows: unknown.len(),
            rows: retained,
            groups,
            hierarchy,
            base_len: base.len(),
        },
        outcome.contributions,
    ))
}

#[derive(Clone, Debug)]
struct Run {
    offset: chrono::FixedOffset,
    calculated: NaiveDateTime,
    id: String,
    revision: u64,
    definition: Value,
    parameters: BTreeMap<String, String>,
    result: ResultData,
    original: Option<Value>,
    baseline: Option<ResultData>,
    added: Vec<usize>,
    removed: Vec<usize>,
}
fn seed_value(id: &str, name: &str, category: &str, base: &str, group: &str) -> Value {
    json!({
        "id": id,
        "name": name,
        "description": "",
        "category": category,
        "baseProbe": base,
        "match": "all",
        "aggregate": "count",
        "aggregateField": "",
        "groupBy": group,
        "favorite": false,
        "conditionExpression": "",
        "parameters": [],
        "computedFields": [],
        "groupBySecondary": "",
        "groupByTertiary": "",
        "groupDateBucket": "none",
        "secondaryDateBucket": "none",
        "tertiaryDateBucket": "none",
        "percentile": 90,
        "conditions": []
    })
}
pub(in crate::ui::original) struct State {
    diagnostic: Diagnostic,
    scope: Option<(glpi_pilot::permissions::Role, i64)>,
    preview: Option<packs::Preview>,
    queries: Vec<Value>,
    run: Option<Run>,
}
impl Default for State {
    fn default() -> Self {
        Self {
            diagnostic: Diagnostic::default(),
            scope: None,
            preview: None,
            queries: vec![
                seed_value(
                    "11111111111111111111111111111111",
                    "Tous les tickets",
                    "Général",
                    "total",
                    "",
                ),
                seed_value(
                    "22222222222222222222222222222222",
                    "Tickets actifs",
                    "Général",
                    "active",
                    "role:status",
                ),
                seed_value(
                    "33333333333333333333333333333333",
                    "Priorités hautes actives",
                    "Général",
                    "high",
                    "role:priority",
                ),
                seed_value(
                    "44444444444444444444444444444444",
                    "Tickets en attente",
                    "Général",
                    "pending",
                    "role:assignee",
                ),
            ],
            run: None,
        }
    }
}
fn require_run<'a>(state: &'a State, a: &Value, rev: u64) -> Local<&'a Run> {
    let run = state.run.as_ref().ok_or(STALE_RUN)?;
    let id = text_arg(a, "runId", 96)?.ok_or(STALE_RUN)?;
    if a["revision"] != rev || run.id != id || run.revision != rev {
        return Err(STALE_RUN);
    }
    Ok(run)
}
fn count_groups(query: &Value) -> usize {
    ["groupBy", "groupBySecondary", "groupByTertiary"]
        .iter()
        .filter(|key| {
            query
                .get(**key)
                .and_then(Value::as_str)
                .is_some_and(|value| !value.is_empty())
        })
        .count()
}
fn metric_json(def: &QueryDef, result: &ResultData) -> Value {
    json!({
        "value": result.metric_value,
        "unit": result.metric_unit,
        "sample": result.metric_sample,
        "explanation": format!("Agrégat « {} » sur la base « {} ». ", def.aggregate, def.base_probe)
    })
}

impl State {
    pub(in crate::ui::original) fn bind_profile(
        &mut self,
        role: glpi_pilot::permissions::Role,
        epoch: i64,
    ) {
        if self.scope.is_some_and(|prior| prior != (role, epoch)) {
            // Even two identical libraries cannot share a comparison or
            // an import token across a change of authorization.
            *self = Self::original();
        }
        self.scope = Some((role, epoch));
        self.diagnostic.0 = None;
    }
    pub(in crate::ui::original) fn message(&mut self, error: &str) -> Option<String> {
        self.diagnostic.0.take().filter(|_| error == FORMULA)
    }
    pub(in crate::ui::original) fn projection(
        &self,
        table: &super::List,
        a: &Value,
        rev: u64,
    ) -> Local<(String, super::List)> {
        if a["revision"] != rev {
            return Err("Le relevé a changé. Rechargez la vue avant de poursuivre.");
        }
        let run = require_run(self, a, rev)?;
        if !run.result.available {
            return Err(
                "Une requête indisponible ne peut pas être exportée comme un résultat vide.",
            );
        }
        let name = run.definition["name"].as_str().ok_or(BAD)?.to_owned();
        if !flag(a, "hierarchy")? {
            let rows = run
                .result
                .rows
                .iter()
                .map(|&i| table.rows().get(i).cloned().ok_or(STALE_RUN))
                .collect::<Local<Vec<_>>>()?;
            return Ok((
                name,
                super::List::from_snapshot(table.headers.clone(), rows)?,
            ));
        }
        let headers = [
            "Niveau",
            "Groupe",
            "Lignes uniques",
            "Valeur",
            "Unité",
            "Échantillon",
            "Dénominateur",
            "Contributeurs",
        ]
        .map(String::from)
        .to_vec();
        let rows = run
            .result
            .hierarchy
            .iter()
            .map(|g| {
                vec![
                    g.path.len().to_string(),
                    g.path.join(" › "),
                    g.count.to_string(),
                    g.value.map(|v| v.to_string()).unwrap_or_default(),
                    g.unit.to_string(),
                    g.sample.to_string(),
                    g.denominator.to_string(),
                    g.contribution_rows.len().to_string(),
                ]
            })
            .collect();
        Ok((name, super::List::from_snapshot(headers, rows)?))
    }
}
impl Demo {
    pub(in crate::ui::original) fn requetes(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        View {
            requetes: &mut self.requetes,
            table: Some(&self.table),
            opened: self.opened,
            mapping: None,
            stamp: None,
            session: &Value::Null,
        }
        .dispatch(op, a, rev)
    }
    pub(in crate::ui::original) fn query_pack(&self, a: &Value) -> Local<(Vec<u8>, usize)> {
        let cat = a
            .get("category")
            .map_or(Some(""), Value::as_str)
            .filter(|s| s.encode_utf16().count() <= 80)
            .ok_or(BAD)?;
        let library = self
            .requetes
            .queries
            .iter()
            .filter(|q| cat.is_empty() || q["category"] == cat)
            .map(|q| super::config::convert(q, true))
            .collect::<Vec<_>>();
        if library.is_empty() {
            return Err("Aucune requête à exporter.");
        }
        let bytes=serde_json::to_vec_pretty(&json!({"Name":if cat.is_empty(){"Bibliothèque GLPI Pilot"}else{cat},"Version":1,"ExportedAt":super::team::stamp(),"Description":"","Queries":library})).map_err(|_|BAD)?;
        if bytes.len() > 2097152 {
            return Err("Le pack de requêtes dépasse 2 Mio.");
        }
        Ok((bytes, library.len()))
    }
    pub(super) fn query_export(&self, a: &Value, rev: u64) -> Local<super::List> {
        Ok(self.requetes.projection(&self.table, a, rev)?.1)
    }
    pub(in crate::ui::original) fn query_templates(&self, name: &str) -> Local<Vec<u8>> {
        let queries = State::default()
            .queries
            .into_iter()
            .filter(|q| q["category"] == name)
            .map(|q| super::config::convert(&q, true))
            .collect::<Vec<_>>();
        if queries.is_empty() {
            return Err("Pack métier inconnu.");
        }
        serde_json::to_vec(&json!({"Name":name,"Version":1,"Description":"Modèles de la simulation.","Queries":queries})).map_err(|_|BAD)
    }
}

impl super::tableaux::Source<'_> {
    pub(in crate::ui::original) fn query_widget(
        &self,
        id: &str,
        indices: &[usize],
        grouped: bool,
        top: usize,
    ) -> Local<(Value, Vec<usize>)> {
        let q = self
            .queries
            .iter()
            .find(|q| q["id"] == id)
            .ok_or("Requête absente.")?;
        let mut def = parse_query(q)?;
        validate_definition(
            &def,
            &mut Diagnostic::default(),
            Vocabulary::for_source(self.mapping.is_some()),
        )?;
        if let Some(mapping) = self.mapping {
            if !self.supports(&def.base_probe) {
                return Err(super::tableaux::UNSUP);
            }
            let mut cohort = vec![];
            for (relative, &i) in indices.iter().enumerate() {
                if self.local_metric(i, &def.base_probe)? {
                    cohort.push(relative);
                }
            }
            def.grain = self.grain();
            def.mapping = Some(mapping.clone());
            def.literals = Some(mapping.quality_dates());
            def.bindings = Some(mapping.indices(&self.table.headers));
            if !def.has_inputs(&self.table.headers)
                || def
                    .check_inputs(&self.table.headers, &def.default_parameters())
                    .is_err()
            {
                return Err(super::tableaux::UNSUP);
            }
            def.cohort = Some(cohort);
        }
        let rows = indices
            .iter()
            .map(|&i| self.table.rows().get(i).cloned().ok_or(BAD))
            .collect::<Local<Vec<_>>>()?;
        let data = evaluate_query(
            &def,
            &def.default_parameters(),
            &rows,
            &self.table.headers,
            self.opened,
        )?;
        let result = if grouped {
            if def.group_by.is_empty() {
                return Err(BAD);
            }
            let buckets=data.groups.iter().take(top).map(|g|json!({"label":g.label,"count":g.count,"value":g.value,"unit":g.unit,"sample":g.sample,"missingSample":g.missing_sample,"isAggregate":false})).collect::<Vec<_>>();
            json!({"key":format!("query-group:{id}"),"available":data.available,"title":def.name,"buckets":buckets,"totalBuckets":data.groups.len(),"truncated":data.groups.len()>top,"denominator":data.base_len,"note":data.message,"unique":data.rows.len(),"assignments":data.rows.len(),"grain":"tickets","shared":0})
        } else {
            let mut metric = metric_json(&def, &data);
            metric["key"] = json!(format!("query:{id}"));
            metric["label"] = json!(def.name);
            metric["count"] = json!(data.rows.len());
            metric["missingSample"] = json!(data.unknown_rows);
            metric
        };
        Ok((result, data.rows.into_iter().map(|i| indices[i]).collect()))
    }
}
impl Demo {
    pub(super) fn query_library(&self) -> &[Value] {
        &self.requetes.queries
    }
    pub(super) fn assign_queries(&mut self, values: Vec<Value>) {
        self.requetes.queries = values;
        self.requetes.run = None;
    }
    pub(super) fn merge_pack(&self, pack: &Value) -> Local<(Vec<Value>, Value)> {
        packs::merge_pack(&self.requetes.queries, pack)
    }
}
struct View<'a> {
    requetes: &'a mut State,
    table: Option<&'a super::List>,
    opened: NaiveDateTime,
    stamp: Option<chrono::DateTime<chrono::FixedOffset>>,
    mapping: Option<&'a super::correspondance::State>,
    session: &'a Value,
}
impl View<'_> {
    fn dispatch(&mut self, op: &str, a: &Value, rev: u64) -> Local<Value> {
        self.requetes.diagnostic.0 = None;
        if self.mapping.is_some()
            && matches!(
                op,
                "queries.preview" | "queries.results" | "queries.explain" | "queries.rows"
            )
            && a["revision"] != rev
        {
            return Err("Le relevé a changé. Rechargez la vue avant de poursuivre.");
        }
        if !OPS.contains(&op) {
            return Err("Opération de requêtes inconnue.");
        }
        match op {
            "queries.list" => Ok(self.requetes_list()),
            "queries.get" => self.requetes_get(a),
            "queries.fields" => self.requetes_fields(a, rev),
            "queries.save" => self.requetes_save(a, rev),
            "queries.delete" => self.requetes_delete(a),
            "queries.preview" => self.requetes_preview(a, rev),
            "queries.results" => self.requetes_results(a, rev),
            "queries.rows" => self.requetes_rows(a, rev),
            "queries.explain" => self.requetes_explain(a, rev),
            _ => Err("Opération de requêtes inconnue."),
        }
    }
    fn requetes_list(&self) -> Value {
        let mut categories = BTreeMap::<String, usize>::new();
        for row in State::default().queries {
            *categories
                .entry(row["category"].as_str().unwrap_or_default().to_owned())
                .or_default() += 1;
        }
        let packs=categories.into_iter().map(|(name,count)|json!({"name":name,"count":count,"description":"Modèles de la simulation."})).collect::<Vec<_>>();
        let queries = self
            .requetes
            .queries
            .iter()
            .map(|query| {
                json!({
                    "id": query.get("id").cloned().unwrap_or(Value::Null),
                    "name": query.get("name").cloned().unwrap_or(Value::Null),
                    "category": query.get("category").cloned().unwrap_or(Value::Null),
                    "favorite": query.get("favorite").cloned().unwrap_or(Value::Bool(false)),
                    "description": query.get("description").cloned().unwrap_or(Value::Null),
                    "baseProbe": query.get("baseProbe").cloned().unwrap_or(Value::Null),
                    "aggregate": query.get("aggregate").cloned().unwrap_or(Value::Null),
                    "groups": count_groups(query)
                })
            })
            .collect::<Vec<_>>();
        if self.mapping.is_some() {
            let mut answer = catalog().clone();
            answer["queries"] = Value::Array(queries);
            answer["maximum"] = json!(MAX_QUERIES);
            return answer;
        }
        json!({
            "queries": queries,
            "bases": BASES.iter().map(|(key, label)| json!({"key": *key, "label": *label})).collect::<Vec<_>>(),
            "aggregates": AGGREGATES,
            "operators": OPERATORS,
            "functions": FUNCTIONS,
            "dateBuckets": DATE_BUCKETS,
            "packs": packs,
            "maximum": MAX_QUERIES
        })
    }
    fn requetes_get(&self, a: &Value) -> Local<Value> {
        let id = text_arg(a, "id", 96)?.unwrap_or("");
        self.requetes
            .queries
            .iter()
            .find(|query| query.get("id").and_then(Value::as_str) == Some(id))
            .cloned()
            .ok_or("Requête introuvable.")
    }
    fn requetes_fields(&self, a: &Value, rev: u64) -> Local<Value> {
        let table = self.table.ok_or(EMPTY)?;
        fields(&table.headers, a, rev)
    }
    fn requetes_preview(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        if a["revision"] != rev {
            return Err("Le relevé a changé. Rechargez la vue avant de poursuivre.");
        }
        self.table.ok_or(EMPTY)?;
        let mut def = input_definition(a.get("query").ok_or("Argument requis : query")?)?;
        validate_definition(
            &def,
            &mut self.requetes.diagnostic,
            Vocabulary::for_source(self.mapping.is_some()),
        )?;
        let mut parameters = def.default_parameters();
        if let Some(raw) = a.get("parameters") {
            let Some(map) = raw.as_object() else {
                return Err("Valeurs de paramètres invalides.");
            };
            if map.len() > 12 {
                return Err("Valeurs de paramètres invalides.");
            }
            for (key, value) in map {
                let Some(text) = value.as_str() else {
                    return Err("Valeurs de paramètres invalides.");
                };
                if utf16_len(key) > 40 || utf16_len(text) > 500 {
                    return Err("Valeurs de paramètres invalides.");
                }
                parameters.insert(key.clone(), text.to_string());
            }
        }
        let compare_saved = flag(a, "compareSaved")?;
        let original_value = if compare_saved {
            Some(
                self.requetes
                    .queries
                    .iter()
                    .find(|query| query.get("id").and_then(Value::as_str) == Some(def.id.as_str()))
                    .cloned()
                    .ok_or("Requête introuvable.")?,
            )
        } else {
            None
        };
        let mut original_def = match &original_value {
            Some(value) => Some(parse_query(value)?),
            None => None,
        };
        let at = self.opened;
        let evaluated = self.evaluate(&mut def, &parameters, None)?;
        let baseline = original_def
            .as_mut()
            .map(|original| {
                let defaults = original.default_parameters();
                self.evaluate(original, &defaults, None)
            })
            .transpose()?;
        let (added, removed) = if let Some(previous) = &baseline
            && previous.available
            && evaluated.available
        {
            let diff = |a: &[usize], b: &[usize]| -> Vec<usize> {
                let old: HashSet<_> = b.iter().copied().collect();
                a.iter().copied().filter(|i| !old.contains(i)).collect()
            };
            (
                diff(&evaluated.rows, &previous.rows),
                diff(&previous.rows, &evaluated.rows),
            )
        } else {
            (vec![], vec![])
        };
        let run_id = super::team::guid()?;
        let stamp = at.format("%Y-%m-%dT%H:%M:%S").to_string();
        let comparison = match (&baseline, &original_def) {
            (Some(previous), Some(original)) => Some(json!({
                "available": previous.available && evaluated.available,
                "message": previous.message,
                "metric": metric_json(original, previous),
                "groups": previous.groups.len(),
                "rows": previous.rows.len(),
                "added": added.len(),
                "removed": removed.len(),
                "linked": 0,
                "impacts": []
            })),
            _ => None,
        };
        let mut result = json!({
            "runId": run_id,
            "revision": rev,
            "available": evaluated.available,
            "message": evaluated.message,
            "metric": metric_json(&def, &evaluated),
            "baseRows": evaluated.base_len,
            "unknownRows": evaluated.unknown_rows,
            "rows": evaluated.rows.len(),
            "groups": evaluated.groups.len(),
            "hierarchy": evaluated.hierarchy.len(),
            "calculatedAt": stamp,
            "extractedAt": stamp,
            "complete": true,
            "definition": def.to_value(),
            "grain": "tickets",
            "comparison": comparison
        });
        if self.mapping.is_some() {
            result.as_object_mut().ok_or(BAD)?.remove("baseRows");
            result["complete"] = self.session["complete"].clone();
            result["extractedAt"] = self.session["date"].clone();
            let stamp = self.stamp.ok_or(BAD)?;
            result["calculatedAt"] = stamp.to_rfc3339().into();
            result["grain"] = def.grain.into();
            result["metric"] = self.metric(&def, &evaluated)?;
            if let (Some(original), Some(previous)) = (&original_def, &baseline) {
                result["comparison"]["metric"] = self.metric(original, previous)?;
                let impacts = self.impacts(original, &def)?;
                result["comparison"]["linked"] = json!(impacts.len());
                result["comparison"]["impacts"] = json!(impacts);
            }
        }
        self.requetes.run = Some(Run {
            offset: def.offset,
            calculated: at,
            id: run_id,
            revision: rev,
            definition: def.to_value(),
            parameters,
            result: evaluated,
            original: original_value,
            baseline,
            added,
            removed,
        });
        Ok(result)
    }
    fn requetes_results(&self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let run = require_run(self.requetes, a, rev)?;
        let hierarchy = flag(a, "hierarchy")?;
        let offset = int_arg(a, "offset", 0, 0, 1_000_000)? as usize;
        let limit = int_arg(a, "limit", 100, 1, 500)? as usize;
        let source = if hierarchy {
            &run.result.hierarchy
        } else {
            &run.result.groups
        };
        let total = source.len();
        let rows = source
            .iter()
            .skip(offset)
            .take(limit)
            .enumerate()
            .map(|(position, group)| {
                json!({
                    "index": offset + position,
                    "label": group.label,
                    "path": group.path,
                    "count": group.count,
                    "value": group.value,
                    "unit": group.unit,
                    "sample": group.sample,
                    "denominator": group.denominator,
                    "missingSample": group.missing_sample,
                    "contributions": group.contribution_rows.len()
                })
            })
            .collect::<Vec<_>>();
        Ok(json!({"total": total, "offset": offset, "limit": limit, "rows": rows}))
    }
    fn requetes_rows(&self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;

        let run = require_run(self.requetes, a, rev)?;
        let mut indices = run.result.rows.clone();
        if let Some(difference) = text_arg(a, "difference", 16)?.filter(|s| !s.is_empty()) {
            if run.baseline.as_ref().map(|item| item.available) != Some(true)
                || !run.result.available
            {
                return Err("Comparaison indisponible.");
            }
            indices = match difference {
                "added" => run.added.clone(),
                "removed" => run.removed.clone(),
                _ => return Err("Écart inconnu."),
            };
        }
        if a.get("groupIndex").is_some() {
            let groups = if flag(a, "hierarchy")? {
                &run.result.hierarchy
            } else {
                &run.result.groups
            };
            let Some(index) = a["groupIndex"].as_i64().filter(|value| *value >= 0) else {
                return Err("Groupe absent.");
            };
            let index = index as usize;
            if index >= groups.len() {
                return Err("Groupe absent.");
            }
            indices = if flag(a, "contributors")? {
                groups[index].contribution_rows.clone()
            } else {
                groups[index].rows.clone()
            };
        }
        int_arg(a, "offset", 0, 0, 1_000_000)?;
        int_arg(a, "limit", 50, 1, 100)?;
        int_arg(a, "columnOffset", 0, 0, 16384)?;
        super::tableaux::query_page(self.table.ok_or(STALE_RUN)?, &indices, a, rev)
    }
    fn requetes_explain(&self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let run = require_run(self.requetes, a, rev)?;
        let table = self.table.ok_or(STALE_RUN)?;
        let Some(row_index) = a
            .get("rowIndex")
            .and_then(Value::as_i64)
            .filter(|value| *value >= 0)
            .map(|value| value as usize)
        else {
            return Err("Ligne absente.");
        };
        let rows = table.rows();
        let headers = &table.headers;
        let at = run.calculated;
        if row_index >= rows.len() {
            return Err("Ligne absente.");
        }
        let mut def = parse_query(&run.definition)?;
        if self.mapping.is_some() {
            def.offset = run.offset;
            if let Err(message) = self.prepare(&mut def, &run.parameters, at, None) {
                return Ok(native::unexplained(row_index, message));
            }
        }
        let base = match &def.cohort {
            Some(v) => v.clone(),
            None => base_rows(&def.base_probe, rows, at)?,
        };
        let within_base = base.contains(&row_index);
        let values = def
            .conditions
            .iter()
            .map(|condition| {
                eval_condition(
                    condition,
                    &rows[row_index],
                    headers,
                    &def,
                    at,
                    &run.parameters,
                )
            })
            .collect::<Vec<_>>();
        let logic = parse_logic(
            &def.condition_expression,
            def.conditions.len(),
            &def.match_mode,
        )
        .unwrap_or(Node::All(Vec::new()));
        if self.mapping.is_some() {
            let answer = def.explain(table, row_index, run, within_base, &logic, &values);
            if def.overflow.get() {
                return Ok(native::unexplained(row_index, native::TOO_LONG.to_string()));
            }
            return Ok(answer);
        }
        let decision_value = logic.evaluate(&values);
        let mut conditions = Vec::new();
        let mut steps = vec![format!(
            "Base « {} » : {}.",
            def.base_probe,
            if within_base {
                "ligne présente"
            } else {
                "ligne absente"
            }
        )];
        for (index, condition) in def.conditions.iter().enumerate() {
            let left = resolve_field(
                &condition.field,
                &rows[row_index],
                headers,
                &def,
                at,
                &mut Vec::new(),
            );
            let operand = resolve_operand(
                &condition.value_source,
                &condition.value,
                &rows[row_index],
                headers,
                &def,
                at,
                &run.parameters,
            );
            let decision = match values[index] {
                Some(true) => "true",
                Some(false) => "false",
                None => "unknown",
            };
            let explanation = match values[index] {
                Some(true) => "Condition satisfaite.",
                Some(false) => "Condition non satisfaite.",
                None => "Valeur indisponible ou illisible.",
            };
            steps.push(format!(
                "Condition {} ({} {} {}) : {}.",
                index + 1,
                condition.field,
                condition.operator,
                operand.as_ref().map(Cell::text).unwrap_or_default(),
                explanation
            ));
            conditions.push(json!({
                "number": index + 1,
                "field": condition.field,
                "operator": condition.operator,
                "value": operand.as_ref().map(Cell::text).unwrap_or_default(),
                "comparison": left.as_ref().map(Cell::text).unwrap_or_default(),
                "decision": decision,
                "explanation": explanation
            }));
        }
        let decision = if !within_base {
            "outside-base"
        } else {
            match decision_value {
                Some(true) => "included",
                Some(false) => "excluded",
                None => "unknown",
            }
        };
        steps.push(format!("Décision : {decision}."));
        let message = if !within_base {
            format!("Hors de la base « {} ».", def.base_probe)
        } else if decision_value.is_none() {
            "Décision indéterminée : une condition n’a pas pu être évaluée.".into()
        } else {
            String::new()
        };
        Ok(json!({
            "row": row_index,
            "withinBase": within_base,
            "decision": decision,
            "logic": logic.describe(),
            "steps": steps,
            "message": message,
            "conditions": conditions
        }))
    }
    fn requetes_save(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let mut def = input_definition(a.get("query").ok_or("Argument requis : query")?)?;
        if self.mapping.is_none() && !BASES.iter().any(|(key, _)| *key == def.base_probe) {
            return Err("Base indisponible en simulation.");
        }
        validate_definition(
            &def,
            &mut self.requetes.diagnostic,
            Vocabulary::for_source(self.mapping.is_some()),
        )?;
        if a.get("runId").is_some() {
            if self.mapping.is_some() && a["revision"] != rev {
                return Err("Le relevé a changé. Rechargez la vue avant de poursuivre.");
            }
            let accepted = {
                let run = require_run(self.requetes, a, rev)?;
                let Some(original) = &run.original else {
                    return Err(
                        "La définition a changé. Recommencez la comparaison avant de remplacer la requête.",
                    );
                };
                let current = self
                    .requetes
                    .queries
                    .iter()
                    .find(|query| query.get("id").and_then(Value::as_str) == Some(def.id.as_str()))
                    .cloned()
                    .ok_or("Requête introuvable.")?;
                canon(&current) == canon(original)
                    && canon(&def.to_value()) == canon(&run.definition)
            };
            if !accepted {
                return Err(
                    "La définition a changé. Recommencez la comparaison avant de remplacer la requête.",
                );
            }
        }
        // Stored labels are cleaned only after comparison of the exact
        // submitted definition. A different case is not an implicit rename.
        def.clean_labels()?;
        let mut replaced = false;
        for query in &mut self.requetes.queries {
            if query.get("id").and_then(Value::as_str) == Some(def.id.as_str()) {
                *query = def.to_value();
                replaced = true;
                break;
            }
        }
        if !replaced {
            if self.requetes.queries.len() >= MAX_QUERIES {
                return Err("La bibliothèque doit contenir au maximum 128 requêtes.");
            }
            if self.requetes.queries.iter().any(|q| {
                q["id"]
                    .as_str()
                    .is_some_and(|id| id.eq_ignore_ascii_case(&def.id))
            }) {
                return Err(
                    "Chaque requête doit avoir un identifiant unique dans la bibliothèque.",
                );
            }
            self.requetes.queries.push(def.to_value());
        }
        self.requetes.run = None;
        Ok(json!({"saved": true, "id": def.id}))
    }
    fn requetes_delete(&mut self, a: &Value) -> Local<Value> {
        let id = text_arg(a, "id", 96)?.unwrap_or("");
        if !self
            .requetes
            .queries
            .iter()
            .any(|query| query.get("id").and_then(Value::as_str) == Some(id))
        {
            return Err("Requête introuvable.");
        }
        self.requetes
            .queries
            .retain(|query| query.get("id").and_then(Value::as_str) != Some(id));
        self.requetes.run = None;
        Ok(json!({
            "deleted": true,
            "warning": "Les widgets qui utilisaient cette requête affichent désormais une source indisponible ; aucune requête de remplacement n’est choisie."
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn exercise() -> Demo {
        Demo::at(Value::Null, super::super::time("01/03/2024 08:00").unwrap()).unwrap()
    }
    fn def(id: &str, name: &str, base: &str) -> Value {
        json!({
            "id": id,
            "name": name,
            "description": "",
            "category": "Tests",
            "baseProbe": base,
            "match": "all",
            "aggregate": "count",
            "aggregateField": "",
            "groupBy": "",
            "favorite": false,
            "conditionExpression": "",
            "parameters": [],
            "computedFields": [],
            "groupBySecondary": "",
            "groupByTertiary": "",
            "groupDateBucket": "none",
            "secondaryDateBucket": "none",
            "tertiaryDateBucket": "none",
            "percentile": 90,
            "conditions": []
        })
    }
    #[test]
    fn missing_ambiguous_and_computed_inputs_cannot_report_fictitious_counts() {
        let mut query = parse_query(&def(
            "11111111111111111111111111111111",
            "Historique",
            "total",
        ))
        .unwrap();
        let headers = ["Lieu".to_owned(), "Groupe".to_owned(), "Lieu".to_owned()];
        query.bindings = Some(BTreeMap::from([("group", 1)]));
        assert!(query.has_inputs(&headers));
        query.group_by = "column:Lieu".into();
        assert!(!query.has_inputs(&headers));
        query.group_by = "role:group".into();
        assert!(query.has_inputs(&headers));
        query.group_by_secondary = "role:city".into();
        assert!(!query.has_inputs(&headers));
        query.group_by_secondary.clear();
        query.computed_fields.push(ComputedDef {
            key: "delta".into(),
            label: "Délai".into(),
            function: "difference".into(),
            field: "role:group".into(),
            other_field: "role:missing".into(),
            constant: String::new(),
            unit: String::new(),
        });
        query.aggregate = "mean".into();
        query.aggregate_field = "calc:delta".into();
        assert!(!query.has_inputs(&headers));
        query.computed_fields[0].other_field = "column:Groupe".into();
        assert!(query.has_inputs(&headers));
        query.computed_fields[0].other_field = "calc:delta".into();
        assert!(!query.has_inputs(&headers));
    }
    #[test]
    fn list_lists_seeds_and_sorted_catalog() {
        let mut demo = exercise();
        let out = demo.requetes("queries.list", &json!({}), 7).unwrap();
        assert_eq!(out["maximum"], 128);
        assert!(out["queries"].as_array().unwrap().len() >= 4);
        let aggregates: Vec<&str> = out["aggregates"]
            .as_array()
            .unwrap()
            .iter()
            .map(|value| value.as_str().unwrap())
            .collect();
        let mut sorted = aggregates.clone();
        sorted.sort_unstable();
        assert_eq!(aggregates, sorted);
        assert!(
            out["bases"]
                .as_array()
                .unwrap()
                .iter()
                .any(|base| base["key"] == "total")
        );
        assert_eq!(out["packs"][0]["name"], "Général");
        assert_eq!(out["packs"][0]["count"], 4);
        assert!(demo.query_templates("inconnu").is_err());
    }
    #[test]
    fn save_get_and_delete_round_trip() {
        let mut demo = exercise();
        let query = def("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Ma requête", "active");
        assert_eq!(
            demo.requetes("queries.save", &json!({"query": query.clone()}), 7)
                .unwrap(),
            json!({"saved": true, "id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"})
        );
        assert_eq!(
            demo.requetes(
                "queries.get",
                &json!({"id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}),
                7
            )
            .unwrap()["name"],
            "Ma requête"
        );
        assert_eq!(
            demo.requetes(
                "queries.delete",
                &json!({"id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}),
                7
            )
            .unwrap()["deleted"],
            true
        );
        assert!(
            demo.requetes(
                "queries.get",
                &json!({"id": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}),
                7
            )
            .is_err()
        );
    }
    #[test]
    fn preview_total_rows_results_and_explain_respect_run() {
        let mut demo = exercise();
        let total = demo.table.rows().len();
        let out = demo
            .requetes(
                "queries.preview",
                &json!({"revision": 7, "query": def("bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "Tous", "total")}),
                7,
            )
            .unwrap();
        assert_eq!(out["available"], true);
        assert_eq!(out["rows"], total as u64);
        let run_id = out["runId"].clone();
        let rows = demo
            .requetes(
                "queries.rows",
                &json!({"revision": 7, "runId": run_id, "limit": 5}),
                7,
            )
            .unwrap();
        assert_eq!(rows["total"], total as u64);
        assert_eq!(rows["rows"].as_array().unwrap().len(), 5);
        let explained = demo
            .requetes(
                "queries.explain",
                &json!({"revision": 7, "runId": run_id, "rowIndex": 0}),
                7,
            )
            .unwrap();
        assert_eq!(explained["withinBase"], true);
        assert_eq!(explained["decision"], "included");
        assert!(
            demo.requetes(
                "queries.results",
                &json!({"revision": 8, "runId": run_id}),
                7
            )
            .is_err()
        );
        assert!(
            demo.requetes(
                "queries.results",
                &json!({"revision": 7, "runId": "00000000000000000000000000000000"}),
                7
            )
            .is_err()
        );
    }
    #[test]
    fn query_rows_match_the_reference_for_sixteen_probes_and_keep_source_indices() {
        let mut demo =
            Demo::at(Value::Null, super::super::time("01/03/2024 16:00").unwrap()).unwrap();
        let sample: Value =
            serde_json::from_str(include_str!("../../../../../parity/boards-gui.json")).unwrap();
        for m in sample["full"]["metrics"].as_array().unwrap() {
            let q = def(
                "ffffffffffffffffffffffffffffffff",
                "Essai",
                m["key"].as_str().unwrap(),
            );
            assert!(
                demo.requetes("queries.preview", &json!({"query":q}), 7)
                    .is_err()
            );
            let run = demo
                .requetes("queries.preview", &json!({"revision":7,"query":q}), 7)
                .unwrap();
            let info = json!({"runId":run["runId"],"revision":7,"columnOffset":20,"limit":100});
            let page = demo.requetes("queries.rows", &info, 7).unwrap();
            let indices = page["rows"]
                .as_array()
                .unwrap()
                .iter()
                .map(|row| row["index"].clone())
                .collect::<Vec<_>>();
            assert_eq!(json!(indices), m["rows"], "{}", m["key"]);
            assert_eq!(page["columns"].as_array().unwrap().len(), 3);
        }
    }
    #[test]
    fn grouping_by_status_partitions_the_whole_table() {
        let mut demo = exercise();
        let mut query = def("cccccccccccccccccccccccccccccccc", "Par statut", "total");
        query["groupBy"] = json!("role:status");
        let out = demo
            .requetes(
                "queries.preview",
                &json!({"revision": 7, "query": query}),
                7,
            )
            .unwrap();
        assert_eq!(out["available"], true);
        let page = demo
            .requetes(
                "queries.results",
                &json!({"revision": 7, "runId": out["runId"], "limit": 500}),
                7,
            )
            .unwrap();
        let total: u64 = page["rows"]
            .as_array()
            .unwrap()
            .iter()
            .map(|group| group["count"].as_u64().unwrap())
            .sum();
        assert_eq!(total, demo.table.rows().len() as u64);
        let hierarchy = demo
            .requetes(
                "queries.results",
                &json!({"revision": 7, "runId": out["runId"], "hierarchy": true, "limit": 500}),
                7,
            )
            .unwrap();
        assert_eq!(hierarchy["total"], page["total"]);
        let first = page["rows"][0].clone();
        let subset = demo
            .requetes(
                "queries.rows",
                &json!({"revision": 7, "runId": out["runId"], "groupIndex": first["index"], "limit": 100}),
                7,
            )
            .unwrap();
        assert_eq!(subset["total"], first["count"]);
        assert!(
            demo.requetes(
                "queries.rows",
                &json!({"revision": 7, "runId": out["runId"], "groupIndex": 9999}),
                7
            )
            .is_err()
        );
        assert!(
            demo.requetes(
                "queries.rows",
                &json!({"revision": 7, "runId": out["runId"], "difference": "added"}),
                7
            )
            .is_err()
        );
    }
    #[test]
    fn validation_refuses_unimplemented_bases_and_bad_definitions() {
        let mut demo = exercise();
        assert!(
            demo.requetes(
                "queries.save",
                &json!({"query": def("dddddddddddddddddddddddddddddddd", "Ville", "city-matched")}),
                7
            )
            .is_err()
        );
        let mut query = def("dddddddddddddddddddddddddddddddd", "Logique", "total");
        query["conditionExpression"] = json!("1");
        assert!(
            demo.requetes("queries.save", &json!({"query": query}), 7)
                .is_err()
        );
        let mut query = def("dddddddddddddddddddddddddddddddd", "Somme", "total");
        query["aggregate"] = json!("sum");
        assert!(
            demo.requetes("queries.save", &json!({"query": query}), 7)
                .is_err()
        );
        let mut query = def("dddddddddddddddddddddddddddddddd", "Nombre", "total");
        query["conditions"] = json!([{
            "field": "role:title",
            "operator": "number-gt",
            "value": "abc",
            "value2": "",
            "valueSource": "literal",
            "value2Source": "literal"
        }]);
        assert!(
            demo.requetes("queries.save", &json!({"query": query}), 7)
                .is_err()
        );
    }
    #[test]
    fn computed_average_age_is_evaluated_from_created_dates() {
        let mut demo = exercise();
        let mut query = def("eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee", "Âge moyen", "active");
        query["aggregate"] = json!("average");
        query["aggregateField"] = json!("calc:age");
        query["computedFields"] = json!([{
            "key": "age",
            "label": "Âge",
            "function": "age-days",
            "field": "role:created",
            "otherField": "",
            "constant": "",
            "unit": "jours"
        }]);
        let out = demo
            .requetes(
                "queries.preview",
                &json!({"revision": 7, "query": query}),
                7,
            )
            .unwrap();
        assert_eq!(out["available"], true);
        assert!(out["metric"]["sample"].as_u64().unwrap() > 0);
    }
    #[test]
    fn save_with_a_run_requires_the_exact_previewed_definition() {
        let mut demo = exercise();
        let query = def("ffffffffffffffffffffffffffffffff", "Comparée", "total");
        demo.requetes("queries.save", &json!({"query": query.clone()}), 7)
            .unwrap();
        let preview = demo
            .requetes(
                "queries.preview",
                &json!({"revision": 7, "query": query.clone(), "compareSaved": true}),
                7,
            )
            .unwrap();
        assert_eq!(preview["comparison"]["added"], 0);
        assert_eq!(preview["comparison"]["removed"], 0);
        let mut changed = query.clone();
        changed["name"] = json!("Changement");
        assert!(
            demo.requetes(
                "queries.save",
                &json!({"revision": 7, "runId": preview["runId"], "query": changed}),
                7
            )
            .is_err()
        );
        demo.requetes(
            "queries.save",
            &json!({"revision": 7, "runId": preview["runId"], "query": query}),
            7,
        )
        .unwrap();
        assert!(
            demo.requetes(
                "queries.results",
                &json!({"revision": 7, "runId": preview["runId"]}),
                7
            )
            .is_err()
        );
    }
    #[test]
    fn fields_are_paginated_and_searchable() {
        let mut demo = exercise();
        let first = demo
            .requetes("queries.fields", &json!({"revision": 7}), 7)
            .unwrap();
        let second = demo
            .requetes("queries.fields", &json!({"revision": 7, "offset": 1}), 7)
            .unwrap();
        assert_eq!(first["total"], second["total"]);
        assert_ne!(first["fields"][0]["key"], second["fields"][0]["key"]);
        let found = demo
            .requetes(
                "queries.fields",
                &json!({"revision": 7, "search": "titre"}),
                7,
            )
            .unwrap();
        assert!(found["total"].as_u64().unwrap() >= 1);
        for field in found["fields"].as_array().unwrap() {
            assert!(
                field["label"]
                    .as_str()
                    .is_some_and(|value| value.to_lowercase().contains("titre"))
                    || field["key"]
                        .as_str()
                        .is_some_and(|value| value.to_lowercase().contains("titre"))
            );
        }
        let beyond = demo
            .requetes(
                "queries.fields",
                &json!({"revision": 7, "offset": 100000}),
                7,
            )
            .unwrap();
        assert_eq!(beyond["fields"], json!([]));
    }
}
