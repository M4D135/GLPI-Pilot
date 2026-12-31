use super::*;

pub(super) fn project(ctx: &Value, a: &Value, token: &str) -> Local<(Value, Vec<Value>)> {
    fn bool_field(v: &Value, key: &str, default: bool) -> bool {
        v.get(key).and_then(Value::as_bool).unwrap_or(default)
    }
    fn num_field(v: &Value, key: &str) -> Option<f64> {
        v.get(key).and_then(Value::as_f64)
    }
    fn row_code(r: &Value) -> u64 {
        r.get("code").and_then(Value::as_u64).unwrap_or(0)
    }
    fn place_json(
        id: &str,
        label: &str,
        address: String,
        precision: &str,
        lat: Option<f64>,
        lon: Option<f64>,
    ) -> Value {
        let valid = matches!(lat, Some(v) if v.is_finite() && (-90.0..=90.0).contains(&v))
            && matches!(lon, Some(v) if v.is_finite() && (-180.0..=180.0).contains(&v));
        if valid {
            json!({"id": id, "label": label, "address": address, "precision": precision, "latitude": lat, "longitude": lon, "sequence": 0})
        } else {
            json!({"id": id, "label": label, "address": address, "precision": "Coordonnées manquantes · à compléter dans le référentiel", "latitude": null, "longitude": null, "sequence": 0})
        }
    }
    fn city_place(city: &Value) -> Value {
        let name = s(city, "name");
        let mut parts = Vec::new();
        if !s(city, "postalCode").is_empty() {
            parts.push(s(city, "postalCode"));
        }
        if !name.is_empty() {
            parts.push(name);
        }
        place_json(
            &format!("city:{}", s(city, "id")),
            name,
            parts.join(" "),
            "Repère de commune · pas une adresse de site",
            num_field(city, "latitude"),
            num_field(city, "longitude"),
        )
    }
    fn site_place(site: &Value, city: Option<&Value>) -> Value {
        let address = if !s(site, "address").is_empty() {
            s(site, "address").to_owned()
        } else if let Some(city) = city {
            let mut parts = Vec::new();
            if !s(city, "postalCode").is_empty() {
                parts.push(s(city, "postalCode"));
            }
            if !s(city, "name").is_empty() {
                parts.push(s(city, "name"));
            }
            parts.join(" ")
        } else {
            String::new()
        };
        place_json(
            &format!("site:{}", s(site, "id")),
            s(site, "name"),
            address,
            "Coordonnées du site",
            num_field(site, "latitude"),
            num_field(site, "longitude"),
        )
    }
    fn select_strings(
        v: &Value,
        name: &str,
        maximum: usize,
        width: usize,
        too_many: &'static str,
    ) -> Local<Vec<String>> {
        let Some(value) = v.get(name) else {
            return Ok(Vec::new());
        };
        let Some(items) = value.as_array() else {
            return Err(too_many);
        };
        if items.len() > maximum {
            return Err(too_many);
        }
        let mut out = Vec::new();
        let mut seen = BTreeSet::new();
        for item in items {
            let item = item.as_str().unwrap_or("");
            if item.trim().is_empty() || item.encode_utf16().count() > width {
                return Err("Une sélection de la carte est invalide. Rechargez les choix.");
            }
            if seen.insert(item.to_owned()) {
                out.push(item.to_owned());
            }
        }
        Ok(out)
    }

    let revision = ctx.get("revision").and_then(Value::as_u64).unwrap_or(0);
    fn array(v: &Value) -> &[Value] {
        v.as_array().map(Vec::as_slice).unwrap_or_default()
    }
    let rows_array = array(&ctx["rows"]);
    let cities_array = array(&ctx["cities"]["cities"]);
    let sites_array = array(&ctx["cities"]["sites"]);
    let has_type = bool_field(ctx, "hasType", false);
    let has_status = bool_field(ctx, "hasStatus", false);
    let roster_available = bool_field(ctx, "hasAssignee", false);
    let include_empty_sites = flag(a, "includeEmptySites", false)?;
    let mine = flag(a, "mine", false)?;

    let mut row_by_index: BTreeMap<usize, &Value> = BTreeMap::new();
    for (pos, row) in rows_array.iter().enumerate() {
        let idx = row
            .get("index")
            .and_then(Value::as_u64)
            .map(|n| n as usize)
            .unwrap_or(pos);
        row_by_index.insert(idx, row);
    }

    let mut roster_name: BTreeMap<String, String> = BTreeMap::new();
    let mut roster_order: Vec<(String, String)> = Vec::new();
    let mut owners: BTreeMap<usize, Vec<String>> = BTreeMap::new();
    for (pos, row) in rows_array.iter().enumerate() {
        let idx = row
            .get("index")
            .and_then(Value::as_u64)
            .map(|n| n as usize)
            .unwrap_or(pos);
        let mut seen_row = BTreeSet::new();
        let mut row_keys = Vec::new();
        if let Some(assignees) = row.get("assignees").and_then(Value::as_array) {
            for name in assignees.iter().filter_map(Value::as_str) {
                if name.trim().is_empty() {
                    continue;
                }
                let key = name.to_uppercase();
                if !roster_name.contains_key(&key) {
                    roster_name.insert(key.clone(), name.to_owned());
                    roster_order.push((key.clone(), name.to_owned()));
                }
                if seen_row.insert(key.clone()) {
                    row_keys.push(key);
                }
            }
        }
        if !row_keys.is_empty() {
            owners.insert(idx, row_keys);
        }
    }

    roster_order.sort_by(|a, b| demo::vues::by_text(&a.1, &b.1));
    let personal: Option<(String, String)> = {
        let trimmed = s(ctx, "personalTechnician").trim();
        if trimmed.is_empty() {
            None
        } else {
            let key = trimmed.to_uppercase();
            roster_order.iter().find(|(k, _)| *k == key).cloned()
        }
    };

    let search_present = ctx.get("searchRows").is_some_and(Value::is_array);
    let mut scope: BTreeSet<usize> = if search_present {
        ctx.get("searchRows")
            .and_then(Value::as_array)
            .map(|arr| {
                arr.iter()
                    .filter_map(|v| v.as_u64())
                    .map(|n| n as usize)
                    .collect()
            })
            .unwrap_or_default()
    } else if let Some(arr) = ctx.get("focusRows").and_then(Value::as_array) {
        arr.iter()
            .filter_map(|v| v.as_u64())
            .map(|n| n as usize)
            .filter(|idx| {
                row_by_index
                    .get(idx)
                    .is_some_and(|row| (1..=4).contains(&row_code(row)))
            })
            .collect()
    } else {
        row_by_index
            .keys()
            .copied()
            .filter(|idx| {
                row_by_index
                    .get(idx)
                    .is_some_and(|row| (1..=4).contains(&row_code(row)))
            })
            .collect()
    };

    let focus_keys = if ctx.get("focusKeys").is_some_and(|v| !v.is_null()) {
        select_strings(
            ctx,
            "focusKeys",
            64,
            1200,
            "La sélection focusKeys accepte au maximum 64 éléments.",
        )?
    } else {
        select_strings(
            a,
            "focusKeys",
            64,
            1200,
            "La sélection focusKeys accepte au maximum 64 éléments.",
        )?
    };

    let raw_type = text(a, "type", 20)?;
    let type_filter: &str = if raw_type.is_empty() { "all" } else { raw_type };
    if !matches!(type_filter, "all" | "incident" | "request" | "unknown") {
        return Err("Type de ticket inconnu.");
    }
    if type_filter != "all" && !has_type {
        return Err("La colonne Type est absente ou ambiguë. Vérifiez ses correspondances.");
    }
    if type_filter != "all" {
        let mut incidents = BTreeSet::new();
        let mut requests = BTreeSet::new();
        for (&idx, row) in &row_by_index {
            let normalized = mapping::norm(s(row, "type"));
            if matches!(normalized.as_str(), "1" | "incident") {
                incidents.insert(idx);
            } else if matches!(normalized.as_str(), "2" | "demande" | "request") {
                requests.insert(idx);
            }
        }
        match type_filter {
            "incident" => scope.retain(|idx| incidents.contains(idx)),
            "request" => scope.retain(|idx| requests.contains(idx)),
            "unknown" => {
                scope.retain(|idx| !incidents.contains(idx) && !requests.contains(idx));
            }
            _ => {}
        }
    }

    let mut statuses: BTreeSet<u64> = BTreeSet::from([1, 2, 3, 4]);
    if let Some(input) = a.get("statusCodes") {
        let Some(arr) = input.as_array() else {
            return Err("Choisissez au moins un des quatre statuts actifs.");
        };
        if arr.is_empty() || arr.len() > 4 {
            return Err("Choisissez au moins un des quatre statuts actifs.");
        }
        let mut parsed = BTreeSet::new();
        for item in arr {
            let Some(code) = item.as_i64() else {
                return Err("Choisissez au moins un des quatre statuts actifs.");
            };
            if !(1..=4).contains(&code) {
                return Err("Choisissez au moins un des quatre statuts actifs.");
            }
            parsed.insert(code as u64);
        }
        statuses = parsed;
    }
    if !search_present {
        scope.retain(|idx| {
            row_by_index
                .get(idx)
                .is_some_and(|row| statuses.contains(&row_code(row)))
        });
    }

    let mut technicians = select_strings(
        a,
        "technicianKeys",
        64,
        400,
        "La sélection technicianKeys accepte au maximum 64 éléments.",
    )?;
    if mine {
        let Some(personal) = personal.clone() else {
            return Err(
                "Sélectionner une identité parmi les techniciens du relevé pour afficher les tickets attribués.",
            );
        };
        technicians = vec![personal.0];
    }
    if !technicians.is_empty() {
        if !roster_available {
            return Err(
                "Les techniciens ne sont pas disponibles dans ce relevé. Vérifiez la colonne du technicien attribué.",
            );
        }
        let known: BTreeSet<&str> = roster_order.iter().map(|(k, _)| k.as_str()).collect();
        if technicians
            .iter()
            .any(|key| key != "@unassigned" && !known.contains(key.as_str()))
        {
            return Err(
                "Un technicien choisi n’existe plus dans ce relevé. Actualisez les filtres.",
            );
        }
        let selected: BTreeSet<&str> = technicians.iter().map(String::as_str).collect();
        scope.retain(|idx| {
            if let Some(keys) = owners.get(idx) {
                keys.iter().any(|key| selected.contains(key.as_str()))
            } else {
                selected.contains("@unassigned")
            }
        });
    }

    let mut city_by_id: BTreeMap<String, Value> = BTreeMap::new();
    for city in cities_array {
        if !s(city, "id").is_empty() {
            city_by_id.insert(s(city, "id").to_owned(), city.clone());
        }
    }
    let mut site_by_id: BTreeMap<String, Value> = BTreeMap::new();
    for site in sites_array {
        if !s(site, "id").is_empty() {
            site_by_id.insert(s(site, "id").to_owned(), site.clone());
        }
    }

    let locate = |row: &Value| -> (Value, &'static str, bool) {
        let state = row["cityState"].as_u64().unwrap_or(1);
        let ambiguous = s(row, "siteState") == "ambiguous";
        if matches!(state, 0 | 4) {
            if !ambiguous && let Some(site) = site_by_id.get(s(row, "siteId")) {
                return (
                    site_place(site, city_by_id.get(s(site, "cityId"))),
                    "site",
                    false,
                );
            }
            if state == 0
                && let Some(city) = city_by_id.get(s(row, "cityId"))
            {
                let mut place = city_place(city);
                if ambiguous {
                    place["precision"] =
                        json!("Sites possibles multiples · repère de commune uniquement");
                }
                return (place, "city", ambiguous);
            }
        }
        let kind = if state == 2 || ambiguous {
            "ambiguous"
        } else if state == 3 {
            "title-unavailable"
        } else {
            "unmatched"
        };
        let label = match kind {
            "ambiguous" => "Localisation ambiguë",
            "title-unavailable" => "Localisation non renseignée",
            _ => "Lieu non reconnu",
        };
        (
            json!({"id": format!("unknown:{kind}"), "label": label, "address": "", "precision": row["explanation"].as_str().unwrap_or_else(||s(ctx,"message")), "latitude": null, "longitude": null, "sequence": 0}),
            kind,
            true,
        )
    };

    struct Agg {
        key: String,
        place: Value,
        kind: String,
        count: usize,
        review: usize,
        unassigned: usize,
        techs: BTreeMap<String, (String, usize)>,
    }

    let mut tickets: Vec<Value> = Vec::new();
    let mut aggs: Vec<Agg> = Vec::new();
    let mut agg_index: BTreeMap<String, usize> = BTreeMap::new();

    for &idx in &scope {
        let Some(row) = row_by_index.get(&idx) else {
            continue;
        };
        let (place, kind, review) = locate(row);
        let place_id = place
            .get("id")
            .and_then(Value::as_str)
            .unwrap_or("")
            .to_owned();
        let located = place.get("latitude").and_then(Value::as_f64).is_some()
            && place.get("longitude").and_then(Value::as_f64).is_some();
        let tech_keys: Vec<String> = owners.get(&idx).cloned().unwrap_or_default();
        let tech_json: Vec<Value> = tech_keys
            .iter()
            .filter_map(|key| {
                roster_name
                    .get(key)
                    .map(|name| json!({"key": key, "name": name, "count": 1}))
            })
            .collect();
        tickets.push(json!({
            "rowIndex": idx,
            "id": s(row, "id"),
            "title": s(row, "title"),
            "status": s(row, "status"),
            "type": s(row, "type"),
            "priority": s(row, "priority"),
            "due": s(row, "due"),
            "placeKey": place_id,
            "placeLabel": place.get("label").and_then(Value::as_str).unwrap_or(""),
            "locationKind": kind,
            "located": located,
            "locationReview": review,
            "assignmentKnown": roster_available,
            "technicians": tech_json,
            "isOverride": row.get("isOverride").and_then(Value::as_bool).unwrap_or(false)
        }));
        if let Some(&pos) = agg_index.get(&place_id) {
            let agg = &mut aggs[pos];
            agg.count += 1;
            if review {
                agg.review += 1;
            }
            if tech_keys.is_empty() {
                agg.unassigned += 1;
            }
            for key in &tech_keys {
                let entry = agg
                    .techs
                    .entry(key.clone())
                    .or_insert_with(|| (roster_name.get(key).cloned().unwrap_or_default(), 0));
                entry.1 += 1;
            }
        } else {
            let mut techs = BTreeMap::new();
            for key in &tech_keys {
                let entry = techs
                    .entry(key.clone())
                    .or_insert_with(|| (roster_name.get(key).cloned().unwrap_or_default(), 0));
                entry.1 += 1;
            }
            agg_index.insert(place_id.clone(), aggs.len());
            aggs.push(Agg {
                key: place_id,
                place,
                kind: kind.to_owned(),
                count: 1,
                review: usize::from(review),
                unassigned: usize::from(tech_keys.is_empty()),
                techs,
            });
        }
    }

    if include_empty_sites {
        for site in sites_array {
            let key = format!("site:{}", s(site, "id"));
            if agg_index.contains_key(&key) {
                continue;
            }
            let place = site_place(
                site,
                site.get("cityId")
                    .and_then(Value::as_str)
                    .and_then(|cid| city_by_id.get(cid)),
            );
            agg_index.insert(key.clone(), aggs.len());
            aggs.push(Agg {
                key,
                place,
                kind: "site".to_owned(),
                count: 0,
                review: 0,
                unassigned: 0,
                techs: BTreeMap::new(),
            });
        }
    }

    aggs.sort_by(|a, b| {
        b.count
            .cmp(&a.count)
            .then_with(|| demo::vues::by_text(s(&a.place, "label"), s(&b.place, "label")))
    });

    let mut locations_json = Vec::with_capacity(aggs.len());
    for agg in &aggs {
        let mut tech_list: Vec<(&String, &(String, usize))> = agg.techs.iter().collect();
        tech_list.sort_by(|a, b| {
            b.1.1
                .cmp(&a.1.1)
                .then_with(|| demo::vues::by_text(&a.1.0, &b.1.0))
        });
        let tech_json: Vec<Value> = tech_list
            .iter()
            .map(|(key, (name, count))| json!({"key": key, "name": name, "count": count}))
            .collect();
        locations_json.push(json!({
            "key": agg.key,
            "place": agg.place,
            "kind": agg.kind,
            "count": agg.count,
            "reviewCount": agg.review,
            "unassignedCount": if roster_available { json!(agg.unassigned) } else { Value::Null },
            "technicians": tech_json
        }));
    }

    let mut city_groups = Vec::new();
    for city in cities_array {
        let key = format!("city:{}", s(city, "id"));
        let place_keys: Vec<String> = aggs
            .iter()
            .filter(|loc| {
                loc.key == key
                    || (loc.kind == "site"
                        && loc
                            .key
                            .strip_prefix("site:")
                            .and_then(|id| site_by_id.get(id))
                            .is_some_and(|site| s(site, "cityId") == s(city, "id")))
            })
            .map(|loc| loc.key.clone())
            .collect();
        if !place_keys.is_empty() {
            city_groups
                .push(json!({"key": key, "label": s(city, "name"), "placeKeys": place_keys}));
        }
    }

    let placed = tickets
        .iter()
        .filter(|t| t.get("located").and_then(Value::as_bool) == Some(true))
        .count();
    let sites_count = tickets
        .iter()
        .filter(|t| s(t, "locationKind") == "site")
        .count();
    let approximate = tickets
        .iter()
        .filter(|t| s(t, "locationKind") == "city")
        .count();
    let review_count = tickets
        .iter()
        .filter(|t| t.get("locationReview").and_then(Value::as_bool) == Some(true))
        .count();
    let without_coordinates = tickets.len() - placed;
    let places_total = aggs
        .iter()
        .filter(|l| l.kind == "site" || l.kind == "city")
        .count();
    let unassigned_total = if roster_available {
        json!(
            tickets
                .iter()
                .filter(|t| t
                    .get("technicians")
                    .and_then(Value::as_array)
                    .is_some_and(|a| a.is_empty()))
                .count()
        )
    } else {
        Value::Null
    };

    let mut groups: Vec<String> = Vec::new();
    let mut seen_groups = BTreeSet::new();
    for row in rows_array {
        let group = s(row, "group");
        if !group.is_empty() && seen_groups.insert(group.to_owned()) {
            groups.push(group.to_owned());
        }
    }
    let teams_json: Vec<Value> = ctx
        .get("teams")
        .and_then(Value::as_array)
        .cloned()
        .unwrap_or_default();
    let visit_date: &str = if !s(ctx, "visitDate").is_empty() {
        s(ctx, "visitDate")
    } else {
        text(a, "visitDate", 10)?
    };
    let correction_reason = s(ctx, "correctionReadOnlyReason");
    let threshold = ctx
        .get("siteInterventionThreshold")
        .cloned()
        .unwrap_or(json!(0));
    let source_rows = ctx
        .get("sourceRows")
        .and_then(Value::as_u64)
        .unwrap_or(rows_array.len() as u64);
    let source_unknown_status = row_by_index
        .values()
        .filter(|row| has_status && row_code(row) == 0)
        .count();

    let response = json!({
        "token": token,
        "revision": revision,
        "title": "Carte des tickets",
        "simulation": bool_field(ctx, "simulation", false),
        "grain": s(ctx, "grain"),
        "sourceDate": s(ctx, "sourceDate"),
        "sourceRows": source_rows,
        "activeAvailable": has_status && (row_by_index.is_empty() || source_unknown_status < row_by_index.len()),
        "sourceUnknownStatus": source_unknown_status,
        "totals": {
            "tickets": tickets.len(),
            "placed": placed,
            "sites": sites_count,
            "approximate": approximate,
            "review": review_count,
            "withoutCoordinates": without_coordinates,
            "places": places_total,
            "unassigned": unassigned_total
        },
        "filters": {
            "focusKeys": focus_keys,
            "technicianKeys": if mine { Vec::<String>::new() } else { technicians },
            "mine": mine,
            "type": type_filter,
            "includeEmptySites": include_empty_sites,
            "statusCodes": statuses.iter().copied().collect::<Vec<_>>(),
            "visitDate": visit_date
        },
        "choices": {
            "teams": teams_json,
            "groups": groups,
            "technicians": roster_order.iter().map(|(key, name)| json!({"key": key, "name": name})).collect::<Vec<_>>(),
            "technicianAvailable": roster_available,
            "typeAvailable": has_type,
            "personalKey": personal.as_ref().map_or("", |(key, _)| key.as_str()),
            "personalName": personal.as_ref().map_or("", |(_, name)| name.as_str())
        },
        "locations": locations_json,
        "cityGroups": city_groups,
        "routes": [{
            "id": "tickets",
            "title": "Localisations du périmètre",
            "ordered": false,
            "places": aggs.iter().map(|loc| loc.place.clone()).collect::<Vec<_>>()
        }],
        "visits": [],
        "visitsWarning": "",
        "siteInterventionThreshold": threshold,
        "selected": 0,
        "selectionLimit": 2000,
        "correctionAllowed": correction_reason.is_empty(),
        "correctionReadOnlyReason": correction_reason,
        "notes": [
            "Les marqueurs décrivent les lieux des tickets observés. Les noms affichés sont des affectations, jamais la position actuelle d’une personne.",
            "Une commune seule est un repère approximatif. Aucun géocodage automatique n’est effectué."
        ],
        "notice": "Rues OpenStreetMap à l’ouverture ; le fond local prend le relais si Internet est indisponible."
    });

    Ok((response, tickets))
}
