//! Dashboard filters apply before counts and pagination. Unknown sources
//! remain visible for recovery, never counted in departure needs.
use super::*;
use glpi_pilot::ticket::treatment::contains;
const COVERAGE: &str = "Besoins des préparations enregistrées, rapprochés du planning et du relevé connus sur ce poste. Les sources absentes ou en conflit sont exclues. Les visites sans préparation ne sont pas assimilées à aucun matériel.";
fn label(key: &str, value: &str) -> Value {
    json!({"id":key,"label":value})
}
fn sort(v: &mut [Value]) {
    v.sort_by_cached_key(|x| mapping::norm(s(x, "label")))
}
fn matches(v: &Value, k: &str, id: &str) -> bool {
    list(v, k).iter().any(|x| x == id)
}
fn haystack(doc: &Value) -> String {
    let p = &doc["plan"];
    let mut parts = vec![s(p, "title"), s(p, "siteName")];
    parts.extend(list(doc, "tickets").iter().map(|t| s(t, "id")));
    for line in list(p, "lines") {
        parts.extend([s(line, "label"), s(line, "code")])
    }
    parts.join(" ")
}
fn stamp(value: &Value) -> Local<i64> {
    chrono::DateTime::parse_from_rfc3339(value.as_str().ok_or(INVALID)?)
        .map(|t| t.timestamp())
        .map_err(|_| INVALID)
}
impl Source {
    pub fn options(&self, db: &Register) -> Local<Value> {
        let mut sites = self
            .sites
            .iter()
            .map(|v| label(s(v, "id"), s(v, "name")))
            .collect::<Vec<_>>();
        let mut technicians = self
            .people
            .iter()
            .map(|(k, v)| label(k, v))
            .collect::<Vec<_>>();
        let teams = self
            .teams
            .iter()
            .map(|t| label(s(t, "key"), s(t, "label")))
            .collect::<Vec<_>>();
        let tours = self
            .tours
            .iter()
            .map(|t| label(s(t, "id"), s(t, "name")))
            .collect::<Vec<_>>();
        for v in db.items.values().filter(|v| v.kind == PLAN) {
            let p = &v.payload["plan"];
            if !s(p, "siteId").is_empty() {
                sites.push(label(s(p, "siteId"), s(p, "siteName")))
            }
        }
        let mut seen = BTreeSet::new();
        sites.retain(|v| seen.insert(s(v, "id").to_string()));
        sort(&mut sites);
        sort(&mut technicians);
        Ok(
            json!({"sites":sites,"technicians":technicians,"teams":teams,"tours":tours,"revision":self.revision}),
        )
    }
    fn in_search(&self, doc: &Value) -> bool {
        let Some(rows) = &self.selected else {
            return true;
        };
        let owns = |key: &str| {
            self.tickets
                .get(key)
                .and_then(|t| t["rowIndex"].as_u64())
                .is_some_and(|i| rows.contains(&(i as usize)))
        };
        let ticket = doc["plan"]["owner"]["kind"] == "ticket";
        let links = list(doc, "tickets");
        links.is_empty() && !ticket
            || links.iter().any(|t| owns(s(t, "key")))
            || ticket && owns(s(&doc["plan"]["owner"], "key"))
    }
    pub fn overview(&self, db: &Register, a: &Value) -> Local<Value> {
        let mine = match text(a, "scope", 20)? {
            "mine" => true,
            "all" => false,
            "" if a["scope"].is_null() => false,
            _ => return Err("Périmètre inconnu."),
        };
        let person = if mine {
            &self.personal
        } else {
            text(a, "technicianKey", 400)?
        };
        let identity = mine && person.is_empty();
        let search = text(a, "search", 300)?;
        let site = text(a, "siteId", 80)?;
        let tour = text(a, "tourId", 100)?;
        let team = text(a, "teamKey", 1200)?;
        let filter = text(a, "readiness", 30)?;
        let closed = flag(a, "includeClosed", false)?;
        let no_date = flag(a, "includeUnscheduled", true)?;
        let range = if a.get("from").is_some() || a.get("to").is_some() {
            Some(demo::diary::live::schedule::preparation_window(a)?)
        } else {
            None
        };
        let mut group = BTreeSet::new();
        if !team.is_empty() {
            for t in self
                .tickets
                .values()
                .filter(|t| matches(t, "teamKeys", team))
            {
                group.extend(list(t, "participantKeys").iter().filter_map(Value::as_str));
            }
            group.extend(
                self.resources
                    .iter()
                    .filter(|r| matches(r, "teamKeys", team))
                    .map(|r| s(r, "key")),
            );
        }
        let linked = self
            .visits
            .values()
            .filter(|t| !tour.is_empty() && t["tourId"] == tour)
            .flat_map(|t| list(t, "tickets"))
            .map(|t| s(t, "key"))
            .collect::<BTreeSet<_>>();
        let mut outside = 0usize;
        let mut pending = 0usize;
        let mut conflicts = 0usize;
        let mut selected = Vec::new();
        for row in db.items.values().filter(|v| v.kind == PLAN) {
            pending += usize::from(row.pending);
            conflicts += usize::from(row.conflicts > 0);
            let observation = self.observe(row)?;
            let doc = &observation.doc;
            let p = &doc["plan"];
            if identity
                || (!person.is_empty() && !matches(p, "participantKeys", person))
                || (!team.is_empty()
                    && !list(p, "participantKeys")
                        .iter()
                        .any(|k| k.as_str().is_some_and(|key| group.contains(key))))
                || (!site.is_empty() && p["siteId"] != site)
                || !(tour.is_empty()
                    || matches(p, "tourIds", tour)
                    || p["owner"]["kind"] == "ticket" && linked.contains(s(&p["owner"], "key")))
                || (!closed && p["state"] != "planned")
                || (!filter.is_empty() && readiness(p) != filter)
                || (!search.is_empty() && !contains(&haystack(doc), search))
            {
                continue;
            }
            let start = (!p["plannedStart"].is_null())
                .then(|| stamp(&p["plannedStart"]))
                .transpose()?;
            if let Some((from, to)) = range {
                if let Some(begin) = start {
                    let end = if p["plannedEnd"].is_null() {
                        begin
                    } else {
                        stamp(&p["plannedEnd"])?
                    };
                    if begin >= to || end <= from {
                        continue;
                    }
                } else if !no_date {
                    continue;
                }
            }
            if !self.in_search(doc) {
                outside += 1;
                continue;
            }
            selected.push((row, observation, start));
        }
        selected.sort_by_key(|(row, _, t)| (*t, &row.id));
        let offset = number(a, "offset", 0, 0, 1000000)? as usize;
        let limit = number(a, "limit", 50, 1, 200)? as usize;
        let all = flag(a, "selectAll", false)?;
        if all && selected.len() > 200 {
            return Err(
                "Plus de 200 préparations correspondent. Affinez les filtres avant de sélectionner toutes les fiches.",
            );
        }
        let plans = selected
            .iter()
            .filter(|(row, o, _)| row.conflicts == 0 && o.verified)
            .map(|(_, o, _)| &o.doc["plan"])
            .collect::<Vec<_>>();
        let mut summary = summarize(&plans, tour)?;
        let visited = selected
            .iter()
            .filter(|(_, o, _)| {
                o.verified
                    && o.doc["plan"]["state"] == "planned"
                    && o.doc["plan"]["owner"]["kind"] == "intervention"
            })
            .flat_map(|(_, o, _)| list(&o.doc, "tickets"))
            .map(|t| s(t, "key"))
            .collect::<BTreeSet<_>>();
        let warnings = summary["warnings"].as_array_mut().ok_or(INVALID)?;
        if selected.iter().any(|(r, _, _)| r.conflicts > 0) {
            warnings.push(json!("Les préparations en conflit sont exclues des totaux. Comparez leurs versions pour les réintégrer."))
        }
        if selected.iter().any(|(_, o, _)| !o.verified) {
            warnings.push(json!("Les fiches dont la source a disparu ou reste non vérifiée sont conservées mais exclues des besoins de départ vérifiés."))
        }
        if selected.iter().any(|(_, o, _)| {
            o.doc["plan"]["owner"]["kind"] == "ticket"
                && visited.contains(s(&o.doc["plan"]["owner"], "key"))
        }) {
            warnings.push(json!("Des préparations de tickets et des besoins complémentaires de visite coexistent. Chaque fiche est comptée une seule fois ; vérifiez les éventuelles lignes saisies deux fois avant le départ."))
        }
        let choices = all.then(|| {
            selected
                .iter()
                .filter(|(x, _, _)| x.conflicts == 0)
                .map(|(x, _, _)| json!({"id":x.id,"expectedRevision":x.revision}))
                .collect::<Vec<_>>()
        });
        let rows=selected.iter().skip(offset).take(limit).map(|(x,o,_)|{
            let d=&o.doc;
            let p=&d["plan"];
            json!({"id":x.id,"revision":x.revision,"pending":x.pending,"conflicts":x.conflicts,"updatedAt":x.updated_at,
                "title":p["title"],"owner":p["owner"],"siteName":p["siteName"],"plannedStart":p["plannedStart"],"plannedEnd":p["plannedEnd"],
                "participantKeys":p["participantKeys"],"participantLabels":d["participantLabels"],"tourIds":p["tourIds"],"observedAtUtc":d["observedAtUtc"],
                "sourceStatus":o.status,"sourceMessage":o.message,"sourceStamp":d["sourceStamp"],"readiness":readiness(p),
                "lines":list(p,"lines").len(),"excludedFromTotals":x.conflicts>0||!o.verified})
        }).collect::<Vec<_>>();
        Ok(
            json!({"revision":self.revision,"total":selected.len(),"outsideSearch":outside,"offset":offset,"limit":limit,
            "summary":summary,"identityRequired":identity,"selections":choices,"rows":rows,"coverage":COVERAGE,
            "sync":{"enabled":false,"simulated":false,"mode":"local","state":"idle","lastSuccess":null,
                "pending":pending,"conflicts":conflicts,"label":"Préparations enregistrées sur ce poste"}}),
        )
    }
}
