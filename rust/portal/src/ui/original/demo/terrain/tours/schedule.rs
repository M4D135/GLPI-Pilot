//! Wall-clock visits grouped by assignee and day. A delay is a projection,
//! never an edit. Only use the exercise calendar and entered travel times.
use super::*;
use chrono::TimeZone;
fn iso(t: NaiveDateTime) -> String {
    t.format("%Y-%m-%dT%H:%M:%S").to_string()
}
struct Schedule {
    visits: Vec<Value>,
    loads: Vec<Value>,
    availability: Vec<Value>,
    unavailable: usize,
    warnings: Vec<String>,
    issues: Vec<Value>,
    travel: i64,
    waiting: i64,
    work: i64,
    late: usize,
    due: usize,
    unknown: usize,
    exportable: bool,
}
impl Schedule {
    fn fingerprint(&self) -> String {
        crate::document::hash(
            self.issues
                .iter()
                .map(Value::to_string)
                .collect::<String>()
                .into_bytes(),
        )
    }
    fn facts(&self, t: &Tour) -> Value {
        json!({"name":t.h.name,"tickets":t.source.len(),"stops":t.stops.len(),"interventionMinutes":self.work,
 "travelMinutes":self.travel,"waitingMinutes":self.waiting,"missedWindows":self.late,
 "closedSites":0,"missedDueDates":self.due,"unknownDueDates":self.unknown,"roadKm":null,"routedLegs":0,
 "explanation":"Simulation locale avec durées de trajet saisies et distances à vol d’oiseau."})
    }
}
impl Tour {
    pub(super) fn nearest(&mut self) {
        let mut point = self.h.start.coords();
        for i in 0..self.stops.len() {
            if !self.stops[i].edit.locked
                && let Some(p) = point
            {
                let closest = (i..self.stops.len())
                    .filter(|&j| !self.stops[j].edit.locked)
                    .min_by(|&a, &b| {
                        let km = |j: usize| distance(&[p.clone(), self.stops[j].loc.point()]);
                        km(a).total_cmp(&km(b))
                    })
                    .unwrap_or(i);
                self.stops.swap(i, closest);
            }
            point = Some(self.stops[i].loc.point());
        }
    }
    fn schedule(&self, d: &Demo, delay: Option<(usize, i64)>) -> Local<Schedule> {
        let mut out = Schedule {
            visits: Vec::new(),
            loads: vec![],
            availability: vec![],
            unavailable: 0,
            warnings: vec![],
            issues: vec![],
            travel: 0,
            waiting: 0,
            work: 0,
            late: 0,
            due: 0,
            unknown: 0,
            exportable: !self.stops.is_empty(),
        };
        if self.reconcile(d)?.iter().any(|r| r["changed"] == true) {
            out.exportable = false;
            out.warnings
                .push("Des tickets ont changé. Vérifiez le rapprochement des étapes.".into());
        }
        let tz = if self.h.time_zone_id == "Romance Standard Time" {
            chrono_tz::Europe::Paris
        } else {
            self.h
                .time_zone_id
                .parse::<chrono_tz::Tz>()
                .map_err(|_| INVALID)?
        };
        let mut groups = BTreeMap::<_, Vec<_>>::new();
        for (i, s) in self.stops.iter().enumerate() {
            groups.entry(s.key(self)).or_default().push((i, s));
        }
        let events = d.tour_bookings()?;
        for ((key, date), stops) in groups {
            let dt = day(date)?;
            let mut cursor = dt.and_time(clock(&self.h.start_time)?);
            let mut budget = allocation::Load::new(allocation::availability(d, key, dt)?);
            if !key.is_empty() {
                out.availability.push(budget.data.clone());
            }
            let offset = |t: NaiveDateTime| (t - dt.and_time(NaiveTime::MIN)).num_minutes();
            let name = person(d, key);
            let mut point = self.h.start.coords();
            let mut km = point.as_ref().map(|_| 0.);
            let (mut tickets, mut work, mut travel, mut waiting) = (0, 0, 0, 0);
            for &(idx, s) in &stops {
                let e = &s.edit;
                if let Some((i, by)) = delay
                    && i == idx
                {
                    cursor += TimeDelta::minutes(by);
                }
                let arrival = cursor + TimeDelta::minutes(e.travel_minutes);
                let start = if e.earliest.is_empty() {
                    arrival
                } else {
                    arrival.max(dt.and_time(clock(&e.earliest)?))
                };
                let finish = start + TimeDelta::minutes(e.duration_minutes);
                let late = !e.latest.is_empty() && finish > dt.and_time(clock(&e.latest)?);
                let wait = (start - arrival).num_minutes();
                let due = s
                    .ticket_ids
                    .iter()
                    .filter_map(|id| d.table.rows().iter().find(|r| r[0] == *id))
                    .filter_map(|r| time(&r[21]).ok())
                    .min();
                let after = due.is_some_and(|x| finish > x);
                let leg = point.map(|p| distance(&[p, s.loc.point()]));
                km = km.zip(leg).map(|(x, y)| x + y);
                point = Some(s.loc.point());
                let unavailable = !budget.charge(offset(cursor), offset(finish), Some(e));
                if unavailable {
                    out.unavailable += 1;
                    out.warnings.push(format!(
                        "{name} · présence, capacité ou compétence incompatible."
                    ));
                }
                let warning = if unavailable {
                    "Technicien indisponible"
                } else if late {
                    "Fin après la fenêtre prévue"
                } else if after {
                    "Intervention après une échéance de ticket"
                } else {
                    "Trajet saisi · distance à vol d’oiseau"
                };
                if late || after {
                    out.warnings.push(format!("{} · {warning}", s.loc.label()));
                }
                if let (Some(b), Some(end)) = (
                    tz.from_local_datetime(&start).single(),
                    tz.from_local_datetime(&finish).single(),
                ) {
                    for (owner, from, until, event) in &events {
                        if key == owner && b.timestamp() < *until && end.timestamp() > *from {
                            let message =
                                format!("{} · conflit de calendrier avec {event}", s.loc.label());
                            out.issues.push(json!({"kind":"tour-overlap","stopId":s.id,"severity":"warning","message":message,"from":from,"until":until}));
                            out.warnings.push(message);
                        }
                    }
                } else {
                    let message = "Horaire ambigu ou inexistant dans le fuseau de la tournée.";
                    out.issues.push(json!({"kind":"tour-time-invalid","severity":"danger","message":message,"stopId":s.id}));
                    out.warnings.push(message.into());
                    out.exportable = false;
                }
                out.visits.push(json!({"number":idx+1,"stopId":s.id,"place":s.loc.label(),"address":if s.loc.city_only{""}else{"Adresse fictive de démonstration"},"technician":name,"arrival":iso(arrival),"start":iso(start),"finish":iso(finish),"waitMinutes":wait,"late":late,"straightLineKm":leg,"roadKm":null,"travelMinutesUsed":e.travel_minutes,"siteClosed":false,"technicianUnavailable":unavailable,"dueExceeded":after,"warning":warning}));
                tickets += s.ticket_ids.len();
                work += e.duration_minutes;
                waiting += wait;
                travel += e.travel_minutes;
                cursor = finish;
                out.late += usize::from(late);
                out.due += usize::from(after);
                out.unknown += usize::from(due.is_none());
            }
            if !budget.charge(offset(cursor), offset(cursor) + self.h.return_minutes, None) {
                out.unavailable += 1;
                out.warnings.push(format!(
                    "{name} · retour incompatible avec la disponibilité."
                ));
            }
            travel += self.h.return_minutes;
            cursor += TimeDelta::minutes(self.h.return_minutes);
            let outside = cursor > dt.and_time(clock(&self.h.end_time)?);
            if outside {
                out.warnings
                    .push(format!("{name} · fin de journée dépassée le {date}"));
            }
            let total_km = km
                .zip(point)
                .zip(self.h.end.coords())
                .map(|((v, p), end)| v + distance(&[p, end]));
            out.loads.push(json!({"technician":name,"date":date,"stops":stops.len(),"tickets":tickets,"interventionMinutes":work,"travelMinutes":travel,"waitMinutes":waiting,"finish":iso(cursor),"outsideDay":outside,"straightLineKm":total_km,"roadKm":null}));
            out.work += work;
            out.travel += travel;
            out.waiting += waiting;
        }
        out.visits.sort_by_key(|v| v["number"].as_u64());
        Ok(out)
    }
    pub(super) fn fits(&self, d: &Demo) -> Local<Option<i64>> {
        let s = self.schedule(d, None)?;
        Ok((s.late == 0
            && s.unavailable == 0
            && s.issues.is_empty()
            && s.loads.iter().all(|v| v["outsideDay"] == false))
        .then_some(s.work + s.travel + s.waiting))
    }
    pub(super) fn transition(&mut self, d: &Demo, a: &Value, today: NaiveDate) -> Local<()> {
        let target = field(a, "state", 20)?;
        let reason = field(a, "reason", 1000)?.trim();
        if reason.is_empty()
            || !matches!(
                (self.state.as_str(), target),
                ("ready", "draft" | "done") | ("draft", "ready") | ("done", "draft")
            )
        {
            return Err("Vérifiez le nouvel état et indiquez un motif.");
        }
        if target == "ready" {
            let plan = self.schedule(d, None)?;
            if !plan.exportable
                || plan.unavailable > 0
                || plan.late > 0
                || plan.loads.iter().any(|l| l["outsideDay"] == true)
                || self.stops.iter().any(|s| s.key(self).0.is_empty())
            {
                return Err(
                    "Vérifiez les affectations, les horaires et le rapprochement des étapes.",
                );
            }
            if !plan.issues.is_empty()
                && (!flag(a, "allowCalendarConflicts", false)?
                    || a["calendarConflictFingerprint"] != plan.fingerprint())
            {
                return Err("Le calendrier commun signale un conflit à arbitrer.");
            }
        }
        if target == "done"
            && self
                .stops
                .iter()
                .any(|s| day(s.key(self).1).is_ok_and(|v| v > today))
        {
            return Err("Une visite future ne peut pas être déclarée effectuée.");
        }
        self.change(target, reason);
        Ok(())
    }
    pub(super) fn report(&self, d: &Demo, op: &str, a: &Value) -> Local<Value> {
        if op == "terrain.tours.reconciliation" {
            let all = self.reconcile(d)?;
            let filter = flag(a, "changedOnly", false)?;
            let mut v = page(
                a,
                all.iter()
                    .filter(|r| !filter || r["state"] != "Inchangé")
                    .cloned()
                    .collect(),
            )?;
            for k in ["missing", "completed", "changed"] {
                v[k] = json!(
                    all.iter()
                        .filter(|r| if k == "missing" {
                            r["sourceIndex"].is_null()
                        } else {
                            r[k] == true
                        })
                        .count()
                );
            }
            return Ok(v);
        }
        let s = self.schedule(d, None)?;
        match op{
 "terrain.tours.stops"=>page(a,self.stops.iter().zip(s.visits).enumerate().map(|(i,(stop,v))|json!({"number":i+1,"stop":stop,"technician":v["technician"],"place":v["place"],"visit":v,"weather":null})).collect()),
 "terrain.tours.delay"=>{
 let projected=self.schedule(d,Some((self.stop(a)?,number(a,"delay",0,1,1440)?)))?;
 let mut items=vec![];
 for ((mut v,old),stop) in projected.visits.into_iter().zip(s.visits).zip(&self.stops){
 let shifted=v["start"]!=old["start"]||v["finish"]!=old["finish"];
 v["shifted"]=json!(shifted);
 v["risk"]=json!(shifted&&(v["late"]==true||v["dueExceeded"]==true||v["technicianUnavailable"]==true||stop.edit.locked||v["finish"].as_str().and_then(|v|v.get(..10))!=old["finish"].as_str().and_then(|v|v.get(..10))));
 v["before"]=old["start"].clone();items.push(v);
 }
 Ok(json!({"items":items,"warnings":projected.warnings,"technicians":projected.loads}))
 }
 "terrain.tours.compare"=>{
 let other=d.terrain.tours.saved.get(field(a,"otherId",40)?).ok_or("La tournée à comparer n’existe plus.")?;
 Ok(json!({"current":s.facts(self),"other":other.schedule(d,None)?.facts(other),"sameBasket":self.source.keys().eq(other.source.keys())}))
 }
 "terrain.tours.calculate"=>{
 let mut visits=s.visits.clone();visits.sort_by_key(|v|v["start"].to_string());
 let mut v=page(a,visits)?;
 v["canExportCalendar"]=json!(s.exportable);v["warnings"]=json!(s.warnings.iter().take(100).collect::<Vec<_>>());v["warningCount"]=json!(s.warnings.len());
 v["calendarIssues"]=json!(s.issues);v["calendarConflictFingerprint"]=json!(s.fingerprint());
 v["totals"]=json!({"interventions":s.work,"travel":s.travel,"waiting":s.waiting,"late":s.late,"closed":0,"unavailable":s.unavailable});
 v["technicians"]=json!(s.loads);v["availability"]=json!(s.availability);v["facts"]=s.facts(self);
 Ok(v)
 }
 _=>Err(BAD)
 }
    }
}
