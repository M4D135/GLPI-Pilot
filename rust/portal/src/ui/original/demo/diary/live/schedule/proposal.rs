//! Compare a proposed route with the calendar, replacing its saved version.
//! The private journal has already been released before opening the agenda.
use super::*;
use crate::ui::original::records_cache::terrain_book::Scheduled;

fn review(ctx: view::Context<'_>, proposal: &Scheduled) -> Local<Vec<Value>> {
    let Some((from, to, name, id)) = proposal.window()? else {
        return Ok(Vec::new());
    };
    let mut w = Range::new(from, to, zone(name)?)?;
    w.name = name.to_owned();
    let mut all = ctx.plan.expand(&w)?;
    let mut stops = Vec::new();
    let mut alerts = Vec::new();
    if let Some(tours) = ctx.tours {
        (stops, alerts) = tours.book.calendar_stops(
            w.start,
            w.end,
            zone(ctx.zone)?.name(),
            ctx.catalog,
            &tours.home,
            &tours.places,
        )?;
    }
    proposal.append(w.start, w.end, ctx.catalog, &mut stops, &mut alerts)?;
    if all.len() + stops.len() > 25_000 {
        return Err(LIMIT);
    }
    for record in stops {
        let time = |k: &str| {
            record[k]
                .as_str()
                .and_then(|v| v.parse::<Instant>().ok())
                .ok_or(INVALID)
        };
        all.push(Event {
            key: record["key"].as_str().ok_or(INVALID)?.to_owned(),
            start: time("startUtc")?,
            end: time("endUtc")?,
            record,
        });
    }
    let mut found = issues::contextual(&ctx, &all, &ctx.resources(&w)?)?;
    found.extend(alerts);
    let prefix = format!("tour:{id}:stop:");
    found.retain(|p| {
        p["occurrenceKeys"].as_array().is_some_and(|keys| {
            keys.iter()
                .any(|k| k.as_str().is_some_and(|k| k.starts_with(&prefix)))
        })
    });
    Ok(found)
}

impl Host {
    pub(in crate::ui::original) fn tour_alerts(
        &self,
        web: &Original,
        proposal: &Scheduled,
    ) -> Local<Vec<Value>> {
        self.with_agenda(web, |ctx| review(ctx, proposal))
    }
}
#[cfg(test)]
pub(in crate::ui::original) fn compare_proposal(
    proposal: &Scheduled,
    file: &LocalFileState,
    settings: &Value,
    preferences: Option<&crate::harvest::dispatch::Book>,
) -> Local<Vec<Value>> {
    let mut plan = Plan::collect(&Cache::default(), "local")?;
    let catalog = file.calendar_catalog(settings)?;
    let due = issues::deadlines(file, &catalog)?;
    let teams = file.calendar_teams(settings)?;
    if let Some(book) = preferences {
        plan.directory = book.clone().calendar_directory();
    }
    plan.directory.names = proposal.labels();
    review(
        view::Context {
            plan: &plan,
            tours: None,
            settings,
            catalog: &catalog,
            teams: &teams,
            due: &due,
            personal: "",
            loaded: true,
            revision: 0,
            now: Instant::from(std::time::SystemTime::now()),
            zone: "Romance Standard Time",
            simulated: false,
        },
        proposal,
    )
}
