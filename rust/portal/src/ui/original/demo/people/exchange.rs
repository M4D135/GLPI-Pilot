//! Only the shared business schema is serialized. Review and application reuse
//! the one-time token of the original shared-operation dialog.
use super::super::{notes::INSTALLATION, team};
use super::{Demo, Local, Value, json, prefs};
use std::collections::BTreeMap;

const MISMATCH: &str = "Les compétences ne correspondent pas au relevé de l’exercice.";
const EMPTY: &str =
    "Aucune compétence ou capacité enregistrée pour les techniciens du relevé courant.";
const SCHEMA: &str = "glpi-pilot.business-document";
type Records = BTreeMap<String, Value>;
fn envelope(records: &Records) -> Value {
    json!({"schema":SCHEMA,"format":1,"installation":INSTALLATION,"technicians":records})
}
fn summary(n: usize) -> String {
    format!(
        "{n} techniciens présents dans le relevé.\nCompétences, secteurs, capacités, calendriers et estimations déclarés.\nLes favoris, objectifs personnels et notes restent sur leur poste."
    )
}
fn display(v: &Value) -> String {
    let mut lines = vec![];
    for (name, key) in [
        ("Compétences", "skills"),
        ("Territoires principaux", "primaryTerritories"),
        ("Remplacements", "backupTerritories"),
        ("Capacité quotidienne (min)", "dailyCapacityMinutes"),
        ("Durée estimée (min)", "estimatedTicketMinutes"),
        ("Absent du", "unavailableFrom"),
        ("Au", "unavailableUntil"),
    ] {
        let s = match &v[key] {
            Value::Array(a) => a
                .iter()
                .filter_map(Value::as_str)
                .collect::<Vec<_>>()
                .join(", "),
            Value::Null => continue,
            Value::String(s) => s.trim_end_matches("T00:00:00").into(),
            other => other.to_string(),
        };
        if !s.is_empty() {
            lines.push(format!("{name} · {s}"))
        }
    }
    let clock = |m: &Value| {
        let n = m.as_u64().unwrap_or_default();
        format!("{:02}:{:02}", n / 60, n % 60)
    };
    let value = |m: &Value| m.as_u64().map_or_else(|| "—".into(), |n| n.to_string());
    for row in v["workPeriods"].as_array().into_iter().flatten() {
        let days = [
            "Dimanche", "Lundi", "Mardi", "Mercredi", "Jeudi", "Vendredi", "Samedi",
        ];
        let day = days
            .get(row["day"].as_u64().unwrap_or_default() as usize)
            .unwrap_or(&"—");
        lines.push(format!(
            "{day} · {} – {} · {} min",
            clock(&row["startMinute"]),
            clock(&row["endMinute"]),
            row["capacityMinutes"]
        ));
    }
    for row in v["capacityDays"].as_array().into_iter().flatten() {
        lines.push(format!(
            "{} · matin {} min · après-midi {} min",
            row["date"]
                .as_str()
                .unwrap_or("")
                .trim_end_matches("T00:00:00"),
            value(&row["morningMinutes"]),
            value(&row["afternoonMinutes"])
        ));
    }
    for row in v["categoryEstimates"].as_array().into_iter().flatten() {
        lines.push(format!(
            "{} · {} min ({} à {})",
            row["category"].as_str().unwrap_or_default(),
            row["minutes"],
            row["minimumMinutes"],
            row["maximumMinutes"]
        ));
    }
    if lines.is_empty() {
        "Non renseigné".into()
    } else {
        lines.join("\n")
    }
}
impl Demo {
    pub(super) fn publish_people(&mut self) -> Local<Value> {
        let records = self
            .people
            .prefs
            .iter()
            .filter(|(k, _)| self.seed_people.contains_key(*k))
            .filter_map(|(k, p)| Some((k.clone(), prefs::business(p)?)))
            .collect::<Records>();
        if records.is_empty() {
            return Err(EMPTY);
        }
        let item = team::Item::publication(
            "technicians",
            "Compétences et capacités de l’équipe",
            &summary(records.len()),
            "",
            &envelope(&records),
        )?;
        Ok(json!(self.space.save(item, None)?))
    }
    fn compare_people(&self, item: &Value) -> Local<(Vec<Value>, Records)> {
        let doc = &item["payload"];
        let records: Records =
            serde_json::from_value(doc["technicians"].clone()).map_err(|_| MISMATCH)?;
        if records.is_empty()
            || records.len() > self.seed_people.len()
            || doc != &envelope(&records)
            || item["ticketKey"] != ""
            || item["body"] != summary(records.len())
        {
            return Err(MISMATCH);
        }
        let mut changes = Vec::new();
        let mut next = self.people.prefs.clone();
        for (k, v) in records {
            if !self.seed_people.contains_key(&k) {
                return Err(MISMATCH);
            }
            let local = self.people.get(&k)?;
            let merged = prefs::merge(&local, &v)?;
            if prefs::business(&merged).as_ref() != Some(&v) {
                return Err(MISMATCH);
            }
            changes.push(json!({"label":k,"current":display(&local),"incoming":display(&v)}));
            next.insert(k, merged);
        }
        Ok((changes, next))
    }
    pub(in super::super) fn preview_people(&self, item: &Value, token: &str) -> Local<Value> {
        let (changes, _) = self.compare_people(item)?;
        Ok(
            json!({"kind":"technicians","title":"Reprendre les compétences et capacités","token":token,"canApply":true,"changes":changes,
     "destinationLabel":"Appliquer les données métier",
     "summary":"Seules les données métier des techniciens nommés seront reprises. Les favoris, objectifs personnels et notes du poste sont conservés.",
     "warnings":["Les identités sont celles du relevé partagé. Vérifiez les homonymes et les disponibilités déclarées. Les notes personnelles ne sont ni publiées ni remplacées."]}),
        )
    }
    pub(in super::super) fn apply_people(&mut self, item: &Value) -> Local<Value> {
        let (_, next) = self.compare_people(item)?;
        self.people.prefs = next;
        Ok(
            json!({"message":"Le travail partagé est disponible sur ce poste.","route":"technicians","params":{},"backupName":""}),
        )
    }
}
