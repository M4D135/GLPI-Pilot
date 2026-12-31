//! Adapter for private technician settings. The caller commits the revised
//! book atomically through Store::save_dispatch for the verified installation.
use super::{BAD, Book, Preference, Result, day, original, valid_label, valid_note};
use serde_json::{Value, json};
use std::collections::BTreeSet;

const CAPACITY: &str = "La capacité doit être de 0 à 1 440 minutes, l’estimation de 1 à 10 080 minutes, et une indisponibilité doit avoir deux dates ordonnées.";
const LABELS: &str =
    "Une liste de compétences ou de secteurs est invalide (50 valeurs de 160 caractères maximum).";
const PERIOD: &str = "Une plage de présence ou sa capacité est invalide.";
const EXCEPTION: &str = "Une exception de capacité est invalide ou dupliquée.";
const ESTIMATE: &str = "Une estimation par catégorie doit avoir un minimum ≤ valeur centrale ≤ maximum, de 1 à 10 080 minutes.";
const CALENDAR: &str =
    "Calendrier limité à 28 plages hebdomadaires, 732 exceptions et 200 modèles de durée.";

fn optional_number(value: &Value, min: u64, max: u64) -> bool {
    value.is_null() || value.as_u64().is_some_and(|n| (min..=max).contains(&n))
}

fn checked_preference(value: &Value) -> Result<Preference> {
    if !value.is_object() {
        return Err("Données absentes ou illisibles.");
    }
    if !optional_number(&value["activeTarget"], 1, 100_000) {
        return Err("L’objectif local doit être vide ou compris entre 1 et 100 000 actifs.");
    }
    let raw = value["notes"].as_str().unwrap_or_default();
    let note = raw.replace("\r\n", "\n").replace('\r', "\n");
    if !valid_note(note.trim()) {
        return Err("La note locale doit contenir au maximum 1 200 caractères de texte.");
    }
    if !optional_number(&value["dailyCapacityMinutes"], 0, 1440)
        || !optional_number(&value["estimatedTicketMinutes"], 1, 10080)
        || value["unavailableFrom"].is_null() != value["unavailableUntil"].is_null()
    {
        return Err(CAPACITY);
    }
    for (field, max) in [
        ("workPeriods", 28),
        ("capacityDays", 732),
        ("categoryEstimates", 200),
    ] {
        if value
            .get(field)
            .is_some_and(|v| v.as_array().is_none_or(|a| a.len() > max))
        {
            return Err(CALENDAR);
        }
    }
    let mut periods = Vec::new();
    for period in value["workPeriods"].as_array().into_iter().flatten() {
        let n = |key: &str| period.get(key).map_or(Some(0), Value::as_u64).ok_or(PERIOD);
        let (day, start, end, size) = (
            n("day")?,
            n("startMinute")?,
            n("endMinute")?,
            n("capacityMinutes")?,
        );
        if day > 6 || start >= end || end > 1440 || size > end - start {
            return Err(PERIOD);
        }
        periods.push((day, start, end));
    }
    periods.sort_unstable();
    if periods
        .windows(2)
        .any(|p| p[0].0 == p[1].0 && p[0].2 > p[1].1)
    {
        return Err("Deux plages de présence se chevauchent le même jour.");
    }
    let mut days = BTreeSet::new();
    for item in value["capacityDays"].as_array().into_iter().flatten() {
        let raw = item["date"].as_str().ok_or(EXCEPTION)?;
        let date = raw.strip_suffix("T00:00:00").unwrap_or(raw);
        if day(date).is_err()
            || !days.insert(date)
            || !optional_number(&item["morningMinutes"], 0, 720)
            || !optional_number(&item["afternoonMinutes"], 0, 720)
            || item["morningMinutes"].is_null() && item["afternoonMinutes"].is_null()
        {
            return Err(EXCEPTION);
        }
    }
    let mut labels = BTreeSet::new();
    for item in value["categoryEstimates"].as_array().into_iter().flatten() {
        let name = item["category"].as_str().ok_or(ESTIMATE)?;
        let n = |key: &str| item[key].as_u64().ok_or(ESTIMATE);
        let (a, b, c) = (n("minimumMinutes")?, n("minutes")?, n("maximumMinutes")?);
        if !valid_label(name.trim(), 300)
            || name.encode_utf16().count() > 300
            || !labels.insert(name.trim().to_uppercase())
            || a < 1
            || c > 10080
            || a > b
            || b > c
        {
            return Err(ESTIMATE);
        }
    }
    if !valid_note(
        value["availabilityNote"]
            .as_str()
            .unwrap_or_default()
            .trim(),
    ) {
        return Err("La note de disponibilité dépasse 1 200 caractères.");
    }
    for field in ["skills", "primaryTerritories", "backupTerritories"] {
        if value.get(field).is_some_and(|v| {
            v.as_array().is_none_or(|values| {
                values.len() > 50
                    || values.iter().any(|v| {
                        v.as_str().is_none_or(|s| {
                            s.encode_utf16().count() > 160 || s.chars().any(char::is_control)
                        })
                    })
            })
        }) {
            return Err(LABELS);
        }
    }
    let mut input = value.clone();
    if input["notes"].is_null() {
        input["notes"] = json!("")
    }
    if input["availabilityNote"].is_null() {
        input["availabilityNote"] = json!("")
    }
    let mut p: Preference = serde_json::from_value(input).map_err(|_| BAD)?;
    for s in p
        .unavailable_from
        .iter_mut()
        .chain(&mut p.unavailable_until)
        .chain(p.capacity_days.iter_mut().map(|x| &mut x.date))
    {
        if s.ends_with("T00:00:00") {
            s.truncate(s.len() - 9)
        }
        if day(s).is_err() {
            return Err(CAPACITY);
        }
    }
    if p.unavailable_from > p.unavailable_until {
        return Err(CAPACITY);
    }
    for estimate in &mut p.category_estimates {
        estimate.category = estimate.category.trim().to_owned()
    }
    p.clean()?;
    Ok(p)
}

impl Book {
    pub(crate) fn workload_favorite(&self, technician: &str) -> bool {
        self.preferences.get(technician).is_some_and(|p| p.favorite)
    }
    pub(crate) fn workload_preference(&self, technician: &str) -> Result<Value> {
        original::clean(&json!(self.preference(technician)))
    }
    pub(crate) fn set_workload_preference(
        &mut self,
        technician: &str,
        raw: &Value,
    ) -> Result<Value> {
        if !valid_label(technician, 400) || super::key(technician) != technician {
            return Err("Une identité de technicien est invalide dans les préférences locales.");
        }
        let pref = checked_preference(raw)?;
        let response = original::clean(&json!(pref))?;
        let mut next = self.preferences.clone();
        if pref == Preference::default() {
            next.remove(technician);
        } else {
            next.insert(technician.to_owned(), pref);
        }
        if next.len() > 2000 {
            return Err("Les préférences locales sont limitées à 2 000 techniciens.");
        }
        if serde_json::to_vec_pretty(&next).map_err(|_| BAD)?.len() > 2 * 1024 * 1024 {
            return Err("Le fichier des préférences des techniciens est trop volumineux.");
        }
        let mut order = self.preferred_people().collect::<Vec<_>>();
        if !next.contains_key(technician) {
            order.retain(|s| s != technician)
        } else if !self.preferences.contains_key(technician) {
            order.push(technician.to_owned())
        }
        self.preference_order = order;
        self.preferences = next;
        Ok(response)
    }
}
