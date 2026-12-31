//! Only tours of the verified installation may reserve a ticket or surface a
//! link. A caller never gets access to the register or its recovered draft.
use super::*;
use crate::harvest::tours::resolve_wall;
use chrono::{DateTime, NaiveDateTime, NaiveTime, SecondsFormat, TimeDelta, TimeZone, Utc};
use chrono_tz::OffsetComponents;
type Instant = DateTime<Utc>;
const INVALID: &str = "Les horaires de la tournée ne peuvent pas être vérifiés.";
pub(in crate::ui::original) struct Scheduled {
    role: Role,
    saved: Vec<Value>,
    cities: Value,
    source: Option<Source>,
}
fn stamp(t: Instant) -> String {
    t.to_rfc3339_opts(SecondsFormat::Secs, false)
}
fn wall(v: &Value, k: &str) -> Local<NaiveDateTime> {
    s(v, k).parse().map_err(|_| INVALID)
}
fn at(stop: &Value, t: &Value) -> String {
    if s(stop, "date").is_empty() {
        s(t, "date")
    } else {
        s(stop, "date")
    }
    .to_owned()
}
impl Scheduled {
    pub(in crate::ui::original) fn saved_tours(&self) -> &[Value] {
        &self.saved
    }
    pub(in crate::ui::original) fn read(
        root: &Path,
        role: Role,
        file: &LocalFileState,
        settings: &Value,
        home: &str,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Self> {
        if role == Role::User {
            return Err(personal::DENIED);
        }
        let key = overrides::canonical(home).ok_or(INVALID)?;
        if key.is_empty()
            || file.calendar_scope().is_none()
            || file
                .browser
                .as_deref()
                .and_then(overrides::canonical)
                .as_ref()
                != Some(&key)
        {
            return Err(INVALID);
        }
        let saved =
            journal::transact(Some(root), &mut journal::Register::default(), guard, |db| {
                Ok((
                    db.saved
                        .iter()
                        .filter(|t| t["sourceKey"] == key)
                        .cloned()
                        .collect::<Vec<_>>(),
                    false,
                ))
            })?;
        if saved.is_empty() {
            return Ok(Self {
                role,
                saved,
                cities: Value::Null,
                source: None,
            });
        }
        let ctx = Context {
            role,
            revision: 0,
            file: Some(file),
            historical: file.cached,
            saved: &settings["cities"],
            effective: host::observed_cities(Some(file), settings),
        };
        let decisions = overrides::Snapshot::open(root)?.load()?;
        let source = Source::read(&ctx, &key, &decisions)?;
        Ok(Self {
            role,
            saved,
            cities: ctx.effective.clone(),
            source: Some(source),
        })
    }
    pub(in crate::ui::original) fn refresh(
        &mut self,
        store: &crate::workspace::Store,
    ) -> Local<()> {
        if !self.saved.is_empty() {
            let prefs = store.dispatch(self.role, &technicians::key())?;
            for tour in &mut self.saved {
                capacity::refresh(tour, Some(&prefs))?;
            }
        }
        Ok(())
    }
    pub(in crate::ui::original) fn reserved(&self, ahead: &str) -> BTreeSet<&str> {
        let mut ids = BTreeSet::new();
        for t in self.saved.iter().filter(|t| t["state"] != "done") {
            for stop in t["stops"].as_array().into_iter().flatten() {
                if at(stop, t).as_str() >= ahead {
                    ids.extend(
                        stop["ticketIds"]
                            .as_array()
                            .into_iter()
                            .flatten()
                            .filter_map(Value::as_str),
                    );
                }
            }
        }
        ids
    }
    pub(in crate::ui::original) fn append(
        &self,
        from: Instant,
        to: Instant,
        catalog: &[Value],
        items: &mut Vec<Value>,
        issues: &mut Vec<Value>,
    ) -> Local<()> {
        if self.saved.is_empty() {
            return Ok(());
        }
        let ctx = Context {
            role: self.role,
            revision: 0,
            saved: &self.cities,
            effective: &self.cities,
            file: None,
            historical: false,
        };
        let first = (from.date_naive() - TimeDelta::days(2)).to_string();
        let last = (to.date_naive() + TimeDelta::days(2)).to_string();
        let mut bytes = 0;
        for t in &self.saved {
            let stops = rows(t, "stops")?;
            if !stops.iter().any(|stop| {
                let date = at(stop, t);
                date >= first && date < last
            }) {
                continue;
            }
            let key = s(t, "sourceKey");
            let tz_id = s(t, "timeZoneId");
            let tz = demo::diary::live::schedule::zone(tz_id)?;
            let mut known = BTreeMap::new();
            for entry in catalog
                .iter()
                .filter(|v| s(v, "installation").trim_end_matches('/') == key)
            {
                known.entry(s(entry, "id")).or_insert(entry);
            }
            let mut changes = BTreeSet::new();
            let page = |op: &str, offset: usize| {
                schedule::answer(
                    &ctx,
                    op,
                    &json!({"offset":offset,"limit":200}),
                    0,
                    t,
                    self.source.as_ref().ok_or(INVALID)?,
                )
            };
            for start in (0..rows(t, "tickets")?.len()).step_by(200) {
                let rec = page("terrain.tours.reconciliation", start)?;
                for row in rows(&rec, "items")? {
                    if row["state"] != "Inchangé" {
                        changes.insert(s(row, "ticketId").to_owned());
                    }
                }
            }
            for i in (0..stops.len()).step_by(200) {
                let response = page("terrain.tours.stops", i)?;
                for item in rows(&response, "items")? {
                    let stop = &item["stop"];
                    let visit = &item["visit"];
                    let id = s(stop, "id");
                    let occurrence = format!("tour:{}:stop:{id}", s(t, "id"));
                    let tech = if s(stop, "technicianKey").is_empty() {
                        s(t, "technicianKey")
                    } else {
                        s(stop, "technicianKey")
                    };
                    let begin = wall(visit, "start")?;
                    let finish = wall(visit, "finish")?;
                    let (start, end) = match resolve_wall(begin, tz, None, tz_id)
                        .and_then(|a| resolve_wall(finish, tz, None, tz_id).map(|b| (a, b)))
                    {
                        Ok(pair) => pair,
                        Err(reason) => {
                            let midnight = begin.date().and_time(NaiveTime::MIN);
                            let start = (midnight
                                - tz.offset_from_utc_datetime(&midnight).base_utc_offset())
                            .and_utc();
                            issues.push(json!({"kind":"tour-time-invalid","severity":"danger","participantKey":tech,
              "message":format!("La tournée « {} » comporte une visite dont l’horaire doit être corrigé : {reason}",s(t,"name")),
              "occurrenceKeys":[occurrence],"startUtc":stamp(start),"endUtc":stamp(start+TimeDelta::days(1))}));
                            continue;
                        }
                    };
                    if start >= to || end <= from {
                        continue;
                    }
                    if end <= start {
                        return Err(INVALID);
                    }
                    let ids = rows(stop, "ticketIds")?;
                    let tickets=ids.iter().map(|value|{
           let id=value.as_str().unwrap_or_default();
           if let Some(row)=known.get(id){
              json!({"key":row["key"],"id":id,"installation":row["installation"],"url":row["url"],"title":row["title"]})
           }else{
              json!({"key":crate::hash(format!("{key}\n{id}")),"id":id,"installation":key,"title":format!("Ticket {id}"),"url":""})
           }
         }).collect::<Vec<_>>();
                    let mut warnings = Vec::new();
                    if ["siteClosed", "technicianUnavailable", "dueExceeded", "late"]
                        .iter()
                        .any(|k| visit[*k] == true)
                    {
                        warnings.push(s(visit, "warning"));
                    }
                    if ids
                        .iter()
                        .any(|id| id.as_str().is_some_and(|id| changes.contains(id)))
                    {
                        warnings.push("Les tickets ou leurs lieux doivent être rapprochés du relevé courant avant le départ.");
                    }
                    let state = match s(t, "state") {
                        "ready" => "confirmed",
                        "done" => "done",
                        _ => "planned",
                    };
                    let people: Vec<_> = (!tech.is_empty()).then_some(tech).into_iter().collect();
                    let local = begin.format("%Y-%m-%dT%H:%M").to_string();
                    let event = json!({"key":occurrence,"interventionId":format!("tour:{}",s(t,"id")),"revision":0,"originalStartLocal":local,"startLocal":local,
           "endLocal":finish.format("%Y-%m-%dT%H:%M").to_string(),"startUtc":stamp(start),"endUtc":stamp(end),"timeZoneId":tz_id,
           "title":format!("{} · {}",s(t,"name"),s(visit,"place")),"kind":"intervention","state":state,"allDay":false,"participantKeys":people,"tickets":tickets,
           "siteId":stop["siteId"],"location":visit["place"],"address":visit["address"],"remote":false,
           "notes":stop["notes"],"contact":stop["contact"],"equipment":stop["equipment"],"requiredSkills":stop["requiredSkills"],
           "travelBeforeMinutes":visit["travelMinutesUsed"],"travelAfterMinutes":0,"reminderMinutes":null,
           "source":"tour","cityId":stop["cityId"],"tourId":t["id"],"stopId":id,"readOnly":true,"recurring":false,"exception":false,
           "warnings":warnings,"durationMinutes":(end-start).num_minutes()});
                    bytes += event.to_string().len();
                    if bytes > 16 * 1024 * 1024 || items.len() >= 25_000 {
                        return Err(INVALID);
                    }
                    items.push(event);
                }
            }
        }
        Ok(())
    }
}

impl Scheduled {
    pub(super) fn proposed(
        ctx: &Context<'_>,
        src: Source,
        saved: &[Value],
        draft: Value,
        prefs: Option<&crate::harvest::dispatch::Book>,
    ) -> Local<Self> {
        let mut tours = Vec::new();
        // Keep only other routes of the current installation. The draft
        // replaces its own saved state rather than competing with it.
        for other in saved
            .iter()
            .filter(|v| v["sourceKey"] == src.info["sourceKey"] && v["id"] != draft["id"])
        {
            let mut item = other.clone();
            capacity::refresh(&mut item, prefs)?;
            tours.push(item);
        }
        tours.push(draft);
        Ok(Self {
            role: ctx.role,
            saved: tours,
            cities: ctx.effective.clone(),
            source: Some(src),
        })
    }
    pub(in crate::ui::original) fn window(
        &self,
    ) -> Local<Option<(chrono::NaiveDate, chrono::NaiveDate, &str, &str)>> {
        let proposal = self.saved.last().ok_or(INVALID)?;
        let mut dates = BTreeSet::<chrono::NaiveDate>::new();
        for stop in rows(proposal, "stops")? {
            dates.insert(at(stop, proposal).parse().map_err(|_| INVALID)?);
        }
        let Some(&first) = dates.first() else {
            return Ok(None);
        };
        let end = dates.last().and_then(|d| d.succ_opt()).ok_or(INVALID)?;
        if (end - first).num_days() > 732 {
            return Err(
                "Le contrôle commun d’une tournée est limité à 732 jours ; répartissez-la en tournées plus courtes.",
            );
        }
        Ok(Some((
            first,
            end,
            s(proposal, "timeZoneId"),
            s(proposal, "id"),
        )))
    }
    #[cfg(test)]
    pub(in crate::ui::original) fn fixture_routes(root: &Path, routes: &[Value]) -> Local<()> {
        journal::transact(
            Some(root),
            &mut journal::Register::default(),
            || Ok(()),
            |register| {
                register.saved = routes.to_vec();
                Ok(((), true))
            },
        )
    }

    #[cfg(test)]
    pub(in crate::ui::original) fn labels(&self) -> BTreeMap<String, String> {
        self.source
            .iter()
            .flat_map(|src| src.info["technicians"].as_array().into_iter().flatten())
            .map(|r| (s(r, "key").to_owned(), s(r, "name").to_owned()))
            .collect()
    }
}
