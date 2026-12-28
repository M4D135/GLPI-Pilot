//! Adapt the dates of the original JS dialog to the validated local model.
//! Sharing is an allow-list, even if the personal preference grows new fields.
use super::{BAD, NaiveDate, Preference, Result};
use serde_json::{Value, json};
const CAPACITY: &str = "La capacité doit être de 0 à 1 440 minutes, l’estimation de 1 à 10 080 minutes, et une indisponibilité doit avoir deux dates ordonnées.";
const FIELDS: [&str; 10] = [
    "skills",
    "primaryTerritories",
    "backupTerritories",
    "dailyCapacityMinutes",
    "estimatedTicketMinutes",
    "unavailableFrom",
    "unavailableUntil",
    "workPeriods",
    "capacityDays",
    "categoryEstimates",
];
fn dates(p: &mut Preference, encode: bool) -> Result<()> {
    for v in p
        .unavailable_from
        .iter_mut()
        .chain(&mut p.unavailable_until)
        .chain(p.capacity_days.iter_mut().map(|x| &mut x.date))
    {
        if encode {
            v.push_str("T00:00:00")
        } else if let Some(date) = v.strip_suffix("T00:00:00") {
            v.truncate(date.len())
        } else if v.len() != 10 {
            return Err(CAPACITY);
        }
    }
    Ok(())
}
fn parse(input: &Value) -> Result<Preference> {
    let mut p: Preference = serde_json::from_value(input.clone()).map_err(|_| BAD)?;
    dates(&mut p, false)?;
    if p.daily_capacity_minutes.is_some_and(|n| n > 1440)
        || p.estimated_ticket_minutes
            .is_some_and(|n| !(1..=10080).contains(&n))
        || p.unavailable_from.is_some() != p.unavailable_until.is_some()
        || p.unavailable_from > p.unavailable_until
    {
        return Err(CAPACITY);
    }
    p.clean()?;
    Ok(p)
}
pub(crate) fn clean(input: &Value) -> Result<Value> {
    if !input.is_object() {
        return Err(BAD);
    }
    let mut p = parse(input)?;
    dates(&mut p, true)?;
    Ok(json!(p))
}
pub(crate) fn capacities(p: &Value, date: NaiveDate) -> Result<[Option<u32>; 3]> {
    Ok(parse(p)?.capacity(date))
}
pub(crate) fn business(p: &Value) -> Option<Value> {
    let mut fields = json!({});
    let mut any = false;
    for k in FIELDS {
        let v = p.get(k)?;
        if !v.is_null() && v.as_array().is_none_or(|a| !a.is_empty()) {
            any = true
        }
        fields[k] = v.clone();
    }
    any.then_some(fields)
}
pub(crate) fn merge(local: &Value, shared: &Value) -> Result<Value> {
    let mut next = local.clone();
    if shared.as_object().is_none_or(|m| m.len() != FIELDS.len()) {
        return Err(BAD);
    }
    for k in FIELDS {
        next[k] = shared.get(k).ok_or(BAD)?.clone()
    }
    clean(&next)
}
