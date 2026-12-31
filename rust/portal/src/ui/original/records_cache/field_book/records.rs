//! Définitions et contrôles métier des préparations terrain.
//!
//! Représentation publique uniquement, en `Value` camelCase.
//! Aucun accès fichier, réseau, runtime ou moteur Demo.

use super::*;

const PLAN_SCHEMA: &str = "glpi-pilot.field-preparation";
const CATALOGUE_SCHEMA: &str = "glpi-pilot.field-catalogue";

const MAXIMUM_CATEGORIES: usize = 100;
const MAXIMUM_REFERENCES: usize = 2000;
const MAXIMUM_LINES: usize = 100;
const MAXIMUM_PLANS: usize = 5000;
const MAXIMUM_TICKETS: usize = 200;
const MAXIMUM_PARTICIPANT_LABELS: usize = 200;
const MAXIMUM_RESOLUTION_KEYS: usize = 1000;
const UNITS: &[&str] = &["piece", "metre", "lot"];

const ERR_VERSION: &str = "Version de préparation inconnue.";
const ERR_OWNER: &str = "Origine de préparation inconnue.";
const ERR_TEXT: &str = "Texte de préparation absent ou trop long.";
const ERR_TICKET_TEXT: &str = "Un texte de la fiche est absent ou trop long.";
const ERR_IDENTIFIER: &str = "Identifiant matériel invalide.";
const ERR_BAD_CATALOGUE: &str = "Catalogue matériel invalide ou trop volumineux.";
const ERR_CATEGORY_EMPTY: &str = "Catégorie vide.";
const ERR_CATEGORY_DUPLICATE: &str = "Identifiant de catégorie répété.";
const ERR_REFERENCE: &str = "Référence matériel : catégorie, identifiant ou unité incorrects.";
const ERR_PLAN_LINK: &str = "La préparation n’est pas liée à la bonne intervention.";
const ERR_STATE: &str = "État de préparation inconnu.";
const ERR_DATES: &str = "La fin de l’intervention doit suivre son début.";
const ERR_LIST: &str = "Liste de préparation invalide.";
const ERR_LINES: &str =
    "Liste matériel incohérente : conservez au maximum 100 lignes, ou choisissez aucun matériel.";
const ERR_LINE_EMPTY: &str = "Ligne matériel vide.";
const ERR_LINE: &str = "Quantité ou identifiant matériel invalide ; une quantité préparée ne dépasse pas la quantité prévue.";
const ERR_BAD_VALUE: &str = "Valeur de préparation invalide.";
const ERR_CONTEXT: &str = "Contexte de préparation absent ou trop volumineux.";
const ERR_DUPLICATE_TICKET: &str = "Un ticket est répété dans la fiche.";
const ERR_TICKET_MISMATCH: &str = "Le détail ne correspond pas au ticket de cette préparation.";
const ERR_ARCHIVE_ONLY: &str = "Archivez une catégorie ou une référence au lieu de la supprimer : les préparations conservent leur historique.";
const ERR_OWNER_CHANGED: &str = "Une préparation ne peut pas changer de ticket ou de visite.";
const ERR_LINE_IDENTITY: &str =
    "L’identité et les libellés historiques d’une ligne ne peuvent pas être remplacés.";
const ERR_CATALOGUE_CHANGED: &str = "Le catalogue a changé. Relisez la référence avant d’ajouter cette ligne ; saisie en cours conservée.";
pub(super) const ERR_PAYLOAD: &str =
    "La fiche de préparation dépasse 2 Mio ; réduisez les détails conservés.";
const ERR_RESOLUTION_TOO_LARGE: &str = "Historique de résolution trop volumineux.";
const ERR_RESOLUTION_ID: &str = "Identité de conflit invalide.";
const ERR_DISTINCT: &str =
    "Deux versions différentes d’une préparation sont présentes. Actualisez avant de totaliser.";
const ERR_SELECTION_TOO_LARGE: &str = "La sélection de préparations est trop volumineuse.";
const ERR_TOO_MANY_PLANS: &str = "Trop de préparations ; réduisez la période ou le périmètre.";
const ERR_CATALOGUE_IDENTITY: &str = "Identité ou version du catalogue matériel invalide.";
const ERR_DOCUMENT_MISSING: &str = "Document de préparation absent ou de type incorrect.";
const ERR_TICKET_EMPTY: &str = "Détail de ticket absent.";

const CATEGORIES: &[(&str, &str)] = &[
    ("computers", "Ordinateurs et clients légers"),
    ("displays", "Écrans et supports"),
    ("docking", "Stations d’accueil et adaptateurs"),
    ("peripherals", "Claviers, souris et périphériques"),
    ("cables", "Câbles et connectique"),
    ("power", "Alimentation et protection électrique"),
    ("network", "Réseau et Wi-Fi"),
    ("printing", "Impression et numérisation"),
    ("consumables", "Consommables et étiquetage"),
    ("audio-video", "Audio, vidéo et visioconférence"),
    ("telephony", "Téléphonie"),
    ("mobility", "Tablettes et mobilité"),
    ("components", "Stockage, mémoire et composants"),
    ("readers", "Lecteurs, badges et code-barres"),
    ("tools", "Outillage et diagnostic"),
    ("accessories", "Accessoires et transport"),
];

// (id, catégorie, libellé, note, unité)
const REFERENCES: &[(&str, &str, &str, &str, &str)] = &[
    (
        "computer-laptop",
        "computers",
        "Ordinateur portable",
        "Préciser le modèle et le chargeur adapté.",
        "piece",
    ),
    (
        "computer-desktop",
        "computers",
        "Unité centrale",
        "",
        "piece",
    ),
    (
        "computer-thin-client",
        "computers",
        "Client léger",
        "",
        "piece",
    ),
    (
        "display-generic",
        "displays",
        "Écran",
        "Préciser la taille, les entrées vidéo et les câbles.",
        "piece",
    ),
    (
        "display-stand",
        "displays",
        "Support d’écran",
        "Vérifier la fixation et le poids admissible.",
        "piece",
    ),
    (
        "dock-usbc",
        "docking",
        "Station d’accueil USB-C",
        "Vérifier la compatibilité du poste, de la vidéo et de l’alimentation.",
        "piece",
    ),
    (
        "adapter-hdmi-dp",
        "docking",
        "Adaptateur vidéo",
        "Préciser les connecteurs et le sens de conversion.",
        "piece",
    ),
    (
        "adapter-usb-ethernet",
        "docking",
        "Adaptateur USB vers Ethernet",
        "",
        "piece",
    ),
    (
        "keyboard-usb",
        "peripherals",
        "Clavier USB",
        "Préciser la disposition du clavier.",
        "piece",
    ),
    ("mouse-usb", "peripherals", "Souris USB", "", "piece"),
    (
        "keyboard-mouse-wireless",
        "peripherals",
        "Ensemble clavier et souris sans fil",
        "Prévoir le récepteur et les piles compatibles.",
        "piece",
    ),
    (
        "cable-rj45",
        "cables",
        "Cordon Ethernet RJ45",
        "Préciser la longueur et la catégorie du câble.",
        "piece",
    ),
    (
        "cable-displayport",
        "cables",
        "Câble DisplayPort",
        "",
        "piece",
    ),
    ("cable-hdmi", "cables", "Câble HDMI", "", "piece"),
    (
        "cable-usbc",
        "cables",
        "Câble USB-C",
        "Vérifier les capacités de données, vidéo et puissance nécessaires.",
        "piece",
    ),
    (
        "cable-usb-printer",
        "cables",
        "Câble USB pour imprimante",
        "Vérifier les connecteurs.",
        "piece",
    ),
    (
        "cable-roll",
        "cables",
        "Câble au mètre",
        "Préciser le type et la longueur nécessaire.",
        "metre",
    ),
    (
        "charger-laptop",
        "power",
        "Chargeur de portable",
        "Préciser la référence compatible ; ne pas supposer l’interchangeabilité.",
        "piece",
    ),
    (
        "power-cord",
        "power",
        "Cordon secteur",
        "Préciser les connecteurs et respecter les règles du site.",
        "piece",
    ),
    (
        "power-strip",
        "power",
        "Bloc multiprise",
        "Utilisation selon les règles électriques du site.",
        "piece",
    ),
    (
        "ups",
        "power",
        "Onduleur",
        "Préciser la puissance et les connecteurs requis.",
        "piece",
    ),
    (
        "network-switch",
        "network",
        "Commutateur réseau",
        "Préciser la référence autorisée et la configuration prévue.",
        "piece",
    ),
    (
        "wifi-access-point",
        "network",
        "Point d’accès Wi-Fi",
        "Préciser la référence et l’alimentation.",
        "piece",
    ),
    (
        "network-module",
        "network",
        "Module réseau",
        "Préciser la référence exacte et la compatibilité.",
        "piece",
    ),
    ("printer", "printing", "Imprimante", "", "piece"),
    ("scanner", "printing", "Scanner", "", "piece"),
    (
        "toner",
        "consumables",
        "Toner ou cartouche",
        "Choisir une référence précise compatible avant le départ.",
        "piece",
    ),
    (
        "labels",
        "consumables",
        "Étiquettes d’identification",
        "Préciser le format du lot.",
        "lot",
    ),
    (
        "cable-ties",
        "consumables",
        "Attaches pour câbles",
        "Préciser le contenu du lot.",
        "lot",
    ),
    (
        "cleaning-kit",
        "consumables",
        "Kit de nettoyage adapté au matériel",
        "",
        "piece",
    ),
    ("headset", "audio-video", "Micro-casque", "", "piece"),
    ("webcam", "audio-video", "Webcam", "", "piece"),
    (
        "speakerphone",
        "audio-video",
        "Haut-parleur de conférence",
        "",
        "piece",
    ),
    (
        "desk-phone",
        "telephony",
        "Téléphone de bureau",
        "",
        "piece",
    ),
    ("smartphone", "telephony", "Téléphone mobile", "", "piece"),
    ("tablet", "mobility", "Tablette", "", "piece"),
    (
        "tablet-case",
        "mobility",
        "Protection de tablette",
        "Vérifier le modèle.",
        "piece",
    ),
    (
        "storage-ssd",
        "components",
        "Disque SSD",
        "Préciser format, interface et capacité ; respecter les procédures de données.",
        "piece",
    ),
    (
        "memory-module",
        "components",
        "Barrette mémoire",
        "Préciser génération, format, capacité et compatibilité.",
        "piece",
    ),
    (
        "external-storage",
        "components",
        "Support de stockage externe",
        "Utiliser un support autorisé selon la politique de sécurité.",
        "piece",
    ),
    (
        "smart-card-reader",
        "readers",
        "Lecteur de carte à puce",
        "",
        "piece",
    ),
    (
        "barcode-reader",
        "readers",
        "Lecteur de code-barres",
        "",
        "piece",
    ),
    ("badge-reader", "readers", "Lecteur de badge", "", "piece"),
    ("screwdriver-kit", "tools", "Jeu de tournevis", "", "piece"),
    (
        "ethernet-tester",
        "tools",
        "Testeur de liaison réseau",
        "",
        "piece",
    ),
    ("esd-kit", "tools", "Protection antistatique", "", "piece"),
    (
        "diagnostic-media",
        "tools",
        "Support de diagnostic autorisé",
        "",
        "piece",
    ),
    (
        "transport-case",
        "accessories",
        "Sacoche ou caisse de transport",
        "",
        "piece",
    ),
    (
        "security-cable",
        "accessories",
        "Câble antivol",
        "Vérifier la fixation compatible.",
        "piece",
    ),
];

static EMPTY_ARR: &[Value] = &[];

fn get_str<'a>(value: &'a Value, key: &str) -> Option<&'a str> {
    value.get(key).and_then(Value::as_str)
}

fn str_default<'a>(value: &'a Value, key: &str, default: &'a str) -> Option<&'a str> {
    match value.get(key) {
        None => Some(default),
        Some(Value::String(s)) => Some(s.as_str()),
        Some(_) => None,
    }
}

fn bool_default(value: &Value, key: &str, default: bool) -> Option<bool> {
    match value.get(key) {
        None => Some(default),
        Some(Value::Bool(b)) => Some(*b),
        Some(_) => None,
    }
}

fn int_default(value: &Value, key: &str, default: i64) -> Option<i64> {
    match value.get(key) {
        None => Some(default),
        Some(Value::Number(n)) => n
            .as_i64()
            .or_else(|| n.as_u64().and_then(|u| i64::try_from(u).ok())),
        Some(_) => None,
    }
}

fn nullable_str<'a>(value: &'a Value, key: &str) -> Option<Option<&'a str>> {
    match value.get(key) {
        None | Some(Value::Null) => Some(None),
        Some(Value::String(s)) => Some(Some(s.as_str())),
        Some(_) => None,
    }
}

fn get_array<'a>(value: &'a Value, key: &str) -> Option<&'a [Value]> {
    match value.get(key) {
        None => Some(EMPTY_ARR),
        Some(Value::Array(items)) => Some(items.as_slice()),
        Some(_) => None,
    }
}

fn utf16_len(value: &str) -> usize {
    value.encode_utf16().count()
}

fn text_ok(value: &str, maximum: usize, required: bool) -> bool {
    (!required || !value.trim().is_empty()) && utf16_len(value) <= maximum && !value.contains('\0')
}

fn identifier(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= 100
        && value
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_' | b'.'))
}

fn validate_strings(
    values: &[Value],
    max_count: usize,
    max_width: usize,
    err: &'static str,
) -> Local<()> {
    if values.len() > max_count {
        return Err(err);
    }
    let mut seen = BTreeSet::new();
    for value in values {
        let Some(text) = value.as_str() else {
            return Err(err);
        };
        if !text_ok(text, max_width, true) || !seen.insert(text) {
            return Err(err);
        }
    }
    Ok(())
}

fn parse_decimal_milli(text: &str) -> Option<i64> {
    let (mantissa, exponent) = match text.split_once(['e', 'E']) {
        Some((m, e)) => (m, e.parse::<i32>().ok()?),
        None => (text, 0),
    };
    let (sign, rest) = if let Some(r) = mantissa.strip_prefix('-') {
        (-1_i128, r)
    } else if let Some(r) = mantissa.strip_prefix('+') {
        (1_i128, r)
    } else {
        (1_i128, mantissa)
    };
    let (int_part, frac_part) = match rest.split_once('.') {
        Some((a, b)) => (a, b),
        None => (rest, ""),
    };
    if (int_part.is_empty() && frac_part.is_empty())
        || !int_part.bytes().all(|b| b.is_ascii_digit())
        || !frac_part.bytes().all(|b| b.is_ascii_digit())
        || int_part.len() + frac_part.len() > 18
    {
        return None;
    }
    let digits: i128 = format!("{int_part}{frac_part}").parse().ok()?;
    let shift = i64::from(exponent) - frac_part.len() as i64 + 3;
    if !(-18..=18).contains(&shift) {
        return None;
    }
    let milli = if shift >= 0 {
        digits * 10_i128.pow(shift as u32)
    } else {
        let divisor = 10_i128.pow((-shift) as u32);
        if digits % divisor != 0 {
            return None;
        }
        digits / divisor
    };
    i64::try_from(milli * sign).ok()
}

fn value_milli(value: &Value) -> Option<i64> {
    match value {
        Value::Number(_) => parse_decimal_milli(&value.to_string()),
        _ => None,
    }
}

fn quantity_field(line: &Value, key: &str, default: i64) -> Option<i64> {
    match line.get(key) {
        None => Some(default),
        Some(v) => value_milli(v),
    }
}

fn milli_value(milli: i64) -> Value {
    if milli % 1000 == 0 {
        Value::from(milli / 1000)
    } else {
        json!(milli as f64 / 1000.0)
    }
}

fn check_quantity(quantity: i64, prepared: i64, unit: &str) -> Local<()> {
    if !UNITS.contains(&unit)
        || quantity <= 0
        || quantity > 10_000_000
        || prepared < 0
        || prepared > quantity
        || (unit != "metre" && (quantity % 1000 != 0 || prepared % 1000 != 0))
    {
        return Err(ERR_LINE);
    }
    Ok(())
}

fn parse_instant(text: &str) -> Option<(i64, u32)> {
    let time = chrono::DateTime::parse_from_rfc3339(text).ok()?;
    if time.offset().local_minus_utc().unsigned_abs() > 14 * 3600 {
        return None;
    }
    Some((time.timestamp(), time.timestamp_subsec_nanos()))
}
fn instant_ok(text: &str) -> bool {
    parse_instant(text).is_some()
}

fn validate_resolution_keys_field(document: &Value) -> Local<()> {
    match document.get("resolvedConflictKeys") {
        None => Ok(()),
        Some(Value::Array(keys)) => {
            if keys.len() > MAXIMUM_RESOLUTION_KEYS {
                return Err(ERR_RESOLUTION_TOO_LARGE);
            }
            for key in keys {
                let Some(text) = key.as_str() else {
                    return Err(ERR_RESOLUTION_ID);
                };
                if text.len() != 64 || !text.bytes().all(|b| b.is_ascii_hexdigit()) {
                    return Err(ERR_RESOLUTION_ID);
                }
            }
            Ok(())
        }
        Some(_) => Err(ERR_RESOLUTION_TOO_LARGE),
    }
}

fn reference_by_id<'a>(catalogue: &'a Value, id: &str) -> Option<&'a Value> {
    get_array(catalogue, "references")?
        .iter()
        .find(|reference| get_str(reference, "id") == Some(id))
}

fn category_by_id<'a>(catalogue: &'a Value, id: &str) -> Option<&'a Value> {
    get_array(catalogue, "categories")?
        .iter()
        .find(|category| get_str(category, "id") == Some(id))
}

pub(super) fn plan_id(owner: &Value) -> Local<String> {
    validate_owner(owner)?;
    let kind = get_str(owner, "kind").ok_or(ERR_OWNER)?;
    let key = get_str(owner, "key").ok_or(ERR_OWNER)?;
    let occurrence = str_default(owner, "occurrenceKey", "").unwrap_or("");
    let bytes = team::wire(
        &json!(["glpi-pilot.preparation.v1", kind, key, occurrence]),
        false,
    )?;
    Ok(crate::hash(bytes)[..32].to_owned())
}

pub(super) fn validate_owner(owner: &Value) -> Local<()> {
    if !owner.is_object() {
        return Err(ERR_OWNER);
    }
    let kind = get_str(owner, "kind").ok_or(ERR_OWNER)?;
    if !matches!(kind, "ticket" | "intervention") {
        return Err(ERR_OWNER);
    }
    let key = get_str(owner, "key").ok_or(ERR_TEXT)?;
    if !text_ok(key, 300, true) {
        return Err(ERR_TEXT);
    }
    if let Some(occurrence) = str_default(owner, "occurrenceKey", "") {
        if !text_ok(occurrence, 300, false) {
            return Err(ERR_TEXT);
        }
    } else {
        return Err(ERR_TEXT);
    }
    Ok(())
}

pub(super) fn validate_catalogue(catalogue: &Value) -> Local<()> {
    if !catalogue.is_object() || int_default(catalogue, "schemaVersion", 1) != Some(1) {
        return Err(ERR_BAD_CATALOGUE);
    }
    let categories = get_array(catalogue, "categories").ok_or(ERR_BAD_CATALOGUE)?;
    if categories.len() > MAXIMUM_CATEGORIES {
        return Err(ERR_BAD_CATALOGUE);
    }
    let mut category_ids = BTreeSet::new();
    for category in categories {
        if !category.is_object() {
            return Err(ERR_CATEGORY_EMPTY);
        }
        let id = get_str(category, "id").ok_or(ERR_IDENTIFIER)?;
        let name = get_str(category, "name").ok_or(ERR_TEXT)?;
        if !identifier(id)
            || !text_ok(name, 120, true)
            || !category_ids.insert(id)
            || bool_default(category, "archived", false).is_none()
        {
            return Err(if category_ids.contains(id) && !identifier(id) {
                ERR_IDENTIFIER
            } else if name.len() > 120 || name.trim().is_empty() {
                ERR_TEXT
            } else {
                ERR_CATEGORY_DUPLICATE
            });
        }
    }
    let references = get_array(catalogue, "references").ok_or(ERR_BAD_CATALOGUE)?;
    if references.len() > MAXIMUM_REFERENCES {
        return Err(ERR_BAD_CATALOGUE);
    }
    let mut reference_ids = BTreeSet::new();
    for reference in references {
        if !reference.is_object() {
            return Err(ERR_REFERENCE);
        }
        let id = get_str(reference, "id").ok_or(ERR_IDENTIFIER)?;
        let category_id = get_str(reference, "categoryId").ok_or(ERR_REFERENCE)?;
        let code = str_default(reference, "code", "").ok_or(ERR_TEXT)?;
        let label = get_str(reference, "label").ok_or(ERR_TEXT)?;
        let note = str_default(reference, "note", "").ok_or(ERR_TEXT)?;
        let unit = str_default(reference, "unit", "piece").ok_or(ERR_REFERENCE)?;
        if !identifier(id) {
            return Err(ERR_IDENTIFIER);
        }
        if !text_ok(code, 100, false) || !text_ok(label, 180, true) || !text_ok(note, 2000, false) {
            return Err(ERR_TEXT);
        }
        if !category_ids.contains(category_id)
            || !reference_ids.insert(id)
            || !UNITS.contains(&unit)
            || bool_default(reference, "archived", false).is_none()
        {
            return Err(ERR_REFERENCE);
        }
    }
    Ok(())
}

pub(super) fn validate_plan(plan: &Value) -> Local<()> {
    if !plan.is_object() || int_default(plan, "schemaVersion", 1) != Some(1) {
        return Err(ERR_VERSION);
    }
    let owner = match plan.get("owner") {
        Some(v) if v.is_object() => v,
        _ => return Err(ERR_OWNER),
    };
    validate_owner(owner)?;
    let id = get_str(plan, "id").ok_or(ERR_PLAN_LINK)?;
    if id != plan_id(owner)? {
        return Err(ERR_PLAN_LINK);
    }
    let title = get_str(plan, "title").ok_or(ERR_TEXT)?;
    if !text_ok(title, 300, true) {
        return Err(ERR_TEXT);
    }
    for (key, maximum) in [
        ("siteId", 80),
        ("siteName", 200),
        ("address", 1000),
        ("contact", 1000),
        ("preparationNote", 4000),
    ] {
        let value = str_default(plan, key, "").ok_or(ERR_TEXT)?;
        if !text_ok(value, maximum, false) {
            return Err(ERR_TEXT);
        }
    }
    let state = str_default(plan, "state", "planned").ok_or(ERR_STATE)?;
    if !matches!(state, "planned" | "done" | "cancelled") {
        return Err(ERR_STATE);
    }
    let start = match nullable_str(plan, "plannedStart") {
        Some(Some(s)) => Some(parse_instant(s).ok_or(ERR_DATES)?),
        Some(None) => None,
        None => return Err(ERR_DATES),
    };
    let end = match nullable_str(plan, "plannedEnd") {
        Some(Some(s)) => Some(parse_instant(s).ok_or(ERR_DATES)?),
        Some(None) => None,
        None => return Err(ERR_DATES),
    };
    if let (Some(s), Some(e)) = (start, end)
        && e <= s
    {
        return Err(ERR_DATES);
    }
    validate_strings(
        get_array(plan, "participantKeys").ok_or(ERR_LIST)?,
        200,
        400,
        ERR_LIST,
    )?;
    validate_strings(
        get_array(plan, "tourIds").ok_or(ERR_LIST)?,
        20,
        100,
        ERR_LIST,
    )?;
    let no_materials = bool_default(plan, "noMaterialsRequired", false).ok_or(ERR_BAD_VALUE)?;
    let lines = get_array(plan, "lines").ok_or(ERR_LINES)?;
    if lines.len() > MAXIMUM_LINES || (no_materials && !lines.is_empty()) {
        return Err(ERR_LINES);
    }
    let mut line_ids = BTreeSet::new();
    for line in lines {
        if !line.is_object() {
            return Err(ERR_LINE_EMPTY);
        }
        let line_id = get_str(line, "id").ok_or(ERR_IDENTIFIER)?;
        let reference_id = get_str(line, "referenceId").ok_or(ERR_IDENTIFIER)?;
        if !identifier(line_id) || !identifier(reference_id) {
            return Err(ERR_IDENTIFIER);
        }
        let code = str_default(line, "code", "").ok_or(ERR_TEXT)?;
        let label = get_str(line, "label").ok_or(ERR_TEXT)?;
        let category = str_default(line, "category", "").ok_or(ERR_TEXT)?;
        let note = str_default(line, "note", "").ok_or(ERR_TEXT)?;
        let prepared_by = str_default(line, "preparedBy", "").ok_or(ERR_TEXT)?;
        if !text_ok(code, 100, false)
            || !text_ok(label, 180, true)
            || !text_ok(category, 120, false)
            || !text_ok(note, 2000, false)
            || !text_ok(prepared_by, 200, false)
        {
            return Err(ERR_TEXT);
        }
        let unit = str_default(line, "unit", "piece").ok_or(ERR_LINE)?;
        let quantity = quantity_field(line, "quantity", 1000).ok_or(ERR_LINE)?;
        let prepared = quantity_field(line, "preparedQuantity", 0).ok_or(ERR_LINE)?;
        if bool_default(line, "reusable", false).is_none() || !line_ids.insert(line_id) {
            return Err(ERR_LINE);
        }
        check_quantity(quantity, prepared, unit)?;
    }
    Ok(())
}

pub(super) fn validate_ticket(ticket: &Value) -> Local<()> {
    if !ticket.is_object() {
        return Err(ERR_TICKET_EMPTY);
    }
    let key = get_str(ticket, "key").ok_or(ERR_TICKET_TEXT)?;
    let id = get_str(ticket, "id").ok_or(ERR_TICKET_TEXT)?;
    if !text_ok(key, 300, true) || !text_ok(id, 100, true) {
        return Err(ERR_TICKET_TEXT);
    }
    for (field, maximum) in [
        ("title", 2000),
        ("description", 200000),
        ("status", 300),
        ("type", 300),
        ("requester", 2000),
    ] {
        let value = str_default(ticket, field, "").ok_or(ERR_TICKET_TEXT)?;
        if !text_ok(value, maximum, false) {
            return Err(ERR_TICKET_TEXT);
        }
    }
    match nullable_str(ticket, "observedAt") {
        Some(Some(s)) if instant_ok(s) => Ok(()),
        Some(None) => Ok(()),
        _ => Err(ERR_TICKET_TEXT),
    }
}

pub(super) fn validate_document(document: &Value) -> Local<()> {
    if !document.is_object() {
        return Err(ERR_DOCUMENT_MISSING);
    }
    if get_str(document, "schema") != Some(PLAN_SCHEMA)
        || int_default(document, "format", 1) != Some(1)
    {
        return Err(ERR_VERSION);
    }
    validate_resolution_keys_field(document)?;
    let plan = match document.get("plan") {
        Some(v) if v.is_object() => v,
        _ => return Err(ERR_DOCUMENT_MISSING),
    };
    validate_plan(plan)?;
    let tickets = get_array(document, "tickets").ok_or(ERR_CONTEXT)?;
    if tickets.len() > MAXIMUM_TICKETS {
        return Err(ERR_CONTEXT);
    }
    let mut ticket_keys = BTreeSet::new();
    for ticket in tickets {
        validate_ticket(ticket)?;
        if !ticket_keys.insert(get_str(ticket, "key").unwrap_or("")) {
            return Err(ERR_DUPLICATE_TICKET);
        }
    }
    let labels = get_array(document, "participantLabels").ok_or(ERR_CONTEXT)?;
    if labels.len() > MAXIMUM_PARTICIPANT_LABELS {
        return Err(ERR_CONTEXT);
    }
    for label in labels {
        let Some(text) = label.as_str() else {
            return Err(ERR_TICKET_TEXT);
        };
        if !text_ok(text, 400, false) {
            return Err(ERR_TICKET_TEXT);
        }
    }
    let observed = get_str(document, "observedAtUtc").ok_or(ERR_CONTEXT)?;
    if !instant_ok(observed) || observed.starts_with("0001-01-01T00:00:00") {
        return Err(ERR_CONTEXT);
    }
    let stamp = get_str(document, "sourceStamp").ok_or(ERR_CONTEXT)?;
    if stamp.len() > 128 || !stamp.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Err(ERR_CONTEXT);
    }
    if let Some(owner) = plan.get("owner")
        && get_str(owner, "kind") == Some("ticket")
        && (tickets.len() != 1
            || get_str(tickets.first().unwrap_or(&Value::Null), "key") != get_str(owner, "key"))
    {
        return Err(ERR_TICKET_MISMATCH);
    }
    Ok(())
}

pub(super) fn validate_catalogue_document(document: &Value) -> Local<()> {
    if !document.is_object()
        || get_str(document, "schema") != Some(CATALOGUE_SCHEMA)
        || int_default(document, "format", 1) != Some(1)
    {
        return Err(ERR_CATALOGUE_IDENTITY);
    }
    validate_resolution_keys_field(document)?;
    match document.get("catalogue") {
        Some(v) if v.is_object() => validate_catalogue(v),
        _ => Err(ERR_DOCUMENT_MISSING),
    }
}

pub(super) fn validate_catalogue_change(previous: &Value, next: &Value) -> Local<()> {
    validate_catalogue(previous)?;
    validate_catalogue(next)?;
    let previous_categories = get_array(previous, "categories").unwrap_or(EMPTY_ARR);
    let next_categories = get_array(next, "categories").unwrap_or(EMPTY_ARR);
    let previous_references = get_array(previous, "references").unwrap_or(EMPTY_ARR);
    let next_references = get_array(next, "references").unwrap_or(EMPTY_ARR);
    if previous_categories.iter().any(|old| {
        !next_categories
            .iter()
            .any(|new| get_str(new, "id") == get_str(old, "id"))
    }) || previous_references.iter().any(|old| {
        !next_references
            .iter()
            .any(|new| get_str(new, "id") == get_str(old, "id"))
    }) {
        return Err(ERR_ARCHIVE_ONLY);
    }
    Ok(())
}

pub(super) fn validate_material_change(
    previous: Option<&Value>,
    next: &Value,
    catalogue: &Value,
) -> Local<()> {
    validate_plan(next)?;
    validate_catalogue(catalogue)?;
    let Some(previous) = previous else {
        return validate_new_lines(next, catalogue);
    };
    if get_str(previous, "id") != get_str(next, "id")
        || get_str(previous.get("owner").unwrap_or(&Value::Null), "kind")
            != get_str(next.get("owner").unwrap_or(&Value::Null), "kind")
        || get_str(previous.get("owner").unwrap_or(&Value::Null), "key")
            != get_str(next.get("owner").unwrap_or(&Value::Null), "key")
        || str_default(
            previous.get("owner").unwrap_or(&Value::Null),
            "occurrenceKey",
            "",
        ) != str_default(
            next.get("owner").unwrap_or(&Value::Null),
            "occurrenceKey",
            "",
        )
    {
        return Err(ERR_OWNER_CHANGED);
    }
    let old_lines: BTreeMap<&str, &Value> = get_array(previous, "lines")
        .unwrap_or(EMPTY_ARR)
        .iter()
        .filter_map(|line| get_str(line, "id").map(|id| (id, line)))
        .collect();
    for line in get_array(next, "lines").unwrap_or(EMPTY_ARR) {
        if let Some(old) = get_str(line, "id").and_then(|id| old_lines.get(id)) {
            for field in ["referenceId", "code", "label", "category", "unit"] {
                if get_str(old, field) != get_str(line, field) {
                    return Err(ERR_LINE_IDENTITY);
                }
            }
        } else {
            validate_new_line(line, catalogue)?;
        }
    }
    Ok(())
}

fn validate_new_lines(next: &Value, catalogue: &Value) -> Local<()> {
    for line in get_array(next, "lines").unwrap_or(EMPTY_ARR) {
        validate_new_line(line, catalogue)?;
    }
    Ok(())
}

fn validate_new_line(line: &Value, catalogue: &Value) -> Local<()> {
    let reference_id = get_str(line, "referenceId").ok_or(ERR_CATALOGUE_CHANGED)?;
    let Some(reference) = reference_by_id(catalogue, reference_id) else {
        return Err(ERR_CATALOGUE_CHANGED);
    };
    let Some(category) =
        get_str(reference, "categoryId").and_then(|id| category_by_id(catalogue, id))
    else {
        return Err(ERR_CATALOGUE_CHANGED);
    };
    if bool_default(reference, "archived", false) == Some(true)
        || bool_default(category, "archived", false) == Some(true)
        || get_str(line, "code") != get_str(reference, "code")
        || get_str(line, "label") != get_str(reference, "label")
        || get_str(line, "category") != get_str(category, "name")
        || get_str(line, "unit") != str_default(reference, "unit", "piece")
    {
        return Err(ERR_CATALOGUE_CHANGED);
    }
    Ok(())
}

pub(super) fn defaults() -> Value {
    let categories: Vec<Value> = CATEGORIES
        .iter()
        .map(|(id, name)| json!({ "id": id, "name": name, "archived": false }))
        .collect();
    let references: Vec<Value> = REFERENCES
        .iter()
        .map(|(id, category, label, note, unit)| {
            json!({
                "id": id,
                "categoryId": category,
                "code": "",
                "label": label,
                "unit": unit,
                "note": note,
                "archived": false
            })
        })
        .collect();
    json!({ "schemaVersion": 1, "categories": categories, "references": references })
}

fn canonical_owner(owner: &Value) -> Local<Value> {
    validate_owner(owner)?;
    Ok(json!({
        "kind": get_str(owner, "kind").ok_or(ERR_OWNER)?,
        "key": get_str(owner, "key").ok_or(ERR_TEXT)?,
        "occurrenceKey": str_default(owner, "occurrenceKey", "").unwrap_or("")
    }))
}

pub(super) fn canonical_catalogue(catalogue: &Value) -> Local<Value> {
    validate_catalogue(catalogue)?;
    let categories: Vec<Value> = get_array(catalogue, "categories")
        .ok_or(ERR_BAD_CATALOGUE)?
        .iter()
        .map(|category| {
            Ok(json!({
                "id": get_str(category, "id").ok_or(ERR_IDENTIFIER)?,
                "name": get_str(category, "name").ok_or(ERR_TEXT)?,
                "archived": bool_default(category, "archived", false).unwrap_or(false)
            }))
        })
        .collect::<Local<Vec<_>>>()?;
    let references: Vec<Value> = get_array(catalogue, "references")
        .ok_or(ERR_BAD_CATALOGUE)?
        .iter()
        .map(|reference| {
            Ok(json!({
                "id": get_str(reference, "id").ok_or(ERR_IDENTIFIER)?,
                "categoryId": get_str(reference, "categoryId").ok_or(ERR_REFERENCE)?,
                "code": str_default(reference, "code", "").unwrap_or(""),
                "label": get_str(reference, "label").ok_or(ERR_TEXT)?,
                "unit": str_default(reference, "unit", "piece").unwrap_or("piece"),
                "note": str_default(reference, "note", "").unwrap_or(""),
                "archived": bool_default(reference, "archived", false).unwrap_or(false)
            }))
        })
        .collect::<Local<Vec<_>>>()?;
    Ok(json!({
        "schemaVersion": 1,
        "categories": categories,
        "references": references
    }))
}

fn canonical_line(line: &Value) -> Local<Value> {
    Ok(json!({
        "id": get_str(line, "id").ok_or(ERR_IDENTIFIER)?,
        "referenceId": get_str(line, "referenceId").ok_or(ERR_IDENTIFIER)?,
        "code": str_default(line, "code", "").unwrap_or(""),
        "label": get_str(line, "label").ok_or(ERR_TEXT)?,
        "category": str_default(line, "category", "").unwrap_or(""),
        "unit": str_default(line, "unit", "piece").unwrap_or("piece"),
        "quantity": milli_value(quantity_field(line, "quantity", 1000).ok_or(ERR_LINE)?),
        "reusable": bool_default(line, "reusable", false).unwrap_or(false),
        "preparedQuantity": milli_value(quantity_field(line, "preparedQuantity", 0).ok_or(ERR_LINE)?),
        "preparedBy": str_default(line, "preparedBy", "").unwrap_or(""),
        "note": str_default(line, "note", "").unwrap_or("")
    }))
}

pub(super) fn canonical_plan(plan: &Value) -> Local<Value> {
    validate_plan(plan)?;
    let lines: Vec<Value> = get_array(plan, "lines")
        .ok_or(ERR_LINES)?
        .iter()
        .map(canonical_line)
        .collect::<Local<Vec<_>>>()?;
    let participant_keys: Vec<Value> = get_array(plan, "participantKeys")
        .unwrap_or(EMPTY_ARR)
        .to_vec();
    let tour_ids: Vec<Value> = get_array(plan, "tourIds").unwrap_or(EMPTY_ARR).to_vec();
    Ok(json!({
        "schemaVersion": 1,
        "id": get_str(plan, "id").ok_or(ERR_PLAN_LINK)?,
        "owner": canonical_owner(plan.get("owner").ok_or(ERR_OWNER)?)?,
        "title": get_str(plan, "title").ok_or(ERR_TEXT)?,
        "siteId": str_default(plan, "siteId", "").unwrap_or(""),
        "siteName": str_default(plan, "siteName", "").unwrap_or(""),
        "address": str_default(plan, "address", "").unwrap_or(""),
        "contact": str_default(plan, "contact", "").unwrap_or(""),
        "plannedStart": match plan.get("plannedStart") {
            Some(Value::String(s)) => Value::String(s.clone()),
            _ => Value::Null
        },
        "plannedEnd": match plan.get("plannedEnd") {
            Some(Value::String(s)) => Value::String(s.clone()),
            _ => Value::Null
        },
        "state": str_default(plan, "state", "planned").unwrap_or("planned"),
        "participantKeys": participant_keys,
        "tourIds": tour_ids,
        "noMaterialsRequired": bool_default(plan, "noMaterialsRequired", false).unwrap_or(false),
        "lines": lines,
        "preparationNote": str_default(plan, "preparationNote", "").unwrap_or("")
    }))
}

// All callers use a validated plan or an observation projected from one.
pub(super) fn readiness(plan: &Value) -> &'static str {
    let state = str_default(plan, "state", "planned").unwrap_or("planned");
    if state != "planned" {
        return match state {
            "done" => "done",
            "cancelled" => "cancelled",
            _ => "planned",
        };
    }
    if bool_default(plan, "noMaterialsRequired", false).unwrap_or(false) {
        return "none";
    }
    let lines = get_array(plan, "lines").unwrap_or(EMPTY_ARR);
    if lines.is_empty() {
        return "unspecified";
    }
    if lines.iter().all(|line| {
        quantity_field(line, "quantity", 1000) == quantity_field(line, "preparedQuantity", 0)
    }) {
        return "ready";
    }
    if lines
        .iter()
        .any(|line| quantity_field(line, "preparedQuantity", 0).unwrap_or(0) > 0)
    {
        return "partial";
    }
    "to-prepare"
}

fn distinct_plans(source: &[&Value], include_closed: bool) -> Local<Vec<Value>> {
    let mut by_id: BTreeMap<String, Value> = BTreeMap::new();
    for (index, plan) in source.iter().enumerate() {
        if index + 1 > MAXIMUM_PLANS * 4 {
            return Err(ERR_SELECTION_TOO_LARGE);
        }
        let canonical = canonical_plan(plan)?;
        let id = get_str(&canonical, "id").unwrap_or("").to_owned();
        if let Some(old) = by_id.get(&id) {
            if old != &canonical {
                return Err(ERR_DISTINCT);
            }
        } else {
            by_id.insert(id, canonical);
        }
    }
    if by_id.len() > MAXIMUM_PLANS {
        return Err(ERR_TOO_MANY_PLANS);
    }
    let mut plans: Vec<Value> = by_id
        .into_values()
        .filter(|plan| include_closed || str_default(plan, "state", "planned") == Some("planned"))
        .collect();
    plans.sort_by(|a, b| {
        let order = match (a.get("plannedStart"), b.get("plannedStart")) {
            (Some(Value::String(x)), Some(Value::String(y))) => x.cmp(y),
            (None | Some(Value::Null), Some(Value::String(_))) => std::cmp::Ordering::Less,
            (Some(Value::String(_)), None | Some(Value::Null)) => std::cmp::Ordering::Greater,
            _ => std::cmp::Ordering::Equal,
        };
        order.then_with(|| {
            get_str(a, "id")
                .unwrap_or("")
                .cmp(get_str(b, "id").unwrap_or(""))
        })
    });
    Ok(plans)
}

fn format_quantity(q: i64) -> String {
    let n = q / 1000;
    if q % 1000 == 0 {
        return n.to_string();
    }
    format!("{n},{:03}", q % 1000)
        .trim_end_matches('0')
        .to_string()
}

pub(super) fn summarize(source: &[&Value], tour_id: &str) -> Local<Value> {
    let plans = distinct_plans(source, false)?;
    let states: Vec<&str> = plans.iter().map(|plan| readiness(plan)).collect();
    let mut entries: Vec<(&str, &Value, &Value)> = Vec::new();
    for plan in &plans {
        if let Some(Value::Array(lines)) = plan.get("lines") {
            for line in lines {
                if let Some(Value::String(plan_id)) = plan.get("id") {
                    entries.push((plan_id.as_str(), plan, line));
                }
            }
        }
    }
    let mut warnings: Vec<String> = Vec::new();
    let mut ids = BTreeSet::new();
    let mut grouped: BTreeMap<(String, String), Vec<usize>> = BTreeMap::new();
    for (index, (_, _, line)) in entries.iter().enumerate() {
        let id = s(line, "referenceId");
        ids.insert(id);
        grouped
            .entry((id.to_string(), s(line, "unit").to_string()))
            .or_default()
            .push(index);
    }
    if grouped.len() > ids.len() {
        warnings.push("Des unités différentes sont conservées pour une même référence ; les quantités sont présentées séparément.".into());
    }
    let mut materials: Vec<(String, String, String, String, Value)> = Vec::new();
    for ((reference_id, unit), indices) in grouped {
        let mut first_indices = indices.clone();
        first_indices.sort_by(|&a, &b| {
            (entries[a].0, get_str(entries[a].2, "id").unwrap_or(""))
                .cmp(&(entries[b].0, get_str(entries[b].2, "id").unwrap_or("")))
        });
        let first = entries[first_indices[0]].2;
        let total: i64 = indices
            .iter()
            .map(|&i| quantity_field(entries[i].2, "quantity", 1000).unwrap_or(0))
            .sum();
        let prepared: i64 = indices
            .iter()
            .map(|&i| quantity_field(entries[i].2, "preparedQuantity", 0).unwrap_or(0))
            .sum();
        let consumables: i64 = indices
            .iter()
            .filter(|&&i| !bool_default(entries[i].2, "reusable", false).unwrap_or(false))
            .map(|&i| quantity_field(entries[i].2, "quantity", 1000).unwrap_or(0))
            .sum();

        let mut reusable_groups = BTreeMap::<(String, String), Vec<usize>>::new();
        for &index in &indices {
            if !bool_default(entries[index].2, "reusable", false).unwrap_or(false) {
                continue;
            }
            let (_, plan, _) = entries[index];
            let tour_key = if !tour_id.is_empty() {
                tour_id.to_owned()
            } else {
                let tours = get_array(plan, "tourIds").unwrap_or(EMPTY_ARR);
                if tours.len() == 1 {
                    tours[0].as_str().ok_or(ERR_LIST)?.to_owned()
                } else {
                    entries[index].0.to_owned()
                }
            };
            let mut participants: Vec<String> = get_array(plan, "participantKeys")
                .unwrap_or(EMPTY_ARR)
                .iter()
                .filter_map(|value| value.as_str().map(str::to_owned))
                .collect();
            participants.sort_unstable();
            let team_key = participants.join("\n");
            reusable_groups
                .entry((tour_key, team_key))
                .or_default()
                .push(index);
        }
        let mut reusable = 0_i64;
        for group in reusable_groups.into_values() {
            let mut events: Vec<((i64, u32), i64)> = Vec::new();
            for index in group {
                let (_, plan, line) = entries[index];
                let quantity = quantity_field(line, "quantity", 1000).unwrap_or(0);
                let start = match plan.get("plannedStart") {
                    Some(Value::String(s)) => parse_instant(s),
                    _ => None,
                };
                let end = match plan.get("plannedEnd") {
                    Some(Value::String(s)) => parse_instant(s),
                    _ => None,
                };
                match (start, end) {
                    (Some(s), Some(e)) if e > s => {
                        events.push((s, quantity));
                        events.push((e, -quantity));
                    }
                    _ => reusable += quantity,
                }
            }
            events.sort_by(|a, b| a.0.cmp(&b.0).then_with(|| a.1.cmp(&b.1)));
            let mut live = 0_i64;
            let mut peak = 0_i64;
            for (_, change) in events {
                live += change;
                peak = peak.max(live);
            }
            reusable += peak;
        }

        let mut site_groups: Vec<(String, bool, String, i64)> = Vec::new();
        let mut positions = BTreeMap::new();
        for &index in &indices {
            let (_, plan, line) = entries[index];
            let site_id = str_default(plan, "siteId", "").unwrap_or("");
            let site_key = if !site_id.is_empty() {
                site_id.to_owned()
            } else {
                entries[index].0.to_owned()
            };
            let is_reusable = bool_default(line, "reusable", false).unwrap_or(false);
            let quantity = quantity_field(line, "quantity", 1000).unwrap_or(0);
            let position = *positions
                .entry((site_key.clone(), is_reusable))
                .or_insert_with(|| {
                    let name = s(plan, "siteName");
                    let title = if name.is_empty() {
                        s(plan, "title")
                    } else {
                        name
                    };
                    site_groups.push((site_key, is_reusable, title.into(), 0));
                    site_groups.len() - 1
                });
            site_groups[position].3 += quantity;
        }
        let site_needs: Vec<Value> = site_groups
            .iter()
            .map(|(_, reusable, label, sum)| {
                Value::String(format!(
                    "{label} · {}{}",
                    format_quantity(*sum),
                    if *reusable {
                        " réutilisable"
                    } else {
                        " consommable"
                    }
                ))
            })
            .collect();
        let plan_ids: Vec<Value> = {
            let mut ids: Vec<&str> = indices.iter().map(|&i| entries[i].0).collect();
            ids.sort_unstable();
            ids.dedup();
            ids.iter()
                .map(|id| Value::String((*id).to_owned()))
                .collect()
        };
        let category = get_str(first, "category").unwrap_or("").to_owned();
        let label = get_str(first, "label").unwrap_or("").to_owned();
        materials.push((
            category.clone(),
            label.clone(),
            reference_id.clone(),
            unit.clone(),
            json!({
                "referenceId": reference_id,
                "label": label,
                "code": get_str(first, "code").unwrap_or(""),
                "category": category,
                "unit": unit,
                "quantity": milli_value(total),
                "preparedQuantity": milli_value(prepared),
                "remainingQuantity": milli_value(total - prepared),
                "planIds": plan_ids,
                "loadQuantity": milli_value(consumables + reusable),
                "reusableQuantity": milli_value(reusable),
                "siteNeeds": site_needs
            }),
        ));
    }
    materials.sort_by(|a, b| {
        demo::vues::by_text(&a.0, &b.0)
            .then_with(|| demo::vues::by_text(&a.1, &b.1))
            .then_with(|| a.2.cmp(&b.2))
            .then_with(|| a.3.cmp(&b.3))
    });
    Ok(json!({
        "planCount": plans.len(),
        "unspecifiedCount": states.iter().filter(|state| **state == "unspecified").count(),
        "noMaterialsCount": states.iter().filter(|state| **state == "none").count(),
        "toPrepareCount": states.iter().filter(|state| **state == "to-prepare").count(),
        "partlyPreparedCount": states.iter().filter(|state| **state == "partial").count(),
        "readyCount": states.iter().filter(|state| **state == "ready").count(),
        "materials": materials.into_iter().map(|(_, _, _, _, value)| value).collect::<Vec<_>>(),
        "warnings": warnings
    }))
}
