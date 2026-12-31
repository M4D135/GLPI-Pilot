//! Extra 6.4 warnings are generated before filtering and in reference order.
//! Workload preferences affect the checks even when the shared resource has
//! its own timetable. Personal notes never appear in the report.
use super::*;

fn participants(event: &Event) -> impl Iterator<Item = &str> {
    event.record["participantKeys"]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(Value::as_str)
}

pub(in super::super) fn opens(
    site: &Value,
    start: chrono::NaiveDateTime,
    end: chrono::NaiveDateTime,
) -> Local<bool> {
    let day = start.date().to_string();
    if site["closedDates"]
        .as_array()
        .is_some_and(|dates| dates.iter().any(|d| d == day.as_str()))
    {
        return Ok(false);
    }
    let periods = site["openings"].as_array().map_or(&[][..], Vec::as_slice);
    if periods.is_empty() {
        return Ok(true);
    }
    if (end - TimeDelta::nanoseconds(1)).date() != start.date() {
        return Ok(false);
    }
    for period in periods {
        if period["day"] != start.weekday().num_days_from_sunday() {
            continue;
        }
        let clock = |field: &str| {
            NaiveTime::parse_from_str(period[field].as_str().ok_or(PERIOD)?, "%H:%M")
                .map_err(|_| PERIOD)
        };
        if start.time() >= clock("from")? && end <= start.date().and_time(clock("until")?) {
            return Ok(true);
        }
    }
    Ok(false)
}

impl Report {
    pub(super) fn absences(
        &mut self,
        event: &Event,
        resources: &BTreeMap<&str, Resource<'_>>,
        ctx: &view::Context<'_>,
    ) -> Local<()> {
        for key in participants(event) {
            let resource = resources.get(key);
            let tz = match resource {
                Some(r) => r.tz,
                None => zone(event.record["timeZoneId"].as_str().unwrap_or(ctx.zone))?,
            };
            let mut date = event.start.with_timezone(&tz).date_naive();
            let end = event.end.with_timezone(&tz).naive_local();
            while date.and_time(NaiveTime::MIN) < end {
                if ctx.plan.directory.absent(key, date) {
                    let who = resource.map_or(key, |r| r.name);
                    self.add(
                        "declared-absence",
                        "warning",
                        format!(
                            "Une indisponibilité est déclarée sur ce poste pour {who} le {}.",
                            date.format("%d/%m/%Y")
                        ),
                        key,
                        &[&event.key],
                        None,
                    )?;
                    break;
                }
                date = date.succ_opt().ok_or(RANGE)?;
            }
        }
        Ok(())
    }
    pub(super) fn daily(
        &mut self,
        active: &[&Event],
        resources: &BTreeMap<&str, Resource<'_>>,
        ctx: &view::Context<'_>,
    ) -> Local<()> {
        // Keep first participant appearance and source order within each day.
        // Clip the local reservation (including travel) at each midnight.
        type Dates<'a> = BTreeMap<NaiveDate, (i64, Vec<&'a str>)>;
        let mut rows = BTreeMap::<&str, Dates<'_>>::new();
        let mut order = Vec::new();
        let mut segments = 0usize;
        for event in active
            .iter()
            .filter(|e| e.record["kind"] != "unavailability")
        {
            for key in participants(event) {
                let Some(limit) = ctx.plan.directory.daily_limit(key) else {
                    continue;
                };
                let dates = rows.entry(key).or_insert_with(|| {
                    order.push((key, limit));
                    Dates::new()
                });
                let tz = match resources.get(key) {
                    Some(r) => r.tz,
                    None => zone(ctx.zone)?,
                };
                let interval = Slot::new(event)?;
                let from = interval.from.with_timezone(&tz).naive_local();
                let until = interval.until.with_timezone(&tz).naive_local();
                let mut date = from.date();
                while date.and_time(NaiveTime::MIN) < until {
                    let start = date.and_time(NaiveTime::MIN).max(from);
                    let end = (date.and_time(NaiveTime::MIN) + TimeDelta::days(1)).min(until);
                    if start < end {
                        segments += 1;
                        if segments > 1_000_000 {
                            return Err(TOO_MANY);
                        }
                        let (minutes, keys) = dates.entry(date).or_default();
                        *minutes += (end - start).num_minutes();
                        keys.push(&event.key);
                    }
                    date = date.succ_opt().ok_or(RANGE)?;
                }
            }
        }
        for (person, limit) in order {
            for (day, (minutes, keys)) in rows.remove(person).ok_or(INTERVAL)? {
                if minutes > i64::from(limit) {
                    self.add("declared-daily-capacity","warning",format!("Le temps réservé dépasse la capacité journalière déclarée sur ce poste pour {person} le {}.",day.format("%d/%m/%Y")),person,&keys,None)?;
                }
            }
        }
        Ok(())
    }

    pub(super) fn sites(&mut self, active: &[&Event], ctx: &view::Context<'_>) -> Local<()> {
        let sites = ctx.settings["cities"]["sites"]
            .as_array()
            .into_iter()
            .flatten()
            .filter_map(|row| Some((row["id"].as_str()?, row)))
            .collect::<BTreeMap<_, _>>();
        for event in active {
            let row = &event.record;
            let Some(id) = row["siteId"]
                .as_str()
                .filter(|id| !id.is_empty() && row["remote"] != true)
            else {
                continue;
            };
            let Some(site) = sites.get(id) else {
                self.add("site-missing","warning","Le site de cette intervention n’existe plus dans le référentiel actuel ; son adresse enregistrée est conservée.".into(),"",&[&event.key],None)?;
                continue;
            };
            let start = calendar::parse_local(row["startLocal"].as_str().ok_or(INTERVAL)?)?;
            let end = calendar::parse_local(row["endLocal"].as_str().ok_or(INTERVAL)?)?;
            if !opens(site, start, end)? {
                let name = site["name"].as_str().ok_or(INVALID)?;
                self.add("site-closed","warning",format!("Cette intervention ne respecte pas les ouvertures déclarées du site « {name} »."),"",&[&event.key],Some((event.start,event.end)))?;
            }
        }
        Ok(())
    }
}
