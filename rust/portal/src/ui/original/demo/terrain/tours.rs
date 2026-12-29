//! Planning in the original exercise. The register, orders and draft live only
//! as long as this exercise, like its corrections and calendar.
use super::super::{now, technicians, time};
use super::*;
use chrono::{NaiveDate, NaiveDateTime, NaiveTime, TimeDelta};
use serde::{Deserialize, Serialize};
mod allocation;
pub(in crate::ui::original) mod exports;
mod projection;
mod schedule;
#[cfg(test)]
mod tests;
pub(in crate::ui::original) const OPS: &[&str] = &[
    "terrain.services.get",
    "terrain.services.save",
    "terrain.tours.capacity",
    "terrain.tours.allocate",
    "terrain.tours.basket",
    "terrain.tours.select",
    "terrain.tours.projection",
    "terrain.tours.projectionMove",
    "terrain.tours.projectionSave",
    "terrain.tours.create",
    "terrain.tours.createFromSearch",
    "terrain.tours.open",
    "terrain.tours.edit",
    "terrain.tours.stops",
    "terrain.tours.stopEdit",
    "terrain.tours.move",
    "terrain.tours.proximity",
    "terrain.tours.rebuild",
    "terrain.tours.calculate",
    "terrain.tours.reconciliation",
    "terrain.tours.delay",
    "terrain.tours.compare",
    "terrain.tours.save",
    "terrain.tours.duplicate",
    "terrain.tours.delete",
    "terrain.tours.transition",
    "terrain.tours.day",
    "terrain.tours.point",
    "terrain.tours.list",
    "terrain.tours.state",
    "workspace.publishTour",
    "terrain.reference.lookup",
];
const INVALID: &str = "Vérifiez les dates, les horaires, le nom et les étapes de la tournée.";
const RELOAD: &str = "La tournée a changé. Rechargez son planning avant de poursuivre.";
const DISCARD: &str = "Enregistrez la tournée en cours ou confirmez l’abandon de son brouillon avant de changer de tournée.";
pub(super) fn day(s: &str) -> Local<NaiveDate> {
    use chrono::Datelike;
    NaiveDate::parse_from_str(s, "%Y-%m-%d")
        .ok()
        .filter(|d| (2000..=2100).contains(&d.year()) && d.to_string() == s)
        .ok_or(INVALID)
}
fn clock(s: &str) -> Local<NaiveTime> {
    NaiveTime::parse_from_str(s, "%H:%M")
        .ok()
        .filter(|t| t.format("%H:%M").to_string() == s)
        .ok_or(INVALID)
}
fn flag(a: &Value, k: &str, default: bool) -> Local<bool> {
    a.get(k).map_or(Ok(default), |v| v.as_bool().ok_or(BAD))
}
fn number(a: &Value, k: &str, default: i64, lo: i64, hi: i64) -> Local<i64> {
    let n = a.get(k).map_or(Ok(default), |v| v.as_i64().ok_or(BAD))?;
    (lo..=hi).contains(&n).then_some(n).ok_or(BAD)
}
pub(super) fn page(a: &Value, rows: Vec<Value>) -> Local<Value> {
    let offset = number(a, "offset", 0, 0, 1_000_000)? as usize;
    let limit = number(a, "limit", 50, 1, 200)? as usize;
    Ok(
        json!({"offset":offset,"limit":limit,"total":rows.len(),"items":rows.into_iter().skip(offset).take(limit).collect::<Vec<_>>()}),
    )
}
fn bounds(index: usize, n: usize, a: &Value) -> Local<usize> {
    match number(a, "delta", 0, -1, 1)? {
        1 => Ok((index + 1).min(n - 1)),
        -1 => Ok(index.saturating_sub(1)),
        _ => Err(BAD),
    }
}
fn stamp() -> String {
    chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).to_rfc3339()
}
fn person(d: &Demo, key: &str) -> String {
    technicians(&d.table)
        .get(key)
        .cloned()
        .unwrap_or_else(|| "À attribuer".into())
}
fn place_key(l: Location) -> String {
    if l.city_only {
        format!("city:{}", l.city_id())
    } else {
        format!("site:{}", l.site_id())
    }
}
fn stop_site(l: Location) -> String {
    if l.city_only {
        String::new()
    } else {
        l.site_id()
    }
}
#[derive(Default, Serialize, Deserialize, Clone)]
#[serde(rename_all = "camelCase")]
struct Point {
    label: String,
    latitude: Option<f64>,
    longitude: Option<f64>,
}
impl Point {
    fn checked(&self) -> Local<()> {
        if self.label.encode_utf16().count() > 500 || self.label.chars().any(char::is_control) {
            return Err(INVALID);
        }
        match (self.latitude, self.longitude) {
            (None, None) => Ok(()),
            (Some(x), Some(y)) if x.abs() <= 90. && y.abs() <= 180. => Ok(()),
            _ => Err(INVALID),
        }
    }
    fn coords(&self) -> Option<Place> {
        Some(Place {
            id: String::new(),
            name: self.label.clone(),
            lat: Some(self.latitude?),
            lon: Some(self.longitude?),
        })
    }
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Header {
    name: String,
    date: String,
    start_time: String,
    end_time: String,
    time_zone_id: String,
    technician_key: String,
    start: Point,
    end: Point,
    return_minutes: i64,
    notes: String,
}
impl Header {
    fn check(&self) -> Local<()> {
        day(&self.date)?;
        self.start.checked()?;
        self.end.checked()?;
        if self.name.trim().is_empty()
            || self.name.encode_utf16().count() > 120
            || self.name.chars().any(char::is_control)
            || self.technician_key.encode_utf16().count() > 400
            || self.technician_key.chars().any(char::is_control)
            || self.notes.encode_utf16().count() > 4000
            || self.notes.contains('\0')
            || !(0..=1440).contains(&self.return_minutes)
            || clock(&self.start_time)? >= clock(&self.end_time)?
        {
            return Err(INVALID);
        }
        if self.time_zone_id != "Romance Standard Time"
            && self.time_zone_id.parse::<chrono_tz::Tz>().is_err()
        {
            return Err("Fuseau horaire inconnu.");
        }
        Ok(())
    }
}
#[derive(Clone, Serialize)]
#[serde(rename_all = "camelCase")]
struct Stop {
    id: String,
    city_id: String,
    site_id: String,
    ticket_ids: Vec<String>,
    #[serde(skip)]
    loc: Location,
    #[serde(flatten)]
    edit: Details,
}
#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Details {
    date: String,
    technician_key: String,
    duration_minutes: i64,
    travel_minutes: i64,
    earliest: String,
    latest: String,
    locked: bool,
    notes: String,
    required_skills: Vec<String>,
    contact: String,
    equipment: String,
}
impl Details {
    fn check(&self) -> Local<()> {
        if !self.date.is_empty() {
            day(&self.date)?;
        }
        for value in [&self.earliest, &self.latest] {
            if !value.is_empty() {
                clock(value)?;
            }
        }
        if !(1..=1440).contains(&self.duration_minutes)
            || !(0..=1440).contains(&self.travel_minutes)
            || (!self.latest.is_empty() && self.earliest > self.latest)
            || self.technician_key.encode_utf16().count() > 400
            || self.technician_key.chars().any(char::is_control)
            || [&self.notes, &self.contact, &self.equipment]
                .iter()
                .any(|s| s.encode_utf16().count() > 2000 || s.contains('\0'))
            || self.required_skills.len() > 50
            || self.required_skills.iter().any(|s| {
                s.trim().is_empty()
                    || s.encode_utf16().count() > 120
                    || s.chars().any(char::is_control)
            })
        {
            return Err(INVALID);
        }
        Ok(())
    }
}
impl Stop {
    fn key<'a>(&'a self, t: &'a Tour) -> (&'a str, &'a str) {
        (
            if self.edit.technician_key.is_empty() {
                &t.h.technician_key
            } else {
                &self.edit.technician_key
            },
            if self.edit.date.is_empty() {
                &t.h.date
            } else {
                &self.edit.date
            },
        )
    }
}
#[derive(Clone)]
pub(super) struct Tour {
    id: String,
    h: Header,
    stops: Vec<Stop>,
    source: BTreeMap<String, (Location, String)>,
    state: String,
    history: Vec<Value>,
    updated: String,
    extracted: String,
}
impl Tour {
    fn header(&self) -> Value {
        let mut v = json!(self.h);
        let label = match self.state.as_str() {
            "ready" => "Prête",
            "done" => "Effectuée",
            _ => "Brouillon",
        };
        v.as_object_mut().unwrap().extend(json!({"id":self.id,"tickets":self.source.len(),"stops":self.stops.len(),"state":self.state,"stateLabel":label,"updatedUtc":self.updated,"sourceExtractedAt":self.extracted,"stateHistory":self.history,"roadSegments":0,"weatherObservations":0}).as_object().unwrap().clone());
        v
    }
    fn create(d: &Demo, rows: &BTreeSet<usize>, a: &Value) -> Local<Self> {
        let h = Header {
            name: field(a, "name", 120)?.to_owned(),
            date: field(a, "date", 10)?.to_owned(),
            start_time: "08:30".into(),
            end_time: "17:30".into(),
            time_zone_id: "Romance Standard Time".into(),
            technician_key: field(a, "technician", 400)?.trim().to_uppercase(),
            start: Point::default(),
            end: Point::default(),
            return_minutes: 0,
            notes: String::new(),
        };
        h.check()?;
        if !(1..=2000).contains(&rows.len()) {
            return Err(SELECTION);
        }
        let mut t = Self {
            id: team::guid()?,
            h,
            stops: vec![],
            source: BTreeMap::new(),
            state: "draft".into(),
            history: vec![],
            updated: stamp(),
            extracted: d.opened.format("%Y-%m-%dT%H:%M:%S").to_string(),
        };
        for &i in rows {
            let row = d.table.rows().get(i).ok_or(SELECTION)?;
            let loc = d.terrain.at(row)?.0;
            if t.source
                .insert(row[0].clone(), (loc, row[2].clone()))
                .is_some()
            {
                return Err(SELECTION);
            }
            if let Some(s) = t.stops.iter_mut().find(|s| s.loc == loc) {
                s.ticket_ids.push(row[0].clone())
            } else {
                t.stops.push(Stop {
                    id: team::guid()?,
                    city_id: loc.city_id(),
                    site_id: stop_site(loc),
                    ticket_ids: vec![row[0].clone()],
                    loc,
                    edit: Details {
                        technician_key: t.h.technician_key.clone(),
                        duration_minutes: 30,
                        travel_minutes: 15,
                        ..Default::default()
                    },
                })
            }
        }
        Ok(t)
    }
    fn change(&mut self, state: &str, why: &str) {
        if state != self.state {
            self.history
                .push(json!({"from":self.state,"to":state,"reason":why.trim(),"at":stamp()}));
            if self.history.len() > 100 {
                self.history.remove(0);
            }
            self.state = state.into();
        }
    }
    fn stop(&self, a: &Value) -> Local<usize> {
        self.stops
            .iter()
            .position(|s| a["stopId"] == s.id)
            .ok_or("Étape absente de cette tournée.")
    }
    fn duplicate(&mut self, a: &Value) -> Local<()> {
        self.h.name = field(a, "name", 120)?.to_owned();
        self.h.check()?;
        self.id = team::guid()?;
        self.history.clear();
        self.state = "draft".into();
        self.updated = stamp();
        for s in &mut self.stops {
            s.id = team::guid()?;
        }
        Ok(())
    }
    fn reconcile(&self, d: &Demo) -> Local<Vec<Value>> {
        let mut out = vec![];
        for (id, (loc, status)) in &self.source {
            let current = d.table.rows().iter().enumerate().find(|(_, r)| r[0] == *id);
            let (index, key, changed, completed) = if let Some((i, row)) = current {
                let site = d.terrain.at(row)?.0;
                (
                    Some(i),
                    place_key(site),
                    site != *loc || row[2] != *status,
                    !classify(row, d.opened)?[0],
                )
            } else {
                (None, String::new(), true, false)
            };
            let state = if index.is_none() {
                "Absent"
            } else if changed {
                "Modifié"
            } else {
                "Inchangé"
            };
            out.push(json!({"ticketId":id,"sourceIndex":index,"state":state,"detail":if changed{"Vérifier le lieu ou le statut du ticket."}else{""},"currentPlaceKey":key,"changed":changed,"completed":completed}));
        }
        Ok(out)
    }
    fn rebuild(&mut self, d: &Demo, a: &Value) -> Local<()> {
        let completed = flag(a, "removeCompleted", false)?;
        let absent = flag(a, "removeAbsent", false)?;
        let mut rows = BTreeSet::new();
        for r in self.reconcile(d)? {
            let locked = self
                .stops
                .iter()
                .any(|s| s.edit.locked && s.ticket_ids.iter().any(|i| r["ticketId"] == *i));
            if locked && r["changed"] == true {
                return Err("Déverrouillez les étapes modifiées avant de les reconstruire.");
            }
            if !locked && completed && r["completed"] == true {
                continue;
            }
            if let Some(i) = r["sourceIndex"].as_u64() {
                rows.insert(i as usize);
            } else if !absent {
                return Err(STALE);
            }
        }
        let mut rebuilt = Self::create(
            d,
            &rows,
            &json!({"date":self.h.date,"name":self.h.name,"technician":self.h.technician_key}),
        )?;
        let mut ordered = vec![];
        for old in &self.stops {
            if let Some(i) = rebuilt.stops.iter().position(|s| s.loc == old.loc) {
                let mut s = rebuilt.stops.remove(i);
                if old.edit.locked && s.ticket_ids != old.ticket_ids {
                    return Err("Une étape verrouillée serait modifiée.");
                }
                s.edit = old.edit.clone();
                s.id.clone_from(&old.id);
                ordered.push(s)
            }
        }
        ordered.append(&mut rebuilt.stops);
        self.stops = ordered;
        self.source = rebuilt.source;
        Ok(())
    }
}
#[derive(Default)]
pub(super) struct Registry {
    pub(super) version: u64,
    pub(super) dirty: bool,
    draft: Option<Tour>,
    saved: BTreeMap<String, Tour>,
    baseline: Option<String>,
    services: Option<Value>,
    basket: BTreeSet<usize>,
    projection: projection::Order,
    reports: BTreeMap<String, exports::Briefing>,
}
impl Registry {
    fn state(&self, revision: u64) -> Value {
        json!({"revision":revision,"draftVersion":self.version,"dirty":self.dirty,"recoveredAt":null,"selected":self.basket.len(),"draft":self.draft.as_ref().map(Tour::header),"loaded":true,"historical":false})
    }
    fn replace(&mut self, t: Option<Tour>, dirty: bool) {
        self.version += 1;
        self.dirty = dirty;
        self.draft = t;
    }
    fn switch(&self, a: &Value) -> Local<()> {
        if self.dirty && !flag(a, "discardDraft", false)? {
            return Err(DISCARD);
        }
        Ok(())
    }
    fn checked(&self, a: &Value) -> Local<&Tour> {
        let t = self.draft.as_ref().ok_or("Créez ou ouvrez une tournée.")?;
        if a["draftVersion"] != self.version {
            return Err(RELOAD);
        }
        Ok(t)
    }
    fn persist(&mut self, mut t: Tour) -> Local<()> {
        if self.saved.get(&t.id).map(|t| &t.updated) != self.baseline.as_ref() {
            return Err(RELOAD);
        }
        if self.saved.len() >= 500 && self.baseline.is_none() {
            return Err("Registre complet.");
        }
        t.updated = stamp();
        self.baseline = Some(t.updated.clone());
        self.saved.insert(t.id.clone(), t.clone());
        self.replace(Some(t), false);
        Ok(())
    }
}

impl Demo {
    pub(in crate::ui::original) fn tours(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
        search: Option<BTreeSet<usize>>,
    ) -> Local<Value> {
        let reg = &self.terrain.tours;
        match op {
            "terrain.services.get" | "terrain.services.save" => {
                return allocation::services(
                    &mut self.terrain.tours.services,
                    a,
                    op == "terrain.services.save",
                );
            }
            "terrain.reference.lookup" => return projection::lookup(self, a),
            "workspace.publishTour" => {
                let t = reg
                    .saved
                    .get(field(a, "id", 80)?)
                    .ok_or("Enregistrez cette tournée avant de la partager.")?;
                if (reg.dirty && reg.draft.as_ref().is_some_and(|x| x.id == t.id))
                    || t.reconcile(self)?.iter().any(|r| r["changed"] == true)
                {
                    return Err(RELOAD);
                }
                let site = "https://simulation.glpi-pilot.invalid";
                let tickets=t.source.iter().map(|(id,(loc,status))|{
                    let key=place_key(*loc);
                    let stamp=crate::document::hash(format!("{id}/{key}/{status}"));
                    json!({"ticketId":id,"placeKey":key,"baselineStatus":crate::signals::status(status),"baselineFingerprint":stamp})
                }).collect::<Vec<_>>();
                let stops = t
                    .stops
                    .iter()
                    .map(|step| {
                        let mut row = json!(step);
                        if step.edit.date.is_empty() {
                            row["date"] = json!(t.h.date)
                        }
                        if step.edit.technician_key.is_empty() {
                            row["technicianKey"] = json!(t.h.technician_key)
                        }
                        for key in ["notes", "contact", "equipment"] {
                            row[key] = json!("")
                        }
                        row
                    })
                    .collect::<Vec<_>>();
                let data = json!({"format":1,"schema":"glpi-pilot.business-document","installation":site,
                    "tour":{"id":t.id,"sourceKey":site,"name":t.h.name,"date":t.h.date,"startTime":t.h.start_time,"endTime":t.h.end_time,"timeZoneId":t.h.time_zone_id,"returnMinutes":t.h.return_minutes,"state":t.state,"updatedUtc":t.updated,"stops":stops,"tickets":tickets}});
                let title = format!("Tournée · {}", t.h.name);
                let body = format!(
                    "{} · {}–{}\n{} tickets · {} étapes. Simulation uniquement.",
                    t.h.date,
                    t.h.start_time,
                    t.h.end_time,
                    tickets.len(),
                    stops.len()
                );
                let item = team::Change::new_tour(&title, &body, &data)?.item;
                return Ok(json!(self.space.save(item, None)?));
            }
            "terrain.tours.state" => return Ok(reg.state(rev)),
            "terrain.tours.point" => return projection::point(a),
            "terrain.tours.list" => return self.list_tours(a, search),
            "terrain.tours.day" => return reg.for_day(a),
            _ => {}
        }
        if a["revision"] != rev {
            return Err(STALE);
        }
        match op {
            "terrain.tours.select" => {
                let mut picked = reg.basket.clone();
                if flag(a, "clear", false)? {
                    picked.clear()
                } else {
                    let selected = flag(a, "selected", true)?;
                    let rows = a["rows"]
                        .as_array()
                        .filter(|v| v.len() <= 2000)
                        .ok_or(SELECTION)?;
                    for row in rows {
                        let i = row
                            .as_u64()
                            .filter(|n| *n < self.table.rows().len() as u64)
                            .ok_or(SELECTION)? as usize;
                        if selected {
                            picked.insert(i);
                        } else {
                            picked.remove(&i);
                        }
                    }
                }
                if picked.len() > 2000 {
                    return Err(SELECTION);
                }
                self.terrain.tours.basket = picked;
                return Ok(json!({"selected":self.terrain.tours.basket.len(),"revision":rev}));
            }
            "terrain.tours.basket"
            | "terrain.tours.projection"
            | "terrain.tours.projectionSave"
            | "terrain.tours.projectionMove" => return self.project(op, a, rev),
            "terrain.tours.open" => {
                reg.switch(a)?;
                let t = reg
                    .saved
                    .get(field(a, "id", 40)?)
                    .ok_or("Tournée introuvable.")?
                    .clone();
                let r = &mut self.terrain.tours;
                r.baseline = Some(t.updated.clone());
                r.replace(Some(t), false)
            }
            "terrain.tours.create" | "terrain.tours.createFromSearch" => {
                reg.switch(a)?;
                let rows = if op == "terrain.tours.create" {
                    &reg.basket
                } else {
                    search.as_ref().ok_or(SELECTION)?
                };
                let t = Tour::create(self, rows, a)?;
                let r = &mut self.terrain.tours;
                r.baseline = None;
                r.replace(Some(t), true)
            }
            _ => {
                let mut t = reg.checked(a)?.clone();
                if matches!(op, "terrain.tours.allocate" | "terrain.tours.capacity") {
                    let options = t.capacity(self, a)?;
                    let count = options
                        .iter()
                        .filter(|v| v["capacityMinutes"].is_null())
                        .count();
                    if op == "terrain.tours.capacity" {
                        let mut v = page(a, options)?;
                        v["revision"] = json!(rev);
                        v["unknown"] = json!(count);
                        return Ok(v);
                    }
                    let mut outcome = t.distribute(self, &options)?;
                    self.terrain.tours.replace(Some(t), true);
                    outcome["state"] = self.terrain.tours.state(rev);
                    outcome["unknownCapacity"] = json!(count);
                    return Ok(outcome);
                }
                match op {
                    "terrain.tours.calculate"
                    | "terrain.tours.delay"
                    | "terrain.tours.stops"
                    | "terrain.tours.compare"
                    | "terrain.tours.reconciliation" => {
                        let mut data = t.report(self, op, a)?;
                        data["revision"] = json!(rev);
                        data["draftVersion"] = json!(reg.version);
                        return Ok(data);
                    }
                    "terrain.tours.delete" => {
                        if !flag(a, "confirmed", false)? {
                            return Err("Confirmez la suppression de cette tournée locale.");
                        }
                        if reg.baseline.is_none()
                            || reg.saved.get(&t.id).map(|s| &s.updated) != reg.baseline.as_ref()
                        {
                            return Err(RELOAD);
                        }
                        let r = &mut self.terrain.tours;
                        r.saved.remove(&t.id);
                        r.reports.remove(&t.id);
                        r.baseline = None;
                        r.replace(None, false);
                        return Ok(r.state(rev));
                    }
                    "terrain.tours.save" | "terrain.tours.transition" => {
                        if op == "terrain.tours.transition" {
                            t.transition(self, a, now()?.date())?;
                        }
                        let r = &mut self.terrain.tours;
                        r.persist(t)?;
                        return Ok(r.state(rev));
                    }
                    "terrain.tours.duplicate" => {
                        t.duplicate(a)?;
                        self.terrain.tours.baseline = None;
                    }
                    "terrain.tours.edit" => {
                        t.h = serde_json::from_value(a["fields"].clone()).map_err(|_| INVALID)?;
                        t.h.check()?;
                    }
                    "terrain.tours.stopEdit" => {
                        let idx = t.stop(a)?;
                        let edit: Details =
                            serde_json::from_value(a["fields"].clone()).map_err(|_| INVALID)?;
                        edit.check()?;
                        t.stops[idx].edit = edit;
                    }
                    "terrain.tours.move" => {
                        let i = t.stop(a)?;
                        let j = bounds(i, t.stops.len(), a)?;
                        if i != j && (t.stops[i].edit.locked || t.stops[j].edit.locked) {
                            return Err(
                                "Déverrouillez les étapes concernées pour modifier leur position.",
                            );
                        }
                        t.stops.swap(i, j)
                    }
                    "terrain.tours.proximity" => t.nearest(),
                    "terrain.tours.rebuild" => t.rebuild(self, a)?,
                    _ => return Err(BAD),
                }
                t.change("draft", "Modification du planning après validation");
                self.terrain.tours.replace(Some(t), true)
            }
        }
        Ok(self.terrain.tours.state(rev))
    }
    fn list_tours(&self, a: &Value, search: Option<BTreeSet<usize>>) -> Local<Value> {
        let query = field(a, "search", 120)?.to_uppercase();
        let state = field(a, "state", 20)?;
        let date = field(a, "date", 10)?;
        if !date.is_empty() {
            day(date)?;
        }
        if !matches!(state, "" | "draft" | "ready" | "done") {
            return Err(INVALID);
        }
        let mut rows = self
            .terrain
            .tours
            .saved
            .values()
            .filter(|t| {
                (state.is_empty() || state == t.state)
                    && (date.is_empty()
                        || t.h.date == date
                        || t.stops.iter().any(|s| s.edit.date == date))
                    && t.h.name.to_uppercase().contains(&query)
                    && search.as_ref().is_none_or(|ids| {
                        ids.iter().any(|&i| {
                            self.table
                                .rows()
                                .get(i)
                                .is_some_and(|r| t.source.contains_key(&r[0]))
                        })
                    })
            })
            .collect::<Vec<_>>();
        rows.sort_by_key(|t| (std::cmp::Reverse(t.h.date.clone()), t.h.name.to_uppercase()));
        page(a, rows.into_iter().map(Tour::header).collect())
    }
}
impl Registry {
    fn for_day(&self, a: &Value) -> Local<Value> {
        let date = field(a, "date", 10)?;
        day(date)?;
        let tech = field(a, "technician", 400)?.to_uppercase();
        let mut rows = vec![];
        for t in self.saved.values() {
            let mut groups = BTreeMap::<_, Vec<_>>::new();
            for s in &t.stops {
                let (key, when) = s.key(t);
                if when == date && (tech.is_empty() || tech == key) {
                    groups.entry(key).or_default().extend(&s.ticket_ids);
                }
            }
            for (key, ids) in groups {
                rows.push(json!({"tourId":t.id,"name":t.h.name,"date":date,"state":t.state,"startTime":t.h.start_time,"endTime":t.h.end_time,"technicianKey":key,"ticketIds":ids}))
            }
        }
        rows.sort_by_key(|v| (v["startTime"].to_string(), v["name"].to_string()));
        page(a, rows)
    }
}

impl Demo {
    pub(in crate::ui::original) fn map_visits(
        &self,
        model: &mut Value,
        indices: &BTreeSet<usize>,
    ) -> Local<()> {
        let date = field(&model["filters"], "visitDate", 10)?;
        let filters = &model["filters"];
        let mut keys = filters["technicianKeys"]
            .as_array()
            .cloned()
            .unwrap_or_default();
        if filters["mine"] == true {
            keys = vec![json!(self.people.identity)];
        }
        let ids = indices
            .iter()
            .filter_map(|&i| self.table.rows().get(i))
            .map(|r| &r[0])
            .collect::<BTreeSet<_>>();
        let mut visits = vec![];
        for t in self
            .terrain
            .tours
            .saved
            .values()
            .filter(|t| t.state != "done")
        {
            for s in &t.stops {
                let (key, when) = s.key(t);
                if date != when
                    || !keys.is_empty()
                        && !keys
                            .iter()
                            .any(|k| k == if key.is_empty() { "@unassigned" } else { key })
                {
                    continue;
                }
                let count = s.ticket_ids.iter().filter(|id| ids.contains(*id)).count();
                if count == 0 {
                    continue;
                }
                let l = s.loc;
                let place = json!({"id":place_key(l),"label":l.label(),"address":if l.city_only{""}else{"Adresse fictive de démonstration"},"precision":if l.city_only{"Commune"}else{"Site"},"latitude":l.point().lat,"longitude":l.point().lon});
                visits.push(json!({"id":format!("{}:{}",t.id,s.id),"tourId":t.id,"tourName":t.h.name,"date":when,"state":t.state,"technicianKey":key,"technician":person(self,key),"count":s.ticket_ids.len(),"inScope":count,"place":place,"label":format!("PRÉVU · {when}")}));
            }
        }
        model["visits"] = json!(visits);
        Ok(())
    }
    pub(super) fn preview_tour(&self, rows: &BTreeSet<usize>, a: &Value) -> Local<(Tour, Value)> {
        let key = field(a, "technicianKey", 400)?;
        if !key.is_empty() && !technicians(&self.table).contains_key(key) {
            return Err("Choisissez un technicien du relevé.");
        }
        let mut opts = a.clone();
        opts["technician"] = json!(key);
        let t = Tour::create(self, rows, &opts)?;
        let r = &self.terrain.tours;
        let stops=t.stops.iter().map(|s|json!({"place":s.loc.label(),"date":t.h.date,"count":s.ticket_ids.len(),"point":{"label":s.loc.label(),"latitude":s.loc.point().lat,"longitude":s.loc.point().lon}})).collect::<Vec<_>>();
        let v = json!({"name":t.h.name,"date":t.h.date,"technician":person(self,key),"tickets":rows.len(),"unlocated":0,"stops":stops,"dirtyDraft":r.dirty,"currentDraftName":r.draft.as_ref().filter(|_|r.dirty).map_or("",|t|t.h.name.as_str()),"simulation":true});
        Ok((t, v))
    }
    pub(super) fn apply_tour(
        &mut self,
        version: u64,
        t: Tour,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        let reg = &mut self.terrain.tours;
        if version != reg.version {
            return Err(RELOAD);
        }
        reg.switch(a)?;
        let id = t.id.clone();
        reg.baseline = None;
        reg.replace(Some(t), true);
        Ok(
            json!({"tourId":id,"draftVersion":reg.version,"revision":rev,"saved":false,"simulation":true}),
        )
    }
}
