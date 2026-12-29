//! Dated local proposals on the exercise. No portal action is constructed.
use super::super::{classify, notes::INSTALLATION, team};
use super::{
    BAD, Demo, Local, NaiveDate, STALE, UNKNOWN, Value, field, json, page, plain, ranking,
};
use chrono::Datelike;
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet};
mod outputs;
mod share;
#[cfg(test)]
mod tests;
pub(in super::super::super) const OPS: &[&str] = &[
    "workplace.planning.get",
    "workplace.planning.save",
    "workplace.planning.assign",
    "workplace.planning.remove",
    "workplace.planning.recommend",
    "workplace.planning.handover",
    "workspace.publishDispatch",
    "workplace.technicians.relief",
    "workplace.technicians.export",
    "workplace.planning.export",
];
const MISSING: &str = "Ticket absent ou identité ambiguë dans ce scénario.";
const INVALID: &str = "Une proposition du scénario est invalide.";
const DATE: &str = "La date ou les références du scénario sont invalides.";
const CONFIRM: &str = "Cette proposition ne satisfait pas les disponibilités ou compétences déclarées. Confirmez explicitement la dérogation locale.";
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Assignment {
    ticket_key: String,
    ticket_id: String,
    technician_key: String,
    estimated_minutes: u32,
    note: String,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(in super::super) struct Scenario {
    version: u32,
    name: String,
    date: String,
    assignments: Vec<Assignment>,
}
impl Scenario {
    pub(in super::super) fn new(day: NaiveDate) -> Self {
        Self {
            version: 1,
            name: "Répartition préparée".into(),
            date: format!("{day}T00:00:00"),
            assignments: vec![],
        }
    }
    fn day(&self) -> Local<NaiveDate> {
        let s = self.date.strip_suffix("T00:00:00").ok_or(DATE)?;
        let d = NaiveDate::parse_from_str(s, "%Y-%m-%d").map_err(|_| DATE)?;
        if s != d.to_string() || !(2000..=2100).contains(&d.year()) {
            return Err(DATE);
        }
        Ok(d)
    }
    fn proposals(&self) -> Vec<Value> {
        self.assignments.iter().map(|a| json!(a)).collect()
    }
    fn replace(&mut self, a: Assignment) {
        self.assignments.retain(|p| p.ticket_key != a.ticket_key);
        self.assignments.push(a)
    }
    pub(in super::super) fn baseline(&self) -> Local<String> {
        Ok(crate::document::hash(
            serde_json::to_vec(self).map_err(|_| BAD)?,
        ))
    }
    fn validate(&self, d: &Demo) -> Local<()> {
        self.day()?;
        if self.version != 1
            || self.name.trim().is_empty()
            || self.name.encode_utf16().count() > 200
            || self.name.chars().any(char::is_control)
            || self.assignments.len() > 5000
        {
            return Err("Le scénario de répartition est invalide ou dépasse 5 000 propositions.");
        }
        let mut keys = BTreeSet::new();
        for a in &self.assignments {
            if !(1..=10080).contains(&a.estimated_minutes)
                || a.note.encode_utf16().count() > 1200
                || a.note.contains('\0')
                || !d.seed_people.contains_key(&a.technician_key)
                || !keys.insert(&a.ticket_key)
                || a.ticket_key != key(&a.ticket_id)?
            {
                return Err(INVALID);
            }
        }
        Ok(())
    }
}
pub(in super::super) fn key(id: &str) -> Local<String> {
    let number = id.parse::<u64>().map_err(|_| MISSING)?;
    if number == 0 || number.to_string() != id {
        return Err(MISSING);
    }
    team::ticket_key(&crate::site::Site::parse(INSTALLATION).ok_or(BAD)?, number)
}
fn skills(a: &Value) -> Local<Vec<String>> {
    const MSG: &str = "Compétences requises invalides.";
    let Some(v) = a.get("requiredSkills") else {
        return Ok(vec![]);
    };
    let mut seen = BTreeSet::new();
    let mut result = vec![];
    for v in v.as_array().filter(|x| x.len() <= 50).ok_or(MSG)? {
        let s = v
            .as_str()
            .filter(|s| s.encode_utf16().count() <= 160 && !s.chars().any(char::is_control))
            .ok_or(MSG)?
            .trim();
        if !s.is_empty() && seen.insert(s.to_uppercase()) {
            result.push(s.into())
        }
    }
    Ok(result)
}
fn flag(a: &Value, k: &str) -> Local<bool> {
    a.get(k).map_or(Ok(false), |v| v.as_bool().ok_or(BAD))
}
impl Demo {
    pub(super) fn candidates(&self) -> Local<Vec<Value>> {
        let mut seen = BTreeSet::new();
        let mut rows = vec![];
        for (i, r) in self.table.rows().iter().enumerate() {
            let k = key(&r[0])?;
            if !seen.insert(k.clone()) {
                return Err(MISSING);
            }
            if !classify(r, self.opened)?[0] {
                continue;
            }
            let names = if r[7].is_empty() {
                vec![]
            } else {
                vec![r[7].to_uppercase()]
            };
            rows.push(json!({"key":k,"id":r[0],"title":r[1],"territory":self.terrain.label(r)?,"category":r[8],"currentTechnicians":names,"sourceIndex":i,"activeKnown":true}))
        }
        Ok(rows)
    }
    fn show_plan(&self, a: &Value, revision: u64) -> Local<Value> {
        let s = &self.scenario;
        let day = s.day()?;
        let (page, size) = page(a)?;
        let proposal_page = a
            .get("proposalPage")
            .map_or(Ok(0), |n| n.as_u64().filter(|n| *n <= 100000).ok_or(BAD))?
            as usize;
        let search = plain(field(a, "search", 300)?);
        let all = self.candidates()?;
        let found = all
            .iter()
            .filter(|r| {
                search.is_empty()
                    || plain(
                        &["id", "title", "category", "territory"]
                            .map(|k| r[k].as_str().unwrap_or_default())
                            .join(" "),
                    )
                    .contains(&search)
            })
            .collect::<Vec<_>>();
        let tickets = found
            .iter()
            .skip(page * size)
            .take(size)
            .collect::<Vec<_>>();
        let assignments = s.proposals();
        let mut proposals = vec![];
        for p in assignments.iter().skip(proposal_page * size).take(size) {
            let t = all.iter().find(|r| r["key"] == p["ticketKey"]);
            let mut item = p.clone();
            item["present"] = json!(t.is_some());
            item["title"] = t.map_or_else(
                || json!("Absent du relevé ; exclu de la simulation"),
                |r| r["title"].clone(),
            );
            proposals.push(item);
        }
        let technicians = self
            .seed_people
            .iter()
            .map(|(key, name)| json!({"key":key,"name":name}))
            .collect::<Vec<_>>();
        let mut labels = BTreeMap::new();
        for p in self.people.prefs.values() {
            for v in p["skills"]
                .as_array()
                .into_iter()
                .flatten()
                .filter_map(Value::as_str)
            {
                labels.entry(v.to_uppercase()).or_insert(v);
            }
        }
        let skills = labels.into_values().take(200).collect::<Vec<_>>();
        let coverage = self.territories(day, &all)?;
        let loads = ranking::loads(self, day, &assignments)?;
        Ok(
            json!({"revision":revision,"name":s.name,"date":s.date,"total":found.len(),"page":page,"pageSize":size,"tickets":tickets,"technicians":technicians,"skills":skills,
      "proposalTotal":assignments.len(),"proposalPage":proposal_page,"proposals":proposals,"loads":loads,"coverage":coverage,"historical":false,"complete":true}),
        )
    }
    fn pick(&self, a: &Value) -> Local<Value> {
        let k = field(a, "ticketKey", 64)?;
        self.candidates()?
            .into_iter()
            .find(|r| r["key"] == k)
            .ok_or(MISSING)
    }
    fn suggest(&self, t: &Value, a: &Value, s: &Scenario) -> Local<Vec<Value>> {
        ranking::recommend(
            self,
            t["sourceIndex"].as_u64().ok_or(MISSING)? as usize,
            s.day()?,
            &skills(a)?,
            &s.proposals(),
        )
    }
    fn save_scenario(&mut self, a: &Value) -> Local<Value> {
        let mut s = self.scenario.clone();
        if a.get("name").is_some() {
            s.name = field(a, "name", 200)?.trim().to_owned()
        }
        if a.get("date").is_some() {
            s.date = format!("{}T00:00:00", field(a, "date", 10)?)
        }
        if flag(a, "clear")? {
            if !flag(a, "confirmed")? {
                return Err("Confirmez le retrait de toutes les propositions.");
            }
            s.assignments.clear();
        }
        s.validate(self)?;
        self.scenario = s;
        Ok(
            json!({"saved":true,"name":self.scenario.name,"date":self.scenario.date,"count":self.scenario.assignments.len()}),
        )
    }
    fn assign(&mut self, a: &Value) -> Local<Value> {
        let t = self.pick(a)?;
        let tech = field(a, "technicianKey", 400)?.trim().to_uppercase();
        let options = self.suggest(&t, a, &self.scenario)?;
        let selection = options
            .iter()
            .find(|r| r["technicianKey"] == tech)
            .ok_or(UNKNOWN)?;
        if selection["availableForScenario"] != true && !flag(a, "overrideConfirmed")? {
            return Err(CONFIRM);
        }
        let mut next = self.scenario.clone();
        let minutes = a.get("minutes").map_or(Ok(30), |v| {
            v.as_u64()
                .filter(|x| (1..=10080).contains(x))
                .ok_or(INVALID)
        })?;
        next.replace(Assignment {
            ticket_key: field(&t, "key", 64)?.into(),
            ticket_id: field(&t, "id", 160)?.into(),
            technician_key: tech,
            estimated_minutes: minutes as u32,
            note: field(a, "note", 1200)?.into(),
        });
        next.validate(self)?;
        self.scenario = next;
        Ok(json!({"saved":true,"localOnly":true}))
    }
    pub(in super::super) fn planning(
        &mut self,
        op: &str,
        a: &Value,
        revision: u64,
    ) -> Local<Value> {
        if !a.is_object() {
            return Err(BAD);
        }
        if (a.get("revision").is_some()
            || !matches!(op, "workplace.planning.save" | "workplace.planning.remove"))
            && a["revision"] != revision
        {
            return Err(STALE);
        }
        match op {
            "workplace.planning.get" => self.show_plan(a, revision),
            "workplace.planning.save" => self.save_scenario(a),
            "workplace.planning.assign" => self.assign(a),
            "workplace.planning.recommend" => {
                let t = self.pick(a)?;
                let options = self.suggest(&t, a, &self.scenario)?;
                let mut estimates = vec![];
                for r in &options {
                    let key = field(r, "technicianKey", 400)?;
                    estimates.push(json!({"technicianKey":key,"estimate":estimate(&self.people.get(key)?,field(&t,"category",4000)?)}))
                }
                Ok(
                    json!({"ticket":t,"date":self.scenario.date,"recommendations":options,"estimates":estimates}),
                )
            }
            "workplace.planning.remove" => {
                let k = field(a, "ticketKey", 64)?;
                if k.is_empty() {
                    return Err(MISSING);
                }
                self.scenario.assignments.retain(|p| p.ticket_key != k);
                Ok(json!({"saved":true}))
            }
            "workspace.publishDispatch" => self.publish_plan(),
            "workplace.planning.handover" => self.handover(a),
            "workplace.technicians.relief" => self.relief(a),
            _ => Err(BAD),
        }
    }
}
pub(super) fn estimate(p: &Value, category: &str) -> Value {
    if let Some(e) = p["categoryEstimates"]
        .as_array()
        .into_iter()
        .flatten()
        .find(|x| {
            x["category"]
                .as_str()
                .is_some_and(|s| s.trim().to_uppercase() == category.trim().to_uppercase())
        })
    {
        return json!({"minimumMinutes":e["minimumMinutes"],"minutes":e["minutes"],"maximumMinutes":e["maximumMinutes"],"evidence":"Modèle déclaré pour la catégorie « ".to_string()+e["category"].as_str().unwrap_or(category)+" » ; estimation, pas une durée mesurée"});
    }
    json!({"minutes":p["estimatedTicketMinutes"],"minimumMinutes":null,"maximumMinutes":null,"evidence":"Estimation générale déclarée ; fourchette non renseignée"})
}
