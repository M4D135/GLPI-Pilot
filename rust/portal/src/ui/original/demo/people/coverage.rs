//! Capacity belongs to a person, not to an individual cell. Compute only
//! the requested page, without building the potentially very large product.
use super::{BAD, Demo, Local, NaiveDate, Value, field, json, page, prefs};
use std::collections::BTreeSet;
fn key(s: &str) -> String {
    s.split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
        .to_uppercase()
}
fn labels<'a>(items: impl Iterator<Item = &'a str>, limit: usize) -> Vec<&'a str> {
    let mut seen = BTreeSet::new();
    items
        .filter(|v| !v.trim().is_empty() && seen.insert(v.to_uppercase()))
        .take(limit)
        .collect()
}
fn values<'a>(p: &'a Value, k: &str) -> impl Iterator<Item = &'a str> {
    p[k].as_array()
        .into_iter()
        .flatten()
        .filter_map(Value::as_str)
}
fn sectors(p: &Value) -> impl Iterator<Item = &str> {
    values(p, "primaryTerritories").chain(values(p, "backupTerritories"))
}
impl Demo {
    pub(super) fn coverage(&self, a: &Value, rev: u64) -> Local<Value> {
        let (page, size) = page(a)?;
        let start = match field(a, "date", 10)? {
            "" => self.opened.date(),
            s => NaiveDate::parse_from_str(s, "%Y-%m-%d").map_err(|_| BAD)?,
        };
        let days = a.get("days").map_or(Ok(7), |d| {
            d.as_u64().filter(|x| (1..=31).contains(x)).ok_or(BAD)
        })? as usize;
        let sector = field(a, "territory", 160)?.trim();
        let skill = field(a, "skill", 160)?.trim();
        let saved = &self.people.prefs;
        let territories = labels(
            saved
                .values()
                .flat_map(sectors)
                .chain(self.table.rows().iter().map(|r| r[19].as_str())),
            200,
        );
        let zones = if sector.is_empty() {
            territories.clone()
        } else {
            vec![sector]
        };
        let skills = if skill.is_empty() {
            labels(saved.values().flat_map(|p| values(p, "skills")), 50)
        } else {
            vec![skill]
        };
        let mut keys = skills.clone();
        if keys.is_empty() {
            keys.push("Toute spécialité")
        }
        let total = zones.len() * keys.len() * days * 2;
        let mut rows = Vec::new();
        for i in page * size..total.min((page + 1) * size) {
            let half = i % 2;
            let d = start
                .checked_add_days(chrono::Days::new((i / 2 % days) as u64))
                .filter(|d| d.to_string().len() == 10)
                .ok_or(BAD)?;
            let skill = keys[i / (2 * days) % keys.len()];
            let territory = zones[i / (2 * days * keys.len())];
            let mut team = vec![];
            let mut capacity = Some(0_u32);
            for (id, name) in &self.seed_people {
                let Some(p) = saved.get(id) else { continue };
                if !sectors(p).any(|s| key(s) == key(territory))
                    || skill != "Toute spécialité"
                        && !values(p, "skills").any(|s| key(s) == key(skill))
                {
                    continue;
                }
                let c = prefs::capacities(p, d)?;
                if c[2] == Some(0) || c[half] == Some(0) {
                    continue;
                }
                team.push(name.as_str());
                capacity = capacity.zip(c[half]).map(|(x, y)| x + y);
            }
            rows.push(json!({"territory":territory,"skill":skill,"date":format!("{d}T00:00:00"),"period":if half==0{"Matin"}else{"Après-midi"},
       "technicians":team.join(", "),"capacityMinutes":capacity,
       "evidence":if team.is_empty(){"Aucune couverture déclarée"}else{"Capacité partagée entre secteurs et compétences ; ne pas additionner les cellules"}}));
        }
        Ok(
            json!({"revision":rev,"territories":territories,"skills":skills,"page":page,"pageSize":size,"total":total,"rows":rows}),
        )
    }
}
