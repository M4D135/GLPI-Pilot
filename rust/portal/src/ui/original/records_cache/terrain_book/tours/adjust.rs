//! Apply edits to a private copy. Locks constrain both the absolute position
//! and membership of a stop, even if a different stop disappeared first.
use super::*;
use document::BAD;
fn stops(t: &mut Value) -> Local<&mut Vec<Value>> {
    t["stops"].as_array_mut().ok_or(BAD)
}
fn place(t: &Value) -> String {
    if s(t, "siteId").is_empty() {
        format!("city:{}", s(t, "cityId"))
    } else {
        format!("site:{}", s(t, "siteId"))
    }
}
pub(super) fn point(ctx: &Context<'_>, place: &str) -> Local<Value> {
    let entry = match place.split_once(':') {
        Some(("city", key)) => rows(ctx.effective, "cities")?
            .iter()
            .find(|row| row["id"] == key),
        Some(("site", key)) => rows(ctx.effective, "sites")?
            .iter()
            .find(|row| row["id"] == key),
        _ => None,
    }
    .unwrap_or(&Value::Null);
    Ok(json!({"label":s(entry,"name"),"latitude":entry["latitude"],"longitude":entry["longitude"]}))
}
pub(super) fn move_stop(t: &mut Value, a: &Value) -> Local<()> {
    let target = text(a, "stopId", 40)?;
    let delta = a["delta"]
        .as_i64()
        .filter(|n| matches!(n, -1 | 1))
        .ok_or("Valeur numérique hors limites : delta")?;
    let list = stops(t)?;
    let i = list
        .iter()
        .position(|stop| stop["id"] == target)
        .ok_or("L’étape n’appartient pas à cette tournée.")?;
    let Some(j) = i
        .checked_add_signed(delta as isize)
        .filter(|&j| j < list.len())
    else {
        return Ok(());
    };
    if list[i]["locked"] == true || list[j]["locked"] == true {
        return Err("Déverrouillez les étapes concernées pour modifier leur position.");
    }
    list.swap(i, j);
    Ok(())
}
pub(super) fn edit(t: &mut Value, a: &Value) -> Local<()> {
    let target = text(a, "stopId", 40)?;
    let stop = stops(t)?
        .iter_mut()
        .find(|stop| stop["id"] == target)
        .ok_or("Étape absente de cette tournée.")?;
    let f = &a["fields"];
    if !f.is_object() {
        return Err("Champs d’étape invalides.");
    }
    for (k, n) in [
        ("date", 10),
        ("technicianKey", 400),
        ("earliest", 5),
        ("latest", 5),
        ("notes", 2000),
        ("contact", 2000),
        ("equipment", 2000),
    ] {
        stop[k] = json!(text(f, k, n)?);
    }
    for (k, default, min, error) in [
        (
            "durationMinutes",
            30,
            1,
            "Valeur numérique hors limites : durationMinutes",
        ),
        (
            "travelMinutes",
            15,
            0,
            "Valeur numérique hors limites : travelMinutes",
        ),
    ] {
        stop[k] = json!(
            f.get(k)
                .map_or(Some(default), Value::as_u64)
                .filter(|v| (min..=1440).contains(v))
                .ok_or(error)?
        );
    }
    stop["locked"] = json!(flag(f, "locked", false)?);
    let skills = f["requiredSkills"]
        .as_array()
        .filter(|_| f["requiredSkills"].to_string().encode_utf16().count() <= 5000)
        .ok_or("Données absentes ou trop volumineuses : requiredSkills")?;
    stop["requiredSkills"] = json!(skills);
    validate_tour(t)
}
fn coords(p: &Value) -> Option<(f64, f64)> {
    Some((
        p["latitude"].as_f64()?.to_radians(),
        p["longitude"].as_f64()?.to_radians(),
    ))
}
fn distance((x, y): (f64, f64), (u, v): (f64, f64)) -> f64 {
    // Monotone part of the great-circle distance for the nearest neighbour.
    ((x - u) / 2.).sin().powi(2) + x.cos() * u.cos() * ((y - v) / 2.).sin().powi(2)
}
pub(super) fn proximity(ctx: &Context<'_>, t: &mut Value) -> Local<()> {
    const MISSING: &str =
        "Chaque étape doit avoir ses coordonnées pour proposer un ordre indicatif.";
    let mut groups = BTreeMap::new();
    let mut points = BTreeMap::new();
    for (i, stop) in rows(t, "stops")?.iter().enumerate() {
        points.insert(
            s(stop, "id").to_owned(),
            coords(&point(ctx, &place(stop))?).ok_or(MISSING)?,
        );
        let field = |k| {
            if s(stop, k).is_empty() {
                s(t, k).to_owned()
            } else {
                s(stop, k).to_owned()
            }
        };
        groups
            .entry((field("technicianKey"), field("date")))
            .or_insert_with(Vec::new)
            .push(i);
    }
    let origin = coords(&t["start"]);
    let list = stops(t)?;
    for order in groups.values() {
        let mut position = origin;
        let mut i = 0;
        while i < order.len() {
            if list[order[i]]["locked"] == true {
                position = Some(points[s(&list[order[i]], "id")]);
                i += 1;
                continue;
            }
            let end = (i..order.len())
                .find(|&j| list[order[j]]["locked"] == true)
                .unwrap_or(order.len());
            let mut options = order[i..end]
                .iter()
                .map(|&j| list[j].clone())
                .collect::<Vec<_>>();
            for &index in &order[i..end] {
                let best = if let Some(at) = position {
                    (0..options.len())
                        .min_by(|&a, &b| {
                            let a = s(&options[a], "id");
                            let b = s(&options[b], "id");
                            distance(at, points[a])
                                .total_cmp(&distance(at, points[b]))
                                .then_with(|| a.cmp(b))
                        })
                        .ok_or(BAD)?
                } else {
                    0
                };
                let item = options.remove(best);
                position = Some(points[s(&item, "id")]);
                list[index] = item;
            }
            i = end;
        }
    }
    Ok(())
}
pub(super) fn compare(
    ctx: &Context<'_>,
    t: &Value,
    a: &Value,
    saved: &[Value],
    src: &Source,
    prefs: Option<&crate::harvest::dispatch::Book>,
) -> Local<Value> {
    let id = text(a, "otherId", 40)?;
    let other = saved
        .iter()
        .find(|t| t["id"] == id)
        .ok_or("La tournée à comparer n’existe plus.")?;
    let mut other = other.clone();
    capacity::refresh(&mut other, prefs)?;
    let facts = |tour: &Value| -> Local<Value> {
        let out = schedule::answer(ctx, "terrain.tours.calculate", &json!({}), 0, tour, src)?;
        out.get("facts").cloned().ok_or(BAD)
    };
    fn ids(t: &Value) -> Local<BTreeSet<&str>> {
        Ok(rows(t, "tickets")?
            .iter()
            .map(|r| s(r, "ticketId"))
            .collect())
    }
    Ok(
        json!({"current":facts(t)?,"other":facts(&other)?,"sameBasket":t["sourceKey"]==other["sourceKey"]&&ids(t)?==ids(&other)?}),
    )
}

pub(super) fn rebuild(
    ctx: &Context<'_>,
    src: &Source,
    key: &str,
    t: &mut Value,
    a: &Value,
    now: &str,
) -> Local<()> {
    let completed = flag(a, "removeCompleted", false)?;
    let absent = flag(a, "removeAbsent", false)?;
    let mut index = BTreeMap::<&str, Vec<usize>>::new();
    for (i, row) in src.rows.iter().enumerate() {
        index.entry(s(row, "id").trim()).or_default().push(i);
    }
    let mut keep = Vec::new();
    let mut unchanged = BTreeSet::new();
    let mut ambiguous = t["sourceKey"] != key;
    for ticket in rows(t, "tickets")? {
        if t["sourceKey"] != key {
            break;
        }
        let id = s(ticket, "ticketId");
        let Some(list) = index.get(id) else {
            if absent {
                continue;
            }
            return Err(
                "Des tickets de cette tournée ne sont plus dans le relevé : résolus depuis, ou hors de la recherche. Cochez « Retirer les tickets absents du relevé », ou rechargez une recherche qui les contient.",
            );
        };
        let [i] = list.as_slice() else {
            ambiguous = true;
            continue;
        };
        let row = &src.rows[*i];
        if completed && matches!(row["code"].as_u64(), Some(5 | 6)) {
            continue;
        }
        keep.push(*i);
        if ticket["placeKey"] == row["placeKey"] {
            unchanged.insert(id);
        }
    }
    if ambiguous {
        return Err(
            "Des identifiants sont ambigus ou issus d’une autre source. Rechargez le bon relevé avant de reconstruire les étapes.",
        );
    }
    if keep.is_empty() {
        return Err("Aucun ticket ne resterait dans cette tournée.");
    }
    let current = rows(t, "stops")?;
    for stop in current.iter().filter(|v| v["locked"] == true) {
        if rows(stop, "ticketIds")?
            .iter()
            .any(|id| !unchanged.contains(id.as_str().unwrap_or("")))
        {
            return Err(
                "Une étape verrouillée serait déplacée ou vidée. Déverrouillez-la après vérification.",
            );
        }
    }
    let fresh = document::create(
        ctx,
        src,
        key,
        &keep,
        &json!({"date":t["date"],"name":t["name"],"technician":t["technicianKey"]}),
        now,
    )?;
    let mut remaining = rows(&fresh, "stops")?.to_vec();
    let mut result = Vec::new();
    for (index, item) in current.iter().enumerate() {
        let Some(i) = remaining.iter().position(|v| place(v) == place(item)) else {
            continue;
        };
        let updated = remaining.remove(i);
        if item["locked"] == true {
            if rows(item, "ticketIds")?.len() != rows(&updated, "ticketIds")?.len() {
                return Err(
                    "Le panier d’une étape verrouillée changerait. Déverrouillez cette étape après vérification.",
                );
            }
            if result.len() != index {
                return Err(
                    "L’actualisation déplacerait une étape verrouillée. Déverrouillez-la après vérification.",
                );
            }
        }
        let mut copy = item.clone();
        copy["ticketIds"] = updated["ticketIds"].clone();
        result.push(copy);
    }
    result.extend(remaining);
    t["tickets"] = fresh["tickets"].clone();
    t["sourceExtractedAt"] = fresh["sourceExtractedAt"].clone();
    t["stops"] = Value::Array(result);
    validate_tour(t)
}
