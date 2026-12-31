//! ScheduledTour documents use the same keys as the original portal. Keep
//! the baseline ticket facts independent of later imports or assignments.
use super::*;
use glpi_pilot::context::technician_display;
pub(super) const BAD: &str = "Tournée invalide : nom, source, date (2000–2100), horaires de journée et points de départ/retour sont à vérifier.";
const TICKET: &str =
    "La sélection de tickets contient un identifiant dupliqué ou une référence invalide.";
const STOP: &str = "Une étape contient un lieu ou des tickets dupliqués, des durées ou une fenêtre horaire invalides.";
pub(super) fn day(day: &str) -> Local<()> {
    if day.len() == 10
        && chrono::NaiveDate::parse_from_str(day, "%Y-%m-%d")
            .is_ok_and(|v| (2000..=2100).contains(&chrono::Datelike::year(&v)))
    {
        Ok(())
    } else {
        Err("Date attendue au format AAAA-MM-JJ, entre 2000 et 2100.")
    }
}
fn hour(v: &str) -> bool {
    v.len() == 5 && chrono::NaiveTime::parse_from_str(v, "%H:%M").is_ok()
}
fn valid(v: &Value, max: usize, multi: bool) -> bool {
    v.as_str().is_some_and(|s| {
        s.encode_utf16().count() <= max
            && !s
                .chars()
                .any(|c| c.is_control() && !(multi && matches!(c, '\t' | '\n' | '\r')))
    })
}
fn guid(id: &str) -> bool {
    id.len() == 32 && id.bytes().all(|b| b.is_ascii_hexdigit()) && id.bytes().any(|b| b != b'0')
}
fn point(v: &Value) -> Local<Value> {
    let label = v.get("label").cloned().unwrap_or(json!(""));
    let coords = (&v["latitude"], &v["longitude"]);
    if !v.is_object()
        || v.to_string().encode_utf16().count() > 1000
        || !valid(&label, 120, false)
        || !((coords.0.is_null() && coords.1.is_null())
            || (coords.0.as_f64().is_some_and(|n| n.abs() <= 90.)
                && coords.1.as_f64().is_some_and(|n| n.abs() <= 180.)))
    {
        return Err(BAD);
    }
    Ok(json!({"label":label,"latitude":coords.0,"longitude":coords.1}))
}
pub(super) fn validate_tour(t: &Value) -> Local<()> {
    let tickets = rows(t, "tickets")?;
    let stops = rows(t, "stops")?;
    if !guid(s(t, "id"))
        || !valid(&t["name"], 120, false)
        || s(t, "name").trim().is_empty()
        || s(t, "sourceKey").len() > 1000
        || overrides::canonical(s(t, "sourceKey")).as_deref() != Some(s(t, "sourceKey"))
        || day(s(t, "date")).is_err()
        || !hour(s(t, "startTime"))
        || !hour(s(t, "endTime"))
        || s(t, "startTime") >= s(t, "endTime")
        || !valid(&t["timeZoneId"], 150, false)
        || !valid(&t["technicianKey"], 400, false)
        || !valid(&t["notes"], 4000, true)
        || t["returnMinutes"].as_u64().is_none_or(|v| v > 1440)
        || tickets.len() > 2000
        || stops.len() > 500
        || !matches!(s(t, "state"), "draft" | "ready" | "done")
        || rows(t, "stateHistory")?.len() > 100
        || ["updatedUtc", "sourceExtractedAt"]
            .iter()
            .any(|k| chrono::DateTime::parse_from_rfc3339(s(t, k)).is_err())
    {
        return Err(BAD);
    }
    if demo::diary::live::schedule::zone(s(t, "timeZoneId")).is_err() {
        return Err("Le fuseau horaire de cette tournée n’est pas disponible sur ce poste.");
    }
    point(&t["start"])?;
    point(&t["end"])?;
    let mut places = BTreeMap::new();
    for item in tickets {
        let id = s(item, "ticketId");
        let location = s(item, "placeKey");
        let hash = s(item, "baselineFingerprint");
        if !valid(&item["ticketId"], 120, false)
            || id.trim().is_empty()
            || places.insert(id, location).is_some()
            || item["baselineStatus"].as_u64().is_none_or(|n| n > 6)
            || (!location.is_empty()
                && !location
                    .strip_prefix("city:")
                    .or_else(|| location.strip_prefix("site:"))
                    .is_some_and(guid))
            || hash.len() != 64
            || !hash.bytes().all(|c| c.is_ascii_hexdigit())
        {
            return Err(TICKET);
        }
    }
    let mut assigned = BTreeSet::new();
    let mut visited = BTreeSet::new();
    let mut ids = BTreeSet::new();
    for stop in stops {
        let id = s(stop, "id");
        let city = s(stop, "cityId");
        let site = s(stop, "siteId");
        let location = if site.is_empty() {
            format!("city:{city}")
        } else {
            format!("site:{site}")
        };
        let members = rows(stop, "ticketIds")?;
        let early = s(stop, "earliest");
        let late = s(stop, "latest");
        if !guid(id)
            || !ids.insert(id.to_ascii_lowercase())
            || (!city.is_empty() && !guid(city))
            || (!site.is_empty() && !guid(site))
            || (city.is_empty() && site.is_empty())
            || !visited.insert(location.clone())
            || members.is_empty()
            || members.len() > 2000
            || stop["durationMinutes"]
                .as_u64()
                .is_none_or(|n| !(1..=1440).contains(&n))
            || stop["travelMinutes"].as_u64().is_none_or(|n| n > 1440)
            || !valid(&stop["technicianKey"], 400, false)
            || ["notes", "contact", "equipment"]
                .iter()
                .any(|k| !valid(&stop[*k], 2000, true))
            || (!early.is_empty() && !hour(early))
            || (!late.is_empty() && (!hour(late) || early > late))
            || (!s(stop, "date").is_empty() && day(s(stop, "date")).is_err())
            || rows(stop, "requiredSkills")?.len() > 30
            || rows(stop, "requiredSkills")?
                .iter()
                .any(|v| !valid(v, 120, false) || v.as_str().is_none_or(|n| n.trim().is_empty()))
        {
            return Err(STOP);
        }
        for value in members {
            let id = value.as_str().ok_or(STOP)?;
            if !assigned.insert(id) {
                return Err(STOP);
            }
            if *places.get(id).ok_or(STOP)? != location {
                return Err(
                    "Le lieu d’une étape ne correspond pas à la référence de ses tickets. Actualisez les étapes depuis le relevé.",
                );
            }
        }
    }
    Ok(())
}

pub(super) fn edit(t: &mut Value, a: &Value, now: &str) -> Local<()> {
    let f = &a["fields"];
    if !f.is_object() {
        return Err("Champs de tournée invalides.");
    }
    for (k, n) in [
        ("name", 120),
        ("date", 10),
        ("startTime", 5),
        ("endTime", 5),
        ("timeZoneId", 150),
        ("technicianKey", 400),
        ("notes", 4000),
    ] {
        t[k] = json!(text(f, k, n)?);
    }
    t["returnMinutes"] = json!(
        f.get("returnMinutes")
            .map_or(Some(0), Value::as_u64)
            .filter(|n| *n <= 1440)
            .ok_or("Valeur numérique hors limites : returnMinutes")?
    );
    for k in ["start", "end"] {
        t[k] = point(&f[k])?;
    }
    edited(t, now, "Modification du planning après validation")
}
pub(super) fn edited(t: &mut Value, now: &str, reason: &str) -> Local<()> {
    if t["state"] != "draft" {
        let change = json!({"from":t["state"],"to":"draft","at":now,"reason":reason});
        let history = t["stateHistory"].as_array_mut().ok_or(BAD)?;
        history.push(change);
        if history.len() > 100 {
            history.remove(0);
        }
        t["state"] = json!("draft");
    }
    validate_tour(t)
}
pub(super) fn duplicate(t: &mut Value, a: &Value, now: &str) -> Local<()> {
    t["id"] = json!(team::guid()?);
    t["name"] = json!(text(a, "name", 120)?);
    t["state"] = json!("draft");
    t["updatedUtc"] = json!(now);
    for key in ["stateHistory", "roadLegs", "weather"] {
        t[key] = json!([]);
    }
    for stop in t["stops"].as_array_mut().ok_or(BAD)? {
        stop["id"] = json!(team::guid()?);
    }
    validate_tour(t)
}

fn gather(
    file: &LocalFileState,
    group: &[&Value],
    terms: &[&str],
    reference: &str,
) -> Local<String> {
    let headers = native(file)?;
    let keys = headers
        .iter()
        .map(|h| detect::phrase(h).replace(' ', ""))
        .collect::<Vec<_>>();
    let columns = keys
        .iter()
        .enumerate()
        .filter(|(_, key)| {
            terms.contains(&key.as_str()) && keys.iter().filter(|t| t == key).count() == 1
        })
        .map(|(i, _)| i)
        .collect::<Vec<_>>();
    let mut details = Vec::new();
    if !reference.is_empty() {
        details.push(format!("Référentiel : {reference}"));
    }
    let mut size = details.first().map_or(0, |s| s.encode_utf16().count());
    for row in group {
        let cells = &file.table.rows()[row["index"].as_u64().ok_or(TICKET)? as usize];
        for &i in &columns {
            let value = cells.get(i).map_or("", String::as_str).trim();
            if value.is_empty() {
                continue;
            }
            let line = format!("{} · {} : {value}", s(row, "id").trim(), headers[i]);
            if details.contains(&line) {
                continue;
            }
            size += usize::from(!details.is_empty()) + line.encode_utf16().count();
            details.push(line);
            if size > 1900 {
                let mut cut = String::new();
                let mut len = 0;
                for ch in details.join("\n").chars() {
                    len += ch.len_utf16();
                    if len > 1900 {
                        break;
                    }
                    cut.push(ch);
                }
                return Ok(cut + "\n[Liste abrégée ; consulter les tickets]");
            }
        }
    }
    Ok(details.join("\n"))
}
pub(super) fn create(
    ctx: &Context<'_>,
    src: &source::Source,
    key: &str,
    selection: &[usize],
    a: &Value,
    now: &str,
) -> Local<Value> {
    let file = ctx.file.ok_or(source::MISSING)?;
    let name = text(a, "name", 120)?;
    let date = text(a, "date", 10)?;
    day(date)?;
    let tech = technician_display(text(a, "technician", 400)?).to_uppercase();
    if !(1..=2000).contains(&selection.len()) || selection.iter().any(|&n| n >= src.rows.len()) {
        return Err("Sélectionnez entre 1 et 2 000 lignes du relevé courant.");
    }
    let mut count = BTreeMap::new();
    for row in &src.rows {
        *count.entry(s(row, "id").trim()).or_insert(0usize) += 1;
    }
    let mut tickets = Vec::with_capacity(selection.len());
    let mut by_place = BTreeMap::new();
    let mut groups = Vec::<Vec<&Value>>::new();
    for &i in selection {
        let row = &src.rows[i];
        let id = s(row, "id").trim();
        if id.is_empty() || count[id] != 1 {
            return Err(
                "Une tournée mémorisée nécessite un ID unique pour chaque ticket sélectionné. Corrigez les doublons et identifiants absents.",
            );
        }
        let place = s(row, "placeKey");
        tickets.push(json!({"ticketId":id,"placeKey":place,"baselineStatus":row["code"],"baselineFingerprint":row["fingerprint"]}));
        if !place.is_empty() {
            let pos = *by_place.entry(place).or_insert_with(|| {
                groups.push(Vec::new());
                groups.len() - 1
            });
            groups[pos].push(row);
        }
    }
    let sites = rows(ctx.effective, "sites")?
        .iter()
        .map(|site| (s(site, "id"), site))
        .collect::<BTreeMap<_, _>>();
    let mut stops = Vec::with_capacity(groups.len());
    for group in groups {
        let row = group[0];
        let site = sites.get(s(row, "siteId")).copied().unwrap_or(&Value::Null);
        let contact = gather(
            file,
            &group,
            &[
                "contact",
                "telephone",
                "telephonedemandeur",
                "contactsurplace",
            ],
            s(site, "contact"),
        )?;
        let equipment = gather(
            file,
            &group,
            &[
                "materiel",
                "equipement",
                "ordinateur",
                "elementassocie",
                "elementsassocies",
            ],
            s(site, "equipment"),
        )?;
        let ids = group.iter().map(|r| s(r, "id").trim()).collect::<Vec<_>>();
        stops.push(json!({"id":team::guid()?,"cityId":row["cityId"],"siteId":row["siteId"],"ticketIds":ids,"technicianKey":tech,
      "durationMinutes":30,"travelMinutes":15,"earliest":"","latest":"","locked":false,"notes":"","date":"","requiredSkills":[],"contact":contact,"equipment":equipment}));
    }
    let origin = point(&json!({}))?;
    let tour = json!({"id":team::guid()?,"name":name,"date":date,"sourceKey":key,"sourceExtractedAt":src.stamp,
   "state":"draft","stateHistory":[],"startTime":"08:30","endTime":"17:30","timeZoneId":crate::library::local_zone_id(),
   "technicianKey":tech,"start":origin,"end":origin,"returnMinutes":0,"notes":"","tickets":tickets,"stops":stops,
   "roadLegs":[],"weather":[],"availability":[],"updatedUtc":now});
    validate_tour(&tour)?;
    Ok(tour)
}
pub(super) fn header(t: &Value) -> Value {
    let mut value = json!({"stateLabel":match s(t,"state"){"ready"=>"Prête","done"=>"Effectuée",_=>"Brouillon"}});
    for k in [
        "id",
        "name",
        "date",
        "startTime",
        "endTime",
        "timeZoneId",
        "technicianKey",
        "start",
        "end",
        "returnMinutes",
        "notes",
        "state",
        "updatedUtc",
        "sourceExtractedAt",
        "stateHistory",
    ] {
        value[k] = t[k].clone();
    }
    for (field, key) in [
        ("stops", "stops"),
        ("tickets", "tickets"),
        ("roadSegments", "roadLegs"),
        ("weatherObservations", "weather"),
    ] {
        value[field] = json!(t[key].as_array().map_or(0, Vec::len));
    }
    value
}
