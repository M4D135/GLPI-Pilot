use super::*;
use crate::harvest::dispatch::{Book as Preferences, calendar::tour_day};
use chrono::{NaiveDate, TimeDelta};
use glpi_pilot::context::technician_display;
pub(super) fn refresh(t: &mut Value, prefs: Option<&Preferences>) -> Local<()> {
    let mut seen = BTreeSet::new();
    let mut entries = Vec::new();
    for stop in rows(t, "stops")? {
        let field = |k| {
            if s(stop, k).is_empty() {
                s(t, k)
            } else {
                s(stop, k)
            }
        };
        let key = field("technicianKey");
        let day = field("date");
        if !key.is_empty() && seen.insert((key, day)) {
            entries.push(tour_day(
                prefs,
                key,
                day.parse().map_err(|_| document::BAD)?,
            ));
        }
    }
    t["availability"] = Value::Array(entries);
    Ok(())
}
pub(super) fn capacity(
    ctx: &Context<'_>,
    a: &Value,
    t: &Value,
    src: &Source,
    prefs: Option<&Preferences>,
) -> Local<Value> {
    let list = available(a, t, src, prefs)?;
    let mut value = paged(&list, a)?;
    value["unknown"] = json!(
        list.iter()
            .filter(|v| v["capacityMinutes"].is_null())
            .count()
    );
    value["revision"] = json!(ctx.revision);
    Ok(value)
}
pub(super) fn available(
    a: &Value,
    t: &Value,
    src: &Source,
    prefs: Option<&Preferences>,
) -> Local<Vec<Value>> {
    let raw = a["technicians"]
        .as_array()
        .filter(|_| a["technicians"].to_string().encode_utf16().count() <= 16000)
        .ok_or("Données absentes ou trop volumineuses : technicians")?;
    let mut seen = BTreeSet::new();
    let keys: Vec<_> = raw
        .iter()
        .map(|name| technician_display(name.as_str().unwrap_or_default()).to_uppercase())
        .filter(|k| seen.insert(k.clone()))
        .collect();
    let days = a
        .get("days")
        .map_or(Some(5), Value::as_i64)
        .filter(|n| (1..=14).contains(n))
        .ok_or("Valeur numérique hors limites : days")?;
    if !(1..=32).contains(&keys.len())
        || keys
            .iter()
            .any(|k| !(1..=400).contains(&k.encode_utf16().count()))
    {
        return Err("Choisissez entre 1 et 32 techniciens.");
    }
    let mut known: BTreeSet<_> = prefs
        .into_iter()
        .flat_map(Preferences::preferred_people)
        .collect();
    for row in &src.rows {
        for name in rows(row, "assignees")? {
            if let Some(value) = name.as_str() {
                known.insert(value.to_uppercase());
            }
        }
    }
    if !seen.is_subset(&known) {
        return Err(
            "Un technicien sélectionné n’existe ni dans le relevé ni dans les préférences locales.",
        );
    }
    let from = s(t, "date")
        .parse::<NaiveDate>()
        .map_err(|_| document::BAD)?;
    let mut list = Vec::new();
    for key in &keys {
        for offset in 0..days {
            list.push(tour_day(prefs, key, from + TimeDelta::days(offset)));
        }
    }
    Ok(list)
}
