//! Projections for the original calendar. Search and personal scope narrow
//! cards and backlog, never the resources used to detect conflicts.
use super::*;

pub(super) fn resource_id(key: &str) -> String {
    crate::hash(format!("calendar-resource:{key}"))[..32].to_owned()
}

pub(super) struct Context<'a> {
    pub plan: &'a Plan,
    pub tours: Option<&'a TourScope>,
    pub settings: &'a Value,
    pub catalog: &'a [Value],
    pub teams: &'a [Value],
    pub due: &'a [Value],
    pub personal: &'a str,
    pub loaded: bool,
    pub revision: u64,
    pub now: Instant,
    pub zone: &'a str,
    pub simulated: bool,
}
fn list(v: &Value) -> &[Value] {
    v.as_array().map_or(&[], Vec::as_slice)
}
fn strings(v: &Value) -> impl Iterator<Item = &str> {
    list(v).iter().filter_map(Value::as_str)
}
fn text(v: &Value) -> &str {
    v.as_str().unwrap_or_default()
}
fn references(v: &Value) -> impl Iterator<Item = &str> {
    list(&v["tickets"]).iter().filter_map(|t| t["key"].as_str())
}

fn summary(events: &[&Event]) -> Value {
    let people = events
        .iter()
        .map(|e| strings(&e.record["participantKeys"]).collect::<Vec<_>>())
        .collect::<Vec<_>>();
    let tickets = events
        .iter()
        .map(|e| references(&e.record).collect::<Vec<_>>())
        .collect::<Vec<_>>();
    let data = events
        .iter()
        .enumerate()
        .map(|(i, e)| calendar::Occurrence {
            key: &e.key,
            kind: text(&e.record["kind"]),
            state: text(&e.record["state"]),
            participants: &people[i],
            tickets: &tickets[i],
            site_id: text(&e.record["siteId"]),
            start_utc: e.start,
            end_utc: e.end,
        })
        .collect::<Vec<_>>();
    let mut result = json!(calendar::summarize(&data));
    for name in ["interventionHours", "personHours", "unavailabilityHours"] {
        if let Some(hours) = result[name].as_f64().filter(|n| n.fract() == 0.) {
            result[name] = json!(hours as i64)
        }
    }
    result
}
fn technicians(row: &Value, selected: &BTreeSet<String>) -> bool {
    selected.is_empty()
        || strings(&row["participantKeys"]).any(|p| selected.contains(p))
        || selected.contains("@unassigned") && list(&row["participantKeys"]).is_empty()
}
fn linked(events: &[Event], key: &str, w: &Range, now: Instant) -> Value {
    let matches = events
        .iter()
        .filter(|e| e.contains("tickets", key))
        .collect::<Vec<_>>();
    let upcoming = matches
        .iter()
        .filter(|e| e.end >= now && e.record["state"] != "cancelled")
        .take(8)
        .map(|e| &e.record)
        .collect::<Vec<_>>();
    let mut past = matches
        .iter()
        .filter(|e| e.end < now || !e.open())
        .collect::<Vec<_>>();
    past.sort_by_key(|e| std::cmp::Reverse(e.start));
    let ids = matches
        .iter()
        .map(|e| text(&e.record["interventionId"]))
        .collect::<BTreeSet<_>>();
    json!({"upcoming":upcoming,"past":past.iter().take(5).map(|e|&e.record).collect::<Vec<_>>(),
        "total":matches.len(),"from":w.from.to_string(),"to":w.to.to_string(),"linkedInterventions":ids.len()})
}
impl Context<'_> {
    fn sites(&self) -> (Vec<Value>, Vec<Value>) {
        let map = &self.settings["cities"];
        let cities=list(&map["cities"]).iter().map(|c|json!({"id":c["id"],"label":c["name"],"name":c["name"],"postalCode":c["postalCode"],"latitude":c["latitude"],"longitude":c["longitude"]})).collect::<Vec<_>>();
        let names = cities
            .iter()
            .map(|c| (text(&c["id"]), text(&c["name"])))
            .collect::<BTreeMap<_, _>>();
        let sites=list(&map["sites"]).iter().map(|s|{
            let mut out=json!({"label":s["name"],"city":names.get(text(&s["cityId"])).copied().unwrap_or_default()});
            for k in ["id","name","cityId","address","latitude","longitude","contact","equipment","openings","closedDates"]{out[k]=s[k].clone()}
            out
        }).collect();
        (sites, cities)
    }
    pub(super) fn resources(&self, w: &Range) -> Local<Vec<Value>> {
        let mut saved = BTreeMap::new();
        for r in &self.plan.resources {
            let key = text(&r["key"]);
            if saved.insert(key, r).is_some() {
                return Err(INVALID);
            }
        }
        let mut keys = saved.keys().map(|s| s.to_string()).collect::<BTreeSet<_>>();
        keys.extend(self.plan.directory.keys().cloned());
        let mut teams = BTreeMap::<&str, Vec<&str>>::new();
        for t in self.catalog {
            for key in strings(&t["participantKeys"]) {
                keys.insert(key.to_owned());
                let assigned = teams.entry(key).or_default();
                for team in strings(&t["teamKeys"]) {
                    if !assigned.contains(&team) {
                        assigned.push(team)
                    }
                }
            }
        }
        for item in &self.plan.visits {
            keys.extend(item.participant_keys.iter().cloned());
            for e in &item.exceptions {
                if let Some(v) = &e.replacement {
                    keys.extend(v.participant_keys.iter().cloned())
                }
            }
        }
        if let Some(tours) = self.tours {
            keys.extend(tours.book.scheduled_people());
            // Register-only technicians are resources too, including completed
            // tours. The technician on a stop overrides the default assignee.
            for tour in tours.scheduled.saved_tours() {
                for stop in list(&tour["stops"]) {
                    let person = match text(&stop["technicianKey"]) {
                        "" => text(&tour["technicianKey"]),
                        key => key,
                    };
                    if !person.is_empty() {
                        keys.insert(person.to_owned());
                    }
                }
            }
        }
        let mut out = Vec::new();
        for key in keys {
            let source = saved.get(key.as_str());
            let mut resource = match source {
                Some(v) if v["revision"] != 0 => (*v).clone(),
                _ => {
                    let mut row = self.plan.directory.person(
                        &key,
                        &w.name,
                        teams.remove(key.as_str()).unwrap_or_default(),
                    );
                    if let Some(person) = source
                        && !self.plan.directory.names.contains_key(&key)
                    {
                        row["label"] = person["label"].clone();
                    }
                    row
                }
            };
            resource["id"] = json!(resource_id(&key));
            resource["saved"] = json!(source.is_some() && resource["revision"] != 0);
            resource["capacityKnown"] = json!(
                !list(&resource["workPeriods"]).is_empty()
                    || !list(&resource["capacityDays"]).is_empty()
            );
            out.push(resource);
        }
        out.sort_by_cached_key(|r| text(&r["label"]).to_lowercase());
        Ok(out)
    }
    fn annotate(&self, events: &mut [Event], sites: &[Value]) {
        let keys = self
            .catalog
            .iter()
            .map(|t| text(&t["key"]))
            .collect::<BTreeSet<_>>();
        let cities = sites
            .iter()
            .map(|s| (text(&s["id"]), &s["cityId"]))
            .collect::<BTreeMap<_, _>>();
        for e in events {
            let v = &mut e.record;
            if v["cityId"] == ""
                && v["siteId"] != ""
                && let Some(id) = cities.get(text(&v["siteId"]))
            {
                v["cityId"] = (*id).clone()
            }
            let n = references(v).filter(|k| !keys.contains(k)).count();
            if n > 0 {
                let mut warnings = std::mem::take(&mut v["warnings"]);
                let more = if self.loaded {
                    json!([format!(
                        "{n} ticket(s) liés sont absents du relevé courant ; l’intervention reste planifiée."
                    )])
                } else {
                    json!([
                        "Aucun relevé chargé : les références de tickets restent conservées sans vérification actuelle."
                    ])
                };
                if let Some(items) = warnings.as_array_mut() {
                    items.extend(list(&more).iter().cloned())
                }
                v["warnings"] = warnings;
            }
        }
    }
    fn sync(&self) -> Value {
        let enabled = self.plan.mode != "local";
        let mode = if self.plan.mode == "postgresql" {
            "postgres"
        } else {
            self.plan.mode
        };
        let mut data = json!({"enabled":enabled,"mode":mode,"simulated":self.simulated,"state":"idle",
        "pending":self.plan.pending,"conflicts":self.plan.conflicts,"lastSuccess":null,"nextSync":null,
        "label":if enabled{"Prêt"}else{"Planning enregistré sur ce poste"}});
        if enabled
            && !self.simulated
            && let Some(view) = &self.plan.timing
        {
            for field in ["lastSuccess", "nextSync", "state", "label"] {
                data[field] = view[field].clone();
            }
        }
        data
    }
    // Both the tickets picker and suggestions need even the stops hidden by
    // display filters. Scheduled::read has already bound the private journal
    // to the current installation. Do not query another site's register.
    pub(super) fn append_tours(&self, w: &Range, all: &mut Vec<Event>) -> Local<Vec<Value>> {
        let Some(tours) = self.tours else {
            return Ok(Vec::new());
        };
        let (mut stops, mut alerts) = tours.book.calendar_stops(
            w.start,
            w.end,
            zone(self.zone)?.name(),
            self.catalog,
            &tours.home,
            &tours.places,
        )?;
        tours
            .scheduled
            .append(w.start, w.end, self.catalog, &mut stops, &mut alerts)?;
        if all.len() + stops.len() > 25_000 {
            return Err(LIMIT);
        }
        let mut ids = all.iter().map(|e| e.key.clone()).collect::<BTreeSet<_>>();
        for record in stops {
            let key = text(&record["key"]).to_owned();
            if key.is_empty() || !ids.insert(key.clone()) {
                return Err(INVALID);
            }
            let time = |k: &str| text(&record[k]).parse::<Instant>().map_err(|_| INVALID);
            all.push(Event {
                key,
                start: time("startUtc")?,
                end: time("endUtc")?,
                record,
            });
        }
        all.sort_by(|a, b| (a.start, &a.key).cmp(&(b.start, &b.key)));
        Ok(alerts)
    }

    pub(super) fn render(
        &self,
        op: &str,
        a: &Value,
        search: Option<&BTreeSet<usize>>,
    ) -> Local<Value> {
        let proposed = (op == "calendar.suggest")
            .then(|| slots::intervention(a, self.zone))
            .transpose()?;
        let related = op == "calendar.forTicket";
        let ticket = param(a, "ticketKey", 300, "")?;
        if related && ticket.is_empty() {
            return Err(NO_KEY);
        }
        let w = Range::parse(a, self.now, related, self.zone).map_err(|e| {
            if proposed.is_some() && e == ERR_RANGE_93 {
                slots::RANGE
            } else {
                e
            }
        })?;
        if proposed.is_some() && (w.to - w.from).num_days() > 31 {
            return Err(slots::RANGE);
        }
        let mut invalid = Vec::new();
        let mut all = self
            .plan
            .expand_checked(&w, self.plan.visits.iter(), &mut invalid)?;
        let tour_issues = self.append_tours(&w, &mut all)?;
        let (sites, cities) = self.sites();
        self.annotate(&mut all, &sites);
        if related {
            return Ok(linked(&all, ticket, &w, self.now));
        }
        let scope = param(a, "scope", 20, "all")?;
        if !matches!(scope, "mine" | "all") {
            return Err(SCOPE);
        }
        let site = param(a, "siteId", 80, "")?;
        let mut people = choices(a, "technicians", 200, 400)?;
        let selected = choices(a, "teams", 100, 1200)?;
        if scope == "mine" {
            people = BTreeSet::from([self.personal.to_owned()])
        }
        let need = scope == "mine" && self.personal.is_empty();
        let resources = self.resources(&w)?;
        if let Some(value) = proposed {
            let inputs = slots::Inputs {
                window: &w,
                resources: &resources,
                sites: &sites,
                tours: &tour_issues,
                context: self,
            };
            return inputs.suggest(a, value, &all);
        }
        let mut issues = issues::contextual(self, &all, &resources)?;
        issues.extend(tour_issues);
        let members = resources
            .iter()
            .filter(|r| strings(&r["teamKeys"]).any(|t| selected.contains(t)))
            .map(|r| text(&r["key"]))
            .collect::<BTreeSet<_>>();
        let found = |t: &Value| {
            search.is_none_or(|rows| {
                t["rowIndex"]
                    .as_u64()
                    .is_some_and(|i| rows.contains(&(i as usize)))
            })
        };
        let keys = self
            .catalog
            .iter()
            .filter(|t| found(t))
            .map(|t| text(&t["key"]))
            .collect::<BTreeSet<_>>();
        let mut outside = 0;
        let mut visible = Vec::new();
        for e in &all {
            let v = &e.record;
            if need
                || !technicians(v, &people)
                || !selected.is_empty()
                    && !strings(&v["participantKeys"]).any(|p| members.contains(p))
                || !ticket.is_empty() && !e.contains("tickets", ticket)
                || !site.is_empty() && v["siteId"] != site
            {
                continue;
            }
            if search.is_some()
                && !list(&v["tickets"]).is_empty()
                && !references(v).any(|k| keys.contains(k))
            {
                outside += 1;
                continue;
            }
            visible.push(e);
        }
        let ids = visible
            .iter()
            .map(|e| e.key.as_str())
            .collect::<BTreeSet<_>>();
        let scoped_errors = invalid
            .iter()
            .filter(|(visit, _)| {
                let p = &visit.participant_keys;
                !need
                    && (people.is_empty()
                        || p.iter().any(|k| people.contains(k))
                        || p.is_empty() && people.contains("@unassigned"))
                    && (selected.is_empty() || p.iter().any(|k| members.contains(k.as_str())))
                    && (ticket.is_empty() || visit.tickets.iter().any(|t| t.key == ticket))
                    && (site.is_empty() || visit.site_id == site)
            })
            .map(|(_, error)| error);
        let filtered = issues
            .iter()
            .filter(|v| {
                strings(&v["occurrenceKeys"]).any(|k| ids.contains(k))
                    || v["kind"] == "tour-time-invalid"
            })
            .chain(scoped_errors);
        let summary = summary(&visible);
        let sync = self.sync();
        if op == "calendar.summary" {
            let upcoming = visible
                .iter()
                .filter(|e| e.end >= self.now && e.record["state"] != "cancelled")
                .take(12)
                .map(|e| &e.record)
                .collect::<Vec<_>>();
            return Ok(
                json!({"summary":summary,"upcoming":upcoming,"issues":filtered.take(20).collect::<Vec<_>>(),
                "personalTechnician":self.personal,"timeZoneId":w.name,"identityRequired":need,"sync":sync}),
            );
        }
        let due = visible
            .iter()
            .filter(|e| {
                e.open()
                    && self.now < e.end
                    && e.record["reminderMinutes"]
                        .as_i64()
                        .is_some_and(|m| self.now >= e.start - TimeDelta::minutes(m))
            })
            .map(|e| &e.key)
            .collect::<Vec<_>>();
        let planned = booked(self.plan, &w, &all, self.tours, self.catalog, self.now)?;
        let backlog = self
            .catalog
            .iter()
            .filter(|t| {
                found(t)
                    && t["active"] == true
                    && !planned.contains(text(&t["key"]))
                    && technicians(t, &people)
                    && (selected.is_empty()
                        || strings(&t["teamKeys"]).any(|k| selected.contains(k)))
            })
            .collect::<Vec<_>>();
        let mut teams = self.teams.to_vec();
        let mut names = self
            .teams
            .iter()
            .map(|t| text(&t["key"]))
            .collect::<BTreeSet<_>>();
        for k in resources.iter().flat_map(|r| strings(&r["teamKeys"])) {
            if names.insert(k) {
                teams.push(
                    json!({"key":k,"label":k.strip_prefix("group:").unwrap_or(k),"groups":[]}),
                )
            }
        }
        let (from, to) = (w.from.to_string(), w.to.to_string());
        Ok(
            json!({"from":from,"to":to,"timeZoneId":w.name,"sourceRevision":self.revision,"revision":self.revision,"sourceLoaded":self.loaded,
        "personalTechnician":self.personal,"scope":scope,"identityRequired":need,"occurrences":visible.iter().map(|e|&e.record).collect::<Vec<_>>(),
        "outsideSearch":outside,"newer":0,"summary":summary,"issues":filtered.collect::<Vec<_>>(),"dueReminders":due,"sync":sync,
        "sites":sites,"teams":teams,"cities":cities,"resources":resources,"backlog":backlog.iter().take(100).collect::<Vec<_>>(),"backlogTotal":backlog.len(),
        "coverage":{"from":from,"to":to,"resourceScope":"Les conflits sont calculés sur tous les rendez-vous connus, avant le filtrage de la vue.",
        "tickets":if self.loaded{"Les liens restent enregistrés lorsque les tickets quittent le relevé courant."}
            else{"Aucun relevé chargé ; les interventions libres et enregistrées restent disponibles."}}}),
        )
    }
}
