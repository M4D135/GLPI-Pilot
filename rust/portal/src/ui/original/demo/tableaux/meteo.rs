//! Thresholds belong to the calculated board, never to a key supplied by the editor.
use super::{
    INVALID, Local, Run, Source, Value, check_selection, hash, indicateurs::metric, json, key, list,
};
use std::collections::{BTreeMap, BTreeSet};

const BAD_WIDGET: &str = "Choisissez un widget météo applicable au périmètre courant.";
const BAD_UNIT: &str =
    "Les seuils demandent une unité valide, une base explicite et des pourcentages de 0 à 100.";
const BAD_NUMBER: &str = "Les objectifs et seuils doivent être des nombres finis entre 0 et 1 000 000 000 000 ; l’objectif doit être strictement positif.";
const BAD_ORDER: &str =
    "Le seuil critique doit être au-delà du seuil d’avertissement dans le sens défavorable choisi.";
const MAX_RULES: &str = "Un widget accepte au maximum 64 jeux de seuils par sélection.";
const BASES: [(&str, &str); 4] = [
    (
        "selection-active",
        "Tickets actifs de la sélection (avant filtres du widget)",
    ),
    (
        "selection-total",
        "Tous les tickets de la sélection (avant filtres du widget)",
    ),
    ("source-active", "Tickets actifs de la source entière"),
    ("source-total", "Tous les tickets de la source entière"),
];

fn policy(a: &Value) -> Local<Value> {
    let unit = a
        .get("unit")
        .map_or(Some("count"), Value::as_str)
        .ok_or(BAD_UNIT)?;
    let base = a
        .get("denominatorKey")
        .map_or(Some("selection-active"), Value::as_str)
        .ok_or(BAD_UNIT)?;
    let w = a["warningValue"].as_f64().ok_or(BAD_NUMBER)?;
    let c = a["criticalValue"].as_f64().ok_or(BAD_NUMBER)?;
    let lower = a
        .get("lowerIsBetter")
        .map_or(Some(true), Value::as_bool)
        .ok_or(BAD_ORDER)?;
    if !matches!(unit, "count" | "percent")
        || !(BASES.iter().any(|(k, _)| *k == base) || base == "selection-sample")
        || unit == "percent" && [w, c].iter().any(|n| !(0.0..=100.0).contains(n))
    {
        return Err(BAD_UNIT);
    }
    if [w, c].iter().any(|n| !(0.0..=1e12).contains(n)) {
        return Err(BAD_NUMBER);
    }
    if (lower && c < w) || (!lower && c > w) {
        return Err(BAD_ORDER);
    }
    Ok(
        json!({"unit":unit,"denominatorKey":base,"warningValue":w,"criticalValue":c,"lowerIsBetter":lower}),
    )
}
pub(super) fn validate_widget(widget: &Value) -> Local<()> {
    if !widget["weatherThresholdPolicy"].is_null() {
        policy(&widget["weatherThresholdPolicy"])?;
    }
    let rules = list(&widget["selectionThresholds"])?;
    if rules.len() > 64 {
        return Err(MAX_RULES);
    }
    let mut keys = BTreeSet::new();
    for rule in rules {
        policy(rule)?;
        let scope = &rule["scope"];
        if !keys.insert(scope_key(scope)?) {
            return Err("Deux jeux de seuils désignent la même sélection.");
        }
    }
    Ok(())
}

#[derive(Default, Clone)]
pub(super) struct Selection {
    saved: Value,
    scopes: BTreeMap<String, Value>,
}
impl Selection {
    pub(super) fn update(&self, b: &mut Value, a: &Value, remove: bool) -> Local<()> {
        let id = key(&a["widgetId"])?;
        let w = b["widgets"]
            .as_array_mut()
            .ok_or(INVALID)?
            .iter_mut()
            .find(|w| w["id"] == id)
            .ok_or("Widget introuvable dans ce calcul.")?;
        let scope = self.scopes.get(id).ok_or(BAD_WIDGET)?;
        let mut rule = if remove { Value::Null } else { policy(a)? };
        match a.get("mode").map_or(Some("selection"), Value::as_str) {
            Some("selection") => {
                let mut rules = list(&w["selectionThresholds"])?.to_vec();
                let target = scope_key(scope)?;
                let mut retained = Vec::new();
                for existing in rules {
                    if scope_key(&existing["scope"])? != target {
                        retained.push(existing);
                    }
                }
                rules = retained;
                if !remove {
                    if rules.len() >= 64 {
                        return Err(MAX_RULES);
                    }
                    rule["scope"] = scope.clone();
                    rules.push(rule);
                }
                w["selectionThresholds"] = Value::Array(rules);
            }
            Some("widget") => {
                if !remove && rule["unit"] != "percent" {
                    return Err(
                        "Une règle réutilisable entre sélections doit utiliser des pourcentages et une base explicite.",
                    );
                }
                w["weatherThresholdPolicy"] = rule;
            }
            _ => return Err("Choisissez cette sélection ou ce widget pour la portée des seuils."),
        }
        b["savedSelection"] = self.saved.clone();
        Ok(())
    }
}

fn strings(v: &Value) -> Local<BTreeSet<&str>> {
    list(v)?.iter().map(|x| x.as_str().ok_or(INVALID)).collect()
}
use super::saved::canonical;
fn scope_key(scope: &Value) -> Local<String> {
    let digest = |value: &Value| {
        value
            .as_str()
            .is_some_and(|s| s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit()))
    };
    if scope["version"] != 1
        || scope["kind"] != "metric"
        || !digest(&scope["sourceIdentity"])
        || !digest(&scope["interpretationIdentity"])
        || scope["sourceKey"]
            .as_str()
            .is_none_or(|v| v.trim().is_empty() || v.encode_utf16().count() > 120)
        || scope
            .get("technicianKey")
            .is_some_and(|v| v.as_str().is_none_or(|v| v.encode_utf16().count() > 300))
    {
        return Err(INVALID);
    }
    hash(
        &json!({"version":1,"kind":"metric","sourceIdentity":scope["sourceIdentity"],"interpretationIdentity":scope["interpretationIdentity"],"sourceKey":scope["sourceKey"],"technicianKey":scope["technicianKey"].as_str().unwrap_or_default(),
        "commonFilters":canonical(list(&scope["commonFilters"])?)?,
        "widgetFilters":canonical(list(&scope["widgetFilters"])?)?}),
    )
}
fn sample(k: &str) -> Option<&'static str> {
    match k {
        "high" => Some("Tickets actifs de la sélection dont la priorité est reconnue"),
        "old" => Some("Tickets actifs de la sélection avec une date d’ouverture exploitable"),
        "stale" => Some(
            "Tickets actifs de la sélection avec une date de modification exploitable et cohérente",
        ),
        "overdue" => Some("Tickets actifs de la sélection avec une date d’échéance exploitable"),
        _ => None,
    }
}
fn members(d: &Source, rows: &[usize], k: &str) -> Local<BTreeSet<usize>> {
    rows.iter()
        .copied()
        .filter_map(|i| match metric(d, i, k) {
            Ok(true) => Some(Ok(i)),
            Ok(false) => None,
            Err(e) => Some(Err(e)),
        })
        .collect()
}
pub(super) fn project(
    d: &Source,
    run: &mut Run,
    a: &Value,
    common: &[Value],
    widgets: &mut [Value],
) -> Local<()> {
    if !d.supports("active") {
        return Ok(());
    }
    let focus = strings(&a["focusKeys"])?;
    let technician = a["technicianKey"].as_str().unwrap_or("");
    run.weather.saved = json!({"focusKeys":focus,"technicianKey":technician,"crossFilters":list(&a["crossFilters"])?});
    check_selection(&run.weather.saved)?;
    let interpretation = hash(&json!({"columns":d.mapped,"mapping":d.interpretation()}))?;

    let identity = hash(
        &json!({"source":if d.demo.is_some(){"glpi-pilot-demo-v1"}else{d.instance},"focus":focus,"mine":(a["mine"]==true).then_some(d.identity),
        "technicians":strings(&a["technicianKeys"])?}),
    )?;
    let source = (0..d.table.rows().len()).collect::<Vec<_>>();
    let active = members(d, &run.rows, "active")?;
    let all_active = members(d, &source, "active")?;
    let totals = [active.len(), run.rows.len(), all_active.len(), source.len()];
    for widget in widgets {
        let w = &widget["settings"];
        if w["kind"] != "metric"
            || w["presentation"] != "weather-volume"
            || widget["available"] != true
        {
            continue;
        }
        let k = w["sourceKey"].as_str().ok_or(INVALID)?;
        if k.contains(':') || widget["content"]["unit"] != "tickets" {
            continue;
        }
        validate_widget(w)?;
        let id = key(&w["id"])?;
        let scope = json!({"version":1,"kind":"metric","sourceIdentity":identity,"interpretationIdentity":interpretation,
            "sourceKey":k,"technicianKey":technician,"commonFilters":common,"widgetFilters":list(&w["filters"])?});
        let wanted = scope_key(&scope)?;
        let mut selected = None;
        for rule in list(&w["selectionThresholds"])? {
            if scope_key(&rule["scope"])? == wanted {
                selected = Some(rule);
                break;
            }
        }
        let reusable = &w["weatherThresholdPolicy"];
        let effective = selected.or_else(|| (!reusable.is_null()).then_some(reusable));
        let current = selected.unwrap_or(&Value::Null);
        let p = effective.unwrap_or(w);
        let numeric = members(d, run.scope(&json!({"widgetId":id}))?, k)?;
        let mut bases = BASES
            .iter()
            .zip(totals)
            .map(|((key, label), n)| json!({"key":key,"label":label,"available":n>0}))
            .collect::<Vec<_>>();
        let mut suggested = match k {
            "active" if list(&w["filters"])?.is_empty() => "source-active",
            "total" | "closed" | "resolved" => "selection-total",
            _ => "selection-active",
        };
        let eligible: BTreeSet<_> = active
            .iter()
            .copied()
            .filter(|&i| d.eligible(i, k))
            .collect();
        if let Some(label) = sample(k) {
            bases.push(
                json!({"key":"selection-sample","label":label,"available":!eligible.is_empty()}),
            );
            suggested = "selection-sample";
        }
        let mut value = Some(numeric.len() as f64);
        let mut reason = String::new();
        let mut denominator = None;
        let mut caption = "";
        if p["unit"] == "percent" {
            let base = p["denominatorKey"].as_str().ok_or(INVALID)?;
            let subset = if base == "selection-sample" {
                caption =
                    sample(k).unwrap_or("Population évaluable indisponible pour cet indicateur");
                if sample(k).is_some() {
                    denominator = Some(eligible.len());
                }
                numeric.is_subset(&eligible)
            } else {
                let pos = BASES
                    .iter()
                    .position(|(key, _)| *key == base)
                    .ok_or(INVALID)?;
                denominator = Some(totals[pos]);
                caption = BASES[pos].1;
                match pos {
                    0 => numeric.is_subset(&active),
                    2 => numeric.is_subset(&all_active),
                    _ => true,
                }
            };
            value = match denominator {
                None => {
                    reason =
                        "Cet indicateur ne définit pas de population évaluable pour cette base."
                            .into();
                    None
                }
                Some(0) => {
                    reason = "La base est nulle. Aucun pourcentage ne peut être calculé.".into();
                    None
                }
                Some(_) if !subset => {
                    reason = "La base ne contient pas tous les tickets de l’indicateur.".into();
                    None
                }
                Some(n) => Some(100.0 * numeric.len() as f64 / n as f64),
            };
        }
        let lower = p["lowerIsBetter"] != false;
        let (state, title) = crate::analytics::business::weather(
            value,
            p["warningValue"].as_f64(),
            p["criticalValue"].as_f64(),
            lower,
            d.ready(),
        );
        let explanation = if value.is_none() {
            reason.clone()
        } else {
            format!(
                "{} · Les seuils sont franchis uniquement pour une valeur strictement {} au seuil.",
                if p["unit"] == "percent" {
                    caption
                } else {
                    "Nombre de tickets"
                },
                if lower { "supérieure" } else { "inférieure" }
            )
        };
        let details = json!({"key":wanted,"configured":selected.is_some(),"canEdit":true,
            "scopeDescription":format!("{} · {} · {} tickets avant les filtres du widget", if d.test {"Simulation"} else if d.cached {"Cache local"}else{"Fichier local"},widget["scopeLabel"].as_str().unwrap_or("Sélection"),run.rows.len()),
            "policy":reusable, "effectivePolicy":effective,"unit":current["unit"].as_str().unwrap_or("count"),
            "lowerIsBetter":current["lowerIsBetter"].as_bool().unwrap_or(w["lowerIsBetter"]!=false),
            "denominatorKey":current["denominatorKey"].as_str().unwrap_or("selection-active"),"warningValue":current["warningValue"],"criticalValue":current["criticalValue"],
            "denominators":bases,"recommendedDenominatorKey":suggested,"percentageAvailable":true,
            "evaluation":effective.map(|_|json!({"unit":p["unit"],"evaluatedValue":value,"numerator":numeric.len(),"denominator":denominator,
                "denominatorLabel":caption,"mode":if selected.is_some(){"selection"}else{"widget"},"reason":reason}))});
        let display = effective.cloned();
        run.weather.scopes.insert(id.to_owned(), scope);
        widget["weatherSelection"] = details;
        if let Some(rule) = display {
            let settings = &mut widget["settings"];
            for key in ["warningValue", "criticalValue", "lowerIsBetter"] {
                settings[key] = rule[key].clone();
            }
            settings["targetValue"] = Value::Null;
        }
        widget["content"]["volumeWeather"] = json!({"state":state,"title":if value.is_some(){title}else{"Pourcentage indisponible"},"explanation":explanation});
    }
    Ok(())
}
