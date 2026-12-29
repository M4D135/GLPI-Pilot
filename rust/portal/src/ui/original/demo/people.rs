//! Roster of the built-in exercise only. Row numbers always refer to the current source.
mod coverage;
pub(super) mod planning;
mod ranking;
use crate::harvest::dispatch::original as prefs;
mod exchange;
use super::{BAD, Demo, KEYS, LABELS, Local, Value, json, library::field, technicians, time};
use chrono::NaiveDate;
use glpi_pilot::context::plain;
use std::collections::BTreeMap;

pub(in super::super) const OPS: &[&str] = &[
    "workplace.technicians.get",
    "workplace.technicians.coverage",
    "workplace.technicians.rows",
    "workplace.technicians.preference",
    "workplace.technicians.save",
    "workplace.technicians.me",
    "workspace.publishTechnicians",
];
const UNKNOWN: &str = "Technicien absent de ce relevé.";
const STALE: &str = "Le relevé a changé. Actualisez l’équipe.";
#[derive(Default)]
pub(super) struct People {
    pub(super) identity: String,
    prefs: BTreeMap<String, Value>,
    pub(super) created: BTreeMap<String, String>,
}
impl People {
    pub(super) fn get(&self, key: &str) -> Local<Value> {
        self.prefs
            .get(key)
            .cloned()
            .map_or_else(|| prefs::clean(&json!({})), Ok)
    }
    pub(super) fn baseline(&self) -> Local<String> {
        Ok(crate::document::hash(
            serde_json::to_vec(&self.prefs).map_err(|_| BAD)?,
        ))
    }
}
fn page(a: &Value) -> Local<(usize, usize)> {
    let n = |k: &str, d: u64| a.get(k).map_or(Ok(d), |v| v.as_u64().ok_or(BAD));
    let (p, size) = (n("page", 0)?, n("pageSize", 50)?);
    if p > 100000 || !(1..=100).contains(&size) {
        return Err(BAD);
    }
    Ok((p as usize, size as usize))
}
#[derive(Default)]
struct Load {
    all: Vec<usize>,
    rows: [Vec<usize>; 6],
    age: Vec<f64>,
    inactivity: Vec<f64>,
}
fn mean(nums: &[f64]) -> Option<f64> {
    (!nums.is_empty()).then(|| nums.iter().sum::<f64>() / nums.len() as f64)
}
impl Demo {
    fn load_person(&self, key: &str) -> Local<Load> {
        let mut load = Load::default();
        for (i, r) in self.table.rows().iter().enumerate() {
            if r[7].to_uppercase() != key {
                continue;
            }
            load.all.push(i);
            let flags = super::classify(r, self.opened)?;
            if !flags[0] {
                continue;
            }
            for (rows, active) in load.rows.iter_mut().zip(flags) {
                if active {
                    rows.push(i)
                }
            }
            let created = time(&r[4])?;
            let updated = time(&r[3])?;
            if created <= self.opened {
                load.age
                    .push((self.opened - created).num_seconds() as f64 / 86400.)
            }
            if updated >= created && updated <= self.opened {
                load.inactivity
                    .push((self.opened - updated).num_seconds() as f64 / 86400.)
            }
        }
        Ok(load)
    }
    fn employee_rows(&self, args: &Value, rev: u64, key: &str) -> Local<Value> {
        let measure = field(args, "measure", 100)?;
        let (page, size) = page(args)?;
        let indices = if key.is_empty() {
            if !matches!(measure, "assigned" | "unassigned" | "multiple") {
                return Err("Périmètre collectif inconnu.");
            }
            self.table
                .rows()
                .iter()
                .enumerate()
                .filter(|(_, r)| {
                    measure != "multiple" && r[7].is_empty() == (measure == "unassigned")
                })
                .map(|(i, _)| i)
                .collect::<Vec<_>>()
        } else {
            let load = self.load_person(key)?;
            if matches!(measure, "" | "total") {
                load.all
            } else {
                let pos = KEYS[..6]
                    .iter()
                    .position(|k| *k == measure)
                    .ok_or("Indicateur inconnu.")?;
                load.rows[pos].clone()
            }
        };
        let items = indices
            .iter()
            .skip(page * size)
            .take(size)
            .map(|&i| json!({"rowIndex":i,"values":self.table.rows()[i]}))
            .collect::<Vec<_>>();
        Ok(
            json!({"revision":rev,"total":indices.len(),"page":page,"pageSize":size,"headers":self.table.headers,"rows":items}),
        )
    }
    fn roster(&self, a: &Value, rev: u64) -> Local<Value> {
        let (page, size) = page(a)?;
        let date = match field(a, "date", 10)? {
            "" => self.opened.date(),
            s => NaiveDate::parse_from_str(s, "%Y-%m-%d").map_err(|_| BAD)?,
        };
        let only = a
            .get("favorites")
            .map_or(Ok(false), |v| v.as_bool().ok_or(BAD))?;
        let search = plain(field(a, "search", 300)?);
        let mut rows = Vec::new();
        let mut assigned = 0;
        for (key, name) in technicians(&self.table) {
            let load = self.load_person(&key)?;
            assigned += load.all.len();
            let p = self.people.get(&key)?;
            let favorite = p["favorite"] == true;
            if only && !favorite || !plain(&name).contains(&search) {
                continue;
            }
            let [active, high, late, stale, old, pending] = load.rows.each_ref().map(Vec::len);
            let percent = p["activeTarget"]
                .as_u64()
                .map(|n| 100. * active as f64 / n as f64);
            let capacity = prefs::capacities(&p, date)?[2];
            let measures=load.rows.iter().enumerate().map(|(i,r)|{
           let n=if i==0||i==5{load.all.len()}else{active};
           json!({"key":KEYS[i],"label":LABELS[i],"count":r.len(),"sample":n,"population":n,"coverage":format!("{n} / {n} · exercice")})
        }).collect::<Vec<_>>();
            let row = json!({"name":name,"key":key,"favorite":favorite,"total":load.all.len(),"activeCount":active,"highCount":high,"overdueCount":late,
        "pendingCount":pending,"staleCount":stale,"oldCount":old,"unknownStatusCount":0,"multipleAssignmentCount":0,"meanAgeDays":mean(&load.age),
        "meanInactivityDays":mean(&load.inactivity),"loadPercent":percent,"activeTarget":p["activeTarget"],"capacityMinutes":capacity,"unavailable":capacity==Some(0),
        "skills":p["skills"],"primaryTerritories":p["primaryTerritories"],"backupTerritories":p["backupTerritories"],"measures":measures});
            rows.push(((!favorite, std::cmp::Reverse(active), name), row))
        }
        rows.sort_by(|a, b| a.0.cmp(&b.0));
        let total = rows.len();
        let items = rows
            .into_iter()
            .skip(page * size)
            .take(size)
            .map(|(_, r)| r)
            .collect::<Vec<_>>();
        Ok(
            json!({"revision":rev,"page":page,"pageSize":size,"rows":items,"total":total,"available":true,
       "sourceDate":self.opened.format("%Y-%m-%dT%H:%M:%S").to_string(),"complete":true,"assigned":assigned,"unassigned":self.table.rows().len()-assigned,"multiple":0,
       "personalTechnician":self.people.identity,"message":"Démonstration · données des techniciens fictifs conservées jusqu’à la fin de l’exercice."}),
        )
    }
    pub(super) fn people_op(&mut self, op: &str, a: &Value, rev: u64) -> Local<Value> {
        if matches!(
            op,
            "workplace.technicians.get"
                | "workplace.technicians.coverage"
                | "workplace.technicians.rows"
                | "workspace.publishTechnicians"
        ) && a["revision"] != rev
        {
            return Err(STALE);
        }
        if op == "workplace.technicians.coverage" {
            return self.coverage(a, rev);
        }
        if op == "workplace.technicians.get" {
            return self.roster(a, rev);
        }
        if op == "workspace.publishTechnicians" {
            return self.publish_people();
        }
        let key = field(a, "technicianKey", 400)?.trim().to_uppercase();
        if !(key.is_empty() && op == "workplace.technicians.rows"
            || self.seed_people.contains_key(&key))
        {
            return Err(UNKNOWN);
        }
        match op {
            "workplace.technicians.rows" => self.employee_rows(a, rev, &key),
            "workplace.technicians.me" => {
                self.people.identity = key;
                self.selection = None;
                Ok(json!({"personalTechnician":self.people.identity}))
            }
            "workplace.technicians.preference" => {
                Ok(json!({"key":key,"preference":self.people.get(&key)?}))
            }
            "workplace.technicians.save" => {
                let p = prefs::clean(&a["preference"])?;
                self.people.prefs.insert(key.clone(), p.clone());
                Ok(json!({"key":key,"preference":p}))
            }
            _ => Err(BAD),
        }
    }
}
#[cfg(test)]
mod tests;
