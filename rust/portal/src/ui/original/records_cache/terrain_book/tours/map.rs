//! Map views own an ordered ticket scope and an editable selection. A draft
//! replacement is the only map action that can write to the visit register.
use super::*;
use std::collections::VecDeque;
use std::time::{Duration, Instant};
mod draft;
mod projection;
mod routes;
mod selection;
#[cfg(test)]
mod tests;

const GONE: &str = "La carte a expiré. Actualisez son périmètre.";
const UPDATED: &str =
    "Le relevé ou ses règles ont changé. Actualisez la carte avant de poursuivre.";
struct View {
    revision: u64,
    token: String,
    fingerprint: String,
    created: Instant,
    tickets: Vec<Value>,
    locations: Vec<Value>,
    selected: BTreeSet<usize>,
    preview: Option<draft::Preview>,
}
#[derive(Default)]
pub(super) struct Maps {
    views: VecDeque<View>,
}
struct Choice<'a> {
    command: &'a str,
    arguments: &'a Value,
    token: &'a str,
    settings: &'a Value,
    personal: &'a str,
    epoch: i64,
    focus: Option<&'a BTreeSet<usize>>,
}
fn signature(
    ctx: &Context<'_>,
    access: Access<'_>,
    input: &Choice<'_>,
    corrections: &Value,
) -> Local<String> {
    let id = ctx.file.map(|f| f.observation_id);
    let bytes = serde_json::to_vec(&(
        id,
        ctx.revision,
        ctx.effective,
        &input.settings["dashboard"],
        input.personal,
        access.source,
        input.epoch,
        corrections,
    ))
    .map_err(|_| PROFILE)?;
    Ok(crate::hash(bytes))
}
impl Maps {
    fn keep(&mut self, model: &Value, tickets: Vec<Value>, fp: String, rev: u64) -> Local<()> {
        let now = Instant::now();
        self.views.retain(|v| {
            v.revision == rev
                && now.saturating_duration_since(v.created) < Duration::from_secs(1800)
        });
        let locations = rows(model, "locations")?.to_owned();
        if self.views.len() >= 8 {
            self.views.pop_front();
        }
        self.views.push_back(View {
            revision: rev,
            created: now,
            token: s(model, "token").into(),
            fingerprint: fp,
            tickets,
            locations,
            selected: BTreeSet::new(),
            preview: None,
        });
        Ok(())
    }
    fn require(&mut self, a: &Value, fp: &str, rev: u64) -> Local<&mut View> {
        let token = text(a, "token", 40)?;
        let view = self
            .views
            .iter_mut()
            .find(|v| v.token == token)
            .ok_or(GONE)?;
        if view.revision != rev || view.fingerprint != fp {
            return Err(UPDATED);
        }
        Ok(view)
    }
}
impl Book {
    pub(in crate::ui::original) fn map_versions(&self, exercise: bool) -> (u64, u64) {
        if exercise {
            self.exercise
                .as_ref()
                .map_or((0, 0), |(_, book)| book.map_versions(false))
        } else {
            (self.version, self.tours.session.version)
        }
    }
    fn map_request(
        &mut self,
        ctx: &Context<'_>,
        access: Access<'_>,
        input: Choice<'_>,
        guard: impl Fn() -> Local<()>,
        copy: impl FnOnce(String) -> Local<()>,
    ) -> Local<Value> {
        Host::map_access(ctx.role)?;
        guard()?;
        let a = input.arguments;
        let command = input.command;
        if command == "preview" {
            let mut value = self.preview_routes(ctx, access, a, &guard)?;
            guard()?;
            value["token"] = json!(input.token);
            return Ok(value);
        }
        let decisions = if let Some(root) = access.root {
            overrides::Snapshot::open(root)?.load()?
        } else {
            self.test_decisions.clone().unwrap_or_else(overrides::empty)
        };
        let fp = signature(ctx, access, &input, &decisions)?;
        let tours = &mut self.tours;
        let session = &mut tours.session;
        if command == "get" {
            if a.get("revision").is_some() {
                revision(ctx, a)?
            }
            let src = Source::read(ctx, access.source, &decisions)?;
            let info = context(ctx, access, &input, &src)?;
            let (mut model, tickets) = projection::project(&info, a, input.token)?;
            let plans = journal::transact(access.root, &mut tours.exercise, &guard, |db| {
                visits(
                    ctx,
                    &db.saved,
                    access.source,
                    &tickets,
                    &mut model,
                    access.search.is_some(),
                )?;
                Ok(((), false))
            });
            guard()?;
            if let Err(failure) = plans {
                if failure == PROFILE {
                    return Err(failure);
                }
                model["visits"] = json!([]);
                model["visitsWarning"] = json!(
                    "Le registre des visites prévues n’a pas pu être lu. Les tickets et leurs localisations restent disponibles ; vérifiez le registre des tournées."
                );
            }
            tours.maps.keep(&model, tickets, fp, ctx.revision)?;
            return Ok(model);
        }
        let view = tours.maps.require(a, &fp, ctx.revision)?;
        match command {
            "rows" => view.page(a),
            "search" => view.search(a, ctx.effective),
            "select" => view.select(a),
            "copyIds" => view.copy_ids(a, |value| {
                guard()?;
                copy(value)
            }),
            "tour.preview" => {
                let src = Source::read(ctx, access.source, &decisions)?;
                journal::transact(access.root, &mut tours.exercise, guard, |db| {
                    db.restore(session)?;
                    if db.version() != session.kept {
                        return Err(UPDATED);
                    }
                    Ok((view.preview(ctx, access, a, &src, session)?, false))
                })
            }
            "tour.apply" => view.apply(a, session, access, &mut tours.exercise, guard),
            _ => Err(UNAVAILABLE),
        }
    }
}

fn context(
    ctx: &Context<'_>,
    access: Access<'_>,
    input: &Choice<'_>,
    src: &Source,
) -> Local<Value> {
    let file = ctx.file.ok_or(source::MISSING)?;
    let names = file.mapping.indices(&file.table.headers);
    let mut tickets = src.rows.clone();
    for (i, t) in tickets.iter_mut().enumerate() {
        t["type"] = json!(
            names
                .get("type")
                .and_then(|col| file.table.rows().get(i)?.get(*col))
                .map_or("", String::as_str)
        );
    }
    let visit = match input.arguments.get("visitDate") {
        Some(v) => v.as_str().ok_or("Date de tournée invalide.")?.to_owned(),
        None => demo::now()?.date().to_string(),
    };
    document::day(&visit)?;
    let settings = file.settings(input.settings);
    let dashboard = &settings["dashboard"];
    let teams = file
        .calendar_teams(settings)?
        .into_iter()
        .filter(|v| s(v, "key").starts_with("team:"))
        .collect::<Vec<_>>();
    let threshold = dashboard["business"]["siteInterventionThreshold"]
        .as_u64()
        .unwrap_or(4);
    Ok(
        json!({"revision":ctx.revision,"rows":tickets,"cities":ctx.effective,
        "personalTechnician":input.personal,"hasType":names.contains_key("type"),"hasStatus":src.has_status,"hasAssignee":src.assignee,
        "message":src.message,"rosterMessage":"La colonne des techniciens est absente ou ambiguë.","searchRows":access.search,"focusRows":input.focus,
        "sourceDate":src.stamp,"grain":file.weather_source().grain(),"siteInterventionThreshold":threshold,
        "correctionReadOnlyReason":corrections::read_only_reason(ctx),"teams":teams,"visitDate":visit}),
    )
}
fn visits(
    ctx: &Context<'_>,
    saved: &[Value],
    source: &str,
    tickets: &[Value],
    model: &mut Value,
    search: bool,
) -> Local<()> {
    let filters = &model["filters"];
    let visible = tickets
        .iter()
        .map(|t| s(t, "id"))
        .filter(|v| !v.is_empty())
        .collect::<BTreeSet<_>>();
    let workers = rows(filters, "technicianKeys")?;
    let personal = if filters["mine"] == true {
        Some(s(&model["choices"], "personalKey"))
    } else {
        None
    };
    let date = s(filters, "visitDate");
    let filter = search
        || !rows(filters, "focusKeys")?.is_empty()
        || filters["type"] != "all"
        || rows(filters, "statusCodes")?.len() != 4;
    let known = rows(&model["choices"], "technicians")?;
    let mut items = Vec::new();
    for tour in saved
        .iter()
        .filter(|v| v["sourceKey"] == source && v["state"] != "done")
    {
        for stop in rows(tour, "stops")? {
            let override_or_tour = |k: &str| {
                if s(stop, k).is_empty() {
                    s(tour, k)
                } else {
                    s(stop, k)
                }
            };
            if override_or_tour("date") != date {
                continue;
            }
            let worker = override_or_tour("technicianKey");
            let wanted = if worker.is_empty() {
                "@unassigned"
            } else {
                worker
            };
            if personal.is_some_and(|k| k != wanted)
                || !workers.is_empty() && !workers.iter().any(|k| k == wanted)
            {
                continue;
            }
            let links = rows(stop, "ticketIds")?;
            let in_scope = links
                .iter()
                .filter(|id| id.as_str().is_some_and(|id| visible.contains(id)))
                .count();
            if filter && in_scope == 0 {
                continue;
            }
            let technician = known.iter().find(|t| t["key"] == worker).map_or(
                if worker.is_empty() {
                    "À attribuer"
                } else {
                    worker
                },
                |t| s(t, "name"),
            );
            let key = schedule::place_key_of_stop(stop);
            let place=map_place(ctx.effective,&key)?.unwrap_or_else(||json!({"id":key,"label":"Lieu absent du référentiel courant","address":"","precision":"Position non vérifiable","latitude":null,"longitude":null,"sequence":0}));
            items.push(json!({"id":format!("{}:{}",s(tour,"id"),s(stop,"id")),"tourId":tour["id"],"tourName":tour["name"],
                "date":date,"state":tour["state"],"technicianKey":worker,"technician":technician,
                "count":links.len(),"inScope":in_scope,"place":place,"label":format!("PRÉVU · {date}")}));
        }
    }
    model["visits"] = Value::Array(items);
    Ok(())
}
fn map_place(cities: &Value, key: &str) -> Local<Option<Value>> {
    let (kind, id) = key.split_once(':').ok_or(UNAVAILABLE)?;
    let city = kind == "city";
    let Some(place) = rows(cities, if city { "cities" } else { "sites" })?
        .iter()
        .find(|v| v["id"] == id)
    else {
        return Ok(None);
    };
    let town = if city {
        place
    } else {
        rows(cities, "cities")?
            .iter()
            .find(|v| v["id"] == place["cityId"])
            .unwrap_or(&Value::Null)
    };
    let address = if !city && !s(place, "address").is_empty() {
        s(place, "address").to_owned()
    } else {
        format!("{} {}", s(town, "postalCode"), s(town, "name"))
            .trim()
            .to_owned()
    };
    let valid = place["latitude"]
        .as_f64()
        .is_some_and(|n| (-90.0..=90.0).contains(&n))
        && place["longitude"]
            .as_f64()
            .is_some_and(|n| (-180.0..=180.0).contains(&n));
    let precision = if !valid {
        "Coordonnées manquantes · à compléter dans le référentiel"
    } else if city {
        "Repère de commune · pas une adresse de site"
    } else {
        "Coordonnées du site"
    };
    Ok(Some(
        json!({"id":key,"label":place["name"],"address":address,"precision":precision,
        "latitude":valid.then_some(&place["latitude"]),"longitude":valid.then_some(&place["longitude"]),"sequence":0}),
    ))
}

fn focus(
    file: Option<&LocalFileState>,
    a: &Value,
    settings: &Value,
    revision: u64,
) -> Local<Option<BTreeSet<usize>>> {
    let Some(keys) = a.get("focusKeys") else {
        return Ok(None);
    };
    let local = file.ok_or(source::MISSING)?;
    let args = json!({"focusKeys":keys,"revision":revision});
    let Some(result) = local.scoped(&args, settings, revision)? else {
        return Ok(None);
    };
    rows(&result, "indices")?
        .iter()
        .map(|v| v.as_u64().map(|v| v as usize).ok_or(UNAVAILABLE))
        .collect::<Local<BTreeSet<_>>>()
        .map(Some)
}
impl Host {
    pub(in crate::ui::original) fn native_map(
        &mut self,
        win: &Window,
        web: &Original,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        Self::map_access(role)?;
        if self.demo.is_some()
            || self.change
            || self.archives.busy()
            || self.journal.active()
            || self.power.sleeping()
            || self.relais_live.busy()
        {
            return Err(PROFILE);
        }
        self.check_live_grid(web)?;
        let guard = || {
            if !policy::blocked()
                && policy::profile() == profile
                && policy::generation() == epoch
                && web.local_source().is_some()
            {
                Ok(())
            } else {
                Err(PROFILE)
            }
        };
        guard()?;
        let command = if op == "maps.preview" {
            "preview"
        } else {
            op.strip_prefix("maps.workspace.").ok_or(UNAVAILABLE)?
        };
        let test = self.records_cache.testing();
        web.sync_tiles(self.revision, role, test);
        let token = if matches!(command, "get" | "preview") {
            team::guid()?
        } else {
            String::new()
        };
        let search = if command == "get" {
            self.calendar_search_rows(a)?
        } else {
            None
        };
        let file = self.records_cache.file.as_ref();
        let settings = &self.settings.value;
        let current = overrides::source(&self.current());
        let root = (!test).then(|| work::local(self.check)).transpose()?;
        let selection = if command == "get" {
            focus(file, a, settings, self.revision)?
        } else {
            None
        };
        let observed = file.map_or(settings, |f| f.settings(settings));
        let personal = file.map_or_else(
            || s(&settings["dashboard"], "personalTechnician"),
            |f| f.calendar_person(settings),
        );
        let input = Choice {
            command,
            arguments: a,
            token: &token,
            settings: observed,
            personal,
            epoch,
            focus: selection.as_ref(),
        };
        let access = Access {
            source: &current,
            root: root.as_deref(),
            prefs: None,
            search: search.as_ref(),
        };
        let ctx = Context {
            role,
            revision: self.revision,
            saved: &settings["cities"],
            effective: super::super::host::observed_cities(file, settings),
            file,
            historical: file.is_some_and(|f| f.cached),
        };
        let check = self.check;
        let book = if test {
            let stamp = &file.ok_or(PROFILE)?.loaded_at;
            let exercise = &mut self.terrain_book.exercise;
            if exercise.as_ref().is_none_or(|(id, _)| id != stamp) {
                *exercise = Some((stamp.clone(), Box::default()))
            }
            exercise.as_mut().ok_or(PROFILE)?.1.as_mut()
        } else {
            self.terrain_book.exercise = None;
            &mut self.terrain_book
        };
        let value = book.map_request(&ctx, access, input, guard, |body| {
            win.copy_value(
                check,
                || {
                    guard()?;
                    Ok(body.clone())
                },
                "les numéros de tickets",
            )
            .map(|_| ())
        })?;
        if !token.is_empty() {
            let (reference, tour) = book.map_versions(false);
            web.register_preview(
                token,
                (a["referenceDraft"] == true && command == "preview").then_some(reference),
                (a["kind"] == "tour" && command == "preview").then_some(tour),
            );
        }
        if command == "tour.apply" {
            event(web, "tours.changed", json!({"draft":true})).map_err(|_| FAILED)?
        }
        Ok(value)
    }
}
