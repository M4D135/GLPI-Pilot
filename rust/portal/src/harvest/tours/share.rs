//! Publish a saved, reconciled tour to the pending team queue. No personal
//! atlas, history, conversations or state-transition reasons leave the desk.
use super::*;
use serde_json::{Value, json};

fn guid(key: &str) -> String {
    if analytics::guid(key) {
        return key.into();
    }
    crate::document::hash(key)[..32].to_string()
}

impl Book {
    pub(crate) fn contribution(
        &self,
        key: &str,
        site: &str,
        run: &Run,
        atlas: &Atlas,
        input: &str,
    ) -> Result<team::Change> {
        self.validate(key)?;
        let (id, zone) = input
            .split_once(';')
            .ok_or("Indiquez l’identifiant de la tournée et son fuseau horaire.")?;
        let zone = zone.trim().parse::<chrono_tz::Tz>().map_err(|_| BAD)?;
        let t = self.find(id.trim())?;
        let source = Source::new(run, atlas)?;
        if !source.changes(t).is_empty() {
            return Err(SHIFT);
        }
        let base = crate::site::Site::parse(site).ok_or(BAD)?;
        let site = base.home().trim_end_matches('/');
        let mut tickets = vec![];
        let mut stops = vec![];
        for (i, s) in t.stops.iter().enumerate() {
            let place = if analytics::guid(&s.place) {
                s.place.clone()
            } else {
                guid(&format!("{site}/pilot/{}", s.place))
            };
            for id in &s.ids {
                let b = &t.baseline[id];
                tickets.push(json!({"ticketId":id.to_string(),"placeKey":format!("site:{place}"),"baselineStatus":b.status,"baselineFingerprint":b.stamp}));
            }
            stops.push(json!({"id":guid(&format!("{}/{i}",t.id)),"cityId":"","siteId":place,
                "ticketIds":s.ids.iter().map(u64::to_string).collect::<Vec<_>>(),"technicianKey":s.tech,
                "durationMinutes":s.work,"travelMinutes":s.travel,"earliest":s.earliest.map(clock).unwrap_or_default(),
                "latest":s.latest.map(clock).unwrap_or_default(),"locked":s.locked,"date":s.date,
                "notes":"","contact":"","equipment":"","requiredSkills":[]}));
        }
        let state = match t.state {
            State::Draft => "draft",
            State::Ready => "ready",
            State::Done => "done",
        };
        let start = clock(t.begin);
        let end = clock(t.end);
        let document = json!({"schema":"glpi-pilot.business-document","format":1,"installation":site,
          "tour":{"id":t.id,"sourceKey":site,"name":t.name,"date":t.date,"startTime":start,"endTime":end,
                  "timeZoneId":zone.name(),"returnMinutes":t.back,"state":state,"tickets":tickets,"stops":stops,"updatedUtc":team::stamp()}});
        let title = format!("Tournée · {}", t.name);
        let description = format!(
            "{}\n{} · {start}–{end}\n{} tickets · {} étapes.\nLa réception crée un nouveau brouillon à rapprocher du relevé local.",
            t.name,
            t.date,
            t.baseline.len(),
            t.stops.len()
        );
        team::Change::new_tour(&title, &description, &document)
    }
}

pub(crate) fn summary(v: &Value) -> Result<String> {
    use std::fmt::Write as _;
    let t = &v["tour"];
    let installation = v["installation"].as_str().ok_or(BAD)?;
    if v["schema"] != "glpi-pilot.business-document"
        || v["format"] != 1
        || t["sourceKey"] != installation
        || crate::site::Site::parse(installation).is_none()
        || installation.ends_with('/')
        || !analytics::guid(t["id"].as_str().ok_or(BAD)?)
    {
        return Err(BAD);
    }
    let steps = t["stops"].as_array().ok_or(BAD)?;
    let tickets = t["tickets"].as_array().ok_or(BAD)?;
    if !(1..=500).contains(&steps.len()) || !(1..=2000).contains(&tickets.len()) {
        return Err(LIMIT);
    }
    let mut ids = HashMap::new();
    for ticket in tickets {
        let id = ticket["ticketId"].as_str().ok_or(BAD)?;
        let fingerprint = ticket["baselineFingerprint"].as_str().ok_or(BAD)?;
        if id.parse::<u64>().unwrap_or(0) == 0
            || id.starts_with(['0', '+'])
            || fingerprint.len() != 64
            || !fingerprint.bytes().all(|c| c.is_ascii_hexdigit())
            || ticket["baselineStatus"].as_u64().is_none_or(|n| n > 6)
            || ids
                .insert(id, ticket["placeKey"].as_str().ok_or(BAD)?)
                .is_some()
        {
            return Err(BAD);
        }
    }
    let mut out = format!(
        "{} • {}",
        installation,
        t["timeZoneId"].as_str().ok_or(BAD)?
    );
    let mut sites = HashSet::new();
    for (i, step) in steps.iter().enumerate() {
        let place = step["siteId"].as_str().ok_or(BAD)?;
        if !analytics::guid(place) || !sites.insert(place) {
            return Err(BAD);
        }
        let key = format!("site:{place}");
        let mut numbers = vec![];
        for id in step["ticketIds"].as_array().ok_or(BAD)? {
            let ticket = id.as_str().ok_or(BAD)?;
            if ids.remove(ticket) != Some(key.as_str()) {
                return Err(BAD);
            }
            numbers.push(ticket);
        }
        if numbers.is_empty() {
            return Err(BAD);
        }
        write!(
            out,
            "\r\n{}. {} • {} • trajet {} min • visite {} min • tickets {}",
            i + 1,
            day(step["date"].as_str().ok_or(BAD)?)?,
            person(step["technicianKey"].as_str().ok_or(BAD)?)?,
            step["travelMinutes"].as_u64().ok_or(BAD)?,
            step["durationMinutes"].as_u64().ok_or(BAD)?,
            numbers.join(", ")
        )
        .map_err(|_| BAD)?;
    }
    if !ids.is_empty() {
        return Err(BAD);
    }
    Ok(out)
}
