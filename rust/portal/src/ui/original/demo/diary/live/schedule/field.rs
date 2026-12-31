//! Resolve preparation owners against the same recurrence engine, team
//! resources, private calendar and scoped tours as the visible agenda.
use super::*;
use crate::workspace::Store;
use crate::workspace::preparations::{PLAN, Register};
pub(in crate::ui::original) fn preparation_window(a: &Value) -> Local<(i64, i64)> {
    let w = Range::parse(
        a,
        Instant::from(std::time::SystemTime::now()),
        false,
        &crate::library::local_zone_id(),
    )?;
    Ok((w.start.timestamp(), w.end.timestamp()))
}
#[derive(Default)]
pub(in crate::ui::original) struct VisitIndex {
    pub series: BTreeSet<String>,
    pub resources: Vec<Value>,
    pub tours: Vec<Value>,
    pub events: BTreeMap<String, Value>,
}
fn root(v: &Intervention) -> &str {
    if v.series_id.is_empty() {
        &v.id
    } else {
        &v.series_id
    }
}
impl Plan {
    fn field_occurrences(&self, wanted: &BTreeSet<&str>) -> Local<BTreeMap<String, Value>> {
        let mut result = BTreeMap::new();
        if wanted.is_empty() {
            return Ok(result);
        }
        if self.conflicts != 0 {
            return Err(RESERVED);
        }
        let mut by_id = BTreeMap::<&str, Vec<usize>>::new();
        for key in wanted {
            if !key.starts_with("tour:")
                && let Some((id, n)) = key.rsplit_once(':')
                && let Ok(i) = n.parse::<usize>()
            {
                by_id.entry(id).or_default().push(i)
            }
        }
        let mut total = 0usize;
        for v in &self.visits {
            let Some(indices) = by_id.get(root(v)) else {
                continue;
            };
            let last = NaiveDate::from_ymd_opt(2100, 12, 31)
                .ok_or(ERR_DATE)?
                .and_time(NaiveTime::from_hms_opt(23, 59, 59).ok_or(ERR_DATE)?);
            let mut days = BTreeSet::new();
            for (index, anchor) in
                calendar::starts(&v.start_local, v.recurrence.as_ref(), last)?.enumerate()
            {
                if !indices.contains(&(index + v.occurrence_offset as usize)) {
                    continue;
                }
                let local = calendar::format_local(anchor);
                let changed = v
                    .exceptions
                    .iter()
                    .find(|e| e.original_start_local == local)
                    .and_then(|e| e.replacement.as_ref());
                let when = match changed {
                    Some(x) => calendar::parse_local(&x.start_local)?,
                    None => anchor,
                };
                days.insert(when.date());
            }
            for day in days {
                let w = Range::new(day, day.succ_opt().ok_or(ERR_DATE)?, zone(&v.time_zone_id)?)?;
                for event in self.expand_visits(&w, std::iter::once(v))? {
                    if !wanted.contains(event.key.as_str())
                        || event.start.with_timezone(&w.tz).date_naive() != day
                    {
                        continue;
                    }
                    total += event.record.to_string().len();
                    if total > 16 * 1024 * 1024 || result.insert(event.key, event.record).is_some()
                    {
                        return Err(LIMIT);
                    }
                }
            }
        }
        Ok(result)
    }
}
fn project(ctx: view::Context<'_>, db: &Register, request: &Value) -> Local<VisitIndex> {
    let mut keys = BTreeSet::new();
    if let Some(key) = request["occurrenceKey"].as_str().filter(|s| !s.is_empty()) {
        keys.insert(key);
    }
    for item in db.items.values().filter(|x| x.kind == PLAN) {
        let owner = &item.payload["plan"]["owner"];
        if owner["kind"] == "intervention" {
            keys.insert(owner["key"].as_str().ok_or(INVALID)?);
        }
    }
    let mut index = VisitIndex {
        series: ctx.plan.visits.iter().map(|v| root(v).to_owned()).collect(),
        resources: ctx.plan.resources.clone(),
        events: ctx.plan.field_occurrences(&keys)?,
        ..VisitIndex::default()
    };
    if let Some(scope) = ctx.tours {
        let tours = scope.scheduled.saved_tours();
        let mut dates = BTreeSet::new();
        for tour in tours {
            let id = tour["id"].as_str().ok_or(INVALID)?;
            let stops = tour["stops"]
                .as_array()
                .ok_or(INVALID)?
                .iter()
                .map(|stop| &stop["id"])
                .collect::<Vec<_>>();
            index
                .tours
                .push(json!({"id":id,"name":tour["name"],"stops":stops}));
            for stop in tour["stops"].as_array().ok_or(INVALID)? {
                let key = format!("tour:{id}:stop:{}", stop["id"].as_str().ok_or(INVALID)?);
                if request["tourId"] != id && !keys.contains(key.as_str()) {
                    continue;
                }
                let date = if stop["date"] == "" {
                    &tour["date"]
                } else {
                    &stop["date"]
                };
                dates.insert((parse_date(date)?, tour["timeZoneId"].as_str().ok_or(ZONE)?));
            }
        }
        let mut bytes = 0;
        for (day, name) in dates {
            let w = Range::new(day, day.succ_opt().ok_or(ERR_DATE)?, zone(name)?)?;
            let mut found = Vec::new();
            scope
                .scheduled
                .append(w.start, w.end, ctx.catalog, &mut found, &mut Vec::new())?;
            for e in found {
                let key = e["key"].as_str().ok_or(INVALID)?;
                if keys.contains(key) || request["tourId"] == e["tourId"] {
                    bytes += e.to_string().len();
                    if bytes > 16 * 1024 * 1024 {
                        return Err(LIMIT);
                    }
                    index.events.insert(key.into(), e);
                }
            }
        }
    }
    Ok(index)
}
impl Host {
    pub(in crate::ui::original) fn preparation_source<T>(
        &self,
        web: &Original,
        a: &Value,
        read: impl FnOnce(&Store, VisitIndex) -> Local<T>,
    ) -> Local<T> {
        self.agenda_transaction(web, |ctx, local| {
            let (store, _) = local.ok_or(CHANGED)?;
            let index = project(ctx, &store.preparations(self.profile.active())?, a)?;
            read(store, index)
        })
    }
}

#[cfg(test)]
impl VisitIndex {
    pub(in crate::ui::original) fn from_intervention(
        entry: &Value,
        deleted: bool,
        window: &Value,
    ) -> Local<Self> {
        let mut plan = Plan::collect(&Cache::default(), "local")?;
        if !deleted {
            plan.visits
                .push(serde_json::from_value(entry.clone()).map_err(|_| INVALID)?)
        }
        let range = Range::parse(
            window,
            Instant::from(std::time::SystemTime::now()),
            false,
            "Europe/Paris",
        )?;
        let keys = plan
            .expand(&range)?
            .into_iter()
            .map(|e| e.key)
            .collect::<Vec<_>>();
        let selection = keys.iter().map(String::as_str).collect::<BTreeSet<_>>();
        Ok(Self {
            series: plan.visits.iter().map(|v| root(v).to_owned()).collect(),
            events: plan.field_occurrences(&selection)?,
            ..Self::default()
        })
    }
}
