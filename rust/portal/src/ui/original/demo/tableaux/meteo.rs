//! Thresholds belong to the calculated board, never to a key supplied by the editor.
use super::{
    INVALID, Local, Run, Source, Value, hash, indicateurs::metric, json, key, list, saved,
};
use std::collections::{BTreeMap, BTreeSet};

#[cfg(test)]
mod session;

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

fn field<'a>(
    a: &'a Value,
    k: &str,
    n: usize,
    default: &'a str,
    error: &'static str,
) -> Local<&'a str> {
    match &a[k] {
        Value::Null => Ok(default),
        Value::String(s) if s.encode_utf16().count() <= n => Ok(s),
        _ => Err(error),
    }
}

// 6.4 serializes whole-valued thresholds and counts without a decimal part.
// Keep unchanged rules stable over a save/restore cycle.
fn number(x: f64) -> Value {
    if x.fract() == 0.0 {
        json!(x as u64)
    } else {
        json!(x)
    }
}

fn policy(a: &Value) -> Local<Value> {
    let unit = field(a, "unit", 20, "count", "Champ texte invalide : unit")?;
    let base = field(
        a,
        "denominatorKey",
        40,
        "selection-active",
        "Champ texte invalide : denominatorKey",
    )?;
    let w = a
        .get("warningValue")
        .ok_or("Argument requis : warningValue")?
        .as_f64()
        .ok_or(BAD_NUMBER)?;
    let c = a
        .get("criticalValue")
        .ok_or("Argument requis : criticalValue")?
        .as_f64()
        .ok_or(BAD_NUMBER)?;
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
        json!({"unit":unit,"denominatorKey":base,"warningValue":number(w),"criticalValue":number(c),"lowerIsBetter":lower}),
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
        let id = field(a, "widgetId", 96, "", "Champ texte invalide : widgetId")?;
        let w = b["widgets"]
            .as_array_mut()
            .ok_or(INVALID)?
            .iter_mut()
            .find(|w| w["id"] == id)
            .ok_or("Widget introuvable dans ce calcul.")?;
        if w["kind"] != "metric" || w["presentation"] != "weather-volume" {
            return Err(BAD_WIDGET);
        }
        let scope = self.scopes.get(id).ok_or(BAD_WIDGET)?;
        let mode = field(a, "mode", 20, "selection", "Champ texte invalide : mode")?;
        if !matches!(mode, "selection" | "widget") {
            return Err("Choisissez cette sélection ou ce widget pour la portée des seuils.");
        }
        let mut rule = if remove { Value::Null } else { policy(a)? };
        if mode == "selection" {
            let target = scope_key(scope)?;
            let mut rules = Vec::new();
            for existing in list(&w["selectionThresholds"])? {
                if scope_key(&existing["scope"])? != target {
                    rules.push(existing.clone());
                }
            }
            if !remove {
                if rules.len() >= 64 {
                    return Err(MAX_RULES);
                }
                rule["scope"] = scope.clone();
                rules.push(rule);
            }
            w["selectionThresholds"] = Value::Array(rules);
        } else {
            if !remove && rule["unit"] != "percent" {
                return Err(
                    "Une règle réutilisable entre sélections doit utiliser des pourcentages et une base explicite.",
                );
            }
            w["weatherThresholdPolicy"] = rule;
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
    // Display order follows the user's choices. The canonical set is used
    // only for identifying this calculation, not for restoring navigation.
    let cross = list(&a["crossFilters"])?;
    run.weather.saved = saved::normalized(
        &json!({"focusKeys":list(&a["focusKeys"])?,"technicianKey":technician,"crossFilters":cross}),
    )?;
    let scoped = !focus.is_empty()
        || !technician.is_empty()
        || !cross.is_empty()
        || a["mine"] == true
        || !list(&a["technicianKeys"])?.is_empty()
        || matches!(
            run.group.as_str(),
            "business-weather" | "business-workspace"
        ) && !common.is_empty();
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
        let mut reason = if p["unit"] == "count" {
            "Seuils enregistrés pour cette sélection exacte.".to_owned()
        } else {
            String::new()
        };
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
                    reason = "La base est nulle ; aucun pourcentage n’est attribué.".into();
                    None
                }
                Some(_) if !subset => {
                    reason = "Cette base ne contient pas tous les tickets de l’indicateur, ou cet indicateur n’est pas un décompte de tickets ; le pourcentage est indisponible.".into();
                    None
                }
                Some(n) => Some(100.0 * numeric.len() as f64 / n as f64),
            };
        }
        let lower = p["lowerIsBetter"] != false;
        // A service-wide threshold is not a threshold for a subset, even
        // when filtering happens to leave the same number of active rows.
        // Only a matching selection or a reusable percentage can replace it.
        let neutral = scoped && effective.is_none();
        let stock = k == "active" && list(&w["filters"])?.is_empty();
        let (state, title) = if neutral {
            (
                "unknown",
                if stock {
                    "Périmètre filtré · seuil global non défini"
                } else {
                    "Périmètre filtré · seuil spécifique non défini"
                },
            )
        } else {
            crate::analytics::business::weather(
                value,
                p["warningValue"].as_f64(),
                p["criticalValue"].as_f64(),
                lower,
                d.ready(),
            )
        };
        let explanation = if neutral {
            if stock {
                "Aucun seuil global n’est défini pour ce périmètre filtré. Les seuils du service ou d’une équipe entière ne sont pas appliqués à un sous-ensemble."
            } else {
                "Le volume est calculé dans le périmètre sélectionné. Les seuils configurés pour l’indicateur complet ne sont pas réutilisés pour ce sous-ensemble."
            }.to_owned()
        } else if value.is_none() {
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
            "percentageReason":"Le pourcentage représente la part de ces tickets dans la base choisie.",
            "evaluation":effective.map(|_|json!({"unit":p["unit"],"evaluatedValue":value.map(number),"numerator":numeric.len(),"denominator":denominator,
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
        } else if neutral {
            for name in ["warningValue", "criticalValue", "targetValue"] {
                widget["settings"][name] = Value::Null;
            }
        }
        widget["content"]["volumeWeather"] = json!({"state":state,"title":if value.is_some(){title}else{"Pourcentage indisponible"},"explanation":explanation});
    }
    Ok(())
}
