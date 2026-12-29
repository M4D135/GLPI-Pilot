//! Carte des tickets sur les données de démonstration.
use super::*;
use std::collections::{BTreeMap, BTreeSet};
use std::time::{Duration, Instant};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "maps.workspace.get",
    "maps.workspace.rows",
    "maps.workspace.search",
    "maps.workspace.select",
    "maps.workspace.copyIds",
    "maps.workspace.tour.preview",
    "maps.workspace.tour.apply",
];

const LIMIT: usize = 2000;
const VIEW_STALE: &str = "La carte a expiré. Actualisez son périmètre.";
const REV_STALE: &str =
    "Le relevé ou ses règles ont changé. Actualisez la carte avant de poursuivre.";
const SITE_THRESHOLD: u64 = 3;

#[derive(Clone)]
struct Person {
    key: String,
    name: String,
    count: usize,
}

#[derive(Clone)]
struct TicketInfo {
    row: usize,
    id: String,
    title: String,
    status: String,
    type_: String,
    priority: String,
    due: String,
    place_key: String,
    place: Value,
    kind: String,
    located: bool,
    review: bool,
    technicians: Vec<Person>,
    is_override: bool,
}

#[derive(Clone)]
struct LocationInfo {
    key: String,
    place: Value,
    kind: String,
    count: usize,
    review_count: usize,
    unassigned_count: Option<usize>,
    technicians: Vec<Person>,
    rows: Vec<usize>,
}

#[derive(Clone)]
struct TourPreviewInfo {
    token: String,
    selection_version: usize,
    planning_version: u64,
    tour: tours::Tour,
}

struct View {
    token: String,
    revision: u64,
    fingerprint: String,
    created: Instant,
    tickets: Vec<TicketInfo>,
    locations: Vec<LocationInfo>,
    selected: BTreeSet<usize>,
    selection_version: usize,
    tour_preview: Option<TourPreviewInfo>,
}

#[derive(Default)]
pub(super) struct Cartes {
    views: BTreeMap<String, View>,
}

fn flag(a: &Value, key: &str, default: bool) -> Local<bool> {
    match a.get(key) {
        None => Ok(default),
        Some(v) => v.as_bool().ok_or(BAD),
    }
}

fn strings(a: &Value, name: &str, maximum: usize, width: usize) -> Local<Vec<String>> {
    match a.get(name) {
        None => Ok(Vec::new()),
        Some(Value::Array(items)) => {
            if items.len() > maximum {
                return Err("Trop de valeurs dans la sélection.");
            }
            let mut out = Vec::new();
            for item in items {
                let s = item
                    .as_str()
                    .ok_or("Une sélection de la carte est invalide. Rechargez les choix.")?;
                if s.trim().is_empty() || s.chars().count() > width {
                    return Err("Une sélection de la carte est invalide. Rechargez les choix.");
                }
                if !out.iter().any(|v| v == s) {
                    out.push(s.to_owned());
                }
            }
            Ok(out)
        }
        Some(_) => Err("Une sélection de la carte est invalide. Rechargez les choix."),
    }
}

fn page(a: &Value) -> Local<(usize, usize)> {
    let num = |k: &str, default: usize, max: usize| -> Local<usize> {
        match a.get(k) {
            None => Ok(default),
            Some(v) => v
                .as_u64()
                .filter(|n| *n <= max as u64)
                .map(|n| n as usize)
                .ok_or(BAD),
        }
    };
    let offset = num("offset", 0, 1_000_000)?;
    let limit = num("limit", 50, 200)?;
    if limit == 0 {
        return Err(BAD);
    }
    Ok((offset, limit))
}

fn contains_ci(hay: &str, needle: &str) -> bool {
    if needle.is_empty() {
        true
    } else {
        hay.to_uppercase().contains(&needle.to_uppercase())
    }
}

fn status_code(s: &str) -> Option<u64> {
    match s {
        "Nouveau" => Some(1),
        "En attente" => Some(4),
        _ if s.starts_with("En cours") && s.contains("planifié") => Some(3),
        _ if s.starts_with("En cours") && s.contains("attribué") => Some(2),
        _ if s == "En cours" => Some(2),
        _ => None,
    }
}

fn is_known_status(s: &str) -> bool {
    status_code(s).is_some() || matches!(s, "Résolu" | "Clos")
}

fn site_place(loc: Location) -> Value {
    let p = loc.point();
    json!({
        "id": format!("site:{}", loc.site_id()),
        "label": loc.name(),
        "address": "Adresse fictive de démonstration",
        "precision": "Coordonnées du site",
        "latitude": p.lat,
        "longitude": p.lon
    })
}

fn city_place(loc: Location) -> Value {
    let p = loc.point();
    json!({
        "id": format!("city:{}", loc.city_id()),
        "label": loc.city(),
        "address": "",
        "precision": "Repère de commune · pas une adresse de site",
        "latitude": p.lat,
        "longitude": p.lon
    })
}

fn unknown_place(kind: &str) -> Value {
    let label = match kind {
        "ambiguous" => "Localisation ambiguë",
        "title-unavailable" => "Localisation non renseignée",
        _ => "Lieu non reconnu",
    };
    json!({
        "id": format!("unknown:{kind}"),
        "label": label,
        "address": "",
        "precision": "Localisation à vérifier dans le référentiel de démonstration.",
        "latitude": Value::Null,
        "longitude": Value::Null
    })
}

fn located_place(place: &Value) -> bool {
    match (place["latitude"].as_f64(), place["longitude"].as_f64()) {
        (Some(lat), Some(lon)) => lat.abs() <= 90. && lon.abs() <= 180.,
        _ => false,
    }
}

fn ticket_value(t: &TicketInfo) -> Value {
    json!({
        "rowIndex": t.row,
        "id": t.id,
        "title": t.title,
        "status": t.status,
        "type": t.type_,
        "priority": t.priority,
        "due": t.due,
        "placeKey": t.place_key,
        "placeLabel": t.place["label"],
        "locationKind": t.kind,
        "located": t.located,
        "locationReview": t.review,
        "assignmentKnown": true,
        "technicians": t.technicians.iter().map(|p| json!({"key": p.key, "name": p.name, "count": p.count})).collect::<Vec<_>>(),
        "isOverride": t.is_override
    })
}

impl Demo {
    pub(in crate::ui::original) fn cartes(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
        token: Option<String>,
    ) -> Local<Value> {
        match op {
            "maps.workspace.get" => self.cartes_get(a, rev, token.ok_or(VIEW_STALE)?),
            "maps.workspace.rows" => self.cartes_rows(a, rev),
            "maps.workspace.search" => self.cartes_search(a, rev),
            "maps.workspace.select" => self.cartes_select(a, rev),
            "maps.workspace.copyIds" => self.cartes_copy_ids(a, rev),
            "maps.workspace.tour.preview" => self.cartes_tour_preview(a, rev),
            "maps.workspace.tour.apply" => self.cartes_tour_apply(a, rev),
            _ => Err(BAD),
        }
    }

    fn cart_fingerprint(&self) -> Local<String> {
        let bytes = serde_json::to_vec(&(
            self.location_stamp()?,
            self.table.rows(),
            &self.people.identity,
        ))
        .map_err(|_| BAD)?;
        Ok(crate::document::hash(bytes))
    }
    fn cartes_locate(&self, r: &[String]) -> (Value, String, bool, bool) {
        match self.terrain.at(r) {
            Ok((loc, manual)) => {
                if loc.city_only {
                    (city_place(loc), "city".to_string(), false, manual)
                } else {
                    (site_place(loc), "site".to_string(), false, manual)
                }
            }
            Err(_) => (
                unknown_place("unmatched"),
                "unmatched".to_string(),
                true,
                false,
            ),
        }
    }

    fn cartes_require(&self, a: &Value, rev: u64) -> Local<String> {
        let token = field(a, "token", 40)?;
        if token.is_empty() {
            return Err(VIEW_STALE);
        }
        let view = self.terrain.cartes.views.get(token).ok_or(VIEW_STALE)?;
        if view.created.elapsed() >= Duration::from_secs(1800)
            || view.revision != rev
            || view.fingerprint != self.cart_fingerprint()?
        {
            return Err(REV_STALE);
        }
        Ok(token.to_owned())
    }

    fn cartes_get(&mut self, a: &Value, rev: u64, token: String) -> Local<Value> {
        if a.get("revision").is_some() && a["revision"] != rev {
            return Err(REV_STALE);
        }
        let type_raw = field(a, "type", 20)?;

        let type_ = if type_raw.is_empty() { "all" } else { type_raw };
        if !matches!(type_, "all" | "incident" | "request" | "unknown") {
            return Err("Type de ticket inconnu.");
        }
        let include_empty = flag(a, "includeEmptySites", false)?;
        let focus_keys = strings(a, "focusKeys", 64, 1200)?;
        let technician_keys = strings(a, "technicianKeys", 64, 400)?;
        let mine = flag(a, "mine", false)?;
        let status_codes: BTreeSet<u64> = if let Some(v) = a.get("statusCodes") {
            let arr = v
                .as_array()
                .ok_or("Choisissez au moins un des quatre statuts actifs.")?;
            if arr.is_empty() || arr.len() > 4 {
                return Err("Choisissez au moins un des quatre statuts actifs.");
            }
            let mut set = BTreeSet::new();
            for item in arr {
                let c = item
                    .as_u64()
                    .filter(|n| (1..=4).contains(n))
                    .ok_or("Choisissez au moins un des quatre statuts actifs.")?;
                set.insert(c);
            }
            set
        } else {
            BTreeSet::from([1, 2, 3, 4])
        };
        let visit_date = if a.get("visitDate").is_some() {
            tours::day(field(a, "visitDate", 10)?)?
        } else {
            self.opened.date()
        };
        let search_rows = if let Some(ts) = a.get("ticketSearch") {
            if ts["revision"] != rev {
                return Err(REV_STALE);
            }
            let rows = ts["indices"]
                .as_array()
                .ok_or(BAD)?
                .iter()
                .map(|n| {
                    n.as_u64()
                        .filter(|v| *v < self.table.rows().len() as u64)
                        .map(|v| v as usize)
                        .ok_or(BAD)
                })
                .collect::<Local<BTreeSet<_>>>()?;
            Some(rows)
        } else {
            None
        };
        if mine && self.people.identity.trim().is_empty() {
            return Err("Sélectionner une identité pour filtrer les tickets attribués.");
        }
        if !focus_keys.is_empty() {
            return Err("Aucun groupe enregistré dans la démonstration.");
        }
        if a.get("focusKey")
            .is_some_and(|v| v.as_str().is_some_and(|s| !s.is_empty()))
        {
            return Err("Aucun groupe enregistré dans la démonstration.");
        }
        let roster = super::super::technicians(&self.table);
        for k in &technician_keys {
            if k != "@unassigned" && !roster.contains_key(k) {
                return Err("Technicien inconnu.");
            }
        }
        let mut allowed = Vec::new();
        if mine && !roster.contains_key(&self.people.identity) {
            return Err("Choisissez une identité du relevé.");
        }
        for (i, r) in self.table.rows().iter().enumerate() {
            if mine {
                if r[7].to_uppercase() != self.people.identity {
                    continue;
                }
            } else if !technician_keys.is_empty() {
                let k = if r[7].is_empty() {
                    "@unassigned".into()
                } else {
                    r[7].to_uppercase()
                };
                if !technician_keys.contains(&k) {
                    continue;
                }
            }
            if let Some(keys) = &search_rows {
                if !keys.contains(&i) {
                    continue;
                }
            } else if !status_code(&r[2]).is_some_and(|c| status_codes.contains(&c)) {
                continue;
            }
            if type_ != "all"
                && type_
                    != match r[13].as_str() {
                        "Incident" => "incident",
                        "Demande" => "request",
                        _ => "unknown",
                    }
            {
                continue;
            }
            allowed.push(i);
        }
        let indices = allowed;
        let mut tickets = Vec::new();
        for i in indices {
            let r = &self.table.rows()[i];
            let (place, kind, review, is_override) = self.cartes_locate(r);
            let technicians: Vec<Person> = if r[7].is_empty() {
                Vec::new()
            } else {
                vec![Person {
                    key: r[7].to_uppercase(),
                    name: r[7].clone(),
                    count: 1,
                }]
            };
            let place_key = place["id"].as_str().unwrap_or_default().to_owned();
            let located = located_place(&place);
            tickets.push(TicketInfo {
                row: i,
                id: r[0].clone(),
                title: r[1].clone(),
                status: r[2].clone(),
                type_: r[13].clone(),
                priority: r[5].clone(),
                due: r[21].clone(),
                place_key,
                place,
                kind,
                located,
                review,
                technicians,
                is_override,
            });
        }
        let mut grouped: BTreeMap<String, Vec<usize>> = BTreeMap::new();
        for (idx, t) in tickets.iter().enumerate() {
            grouped.entry(t.place_key.clone()).or_default().push(idx);
        }
        let mut locations = Vec::new();
        for (key, idxs) in grouped {
            let first = &tickets[idxs[0]];
            let count = idxs.len();
            let review_count = idxs.iter().filter(|&&j| tickets[j].review).count();
            let unassigned = idxs
                .iter()
                .filter(|&&j| tickets[j].technicians.is_empty())
                .count();
            let mut agg: BTreeMap<String, (String, usize)> = BTreeMap::new();
            for &j in &idxs {
                for p in &tickets[j].technicians {
                    agg.entry(p.key.clone())
                        .or_insert_with(|| (p.name.clone(), 0))
                        .1 += p.count;
                }
            }
            let mut techs: Vec<Person> = agg
                .into_iter()
                .map(|(k, (name, count))| Person {
                    key: k,
                    name,
                    count,
                })
                .collect();
            techs.sort_by(|a, b| b.count.cmp(&a.count).then_with(|| a.name.cmp(&b.name)));
            locations.push(LocationInfo {
                key,
                place: first.place.clone(),
                kind: first.kind.clone(),
                count,
                review_count,
                unassigned_count: Some(unassigned),
                technicians: techs,
                rows: idxs.iter().map(|&j| tickets[j].row).collect(),
            });
        }
        if include_empty {
            for loc in sites() {
                let key = format!("site:{}", loc.site_id());
                if locations.iter().any(|l| l.key == key) {
                    continue;
                }
                locations.push(LocationInfo {
                    key,
                    place: site_place(loc),
                    kind: "site".into(),
                    count: 0,
                    review_count: 0,
                    unassigned_count: Some(0),
                    technicians: vec![],
                    rows: vec![],
                });
            }
        }
        locations.sort_by(|a, b| {
            b.count.cmp(&a.count).then_with(|| {
                a.place["label"]
                    .as_str()
                    .unwrap_or("")
                    .to_lowercase()
                    .cmp(&b.place["label"].as_str().unwrap_or("").to_lowercase())
            })
        });
        let site_to_city: BTreeMap<String, String> =
            sites().map(|l| (l.site_id(), l.city_id())).collect();
        let city_groups: Vec<Value> = sites()
            .map(|city| {
                let key = format!("city:{}", city.city_id());
                let place_keys: Vec<String> = locations
                    .iter()
                    .filter(|l| {
                        l.key == key
                            || (l.kind == "site"
                                && l.key
                                    .strip_prefix("site:")
                                    .and_then(|id| site_to_city.get(id))
                                    .is_some_and(|cid| cid == &city.city_id()))
                    })
                    .map(|l| l.key.clone())
                    .collect();
                json!({"key": key, "label": city.city(), "placeKeys": place_keys})
            })
            .filter(|v| !v["placeKeys"].as_array().unwrap().is_empty())
            .collect();
        let mut unknown_status = 0usize;
        for r in self.table.rows() {
            if !is_known_status(&r[2]) {
                unknown_status += 1;
            }
        }
        let personal_key = self.people.identity.clone();
        let personal_name = roster.get(&personal_key).cloned().unwrap_or_default();
        let fingerprint = self.cart_fingerprint()?;
        let mut result = json!({
            "token": token,
            "revision": rev,
            "title": "Carte des tickets",
            "simulation": true,
            "grain": "tickets",
            "sourceDate": self.opened.format("%Y-%m-%dT%H:%M:%S").to_string(),
            "sourceRows": self.table.rows().len(),
            "activeAvailable": unknown_status == 0,
            "sourceUnknownStatus": unknown_status,
            "totals": {
                "tickets": tickets.len(),
                "placed": tickets.iter().filter(|t| t.located).count(),
                "sites": tickets.iter().filter(|t| t.kind == "site").count(),
                "approximate": tickets.iter().filter(|t| t.kind == "city").count(),
                "review": tickets.iter().filter(|t| t.review).count(),
                "withoutCoordinates": tickets.iter().filter(|t| !t.located).count(),
                "places": locations.iter().filter(|l| matches!(l.kind.as_str(), "site" | "city")).count(),
                "unassigned": tickets.iter().filter(|t| t.technicians.is_empty()).count()
            },
            "filters": {
                "focusKeys": focus_keys,
                "technicianKeys": if mine { json!([]) } else { json!(technician_keys) },
                "mine": mine,
                "type": type_,
                "includeEmptySites": include_empty,
                "statusCodes": status_codes.into_iter().collect::<Vec<_>>(),
                "visitDate": visit_date.format("%Y-%m-%d").to_string()
            },
            "choices": {
                "teams": [],
                "groups": [],
                "technicians": roster.into_iter().map(|(key, name)| json!({"key": key, "name": name})).collect::<Vec<_>>(),
                "technicianAvailable": true,
                "typeAvailable": true,
                "personalKey": personal_key,
                "personalName": personal_name
            },
            "locations": locations.iter().map(|l| json!({
                "key": l.key,
                "place": l.place,
                "kind": l.kind,
                "count": l.count,
                "reviewCount": l.review_count,
                "unassignedCount": l.unassigned_count,
                "technicians": l.technicians.iter().map(|p| json!({"key": p.key, "name": p.name, "count": p.count})).collect::<Vec<_>>()
            })).collect::<Vec<_>>(),
            "cityGroups": city_groups,
            "routes": [{
                "id": "tickets",
                "title": "Localisations du périmètre",
                "ordered": false,
                "places": locations.iter().map(|l| l.place.clone()).collect::<Vec<_>>()
            }],
            "visits": [],
            "visitsWarning": "",
            "siteInterventionThreshold": SITE_THRESHOLD,
            "selected": 0,
            "selectionLimit": LIMIT,
            "correctionAllowed": true,
            "correctionReadOnlyReason": "",
            "notes": [
                "Les marqueurs décrivent les lieux des tickets observés. Les noms affichés sont des affectations, jamais la position actuelle d’une personne.",
                "Une commune seule est un repère approximatif. Aucun géocodage automatique n’est effectué."
            ],
            "notice": "Fond local de la simulation. Les rues nécessitent une autorisation distincte."
        });
        self.map_visits(&mut result, &tickets.iter().map(|t| t.row).collect())?;
        {
            let views = &mut self.terrain.cartes.views;
            views.retain(|_, v| {
                v.revision == rev && v.created.elapsed() < Duration::from_secs(1800)
            });
            if views.len() >= 8
                && let Some(oldest) = views
                    .iter()
                    .min_by_key(|(_, v)| v.created)
                    .map(|(k, _)| k.clone())
            {
                views.remove(&oldest);
            }
            views.insert(
                token.clone(),
                View {
                    token,
                    revision: rev,
                    fingerprint,
                    created: Instant::now(),
                    tickets,
                    locations,
                    selected: BTreeSet::new(),
                    selection_version: 0,
                    tour_preview: None,
                },
            );
        }
        Ok(result)
    }

    fn cartes_rows(&self, a: &Value, rev: u64) -> Local<Value> {
        let token = self.cartes_require(a, rev)?;
        let place_key = field(a, "placeKey", 80)?;
        let term = field(a, "search", 300)?.trim();
        let (offset, limit) = page(a)?;
        let view = self.terrain.cartes.views.get(&token).ok_or(VIEW_STALE)?;
        if !place_key.is_empty() && !view.locations.iter().any(|l| l.key == place_key) {
            return Err("Ce lieu n’appartient pas au périmètre de la carte.");
        }
        let filtered: Vec<&TicketInfo> = view
            .tickets
            .iter()
            .filter(|t| {
                (place_key.is_empty() || t.place_key == place_key)
                    && (term.is_empty() || contains_ci(&t.id, term) || contains_ci(&t.title, term))
            })
            .collect();
        let total = filtered.len();
        let items: Vec<Value> = filtered
            .iter()
            .skip(offset)
            .take(limit)
            .map(|t| json!({"ticket": ticket_value(t), "selected": view.selected.contains(&t.row)}))
            .collect();
        Ok(json!({
            "token": view.token,
            "revision": view.revision,
            "total": total,
            "offset": offset,
            "limit": limit,
            "selected": view.selected.len(),
            "items": items
        }))
    }

    fn cartes_search(&self, a: &Value, rev: u64) -> Local<Value> {
        let token = self.cartes_require(a, rev)?;
        let view = self.terrain.cartes.views.get(&token).ok_or(VIEW_STALE)?;
        let mut keys = strings(a, "placeKeys", 2000, 80)?;
        let key = field(a, "placeKey", 80)?;
        if !key.is_empty() && !keys.iter().any(|k| k == key) {
            keys.push(key.into())
        }
        let mut places = vec![];
        let mut expanded = BTreeSet::new();
        for key in keys {
            let city = sites().find(|l| key == format!("city:{}", l.city_id()));
            let group = view
                .locations
                .iter()
                .filter(|v| {
                    v.key == key || city.is_some_and(|l| v.key == format!("site:{}", l.site_id()))
                })
                .collect::<Vec<_>>();
            let first = group
                .first()
                .ok_or("Lieu absent du périmètre de la carte.")?;
            places.push(json!({"key":key,"label":city.map_or_else(||first.place["label"].clone(),|l|json!(l.city()))}));
            expanded.extend(group.iter().map(|v| &v.key));
        }
        let indices = view
            .tickets
            .iter()
            .filter(|t| expanded.is_empty() || expanded.contains(&t.place_key))
            .map(|t| t.row)
            .collect::<Vec<_>>();
        let focused = if let Some(row) = a.get("rowIndex") {
            let i = row.as_u64().ok_or(BAD)?;
            view.tickets.iter().find(|t| t.row as u64 == i)
        } else {
            None
        };
        Ok(
            json!({"revision":rev,"indices":indices,"total":indices.len(),"baseIndices":view.tickets.iter().map(|t|t.row).collect::<Vec<_>>(),"places":places,"focusedRow":focused.map(|t|t.row),"focusedPlaceKey":focused.map(|t|&t.place_key)}),
        )
    }
    fn cartes_select(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let token = self.cartes_require(a, rev)?;
        let clear = flag(a, "clear", false)?;
        let mut next = {
            self.terrain
                .cartes
                .views
                .get(&token)
                .ok_or(VIEW_STALE)?
                .selected
                .clone()
        };
        if clear {
            next.clear();
        } else {
            let requested: Vec<usize> = if let Some(v) = a.get("rows") {
                let arr = v.as_array().ok_or(BAD)?;
                if arr.len() > 100_000 {
                    return Err(BAD);
                }
                arr.iter()
                    .map(|item| item.as_u64().ok_or(BAD).map(|n| n as usize))
                    .collect::<Local<Vec<_>>>()?
            } else {
                Vec::new()
            };
            let place_keys = strings(a, "placeKeys", 2000, 80)?;
            let view = self.terrain.cartes.views.get(&token).ok_or(VIEW_STALE)?;
            if place_keys
                .iter()
                .any(|k| !view.locations.iter().any(|l| l.key == *k))
            {
                return Err("Un lieu sélectionné n’appartient pas à cette carte.");
            }
            let allowed: BTreeSet<usize> = view.tickets.iter().map(|t| t.row).collect();
            if requested.iter().any(|r| !allowed.contains(r)) {
                return Err("Une ligne sélectionnée est hors du périmètre de cette carte.");
            }
            let mut toggle: BTreeSet<usize> = BTreeSet::new();
            if flag(a, "all", false)? {
                toggle = allowed;
            } else {
                toggle.extend(requested);
                for loc in view
                    .locations
                    .iter()
                    .filter(|l| place_keys.contains(&l.key))
                {
                    toggle.extend(loc.rows.iter().copied());
                }
            }
            if flag(a, "selected", true)? {
                next.extend(toggle);
            } else {
                for r in toggle {
                    next.remove(&r);
                }
            }
            if next.len() > LIMIT {
                return Err(
                    "Une tournée accepte au maximum 2 000 tickets. Réduisez le périmètre ou la sélection ; aucun ticket n’a été ajouté.",
                );
            }
        }
        let view = self
            .terrain
            .cartes
            .views
            .get_mut(&token)
            .ok_or(VIEW_STALE)?;
        view.selected = next.clone();
        view.selection_version += 1;
        view.tour_preview = None;
        Ok(json!({"selected": next.len(), "rows": next.iter().copied().collect::<Vec<_>>()}))
    }

    fn cartes_copy_ids(&self, a: &Value, rev: u64) -> Local<Value> {
        let token = self.cartes_require(a, rev)?;
        let place_key = field(a, "placeKey", 80)?;
        let view = self.terrain.cartes.views.get(&token).ok_or(VIEW_STALE)?;
        if !place_key.is_empty() && !view.locations.iter().any(|l| l.key == place_key) {
            return Err("Ce lieu n’appartient pas au périmètre de la carte.");
        }
        let filtered: Vec<&TicketInfo> = view
            .tickets
            .iter()
            .filter(|t| place_key.is_empty() || t.place_key == place_key)
            .collect();
        let ids: Vec<String> = filtered
            .iter()
            .map(|t| t.id.clone())
            .filter(|id| !id.is_empty())
            .collect();
        if ids.is_empty() {
            return Err("Aucun identifiant exploitable à copier dans ce périmètre.");
        }
        Ok(json!({
            "copied": ids.len(),
            "missing": filtered.len() - ids.len(),
            "total": filtered.len(),
            "_text": ids.join("\r\n")
        }))
    }

    fn cartes_tour_preview(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let key = self.cartes_require(a, rev)?;
        let view = self.terrain.cartes.views.get(&key).ok_or(VIEW_STALE)?;
        let (tour, mut v) = self.preview_tour(&view.selected, a)?;
        let ticket = team::guid()?;
        v["token"] = json!(ticket);
        v["revision"] = json!(rev);
        let preview = TourPreviewInfo {
            token: ticket,
            selection_version: view.selection_version,
            planning_version: self.terrain.tours.version,
            tour,
        };
        self.terrain
            .cartes
            .views
            .get_mut(&key)
            .ok_or(VIEW_STALE)?
            .tour_preview = Some(preview);
        Ok(v)
    }
    fn cartes_tour_apply(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let key = self.cartes_require(a, rev)?;
        let view = self.terrain.cartes.views.get(&key).ok_or(VIEW_STALE)?;
        let p = view
            .tour_preview
            .as_ref()
            .filter(|p| {
                a["previewToken"] == p.token && p.selection_version == view.selection_version
            })
            .ok_or(REV_STALE)?;
        let result = self.apply_tour(p.planning_version, p.tour.clone(), a, rev)?;
        self.terrain
            .cartes
            .views
            .get_mut(&key)
            .ok_or(VIEW_STALE)?
            .tour_preview = None;
        Ok(result)
    }
}
#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn original_map_rejects_stale_preview_and_never_clobbers_dirty_draft() {
        let mut d = exercise();
        let model = get(&mut d);
        assert_eq!(model["token"], "0000000000000000000000000000000a");
        let select = json!({"token":"0000000000000000000000000000000a","all":true});
        let prep =
            json!({"token":"0000000000000000000000000000000a","name":"Carte","date":"2024-03-05"});
        call(&mut d, "maps.workspace.select", select.clone()).unwrap();
        let preview = call(&mut d, "maps.workspace.tour.preview", prep.clone()).unwrap();
        let req =
            json!({"token":"0000000000000000000000000000000a","previewToken":preview["token"]});
        call(&mut d, "maps.workspace.select", select).unwrap();
        assert!(call(&mut d, "maps.workspace.tour.apply", req).is_err());
        let preview = call(&mut d, "maps.workspace.tour.preview", prep.clone()).unwrap();
        let req = json!({"token":"0000000000000000000000000000000a","previewToken":preview["token"],"discardDraft":true});
        d.tours(
            "terrain.tours.select",
            &json!({"revision":7,"rows":[1]}),
            7,
            None,
        )
        .unwrap();
        let original = d
            .tours(
                "terrain.tours.create",
                &json!({"revision":7,"date":"2024-03-06","name":"Panier"}),
                7,
                None,
            )
            .unwrap();
        assert!(call(&mut d, "maps.workspace.tour.apply", req).is_err());
        let preview = call(&mut d, "maps.workspace.tour.preview", prep).unwrap();
        assert_eq!(preview["dirtyDraft"], true);
        assert_eq!(preview["currentDraftName"], "Panier");
        let mut req =
            json!({"token":"0000000000000000000000000000000a","previewToken":preview["token"]});
        assert!(call(&mut d, "maps.workspace.tour.apply", req.clone()).is_err());
        assert_eq!(
            d.tours("terrain.tours.state", &json!({}), 7, None).unwrap(),
            original
        );
        req["discardDraft"] = json!(true);
        let draft = call(&mut d, "maps.workspace.tour.apply", req).unwrap();
        d.tours(
            "terrain.tours.save",
            &json!({"revision":7,"draftVersion":draft["draftVersion"]}),
            7,
            None,
        )
        .unwrap();
        let map = d
            .cartes(
                "maps.workspace.get",
                &json!({"visitDate":"2024-03-05"}),
                7,
                Some("new".into()),
            )
            .unwrap();
        assert_eq!(map["visits"].as_array().unwrap().len(), 4);
        let result = call(
            &mut d,
            "maps.workspace.search",
            json!({"token":"new","placeKeys":[map["cityGroups"][0]["key"]]}),
        )
        .unwrap();
        assert_eq!(result["indices"].as_array().unwrap().len(), 10);
        assert_eq!(result["baseIndices"].as_array().unwrap().len(), 40);
    }

    fn exercise() -> Demo {
        Demo::open(Value::Null).unwrap()
    }

    fn get(d: &mut Demo) -> Value {
        d.cartes(
            "maps.workspace.get",
            &json!({}),
            7,
            Some("0000000000000000000000000000000a".to_string()),
        )
        .unwrap()
    }

    fn call(d: &mut Demo, op: &str, args: Value) -> Local<Value> {
        d.cartes(op, &args, 7, None)
    }

    #[test]
    fn get_returns_bound_view_totals_and_locations() {
        let mut d = exercise();
        let model = get(&mut d);
        assert_eq!(model["revision"], 7);
        assert_eq!(model["simulation"], true);
        assert_eq!(model["grain"], "tickets");
        assert!(model["token"].as_str().unwrap().len() >= 16);
        assert!(model["totals"]["tickets"].as_u64().unwrap() > 0);
        assert_eq!(model["selected"], 0);
        assert_eq!(model["selectionLimit"], 2000);
        assert_eq!(model["visits"], json!([]));
        assert_eq!(model["siteInterventionThreshold"], SITE_THRESHOLD);
        let locations = model["locations"].as_array().unwrap();
        assert!(!locations.is_empty());
        let counts: Vec<u64> = locations
            .iter()
            .map(|l| l["count"].as_u64().unwrap())
            .collect();
        assert!(counts.windows(2).all(|w| w[0] >= w[1]));
        assert_eq!(model["routes"][0]["id"], "tickets");
        assert_eq!(
            model["routes"][0]["places"].as_array().unwrap().len(),
            locations.len()
        );
        let mut places: u64 = 0;
        for l in locations {
            if matches!(l["kind"].as_str(), Some("site") | Some("city")) {
                places += 1;
            }
        }
        assert_eq!(model["totals"]["places"], places);
        assert!(
            model["totals"]["placed"].as_u64().unwrap()
                + model["totals"]["withoutCoordinates"].as_u64().unwrap()
                == model["totals"]["tickets"].as_u64().unwrap()
        );
    }

    #[test]
    fn get_validates_revision_filters_and_technicians() {
        let mut d = exercise();
        assert!(
            d.cartes(
                "maps.workspace.get",
                &json!({"revision": 6}),
                7,
                Some("0000000000000000000000000000000a".to_string())
            )
            .is_err()
        );
        assert!(
            d.cartes(
                "maps.workspace.get",
                &json!({"technicianKeys": ["INCONNU"]}),
                7,
                Some("0000000000000000000000000000000a".to_string())
            )
            .is_err()
        );
        assert!(
            d.cartes(
                "maps.workspace.get",
                &json!({"focusKeys": ["x"]}),
                7,
                Some("0000000000000000000000000000000a".to_string())
            )
            .is_err()
        );
        assert!(
            d.cartes(
                "maps.workspace.get",
                &json!({"statusCodes": []}),
                7,
                Some("0000000000000000000000000000000a".to_string())
            )
            .is_err()
        );
        assert!(
            d.cartes(
                "maps.workspace.get",
                &json!({"mine": true}),
                7,
                Some("0000000000000000000000000000000a".to_string())
            )
            .is_err()
        );
        let base = get(&mut d);
        let filtered = d
            .cartes(
                "maps.workspace.get",
                &json!({"statusCodes": [1]}),
                7,
                Some("0000000000000000000000000000000a".to_string()),
            )
            .unwrap();
        assert!(
            filtered["totals"]["tickets"].as_u64().unwrap()
                <= base["totals"]["tickets"].as_u64().unwrap()
        );
        assert_eq!(filtered["filters"]["statusCodes"], json!([1]));
        if base["choices"]["typeAvailable"] == true {
            let incident = d
                .cartes(
                    "maps.workspace.get",
                    &json!({"type": "incident"}),
                    7,
                    Some("0000000000000000000000000000000a".to_string()),
                )
                .unwrap();
            assert!(
                incident["totals"]["tickets"].as_u64().unwrap()
                    <= base["totals"]["tickets"].as_u64().unwrap()
            );
        } else {
            assert!(
                d.cartes(
                    "maps.workspace.get",
                    &json!({"type": "incident"}),
                    7,
                    Some("0000000000000000000000000000000a".to_string())
                )
                .is_err()
            );
        }
        if let Some(first) = base["choices"]["technicians"].get(0) {
            let key = first["key"].clone();
            let scoped = d
                .cartes(
                    "maps.workspace.get",
                    &json!({"technicianKeys": [key]}),
                    7,
                    Some("0000000000000000000000000000000a".to_string()),
                )
                .unwrap();
            assert!(
                scoped["totals"]["tickets"].as_u64().unwrap()
                    <= base["totals"]["tickets"].as_u64().unwrap()
            );
        }
        assert!(
            d.cartes("maps.workspace.inconnu", &json!({}), 7, None)
                .is_err()
        );
    }

    #[test]
    fn include_empty_sites_adds_every_reference_site() {
        let mut d = exercise();
        let model = d
            .cartes(
                "maps.workspace.get",
                &json!({"includeEmptySites": true}),
                7,
                Some("0000000000000000000000000000000a".to_string()),
            )
            .unwrap();
        let keys: Vec<String> = model["locations"]
            .as_array()
            .unwrap()
            .iter()
            .map(|l| l["key"].as_str().unwrap().to_owned())
            .collect();
        for loc in sites() {
            assert!(keys.contains(&format!("site:{}", loc.site_id())));
        }
    }

    #[test]
    fn rows_paginate_search_and_require_valid_view() {
        let mut d = exercise();
        let model = get(&mut d);
        let token = model["token"].clone();
        let rows = call(
            &mut d,
            "maps.workspace.rows",
            json!({"token": token, "offset": 0, "limit": 2}),
        )
        .unwrap();
        assert_eq!(rows["total"], model["totals"]["tickets"]);
        assert!(rows["items"].as_array().unwrap().len() <= 2);
        assert_eq!(rows["items"][0]["selected"], false);
        assert!(rows["items"][0]["ticket"]["rowIndex"].is_number());
        let beyond = call(
            &mut d,
            "maps.workspace.rows",
            json!({"token": token, "offset": 10000, "limit": 10}),
        )
        .unwrap();
        assert_eq!(beyond["total"], model["totals"]["tickets"]);
        assert_eq!(beyond["items"], json!([]));
        let id = rows["items"][0]["ticket"]["id"]
            .as_str()
            .unwrap()
            .to_owned();
        let searched = call(
            &mut d,
            "maps.workspace.rows",
            json!({"token": token, "search": id}),
        )
        .unwrap();
        assert!(searched["total"].as_u64().unwrap() >= 1);
        assert!(
            call(
                &mut d,
                "maps.workspace.rows",
                json!({"token": token, "placeKey": "site:inconnu"})
            )
            .is_err()
        );
        assert!(call(&mut d, "maps.workspace.rows", json!({"token": "expired"})).is_err());
        assert!(
            d.cartes("maps.workspace.rows", &json!({"token": token}), 8, None)
                .is_err()
        );
    }

    #[test]
    fn select_is_reversible_and_validated() {
        let mut d = exercise();
        let model = get(&mut d);
        let token = model["token"].clone();
        let all = call(
            &mut d,
            "maps.workspace.select",
            json!({"token": token, "all": true}),
        )
        .unwrap();
        assert_eq!(all["selected"], model["totals"]["tickets"]);
        let rows: Vec<u64> = all["rows"]
            .as_array()
            .unwrap()
            .iter()
            .map(|v| v.as_u64().unwrap())
            .collect();
        assert!(rows.windows(2).all(|w| w[0] < w[1]));
        let first = rows[0];
        let removed = call(
            &mut d,
            "maps.workspace.select",
            json!({"token": token, "rows": [first], "selected": false}),
        )
        .unwrap();
        assert_eq!(
            removed["selected"].as_u64().unwrap(),
            all["selected"].as_u64().unwrap() - 1
        );
        assert!(
            !removed["rows"]
                .as_array()
                .unwrap()
                .iter()
                .any(|v| v.as_u64().unwrap() == first)
        );
        let added = call(
            &mut d,
            "maps.workspace.select",
            json!({"token": token, "rows": [first], "selected": true}),
        )
        .unwrap();
        assert_eq!(added["selected"], all["selected"]);
        let cleared = call(
            &mut d,
            "maps.workspace.select",
            json!({"token": token, "clear": true}),
        )
        .unwrap();
        assert_eq!(cleared["selected"], 0);
        assert_eq!(cleared["rows"], json!([]));
        assert!(
            call(
                &mut d,
                "maps.workspace.select",
                json!({"token": token, "rows": [99999]})
            )
            .is_err()
        );
        assert!(
            call(
                &mut d,
                "maps.workspace.select",
                json!({"token": token, "placeKeys": ["site:inconnu"]})
            )
            .is_err()
        );
    }

    #[test]
    fn search_filters_by_place_and_expands_cities() {
        let mut d = exercise();
        let model = get(&mut d);
        let token = model["token"].clone();
        let loc = model["locations"][0].clone();
        let res = call(
            &mut d,
            "maps.workspace.search",
            json!({"token": token, "placeKeys": [loc["key"]]}),
        )
        .unwrap();
        assert_eq!(res["total"], loc["count"]);
        assert_eq!(
            res["indices"].as_array().unwrap().len(),
            loc["count"].as_u64().unwrap() as usize
        );
        if let Some(city) = model["cityGroups"].get(0) {
            let expanded = call(
                &mut d,
                "maps.workspace.search",
                json!({"token": token, "placeKeys": [city["key"]]}),
            )
            .unwrap();
            assert!(expanded["total"].as_u64().unwrap() > 0);
            assert!(
                expanded["total"].as_u64().unwrap() <= model["totals"]["tickets"].as_u64().unwrap()
            );
        }
        assert!(
            call(
                &mut d,
                "maps.workspace.search",
                json!({"token": token, "placeKeys": ["site:inconnu"]})
            )
            .is_err()
        );
    }

    #[test]
    fn copy_ids_returns_private_text_without_clipboard() {
        let mut d = exercise();
        let model = get(&mut d);
        let token = model["token"].clone();
        let res = call(&mut d, "maps.workspace.copyIds", json!({"token": token})).unwrap();
        assert!(res["copied"].as_u64().unwrap() > 0);
        let text = res["_text"].as_str().unwrap();
        assert_eq!(
            text.lines().count(),
            res["copied"].as_u64().unwrap() as usize
        );
        assert!(text.lines().all(|line| !line.is_empty()));
        let loc = model["locations"][0].clone();
        let scoped = call(
            &mut d,
            "maps.workspace.copyIds",
            json!({"token": token, "placeKey": loc["key"]}),
        )
        .unwrap();
        assert_eq!(scoped["total"], loc["count"]);
        assert!(scoped["copied"].as_u64().unwrap() <= loc["count"].as_u64().unwrap());
        assert!(
            call(
                &mut d,
                "maps.workspace.copyIds",
                json!({"token": token, "placeKey": "site:inconnu"})
            )
            .is_err()
        );
    }

    #[test]
    fn tour_preview_then_apply_creates_the_draft_once() {
        let mut d = exercise();
        let model = get(&mut d);
        let token = model["token"].clone();
        assert!(call(
            &mut d,
            "maps.workspace.tour.preview",
            json!({"token": token, "name": "Tournée test", "date": "2024-03-05", "technicianKey": ""})
        )
        .is_err());
        call(
            &mut d,
            "maps.workspace.select",
            json!({"token": token, "all": true}),
        )
        .unwrap();
        assert!(call(
            &mut d,
            "maps.workspace.tour.preview",
            json!({"token": token, "name": "Tournée test", "date": "05/03/2024", "technicianKey": ""})
        )
        .is_err());
        assert!(call(
            &mut d,
            "maps.workspace.tour.preview",
            json!({"token": token, "name": "Tournée test", "date": "2024-03-05", "technicianKey": "INCONNU"})
        )
        .is_err());
        let preview = call(
            &mut d,
            "maps.workspace.tour.preview",
            json!({"token": token, "name": "Tournée test", "date": "2024-03-05", "technicianKey": ""}),
        )
        .unwrap();
        assert!(preview["token"].as_str().unwrap().len() >= 16);
        assert_eq!(preview["tickets"], model["totals"]["tickets"]);
        assert_eq!(preview["name"], "Tournée test");
        assert_eq!(preview["date"], "2024-03-05");
        assert_eq!(preview["technician"], "À attribuer");
        assert_eq!(preview["simulation"], true);
        assert_eq!(preview["dirtyDraft"], false);
        let stops_sum: u64 = preview["stops"]
            .as_array()
            .unwrap()
            .iter()
            .map(|s| s["count"].as_u64().unwrap())
            .sum();
        assert_eq!(
            stops_sum + preview["unlocated"].as_u64().unwrap(),
            preview["tickets"].as_u64().unwrap()
        );
        assert!(
            call(
                &mut d,
                "maps.workspace.tour.apply",
                json!({"token": token, "previewToken": "mauvais"})
            )
            .is_err()
        );
        let applied = call(
            &mut d,
            "maps.workspace.tour.apply",
            json!({"token": token, "previewToken": preview["token"]}),
        )
        .unwrap();
        assert_eq!(applied["saved"], false);
        assert_eq!(applied["simulation"], true);
        let state = d.tours("terrain.tours.state", &json!({}), 7, None).unwrap();
        assert_eq!(state["draft"]["name"], "Tournée test");
        assert_eq!(state["draft"]["id"], applied["tourId"]);
        assert_eq!(state["draft"]["tickets"], model["totals"]["tickets"]);
        assert!(
            call(
                &mut d,
                "maps.workspace.tour.apply",
                json!({"token": token, "previewToken": preview["token"]})
            )
            .is_err()
        );
    }
}
