//! Atomic edits to appointments, recurring series and their exceptions on the shared v1 calendar.
use super::*;
mod agenda;
mod catalog;
pub(crate) use catalog::key as ticket_key;
use glpi_pilot::calendar::{Recurrence, format_local, parse_local, resolve_local, starts};
use serde_json::{Value as V, json};
const EDIT: &str = "Vérifiez la fiche de calendrier. Les séries scindées sont protégées.";
fn strings(data: &V, name: &str) -> Result<String> {
    data[name].as_str().map(str::to_owned).ok_or(EDIT)
}
fn payload(item: &Item) -> Result<V> {
    if item.kind != "calendar-intervention" || item.deleted {
        return Err(EDIT);
    }
    let v: V = serde_json::from_str(item.payload.as_ref().ok_or(EDIT)?.get()).map_err(|_| EDIT)?;
    if v["id"] != item.id
        || !v["allDay"].is_boolean()
        || v["seriesId"] != "" && v["seriesId"] != item.id
        || v["occurrenceOffset"] != 0
        || !v["exceptions"].is_array()
    {
        return Err(EDIT);
    }
    Ok(v)
}
fn offset(s: &str) -> Result<Option<i32>> {
    if s.is_empty() {
        return Ok(None);
    }
    let n = s.parse().map_err(|_| EDIT)?;
    if !(-840..=840).contains(&n) {
        return Err(EDIT);
    }
    Ok(Some(n))
}
fn recurrence_fields(v: &V) -> Result<String> {
    if v["recurrence"].is_null() {
        return Ok(String::new());
    }
    let rec = &v["recurrence"];
    let r: Recurrence = serde_json::from_value(rec.clone()).map_err(|_| EDIT)?;
    let count = r.count.map(|x| x.to_string()).unwrap_or_default();
    let days = r
        .week_days
        .iter()
        .map(u32::to_string)
        .collect::<Vec<_>>()
        .join(",");
    Ok(format!(
        ";{};{};{count};{days};{}",
        strings(rec, "frequency")?,
        r.interval,
        r.until
    ))
}
fn times(a: &str, b: &str) -> Result<(String, String, bool)> {
    if a.len() == 10 && b.len() == 10 {
        return Ok((format!("{a}T00:00"), format!("{b}T00:00"), true));
    }
    if a.len() == 10 || b.len() == 10 {
        return Err(EDIT);
    }
    Ok((a.into(), b.into(), false))
}
fn zone(v: &V) -> Result<chrono_tz::Tz> {
    match strings(v, "timeZoneId")?.as_str() {
        "Romance Standard Time" => Ok(chrono_tz::Europe::Paris),
        name => name.parse().map_err(|_| EDIT),
    }
}
fn instants(
    v: &V,
    start: chrono::NaiveDateTime,
    end: chrono::NaiveDateTime,
) -> Result<(chrono::DateTime<chrono::Utc>, chrono::DateTime<chrono::Utc>)> {
    if v["allDay"].as_bool().ok_or(EDIT)?
        && (start.time() != chrono::NaiveTime::MIN || end.time() != chrono::NaiveTime::MIN)
    {
        return Err("Une journée entière se termine à minuit le lendemain.");
    }
    let zone = zone(v)?;
    let offset = |key: &str| -> Result<Option<i32>> {
        if v[key].is_null() {
            return Ok(None);
        }
        let value = v[key]
            .as_i64()
            .filter(|x| (-840..=840).contains(x))
            .ok_or(EDIT)?;
        Ok(Some(value as i32))
    };
    let a = resolve_local(start, &zone, offset("startOffsetMinutes")?)?;
    let b = resolve_local(end, &zone, offset("endOffsetMinutes")?)?;
    let minutes = (b - a).num_minutes();
    if !(1..=44640).contains(&minutes) {
        return Err("Durée réelle invalide dans cette série.");
    }
    Ok((a, b))
}
fn duration(v: &V, start: chrono::NaiveDateTime, end: chrono::NaiveDateTime) -> Result<i64> {
    let (a, b) = instants(v, start, end)?;
    Ok((b - a).num_minutes())
}
fn occurrences(v: &V) -> Result<String> {
    walk(v, |_, _, _, _, _| Ok(()))
}
fn walk(
    v: &V,
    mut visit: impl FnMut(&V, &str, chrono::NaiveDateTime, chrono::NaiveDateTime, bool) -> Result<()>,
) -> Result<String> {
    let first = strings(v, "startLocal")?;
    let span = parse_local(&strings(v, "endLocal")?)? - parse_local(&first)?;
    let zone = zone(v)?;
    let rec: Option<Recurrence> =
        serde_json::from_value(v["recurrence"].clone()).map_err(|_| EDIT)?;
    let mut exceptions = std::collections::BTreeMap::new();
    for change in v["exceptions"].as_array().ok_or(EDIT)? {
        let key = strings(change, "originalStartLocal")?;
        if rec.is_none() || exceptions.len() >= 1000 || exceptions.insert(key, change).is_some() {
            return Err(EDIT);
        }
    }
    let mut lines = Vec::new();
    let mut n = 0;
    for start in starts(&first, rec.as_ref(), parse_local("2100-12-31T23:59")?)? {
        n += 1;
        if n > 25_000 {
            return Err("Réduisez la durée de la série à 25 000 occurrences.");
        }
        let end = start.checked_add_signed(span).ok_or(EDIT)?;
        let original = format_local(start);
        let minutes = duration(v, start, end)?;
        if let Some(ex) = exceptions.remove(&original) {
            let changed = &ex["replacement"];
            if ex["cancelled"] == true && changed.is_null() {
                visit(v, &original, start, end, true)?;
                if n <= 50 {
                    lines.push(format!("{original} • annulée"))
                }
            } else {
                if ex["cancelled"] != false
                    || changed["id"] != v["id"]
                    || !changed["recurrence"].is_null()
                    || !changed["exceptions"].as_array().is_some_and(Vec::is_empty)
                {
                    return Err(EDIT);
                }
                let a = strings(changed, "startLocal")?;
                let b = strings(changed, "endLocal")?;
                let actual = duration(changed, parse_local(&a)?, parse_local(&b)?)?;
                visit(
                    changed,
                    &original,
                    parse_local(&a)?,
                    parse_local(&b)?,
                    false,
                )?;
                if n <= 50 {
                    lines.push(format!(
                        "{original} • déplacée au {a} → {b} • {} • {actual} min",
                        strings(changed, "timeZoneId")?
                    ))
                }
            }
        } else {
            visit(v, &original, start, end, false)?;
            if n > 50 {
                continue;
            }
            lines.push(format!(
                "{original} → {} • {minutes} min",
                format_local(end)
            ))
        }
    }
    if !exceptions.is_empty() {
        return Err(
            "Une exception ne correspond à aucune date de la série. Rétablissez-la avant de changer la règle.",
        );
    }
    if n == 0 {
        return Err(EDIT);
    }
    Ok(format!(
        "{n} occurrence(s) • {zone} • 50 premières au maximum\r\n{}",
        lines.join("\r\n")
    ))
}
fn validate(v: &V) -> Result<()> {
    occurrences(v)?;
    let mut seen = std::collections::BTreeSet::new();
    let people = v["participantKeys"].as_array().ok_or(EDIT)?;
    if people.len() > 100 {
        return Err(EDIT);
    }
    for person in people {
        let key = person.as_str().ok_or(EDIT)?;
        if key.trim().is_empty()
            || key.encode_utf16().count() > 500
            || key.chars().any(char::is_control)
            || !seen.insert(key.to_lowercase())
        {
            return Err(EDIT);
        }
    }
    if !matches!(
        v["state"].as_str(),
        Some("planned" | "confirmed" | "inProgress" | "done" | "cancelled")
    ) || !matches!(
        v["kind"].as_str(),
        Some("meeting" | "intervention" | "maintenance" | "unavailability")
    ) || strings(v, "notes")?.encode_utf16().count() > 8000
        || strings(v, "title")?.chars().any(char::is_control)
    {
        return Err(EDIT);
    }
    Ok(())
}
impl Item {
    pub(super) fn appointment_change(mut self) -> Result<Change> {
        let mut visible = self.clone();
        visible.deleted = false;
        validate(&payload(&visible)?)?;
        self.validate()?;
        self.updated_at = stamp();
        Ok(Change {
            mutation_id: guid()?,
            base_revision: self.central_revision,
            item: self,
        })
    }
    pub fn exception_summary(&self) -> Result<String> {
        let d = payload(self)?;
        let mut notes = String::new();
        for change in d["exceptions"].as_array().ok_or(EDIT)? {
            let key = strings(change, "originalStartLocal")?;
            let updated = &change["replacement"];
            if change["cancelled"] == true {
                notes.push_str(&format!("\r\n{key} • annulée"))
            } else {
                notes.push_str(&format!(
                    "\r\n{key} • déplacée au {} → {} • {}",
                    strings(updated, "startLocal")?,
                    strings(updated, "endLocal")?,
                    strings(updated, "timeZoneId")?
                ))
            }
        }
        Ok(notes)
    }
    pub fn dates(&self) -> Result<String> {
        occurrences(&payload(self)?)
    }
    pub fn meeting_form(&self) -> Result<String> {
        let d = payload(self)?;
        let names = d["participantKeys"]
            .as_array()
            .ok_or(EDIT)?
            .iter()
            .map(|x| x.as_str().ok_or(EDIT))
            .collect::<Result<Vec<_>>>()?;
        let minute = |key: &str| d[key].as_i64().map(|m| m.to_string()).unwrap_or_default();
        if names.iter().any(|s| s.contains([',', ';'])) {
            return Err(EDIT);
        }
        let date = |key: &str| -> Result<String> {
            let value = strings(&d, key)?;
            if d["allDay"] == true {
                return Ok(value.strip_suffix("T00:00").ok_or(EDIT)?.into());
            }
            Ok(value)
        };
        Ok(format!(
            "{};{}\r\n{}\r\n{};{};{};{};{};{};{}{}\r\n{}",
            self.id,
            self.central_revision,
            self.title,
            date("startLocal")?,
            date("endLocal")?,
            strings(&d, "timeZoneId")?,
            names.join(","),
            minute("startOffsetMinutes"),
            minute("endOffsetMinutes"),
            strings(&d, "state")?,
            recurrence_fields(&d)?,
            strings(&d, "notes")?
        ))
    }
}
fn exception(data: &mut V, operation: usize, line: &str) -> Result<()> {
    if data["recurrence"].is_null() {
        return Err("Cette intervention n’est pas une série.");
    }
    let fields = line.split(';').map(str::trim).collect::<Vec<_>>();
    let key = fields[0];
    parse_local(key)?;
    if operation != 22 && fields.len() != 1 {
        return Err(EDIT);
    }
    let mut list = data["exceptions"].as_array().ok_or(EDIT)?.clone();
    let previous = list
        .iter()
        .position(|ex| ex["originalStartLocal"] == key)
        .map(|pos| list.remove(pos));
    if operation == 24 {
        if previous.is_none() {
            return Err("Cette date ne comporte aucune exception.");
        }
    } else {
        let replacement = if operation == 22 {
            if !(3..=5).contains(&fields.len()) {
                return Err(EDIT);
            }
            let mut visit = previous
                .and_then(|x| {
                    x["replacement"]
                        .is_object()
                        .then(|| x["replacement"].clone())
                })
                .unwrap_or_else(|| data.clone());
            let (start, end, day) = times(fields[1], fields[2])?;
            visit["startLocal"] = json!(start);
            visit["endLocal"] = json!(end);
            visit["allDay"] = json!(day);
            visit["startOffsetMinutes"] = json!(offset(fields.get(3).copied().unwrap_or(""))?);
            visit["endOffsetMinutes"] = json!(offset(fields.get(4).copied().unwrap_or(""))?);
            visit["recurrence"] = V::Null;
            visit["exceptions"] = json!([]);
            visit["history"] = json!([]);
            visit.as_object_mut().ok_or(EDIT)?.remove("mergeBase");
            visit
        } else {
            V::Null
        };
        list.push(
            json!({"originalStartLocal":key,"cancelled":operation==23,"replacement":replacement}),
        )
    }
    data["exceptions"] = V::Array(list);
    Ok(())
}
impl Cache {
    pub fn meeting(&mut self, operation: usize, input: &str) -> Result<()> {
        let mut lines = input.lines();
        let (mut item, mut data) = if operation == 16 {
            let mut item = Item::new("note", "Intervention", "", "", "")?;
            item.kind = "calendar-intervention".into();
            let data = json!({"id":item.id,"revision":0,"seriesId":"","occurrenceOffset":0,"title":"","kind":"intervention","startLocal":"","endLocal":"","timeZoneId":"","startOffsetMinutes":null,"endOffsetMinutes":null,"allDay":false,"participantKeys":[],"tickets":[],"siteId":"","location":"","address":"","remote":false,"state":"planned","notes":"","contact":"","equipment":"","requiredSkills":[],"travelBeforeMinutes":0,"travelAfterMinutes":0,"reminderMinutes":null,"recurrence":null,"exceptions":[],"history":[]});
            (item, data)
        } else {
            let (id, revision) = lines
                .next()
                .and_then(|v| v.split_once(';'))
                .ok_or("Première ligne attendue • identifiant;révision")?;
            let item = self.items.get(id).ok_or(EDIT)?.clone();
            if self.conflicts.contains_key(id) || revision.parse() != Ok(item.central_revision) {
                return Err("Version modifiée ou en conflit. Rechargez l’intervention.");
            }
            let d = payload(&item)?;
            (item, d)
        };
        if operation == 32 {
            if lines.next().is_some() {
                return Err(EDIT);
            }
            item.deleted = true;
        } else if (22..=24).contains(&operation) {
            exception(&mut data, operation, lines.next().ok_or(EDIT)?)?;
            if lines.next().is_some() {
                return Err(EDIT);
            }
        } else if operation == 18 {
            data["state"] = json!("cancelled");
        } else {
            let title = lines.next().ok_or(EDIT)?.trim();
            let schedule = lines
                .next()
                .ok_or(EDIT)?
                .split(';')
                .map(str::trim)
                .collect::<Vec<_>>();
            if !(3..=12).contains(&schedule.len()) {
                return Err(EDIT);
            }
            let get = |i: usize| schedule.get(i).copied().unwrap_or("");
            let state = if get(6).is_empty() { "planned" } else { get(6) };
            let people = get(3)
                .split(',')
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .collect::<Vec<_>>();
            if !get(7).is_empty() {
                let interval = get(8).parse::<u32>().map_err(|_| EDIT)?;
                let count = if get(9).is_empty() {
                    None
                } else {
                    Some(get(9).parse::<u32>().map_err(|_| EDIT)?)
                };
                let days = get(10)
                    .split(',')
                    .filter(|s| !s.is_empty())
                    .map(|s| s.parse::<u32>().map_err(|_| EDIT))
                    .collect::<Result<Vec<_>>>()?;
                data["recurrence"] = json!({"frequency":get(7),"interval":interval,"weekDays":days,"until":get(11),"count":count});
            } else if schedule.len() > 8 || operation == 17 && !data["recurrence"].is_null() {
                return Err("Une série exige sa règle de récurrence.");
            }
            item.title = title.to_owned();
            item.body = lines.collect::<Vec<_>>().join("\n");
            data["title"] = json!(item.title);
            data["notes"] = json!(item.body);
            let (start, end, day) = times(get(0), get(1))?;
            data["startLocal"] = json!(start);
            data["endLocal"] = json!(end);
            data["allDay"] = json!(day);
            data["timeZoneId"] = json!(get(2));
            data["participantKeys"] = json!(people);
            data["state"] = json!(state);
            data["startOffsetMinutes"] = json!(offset(get(4))?);
            data["endOffsetMinutes"] = json!(offset(get(5))?);
        }
        data.as_object_mut().ok_or(EDIT)?.remove("mergeBase");
        item.status = if matches!(data["state"].as_str(), Some("done" | "cancelled")) {
            "done"
        } else {
            "open"
        }
        .into();
        item.payload = Some(serde_json::value::to_raw_value(&data).map_err(|_| EDIT)?);
        self.stage(item.appointment_change()?)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn recurring_visits_keep_local_time_and_reject_future_dst_gaps() {
        let mut c = Cache::default();
        let weekly = "Permanence\n2027-03-22T09:00;2027-03-22T10:00;Europe/Paris;tech;;;planned;weekly;1;3;1,3;";
        c.meeting(16, weekly).unwrap();
        let item = c.pending.pop_first().unwrap().1.item;
        let summary = item.dates().unwrap();
        assert!(summary.contains("3 occurrence") && summary.contains("2027-03-29T09:00"));
        let form = item.meeting_form().unwrap();
        c.items.insert(item.id.clone(), item);
        c.meeting(17, &form).unwrap();
        assert_eq!(
            c.pending.pop_first().unwrap().1.item.dates().unwrap(),
            summary
        );
        assert!(
            c.meeting(
                16,
                "Ronde\n2027-03-27T02:10;2027-03-27T02:50;Europe/Paris;tech;;;planned;daily;1;3"
            )
            .is_err()
        );
        assert!(c.meeting(16, &weekly.replace("1,3", "3,4")).is_err());
    }
    #[test]
    fn individual_moves_cancellations_and_restoration_keep_the_original_identity() {
        let mut c = Cache::default();
        c.meeting(
            16,
            "Permanence\n2027-03-27;2027-03-28;Romance Standard Time;tech;;;planned;daily;1;3",
        )
        .unwrap();
        let mut item = c.pending.pop_first().unwrap().1.item;
        assert!(item.dates().unwrap().contains("1380 min"));
        assert!(
            item.meeting_form()
                .unwrap()
                .contains("2027-03-27;2027-03-28;")
        );
        item.central_revision = 1;
        let id = item.id.clone();
        c.items.insert(id.clone(), item);
        let form = |day: &str| format!("{id};1\n2027-03-{day}T00:00");
        assert!(c.meeting(23, &form("30")).is_err());
        assert!(
            c.meeting(
                22,
                &format!("{};2027-03-28T02:10;2027-03-28T04:30", form("28"))
            )
            .is_err()
        );
        assert!(c.meeting(24, &form("28")).is_err());
        c.meeting(
            22,
            &format!("{};2027-03-29T10:00;2027-03-29T11:30", form("28")),
        )
        .unwrap();
        let moved = c.pending.pop_first().unwrap().1.item;
        assert!(
            moved
                .dates()
                .unwrap()
                .contains("déplacée au 2027-03-29T10:00")
        );
        c.items.insert(id.clone(), moved);
        c.meeting(23, &form("28")).unwrap();
        let cancelled = c.pending.pop_first().unwrap().1.item;
        assert!(
            cancelled
                .dates()
                .unwrap()
                .contains("2027-03-28T00:00 • annulée")
        );
        assert_eq!(
            payload(&cancelled).unwrap()["exceptions"]
                .as_array()
                .unwrap()
                .len(),
            1
        );
        c.items.insert(id.clone(), cancelled);
        c.meeting(24, &form("28")).unwrap();
        assert!(c.pending[&id].item.dates().unwrap().contains("1380 min"))
    }
    #[test]
    fn wall_time_and_stale_edits() {
        let mut c = Cache::default();
        for span in [
            "2026-03-29T02:10;2026-03-29T03:30;Europe/Paris",
            "2026-10-25T02:00;2026-10-25T02:10;Europe/Paris",
            "2026-10-25T02:10;2026-10-25T02:30;Europe/Paris;a;60;120",
            "2026-11-02T09:00;2026-11-02T10:00;Europe/Paris;abc,ABC",
        ] {
            assert!(c.meeting(16, &format!("Visite\n{span}")).is_err());
        }
        c.meeting(
            16,
            "Visite\n2026-10-25T02:30;2026-10-25T02:10;Europe/Paris;a;120;60;confirmed\nNote",
        )
        .unwrap();
        let mut item = c.pending.pop_first().unwrap().1.item;
        let old = item.meeting_form().unwrap();
        item.central_revision = 5;
        c.items.insert(item.id.clone(), item.clone());
        assert!(c.meeting(17, &old).is_err());
        let form = item.meeting_form().unwrap();
        c.meeting(17, &form.replace("Visite", "Retour")).unwrap();
        assert_eq!(c.pending.pop_first().unwrap().1.item.title, "Retour");
        c.meeting(18, &form).unwrap();
        assert_eq!(
            payload(&c.pending[&item.id].item).unwrap()["state"],
            "cancelled"
        )
    }
}
