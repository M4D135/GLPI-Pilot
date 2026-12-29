use super::*;
// Only fields that the native preferences engine can persist and validate.
// In particular, never import monitor coordinates from a different PC.
const FIELDS: &[&str] = &[
    "accent",
    "density",
    "colorVision",
    "followWindowsTheme",
    "followWindowsMotion",
    "highContrast",
    "reduceMotion",
    "focusMode",
    "navigationCollapsed",
    "onboardingCompleted",
    "navigationGroups",
    "frozenColumns",
    "navigationOrder",
    "hiddenNavigation",
    "pinnedNavigation",
    "navigationGroupOrder",
];
fn field<'a>(value: &'a Value, name: &str) -> Local<&'a Value> {
    value
        .as_object()
        .and_then(|m| m.iter().find(|(k, _)| k.eq_ignore_ascii_case(name)))
        .map(|(_, v)| v)
        .ok_or(INVALID)
}
pub(super) fn appearance(value: &Value) -> Value {
    let mut out = json!({});
    for &k in FIELDS {
        out[k] = value["interface"][k].clone()
    }
    json!({"theme":value["theme"],"zoom":value["interfaceZoomPercent"],"preferences":out})
}
pub(super) fn decode(raw: &[u8]) -> Local<Value> {
    if raw.is_empty() || raw.len() > LIMIT {
        return Err(INVALID);
    }
    let doc = bridge::configuration_document(std::str::from_utf8(raw).map_err(|_| INVALID)?)
        .ok_or(INVALID)?;
    if field(&doc, "Schema")? != "glpi-pilot.deployment" || field(&doc, "SchemaVersion")? != 1 {
        return Err(INVALID);
    }
    let version = field(&doc, "AppVersion")?.as_str().ok_or(INVALID)?;
    if !(2..=4).contains(&version.split('.').count())
        || version
            .split('.')
            .any(|p| p.parse::<i32>().map_or(true, |v| v < 0))
    {
        return Err(INVALID);
    }
    for key in [
        "Options",
        "Library",
        "Assistant",
        "Settings",
        "UpdatePolicy",
    ] {
        if !field(&doc, key)?.is_object() {
            return Err(INVALID);
        }
    }
    let policy = field(&doc, "UpdatePolicy")?;
    if !field(policy, "RequireSignature")?.is_boolean()
        || !field(policy, "TrustedPublisherSha256")?.is_string()
    {
        return Err(INVALID);
    }
    let settings = field(&doc, "Settings")?;
    let interface = field(settings, "Interface")?;
    let mut prefs = json!({});
    for &k in FIELDS {
        prefs[k] = field(interface, k)?.clone()
    }
    let choice = json!({"theme":field(settings,"Theme")?,"zoom":field(settings,"InterfaceZoomPercent")?,"preferences":prefs});
    let mut target = preferences::defaults();
    preferences::apply(&mut target, &choice)?;
    if appearance(&target) != choice {
        return Err(INVALID);
    }
    Ok(choice)
}
pub(super) fn parts(value: &Value) -> Value {
    let count = |v: &Value| v.as_array().map_or(0, Vec::len);
    let defaults = preferences::defaults();
    let stock = defaults["queries"]["queries"].as_array();
    let extra = value["queries"]["queries"]
        .as_array()
        .into_iter()
        .flatten()
        .filter(|q| {
            q["id"].is_string() && !stock.is_some_and(|s| s.iter().any(|d| d["id"] == q["id"]))
        })
        .count();
    let dash = &value["dashboard"];
    let sites = &value["cities"];
    let part = |key: &str, label: &str, n: usize, detail: &str| json!({"key":key,"label":label,"count":n,"detail":detail,"selected":n>0&&key!="instructions"});
    json!([
        part(
            "places",
            "Lieux et communes",
            count(&sites["sites"]) + count(&sites["cities"]),
            "Avec leurs adresses, contacts et coordonnées."
        ),
        part(
            "boards",
            "Tableaux et règles du service",
            count(&dash["layout"]["boards"])
                + count(&dash["business"]["weatherRules"])
                + count(&dash["priorityRules"]),
            "Sans votre tableau personnel ni vos favoris."
        ),
        part(
            "queries",
            "Requêtes ajoutées",
            extra,
            "Celles fournies avec l’application y sont déjà."
        ),
        part("folder", "Dossier commun", 0, "Non exporté par ce client."),
        part(
            "updates",
            "Dossier des mises à jour",
            0,
            "Non exporté par ce client."
        ),
        part(
            "instructions",
            "Consignes des chats",
            0,
            "Non exportées par ce client."
        )
    ])
}
