use super::super::prefs;
use super::*;
use crate::history::csv_row;
fn has(p: &Value, k: &str, label: &str) -> bool {
    !label.is_empty()
        && p[k]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(Value::as_str)
            .any(|s| s.to_uppercase() == label.to_uppercase())
}
impl Demo {
    pub(super) fn territories(&self, day: NaiveDate, tickets: &[Value]) -> Local<Vec<Value>> {
        let declared = self.people.prefs.values().flat_map(|p| {
            ["primaryTerritories", "backupTerritories"]
                .into_iter()
                .flat_map(move |k| p[k].as_array().into_iter().flatten())
        });
        let mut sectors = BTreeMap::new();
        for x in tickets
            .iter()
            .map(|t| &t["territory"])
            .chain(declared)
            .take(2000)
            .filter_map(Value::as_str)
            .filter(|s| !s.trim().is_empty())
        {
            sectors.entry(x.to_uppercase()).or_insert(x);
        }
        let mut results = vec![];
        for label in sectors.into_values().take(200) {
            let mut team = [vec![], vec![]];
            let mut available = vec![];
            for (i, field) in ["primaryTerritories", "backupTerritories"]
                .iter()
                .enumerate()
            {
                for (key, name) in &self.seed_people {
                    let p = self.people.get(key)?;
                    if has(&p, field, label) {
                        team[i].push(name.as_str());
                        if !available.contains(&name.as_str())
                            && prefs::capacities(&p, day)?[2] != Some(0)
                        {
                            available.push(name.as_str());
                        }
                    }
                }
            }
            let gaps = if team.iter().all(Vec::is_empty) {
                "Aucun secteur déclaré"
            } else if available.is_empty() {
                "Tous les intervenants déclarés indisponibles"
            } else if team[1].is_empty() {
                "Aucun remplaçant déclaré"
            } else {
                "Couverture déclarée ; présence non vérifiée"
            };
            results.push(json!({"territory":label,"primary":team[0].join(", "),"backup":team[1].join(", "),"availableDeclared":available.join(", "),"gaps":gaps}));
        }
        Ok(results)
    }
    pub(super) fn handover(&mut self, a: &Value) -> Local<Value> {
        let leaving = field(a, "technicianKey", 400)?;
        let name = self.seed_people.get(leaving).ok_or(UNKNOWN)?;
        let save = flag(a, "save")?;
        flag(a, "copy")?;
        let mut next = self.scenario.clone();
        let mut text = format!(
            "PASSATION PRÉPARÉE · {name}\nDate : {}\nPropositions locales à examiner ; aucun changement GLPI.\n\n",
            next.day()?.format("%d/%m/%Y")
        );
        let mut proposed = 0;
        for t in self
            .candidates()?
            .iter()
            .filter(|t| t["currentTechnicians"][0] == leaving)
            .take(5000)
        {
            let id = field(t, "id", 160)?;
            let choices = self.suggest(t, a, &next)?;
            let Some(c) = choices
                .iter()
                .find(|r| r["availableForScenario"] == true && r["technicianKey"] != leaving)
            else {
                text.push_str(&format!(
                    "{id} · aucun relais admissible dans les déclarations.\r\n"
                ));
                continue;
            };
            let target = field(c, "technicianKey", 400)?;
            let other = self.seed_people.get(target).ok_or(UNKNOWN)?;
            let Some(minutes) =
                estimate(&self.people.get(target)?, field(t, "category", 4000)?)["minutes"]
                    .as_u64()
            else {
                text.push_str(&format!(
                    "{id} · {other} possible, durée non déclarée ; proposition à compléter.\r\n"
                ));
                continue;
            };
            next.replace(Assignment {
                ticket_id: id.into(),
                ticket_key: field(t, "key", 64)?.into(),
                technician_key: target.into(),
                estimated_minutes: minutes as u32,
                note: format!("Relais préparé pour {name}"),
            });
            proposed += 1;
            text.push_str(&format!(
                "{id} · {}\nRelais proposé : {other} · {minutes} min estimées\n{}\n\r\n",
                field(t, "title", 4096)?,
                field(c, "evidence", 16384)?
            ));
        }
        if save {
            next.validate(self)?;
            self.scenario = next;
        }
        Ok(json!({"text":text,"proposed":proposed,"saved":save}))
    }
    pub(super) fn relief(&self, a: &Value) -> Local<Value> {
        let who = field(a, "technicianKey", 400)?;
        if !self.seed_people.contains_key(who) {
            return Err(UNKNOWN);
        }
        let day = match field(a, "date", 10)? {
            "" => self.opened.date(),
            s => NaiveDate::parse_from_str(s, "%Y-%m-%d").map_err(|_| DATE)?,
        };
        if prefs::capacities(&self.people.get(who)?, day)?[2] != Some(0) {
            return Err("Aucune absence déclarée à cette date.");
        }
        let load = self.load_person(who)?;
        let urgent = load.rows[1]
            .iter()
            .chain(&load.rows[2])
            .copied()
            .collect::<BTreeSet<_>>();
        let selected = field(a, "ticketKey", 64)?;
        let tickets=self.candidates()?.into_iter().filter(|t|t["sourceIndex"].as_u64().is_some_and(|i|urgent.contains(&(i as usize)))&&t["currentTechnicians"][0]==who).map(|t|json!({"id":t["id"],"key":t["key"],"category":t["category"],"territory":t["territory"]})).collect::<Vec<_>>();
        let Some(t) = tickets
            .iter()
            .find(|t| selected.is_empty() || t["key"] == selected)
        else {
            return Ok(json!({"empty":true}));
        };
        let category = field(t, "category", 4000)?;
        let site = field(t, "territory", 4000)?;
        let skill = if a["skill"].is_null() {
            category
        } else {
            field(a, "skill", 160)?
        };
        let mut candidates = vec![];
        for l in ranking::loads(self, day, &[])? {
            let key = field(&l, "technician", 400)?.to_uppercase();
            let p = self.people.get(&key)?;
            let free = l["capacityMinutes"]
                .as_i64()
                .zip(l["beforeMinutes"].as_i64())
                .map(|(a, b)| a - b);
            let minutes = estimate(&p, category)["minutes"].as_i64();
            let mut reasons = vec![];
            if l["capacityMinutes"] == 0 {
                reasons.push("indisponible")
            }
            if key == who {
                reasons.push("déjà affecté")
            }
            if !has(&p, "skills", skill) {
                reasons.push("compétence non déclarée")
            }
            if !has(&p, "primaryTerritories", site) && !has(&p, "backupTerritories", site) {
                reasons.push("site non couvert")
            }
            match free.zip(minutes) {
                None => reasons.push("charge ou durée inconnue"),
                Some((a, b)) if a < b => reasons.push("capacité insuffisante"),
                _ => (),
            }
            let allowed = reasons.is_empty();
            let reason = if allowed {
                "Compétence, site et capacité compatibles".into()
            } else {
                reasons.join(", ")
            };
            candidates.push(json!({"name":l["technician"],"free":free,"minutes":minutes,"allowed":allowed,"reason":reason}));
        }
        candidates.sort_by_key(|r| std::cmp::Reverse((r["allowed"] == true, r["free"].as_i64())));
        let mut seen = BTreeSet::new();
        let skills = self
            .people
            .prefs
            .values()
            .flat_map(|p| {
                p["skills"]
                    .as_array()
                    .into_iter()
                    .flatten()
                    .filter_map(Value::as_str)
            })
            .chain([category])
            .filter(|s| seen.insert(s.to_uppercase()))
            .collect::<Vec<_>>();
        Ok(
            json!({"tickets":tickets,"key":t["key"],"territory":site,"skill":skill,"candidates":candidates,"skills":skills,"complete":true}),
        )
    }
    pub(in super::super::super::super) fn export_plan(
        &self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<(Vec<u8>, usize)> {
        if a["revision"] != rev {
            return Err(STALE);
        }
        let mut text = String::from("\u{feff}");
        let count;
        if op == "workplace.planning.export" {
            csv_row(
                &mut text,
                &[
                    "Ticket",
                    "Titre / couverture",
                    "Technicien proposé",
                    "Minutes prévues",
                    "Date du scénario",
                    "Nature",
                    "Note",
                ],
            )?;
            let table = self.candidates()?;
            let day = self.scenario.day()?.to_string();
            for p in &self.scenario.assignments {
                let title = table
                    .iter()
                    .find(|r| r["key"] == p.ticket_key)
                    .and_then(|r| r["title"].as_str())
                    .unwrap_or("Absent du relevé");
                csv_row(
                    &mut text,
                    &[
                        &p.ticket_id,
                        title,
                        &p.technician_key,
                        &p.estimated_minutes.to_string(),
                        &day,
                        "Proposition locale, non appliquée dans GLPI",
                        &p.note,
                    ],
                )?;
            }
            count = self.scenario.assignments.len();
        } else if op == "workplace.technicians.export" {
            csv_row(
                &mut text,
                &[
                    "Technicien",
                    "Tickets observés",
                    "Actifs",
                    "Priorité élevée",
                    "Échéance dépassée",
                    "Statuts inconnus",
                    "Objectif local",
                    "Capacité déclarée (min)",
                    "Couverture",
                ],
            )?;
            let roster = self.roster(&json!({"date":a["date"]}), rev)?;
            let rows = roster["rows"].as_array().ok_or(BAD)?;
            for name in self.seed_people.values() {
                let t = rows.iter().find(|t| t["name"] == *name).ok_or(UNKNOWN)?;
                let [total, active, high, late, unknown, target, capacity] = [
                    "total",
                    "activeCount",
                    "highCount",
                    "overdueCount",
                    "unknownStatusCount",
                    "activeTarget",
                    "capacityMinutes",
                ]
                .map(|k| {
                    if t[k].is_null() {
                        "Indéterminé".into()
                    } else {
                        t[k].to_string()
                    }
                });
                csv_row(
                    &mut text,
                    &[
                        name,
                        &total,
                        &active,
                        &high,
                        &late,
                        &unknown,
                        &target,
                        &capacity,
                        "Relevé complet",
                    ],
                )?;
            }
            count = rows.len();
        } else {
            return Err(BAD);
        }
        Ok((text.into_bytes(), count))
    }
}
