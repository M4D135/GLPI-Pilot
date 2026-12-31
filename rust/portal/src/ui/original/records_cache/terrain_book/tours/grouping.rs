//! Keep only row positions in a plan. Re-read the same observation on export.
use super::*;
use glpi_pilot::copies::lists::{List, mapping};
mod handler;
pub(in crate::ui::original::records_cache::terrain_book) fn extension(
    path: &Path,
) -> Local<&'static str> {
    match path
        .extension()
        .and_then(|e| e.to_str())
        .unwrap_or_default()
        .to_ascii_lowercase()
        .as_str()
    {
        "csv" => Ok("csv"),
        "xlsx" => Ok("xlsx"),
        _ => Err("Choisissez une extension CSV ou XLSX."),
    }
}
pub(in crate::ui::original::records_cache::terrain_book) fn encode(
    table: &List,
    ext: &str,
) -> Local<Vec<u8>> {
    table.export(&(0..table.rows().len()).collect::<Vec<_>>(), ext)
}
#[cfg(test)]
mod tests;
use chrono::{NaiveDate, NaiveDateTime};
use glpi_pilot::context::technician_display;
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Copy, PartialEq, Eq)]
enum OrderKind {
    Alphabetical,
    Priorities,
    DueDates,
    Manual,
    Saved,
    Proximity,
}
impl OrderKind {
    fn label(self) -> &'static str {
        match self {
            OrderKind::Priorities => "Priorités actives décroissantes",
            OrderKind::DueDates => "Échéances actives les plus proches",
            OrderKind::Manual => "Ordre manuel",
            OrderKind::Saved => "Ordre mémorisé sur ce poste",
            OrderKind::Proximity => "Proximité indicative à vol d’oiseau",
            OrderKind::Alphabetical => "Ordre alphabétique",
        }
    }
}

#[derive(Clone)]
struct Stop {
    city_id: String,
    city_name: String,
    postal_code: String,
    latitude: Option<f64>,
    longitude: Option<f64>,
    rows: Vec<usize>,
    active_count: Option<usize>,
    high_priority_count: Option<usize>,
    overdue_count: Option<usize>,
    unknown_status_count: usize,
    priority_sample: usize,
    due_sample: usize,
    maximum_active_priority: Option<i64>,
    first_active_due: Option<NaiveDateTime>,
}
impl Stop {
    fn has_coords(&self) -> bool {
        has_coords(self.latitude, self.longitude)
    }
}

#[derive(Clone)]
struct Plan {
    revision: u64,
    technician_key: String,
    all_statuses: bool,
    scope_label: String,
    available: bool,
    message: String,
    stops: Vec<Stop>,
    selected: Vec<usize>,
    unlocated: Vec<usize>,
    ambiguous: Vec<usize>,
    unknown_status: Vec<usize>,
    excluded_completed: usize,
    source_complete: bool,
    grain: String,
    order: OrderKind,
    states: Vec<u64>,
}

#[derive(Default, Clone)]
pub(super) struct Projection {
    current: Option<Plan>,
    source: Option<(u64, String)>,
    preferences: Value,
}

fn has_coords(lat: Option<f64>, lon: Option<f64>) -> bool {
    lat.is_some_and(|v| v.is_finite() && (-90.0..=90.0).contains(&v))
        && lon.is_some_and(|v| v.is_finite() && (-180.0..=180.0).contains(&v))
}

fn is_active(code: u64) -> bool {
    (1..=4).contains(&code)
}

fn priority_value(v: &str) -> Option<i64> {
    Some(match mapping::norm(v).as_str() {
        "1" | "tres basse" | "very low" => 1,
        "2" | "basse" | "low" => 2,
        "3" | "moyenne" | "medium" => 3,
        "4" | "haute" | "high" => 4,
        "5" | "tres haute" | "very high" => 5,
        "6" | "majeure" | "major" => 6,
        _ => return None,
    })
}
fn parse_due(v: &str) -> Option<NaiveDateTime> {
    NaiveDateTime::parse_from_str(v, "%Y-%m-%dT%H:%M:%S")
        .ok()
        .or_else(|| {
            NaiveDate::parse_from_str(v, "%Y-%m-%d")
                .ok()
                .and_then(|d| d.and_hms_opt(0, 0, 0))
        })
}

fn state_of(row: &Value) -> u64 {
    row["cityState"].as_u64().unwrap_or(1)
}
fn assignee_matches(row: &Value, key: &str) -> bool {
    row["assignees"].as_array().is_some_and(|list| {
        list.iter()
            .any(|v| v.as_str().is_some_and(|t| t.to_uppercase() == key))
    })
}

fn num(v: &Value) -> Option<f64> {
    v.as_f64()
        .or_else(|| v.as_str().and_then(|s| s.trim().parse().ok()))
}

fn scope_key(key: &str, all: bool) -> String {
    format!(
        "{}{}",
        if key.is_empty() {
            "team:".to_owned()
        } else {
            format!("technician:{key}")
        },
        if all { "|all" } else { "|active" }
    )
}

fn distance_km(a: &Stop, b: &Stop) -> f64 {
    let (Some(la), Some(lo), Some(la2), Some(lo2)) =
        (a.latitude, a.longitude, b.latitude, b.longitude)
    else {
        return 0.0;
    };
    const R: f64 = std::f64::consts::PI / 180.0;
    let dlat = (la2 - la) * R;
    let dlon = (lo2 - lo) * R;
    let h =
        (dlat / 2.0).sin().powi(2) + (la * R).cos() * (la2 * R).cos() * (dlon / 2.0).sin().powi(2);
    6371.0
        * 2.0
        * h.clamp(0.0, 1.0)
            .sqrt()
            .atan2((1.0 - h.clamp(0.0, 1.0)).sqrt())
}

fn can_use(plan: &Plan) -> bool {
    plan.stops.len() > 1 && plan.stops.iter().all(Stop::has_coords)
}

fn straight_line(plan: &Plan) -> Option<f64> {
    if !can_use(plan) {
        return None;
    }
    Some(
        plan.stops
            .windows(2)
            .map(|w| distance_km(&w[0], &w[1]))
            .sum(),
    )
}

fn render(plan: &Plan, offset: usize, limit: usize) -> Value {
    let items = plan
        .stops
        .iter()
        .skip(offset)
        .take(limit)
        .enumerate()
        .map(|(i, stop)| {
            json!({
                "number": offset + i + 1,
                "cityId": stop.city_id,
                "cityName": stop.city_name,
                "postalCode": stop.postal_code,
                "count": stop.rows.len(),
                "activeCount": stop.active_count,
                "highPriorityCount": stop.high_priority_count,
                "overdueCount": stop.overdue_count,
                "unknownStatusCount": stop.unknown_status_count,
                "prioritySample": stop.priority_sample,
                "dueSample": stop.due_sample,
                "firstActiveDue": stop.first_active_due.map(|d| d.format("%Y-%m-%dT%H:%M:%S").to_string()),
                "latitude": stop.latitude,
                "longitude": stop.longitude
            })
        })
        .collect::<Vec<_>>();
    json!({
        "revision": plan.revision,
        "total": plan.stops.len(),
        "offset": offset,
        "limit": limit,
        "scopeLabel": plan.scope_label,
        "statusLabel": if plan.all_statuses { "Tous les statuts" } else { "Actifs reconnus uniquement" },
        "orderLabel": plan.order.label(),
        "available": plan.available,
        "message": plan.message,
        "tickets": plan.selected.len(),
        "unlocated": plan.unlocated.len(),
        "ambiguous": plan.ambiguous.len(),
        "unknownStatus": plan.unknown_status.len(),
        "completedExcluded": plan.excluded_completed,
        "sourceComplete": plan.source_complete,
        "grain": plan.grain,
        "straightLineDistanceKm": straight_line(plan),
        "canUseProximity": can_use(plan),
        "items": items
    })
}

fn page_plan(plan: &Plan, a: &Value) -> Local<Value> {
    let (offset, limit) = page(a)?;
    Ok(render(plan, offset, limit))
}

fn build_plan(
    ctx: &Context<'_>,
    src: &Source,
    key: &str,
    all: bool,
    today: NaiveDate,
) -> Local<Plan> {
    let found = !key.is_empty() && src.rows.iter().any(|r| assignee_matches(r, key));
    let scope_label = if key.is_empty() {
        "Toute l’équipe".to_owned()
    } else if let Some(name) = src.rows.iter().find_map(|r| {
        r["assignees"].as_array().and_then(|list| {
            list.iter().find_map(|v| {
                v.as_str()
                    .filter(|t| t.to_uppercase() == key)
                    .map(str::to_owned)
            })
        })
    }) {
        format!("Technicien · {name}")
    } else {
        format!("Technicien · {key}")
    };
    let available = key.is_empty() || src.assignee;
    let file = ctx.file.ok_or(source::MISSING)?;
    let fields = file.mapping.indices(native(file)?);
    let has_priority = fields.contains_key("priority");
    let has_due = fields.contains_key("due");
    let mut keys = BTreeSet::new();
    let distinct = fields.contains_key("id")
        && src.rows.iter().all(|r| {
            let id = s(r, "id").trim();
            !id.is_empty() && keys.insert(id.to_uppercase())
        });

    let mut selected = Vec::new();
    let mut unlocated = Vec::new();
    let mut ambiguous = Vec::new();
    let mut unknown_status = Vec::new();
    let mut excluded_completed = 0usize;
    let mut groups: Vec<(String, Vec<usize>)> = Vec::new();
    let mut positions: BTreeMap<String, usize> = BTreeMap::new();

    for (i, row) in src.rows.iter().enumerate() {
        if !key.is_empty() && !assignee_matches(row, key) {
            continue;
        }
        let code = row["code"].as_u64().unwrap_or(0);
        if code == 0 {
            unknown_status.push(i);
        }
        if !all && !is_active(code) {
            if matches!(code, 5 | 6) {
                excluded_completed += 1;
            }
            continue;
        }
        selected.push(i);
        let state = state_of(row);
        if state == 2 {
            ambiguous.push(i);
            continue;
        }
        let city_id = s(row, "cityId");
        if state != 0 || city_id.is_empty() {
            unlocated.push(i);
            continue;
        }
        if let Some(&pos) = positions.get(city_id) {
            groups[pos].1.push(i);
        } else {
            positions.insert(city_id.to_owned(), groups.len());
            groups.push((city_id.to_owned(), vec![i]));
        }
    }

    let cities: &[Value] = ctx.effective["cities"]
        .as_array()
        .map(Vec::as_slice)
        .unwrap_or(&[]);
    let city_map: BTreeMap<&str, &Value> = cities.iter().map(|c| (s(c, "id"), c)).collect();
    let mut stops = Vec::with_capacity(groups.len());
    for (city_id, indices) in groups {
        let active: Vec<usize> = indices
            .iter()
            .copied()
            .filter(|&i| is_active(src.rows[i]["code"].as_u64().unwrap_or(0)))
            .collect();
        let known = indices
            .iter()
            .filter(|&&i| src.rows[i]["code"].as_u64().unwrap_or(0) != 0)
            .count();
        let status_available = src.has_status && known > 0;
        let priorities: Vec<i64> = active
            .iter()
            .filter_map(|&i| priority_value(s(&src.rows[i], "priority")))
            .collect();
        let dues: Vec<NaiveDateTime> = active
            .iter()
            .filter_map(|&i| parse_due(s(&src.rows[i], "dueAt")))
            .collect();
        let high = active
            .iter()
            .filter(|&&i| priority_value(s(&src.rows[i], "priority")).is_some_and(|p| p >= 4))
            .count();
        let overdue = active
            .iter()
            .filter(|&&i| parse_due(s(&src.rows[i], "dueAt")).is_some_and(|d| d.date() < today))
            .count();
        let info = city_map.get(city_id.as_str()).ok_or(STALE)?;
        stops.push(Stop {
            city_id,
            city_name: s(info, "name").to_owned(),
            postal_code: s(info, "postalCode").to_owned(),
            latitude: num(&info["latitude"]),
            longitude: num(&info["longitude"]),
            rows: indices.clone(),
            active_count: status_available.then_some(active.len()),
            high_priority_count: (status_available
                && has_priority
                && (active.is_empty() || !priorities.is_empty()))
            .then_some(high),
            overdue_count: (status_available && has_due && (active.is_empty() || !dues.is_empty()))
                .then_some(overdue),
            unknown_status_count: indices.len() - known,
            priority_sample: priorities.len(),
            due_sample: dues.len(),
            maximum_active_priority: priorities.iter().max().copied(),
            first_active_due: dues.iter().min().copied(),
        });
    }
    stops.sort_by(|a, b| {
        a.city_name
            .to_lowercase()
            .cmp(&b.city_name.to_lowercase())
            .then_with(|| a.city_id.cmp(&b.city_id))
    });

    let message = if !available {
        "La colonne du technicien attribué est absente ou non reconnue. Ajoutez-la au relevé ou choisissez sa correspondance dans Réglages → Dashboard.".to_owned()
    } else if !key.is_empty() && !found {
        "Ce technicien n’apparaît pas dans les affectations du relevé. Aucun ticket ne lui est attribué dans ce périmètre.".to_owned()
    } else if !src.applied {
        src.message.clone()
    } else if !all && !src.has_status {
        "La colonne Statut n’est pas reconnue. Choisissez « Tous les statuts » pour préparer un plan sans filtrage d’état.".to_owned()
    } else if !all && selected.is_empty() && !unknown_status.is_empty() {
        "Aucun actif reconnu dans ce périmètre. Des statuts non classés restent accessibles séparément.".to_owned()
    } else {
        "Les étapes regroupent les villes confirmées du relevé. Un site sans commune reste disponible dans le panier pour créer une étape de tournée. Les affectations multiples restent visibles dans chaque tournée concernée ; les totaux par technicien ne s’additionnent pas.".to_owned()
    };

    Ok(Plan {
        revision: ctx.revision,
        technician_key: key.to_owned(),
        all_statuses: all,
        scope_label,
        available,
        message,
        stops,
        selected,
        unlocated,
        ambiguous,
        unknown_status,
        excluded_completed,
        source_complete: src.info["complete"] == true,
        grain: if distinct { "tickets" } else { "lignes" }.into(),
        order: OrderKind::Alphabetical,
        states: src.rows.iter().map(state_of).collect(),
    })
}

fn saved_ids(preferences: &Value, key: &str) -> Vec<String> {
    preferences
        .get("profiles")
        .and_then(Value::as_object)
        .and_then(|m| m.get(key))
        .and_then(|p| p.get("cityIds"))
        .and_then(Value::as_array)
        .map(|list| {
            list.iter()
                .filter_map(Value::as_str)
                .map(str::to_owned)
                .collect()
        })
        .unwrap_or_default()
}

fn apply_saved(stops: Vec<Stop>, ids: Vec<String>) -> Vec<Stop> {
    let order: BTreeMap<_, _> = ids.into_iter().enumerate().map(|(i, id)| (id, i)).collect();
    let mut stops = stops;
    stops.sort_by_key(|s| order.get(&s.city_id).copied().unwrap_or(usize::MAX));
    stops
}

fn sort_priorities(stops: &mut [Stop]) {
    stops.sort_by(|a, b| {
        b.maximum_active_priority
            .unwrap_or(-1)
            .cmp(&a.maximum_active_priority.unwrap_or(-1))
            .then_with(|| {
                b.high_priority_count
                    .map(|v| v as i64)
                    .unwrap_or(-1)
                    .cmp(&a.high_priority_count.map(|v| v as i64).unwrap_or(-1))
            })
            .then_with(|| {
                a.first_active_due
                    .unwrap_or(NaiveDateTime::MAX)
                    .cmp(&b.first_active_due.unwrap_or(NaiveDateTime::MAX))
            })
            .then_with(|| a.city_name.to_lowercase().cmp(&b.city_name.to_lowercase()))
            .then_with(|| a.city_id.cmp(&b.city_id))
    });
}

fn sort_due(stops: &mut [Stop]) {
    stops.sort_by(|a, b| {
        a.first_active_due
            .unwrap_or(NaiveDateTime::MAX)
            .cmp(&b.first_active_due.unwrap_or(NaiveDateTime::MAX))
            .then_with(|| {
                b.maximum_active_priority
                    .unwrap_or(-1)
                    .cmp(&a.maximum_active_priority.unwrap_or(-1))
            })
            .then_with(|| a.city_name.to_lowercase().cmp(&b.city_name.to_lowercase()))
            .then_with(|| a.city_id.cmp(&b.city_id))
    });
}

fn sort_proximity(mut stops: Vec<Stop>, first: &str) -> Local<Vec<Stop>> {
    if stops.len() <= 1 || stops.iter().any(|s| !s.has_coords()) {
        return Err(
            "Chaque étape doit disposer de coordonnées valides pour proposer un ordre à vol d’oiseau.",
        );
    }
    let Some(pos) = stops.iter().position(|s| s.city_id == first) else {
        return Err("Choisissez une étape de départ du plan. (Parameter 'firstCityId')");
    };
    let mut ordered = vec![stops.remove(pos)];
    while !stops.is_empty() {
        let last = ordered
            .last()
            .ok_or("Choisissez une étape de départ du plan. (Parameter 'firstCityId')")?;
        let mut best: Option<usize> = None;
        let mut best_dist = f64::INFINITY;
        for (idx, candidate) in stops.iter().enumerate() {
            let d = distance_km(last, candidate);
            if d < best_dist
                || (d == best_dist && best.is_some_and(|b| candidate.city_id < stops[b].city_id))
            {
                best = Some(idx);
                best_dist = d;
            }
        }
        let idx =
            best.ok_or("Choisissez une étape de départ du plan. (Parameter 'firstCityId')")?;
        ordered.push(stops.remove(idx));
    }
    Ok(ordered)
}

fn updated_ts(v: &Value) -> i64 {
    v.as_str()
        .and_then(|s| chrono::DateTime::parse_from_rfc3339(s).ok())
        .map(|d| d.timestamp())
        .unwrap_or(i64::MIN)
}

fn validate_preferences(p: &Value) -> Local<Value> {
    const INVALID: &str = "Les préférences d’ordre de tournée sont invalides.";
    const LIMIT: &str = "Une préférence d’ordre de tournée dépasse les limites autorisées.";
    if p.is_null() {
        return Ok(json!({"version": 1, "profiles": {}}));
    }
    if !p.is_object() || p.get("version").is_some_and(|v| v.as_i64() != Some(1)) {
        return Err(INVALID);
    }
    let profiles = p.get("profiles").cloned().unwrap_or(json!({}));
    let Some(obj) = profiles.as_object() else {
        return Err(INVALID);
    };
    if obj.len() > 128 {
        return Err(INVALID);
    }
    let mut out = serde_json::Map::new();
    for (k, v) in obj {
        if k.is_empty() || k.encode_utf16().count() > 450 || k.chars().any(char::is_control) {
            return Err(LIMIT);
        }
        let Some(ids) = v.get("cityIds").and_then(Value::as_array) else {
            return Err(LIMIT);
        };
        if ids.len() > 5000 {
            return Err(LIMIT);
        }
        let mut seen = BTreeSet::new();
        let mut dedup = Vec::new();
        for id in ids {
            let Some(s) = id.as_str() else {
                return Err(LIMIT);
            };
            if s.trim().is_empty()
                || s.encode_utf16().count() > 128
                || s.chars().any(char::is_control)
            {
                return Err(LIMIT);
            }
            if seen.insert(s.to_owned()) {
                dedup.push(Value::String(s.to_owned()));
            }
        }
        let mut profile = serde_json::Map::new();
        profile.insert("cityIds".into(), Value::Array(dedup));
        if let Some(u) = v.get("updatedUtc") {
            profile.insert("updatedUtc".into(), u.clone());
        }
        out.insert(k.clone(), Value::Object(profile));
    }
    Ok(json!({"version": 1, "profiles": Value::Object(out)}))
}

impl Projection {
    pub(super) fn cities(&self, revision: u64) -> Local<Vec<&str>> {
        let plan = self
            .current
            .as_ref()
            .filter(|p| p.revision == revision)
            .ok_or("Actualisez le regroupement des villes avant d’afficher sa carte.")?;
        Ok(plan.stops.iter().map(|p| p.city_id.as_str()).collect())
    }
    pub(super) fn create(
        &mut self,
        ctx: &Context<'_>,
        src: &Source,
        a: &Value,
        preferences: &Value,
        today: chrono::NaiveDate,
    ) -> Local<Value> {
        let order_raw = text(a, "order", 20)?;
        let order = if order_raw.is_empty() {
            "saved"
        } else {
            order_raw
        };
        let tech_input = text(a, "technician", 400)?;
        let all = flag(a, "allStatuses", false)?;
        let key = if tech_input.trim().is_empty() {
            String::new()
        } else {
            let display = technician_display(tech_input);
            if display.trim().is_empty() {
                String::new()
            } else {
                display.to_uppercase()
            }
        };
        if order == "current" {
            let plan = self
                .current
                .as_ref()
                .filter(|p| {
                    p.revision == ctx.revision && p.technician_key == key && p.all_statuses == all
                })
                .ok_or("Ordre de villes inconnu ou devenu périmé.")?;
            return page_plan(plan, a);
        }
        if !matches!(
            order,
            "saved" | "priority" | "due" | "alphabetical" | "proximity"
        ) {
            return Err("Ordre de villes inconnu ou devenu périmé.");
        }
        if order == "saved" {
            validate_preferences(preferences)?;
        }
        let mut plan = build_plan(ctx, src, &key, all, today)?;
        match order {
            "saved" => {
                plan.stops = apply_saved(plan.stops, saved_ids(preferences, &scope_key(&key, all)));
                plan.order = OrderKind::Saved;
            }
            "priority" => {
                sort_priorities(&mut plan.stops);
                plan.order = OrderKind::Priorities;
            }
            "due" => {
                sort_due(&mut plan.stops);
                plan.order = OrderKind::DueDates;
            }
            "proximity" => {
                let first = text(a, "firstCity", 40)?;
                plan.stops = sort_proximity(plan.stops, first)?;
                plan.order = OrderKind::Proximity;
            }
            _ => {}
        }
        let result = page_plan(&plan, a)?;
        self.current = Some(plan);
        Ok(result)
    }

    pub(super) fn change(&mut self, rev: u64, a: &Value) -> Local<Value> {
        let (offset, limit) = page(a)?;
        let city_id = text(a, "cityId", 40)?;
        let delta = a
            .get("delta")
            .and_then(Value::as_i64)
            .filter(|n| *n == -1 || *n == 1)
            .ok_or("Valeur numérique hors limites : delta")?;
        let plan = self
            .current
            .as_mut()
            .ok_or("Calculez d’abord le regroupement des villes sur le relevé courant.")?;
        if plan.revision != rev {
            return Err("Calculez d’abord le regroupement des villes sur le relevé courant.");
        }
        let index = plan
            .stops
            .iter()
            .position(|s| s.city_id == city_id)
            .ok_or("L’étape choisie n’appartient pas au plan. (Parameter 'cityId')")?;
        let dest = index as i64 + delta;
        if (0..plan.stops.len() as i64).contains(&dest) {
            plan.stops.swap(index, dest as usize);
        }
        plan.order = OrderKind::Manual;
        Ok(render(plan, offset, limit))
    }

    pub(super) fn save(&self, rev: u64, preferences: &Value) -> Local<(Value, Value)> {
        let plan = self
            .current
            .as_ref()
            .filter(|p| p.revision == rev)
            .ok_or("Calculez d’abord le regroupement des villes sur le relevé courant.")?;
        let mut prefs = validate_preferences(preferences)?;
        let key = scope_key(&plan.technician_key, plan.all_statuses);
        let city_ids: Vec<Value> = plan
            .stops
            .iter()
            .map(|s| Value::String(s.city_id.clone()))
            .collect();
        let profiles = prefs
            .get_mut("profiles")
            .and_then(Value::as_object_mut)
            .ok_or("Les préférences d’ordre de tournée sont invalides.")?;
        profiles.insert(
            key.clone(),
            json!({
                "cityIds": city_ids,
                "updatedUtc": team::stamp()
            }),
        );
        let mut entries: Vec<(String, Value)> = std::mem::take(profiles).into_iter().collect();
        entries.sort_by(|(ka, va), (kb, vb)| {
            let na = ka == &key;
            let nb = kb == &key;
            nb.cmp(&na)
                .then_with(|| updated_ts(&vb["updatedUtc"]).cmp(&updated_ts(&va["updatedUtc"])))
                .then_with(|| ka.cmp(kb))
        });
        entries.truncate(128);
        let mut rebuilt = serde_json::Map::new();
        for (k, v) in entries {
            rebuilt.insert(k, v);
        }
        prefs["profiles"] = Value::Object(rebuilt);
        validate_preferences(&prefs)?;
        Ok((json!({"saved": true, "cities": plan.stops.len()}), prefs))
    }

    fn export(&self, rev: u64, table: &List) -> Local<List> {
        let plan = self
            .current
            .as_ref()
            .filter(|p| p.revision == rev)
            .ok_or("Calculez d’abord le regroupement des villes sur le relevé courant.")?;
        let mut headers = vec![
            "Tournée · étape",
            "Tournée · ville",
            "Tournée · code postal",
            "Tournée · localisation",
            "Tournée · périmètre",
            "Tournée · statuts",
            "Tournée · ligne du relevé",
        ]
        .into_iter()
        .map(str::to_owned)
        .collect::<Vec<_>>();
        let mut used_titles: BTreeSet<String> = headers.iter().map(|h| h.to_lowercase()).collect();
        for h in &table.headers {
            let mut title = h.clone();
            let mut suffix = 2usize;
            while used_titles.contains(&title.to_lowercase()) {
                title = format!("{h} (source {suffix})");
                suffix += 1;
            }
            used_titles.insert(title.to_lowercase());
            headers.push(title);
        }

        fn add_row(
            plan: &Plan,
            table: &List,
            index: usize,
            order: &str,
            city: &str,
            postal: &str,
            state: &str,
        ) -> Vec<String> {
            let mut row = vec!["".to_owned(); table.headers.len() + 7];
            row[0] = order.to_owned();
            row[1] = city.to_owned();
            row[2] = postal.to_owned();
            row[3] = state.to_owned();
            row[4] = plan.scope_label.clone();
            row[5] = if plan.all_statuses {
                "Tous les statuts".to_owned()
            } else {
                "Actifs reconnus uniquement".to_owned()
            };
            row[6] = (index + 1).to_string();
            for (col, cell) in table
                .rows()
                .get(index)
                .map(Vec::as_slice)
                .unwrap_or(&[])
                .iter()
                .enumerate()
            {
                if 7 + col < row.len() {
                    row[7 + col] = cell.clone();
                }
            }
            row
        }

        let mut rows_out = Vec::with_capacity(plan.selected.len());
        for (order, stop) in plan.stops.iter().enumerate() {
            for &index in &stop.rows {
                rows_out.push(add_row(
                    plan,
                    table,
                    index,
                    &(order + 1).to_string(),
                    &stop.city_name,
                    &stop.postal_code,
                    "Ville confirmée",
                ));
            }
        }
        for &index in &plan.unlocated {
            let state = match plan.states.get(index).copied().unwrap_or(0) {
                3 => "Titre indisponible",
                4 => "Site reconnu · commune non renseignée",
                _ => "Non localisé",
            };
            rows_out.push(add_row(plan, table, index, "", "", "", state));
        }
        for &index in &plan.ambiguous {
            rows_out.push(add_row(
                plan,
                table,
                index,
                "",
                "",
                "",
                "Localisation ambiguë",
            ));
        }
        if rows_out.len() != plan.selected.len() {
            return Err("Le plan ne conserve pas exactement le périmètre sélectionné.");
        }
        List::from_snapshot(headers, rows_out)
    }
}
