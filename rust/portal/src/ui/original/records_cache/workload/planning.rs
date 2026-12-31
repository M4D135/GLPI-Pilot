//! Team proposal scenarios. A proposed technician is never sent to GLPI.
//! The caller commits the new scenario only after validating the whole batch.
use super::*;
use std::fmt::Write;
mod handover;
mod ranking;
#[cfg(test)]
mod session;

const BAD: &str = "Le scénario de répartition est invalide ou dépasse 5 000 propositions.";
const INVALID: &str = "Une proposition du scénario est invalide.";
const LARGE: &str = "Le scénario dépasse 2 Mo.";
const UNKNOWN: &str = "Ticket absent ou identité ambiguë dans ce scénario.";
const MISSING: &str = "Le ticket n’est plus disponible dans ce scénario.";
const DENIED: &str = "Cette proposition ne satisfait pas les disponibilités ou compétences déclarées. Confirmez explicitement la dérogation locale.";
const SKILLS: &str = "Compétences requises invalides.";
const CLEAR: &str = "Confirmez le retrait de toutes les propositions.";
const TITLE: &str = "Champ texte invalide : name";

fn flag(a: &Value, k: &str) -> Local<bool> {
    a.get(k)
        .map_or(Some(false), Value::as_bool)
        .ok_or("Choix invalide.")
}
fn bounded(
    a: &Value,
    k: &str,
    default: usize,
    low: usize,
    high: usize,
    error: &'static str,
) -> Local<usize> {
    a.get(k)
        .map_or(Some(default), |v| {
            v.as_u64().and_then(|n| usize::try_from(n).ok())
        })
        .filter(|n| (low..=high).contains(n))
        .ok_or(error)
}
fn skills(a: &Value) -> Local<Vec<String>> {
    let Some(list) = a.get("requiredSkills") else {
        return Ok(Vec::new());
    };
    let mut keys = BTreeSet::new();
    let mut result = Vec::new();
    for x in list.as_array().filter(|v| v.len() <= 50).ok_or(SKILLS)? {
        let v = x
            .as_str()
            .filter(|s| s.encode_utf16().count() <= 160 && !s.chars().any(char::is_control))
            .ok_or(SKILLS)?;
        if !v.is_empty() && keys.insert(v.to_uppercase()) {
            result.push(v.to_string());
        }
    }
    Ok(result)
}
fn technician(a: &Value) -> Local<String> {
    let value = key(field(a, "technicianKey", 400, KEY)?);
    if value.is_empty() || value.chars().any(char::is_control) {
        return Err(IDENTITY);
    }
    Ok(value)
}
fn tickets(ctx: &Context<'_>, activity: &Activity) -> Vec<Value> {
    let Some(data) = ctx.data else {
        return Vec::new();
    };
    let mut owners = BTreeMap::<usize, Vec<&str>>::new();
    let mut workers = activity.people.values().collect::<Vec<_>>();
    workers.sort_by(|a, b| demo::vues::by_text(&a.name, &b.name));
    for worker in workers {
        for &i in &worker.rows[0] {
            owners.entry(i).or_default().push(&worker.identity)
        }
    }
    coverage::dispatch(ctx).into_iter().map(|t|{
        let status=crate::signals::status(data.cell(t.row,2));
        let raw=data.cell(t.row,1);
        let clean=raw.chars().map(|c|if c.is_control(){' '}else{c}).collect::<String>();
        let title=String::from_utf16_lossy(&clean.encode_utf16().take(2000).collect::<Vec<_>>());
        json!({"key":t.key,"id":t.id,"title":title.trim(),"territory":t.territory,"category":t.category,
            "currentTechnicians":owners.remove(&t.row).unwrap_or_default(),"sourceIndex":t.row,"activeKnown":matches!(status,1..=4)})
    }).collect()
}
fn fresh(date: NaiveDate) -> Value {
    json!({"version":1,"name":"Répartition préparée","date":format!("{date}T00:00:00"),"assignments":[]})
}
fn date(state: &Value) -> Local<NaiveDate> {
    let dt = state["date"]
        .as_str()
        .and_then(|s| s.strip_suffix("T00:00:00"))
        .ok_or(BAD)?;
    dt.parse().map_err(|_| BAD)
}
fn validate(state: &Value) -> Local<()> {
    let text = |v: &Value, n: usize| {
        v.as_str().is_some_and(|s| {
            !s.trim().is_empty()
                && s.encode_utf16().count() <= n
                && !s.chars().any(char::is_control)
        })
    };
    date(state)?;
    if state["version"] != 1 || !text(&state["name"], 200) {
        return Err(BAD);
    }
    let mut seen = BTreeSet::new();
    for p in state["assignments"]
        .as_array()
        .filter(|r| r.len() <= 5000)
        .ok_or(BAD)?
    {
        let k = p["ticketKey"].as_str().ok_or(INVALID)?;
        if k.len() != 64
            || !k.bytes().all(|c| c.is_ascii_hexdigit())
            || !seen.insert(k)
            || !text(&p["ticketId"], 160)
            || !text(&p["technicianKey"], 400)
            || p["estimatedMinutes"]
                .as_u64()
                .is_none_or(|n| !(1..=10080).contains(&n))
            || p["note"]
                .as_str()
                .is_none_or(|s| s.encode_utf16().count() > 1200)
        {
            return Err(INVALID);
        }
    }
    if serde_json::to_vec_pretty(state).map_err(|_| BAD)?.len() > 2 * 1024 * 1024 {
        return Err(LARGE);
    }
    Ok(())
}
fn remove(state: &mut Value, id: &Value) -> Local<()> {
    state["assignments"]
        .as_array_mut()
        .ok_or(BAD)?
        .retain(|s| s["ticketKey"] != *id);
    Ok(())
}
fn add(state: &mut Value, t: &Value, technician: &str, minutes: usize, note: &str) -> Local<()> {
    remove(state, &t["key"])?;
    state["assignments"].as_array_mut().ok_or(BAD)?.push(json!({
        "ticketKey":t["key"],"ticketId":t["id"],"technicianKey":technician,
        "estimatedMinutes":minutes,"note":note
    }));
    Ok(())
}

fn overview(
    ctx: &Context<'_>,
    activity: &Activity,
    book: &Book,
    scenario: &Value,
    all: &[Value],
    a: &Value,
) -> Local<Value> {
    let d = ctx.data.ok_or(NONE)?;
    let (page, size) = page(a)?;
    let proposal_page = bounded(
        a,
        "proposalPage",
        0,
        0,
        100000,
        "Valeur numérique hors limites : proposalPage",
    )?;
    let search = plain(field(a, "search", 300, "Champ texte invalide : search")?);
    let filtered = all
        .iter()
        .filter(|t| {
            search.is_empty()
                || plain(
                    &["id", "title", "category", "territory"]
                        .map(|k| t[k].as_str().unwrap_or(""))
                        .join(" "),
                )
                .contains(&search)
        })
        .collect::<Vec<_>>();
    let page_rows = filtered
        .iter()
        .skip(page * size)
        .take(size)
        .collect::<Vec<_>>();
    let mut techs = activity.people.values().collect::<Vec<_>>();
    techs.sort_by(|a, b| demo::vues::by_text(&a.name, &b.name));
    let techs = techs
        .iter()
        .take(2000)
        .map(|p| json!({"key":p.identity,"name":p.name}))
        .collect::<Vec<_>>();
    let members = book
        .preferred_people()
        .map(|k| book.workload_preference(&k))
        .collect::<Local<Vec<_>>>()?;
    let skills = coverage::distinct(
        members.iter().flat_map(|p| coverage::values(p, "skills")),
        200,
    );
    let raw = coverage::dispatch(ctx);
    let mut roster = coverage::Roster::read(activity, book, &raw, false)?;
    roster.territories = coverage::distinct(
        raw.iter()
            .map(|t| t.territory)
            .chain(members.iter().flat_map(|p| {
                coverage::values(p, "primaryTerritories")
                    .chain(coverage::values(p, "backupTerritories"))
            }))
            .take(2000),
        2000,
    );
    let mut summary = roster.summary(date(scenario)?)?;
    summary.truncate(200);
    let assignments = scenario["assignments"].as_array().ok_or(BAD)?;
    let titles = labels(all);
    let proposals = assignments
        .iter()
        .skip(proposal_page * size)
        .take(size)
        .map(|x| {
            let mut item = x.clone();
            let name = titles.get(x["ticketKey"].as_str().unwrap_or(""));
            item["title"] = json!(
                name.copied()
                    .unwrap_or("Absent du relevé ; exclu de la simulation")
            );
            item["present"] = json!(name.is_some());
            item
        })
        .collect::<Vec<_>>();
    Ok(
        json!({"revision":ctx.revision,"name":scenario["name"],"date":scenario["date"],
        "total":filtered.len(),"page":page,"pageSize":size,"tickets":page_rows,"technicians":techs,"skills":skills,
        "proposalTotal":assignments.len(),"proposalPage":proposal_page,"proposals":proposals,
        "loads":ranking::loads(activity,book,scenario,all)?,"coverage":summary,
        "historical":ctx.historical,"complete":d.complete}),
    )
}
fn labels(all: &[Value]) -> BTreeMap<&str, &str> {
    all.iter()
        .filter_map(|t| Some((t["key"].as_str()?, t["title"].as_str()?)))
        .collect()
}
pub(in crate::ui::original) fn writes(op: &str, a: &Value) -> bool {
    matches!(
        op,
        "workplace.planning.save" | "workplace.planning.remove" | "workplace.planning.assign"
    ) || op == "workplace.planning.handover" && a["save"] == true
}
pub(super) fn request(ctx: &Context<'_>, book: &mut Book, op: &str, a: &Value) -> Local<Value> {
    let mut state = book
        .original_plan
        .clone()
        .unwrap_or_else(|| fresh(ctx.today));
    validate(&state)?;
    let result = match op {
        "workplace.planning.save" => {
            if a.get("name").is_some() {
                state["name"] = json!(field(a, "name", 200, TITLE)?);
            }
            state["date"] = json!(format!("{}T00:00:00", export::day(a, date(&state)?)?));
            if flag(a, "clear")? {
                if !flag(a, "confirmed")? {
                    return Err(CLEAR);
                }
                state["assignments"] = json!([]);
            }
            json!({"saved":true,"date":state["date"],"name":state["name"],"count":state["assignments"].as_array().ok_or(BAD)?.len()})
        }
        "workplace.planning.remove" => {
            remove(
                &mut state,
                &json!(field(
                    a,
                    "ticketKey",
                    64,
                    "Champ texte invalide : ticketKey"
                )?),
            )?;
            json!({"saved":true})
        }
        _ => {
            if a["revision"] != ctx.revision {
                return Err(REV);
            }
            let data = ctx.data.ok_or(NONE)?;
            let activity = Activity::read(data);
            let all = tickets(ctx, &activity);
            match op {
                "workplace.planning.get" => overview(ctx, &activity, book, &state, &all, a)?,
                "workplace.planning.handover" => {
                    handover::prepare(&activity, book, &mut state, &all, a)?
                }
                "workplace.planning.assign" | "workplace.planning.recommend" => {
                    let assign = op.ends_with(".assign");
                    let id = field(a, "ticketKey", 64, "Champ texte invalide : ticketKey")?;
                    let target = if assign { Some(technician(a)?) } else { None };
                    let t = all.iter().find(|t| t["key"] == id).ok_or(if assign {
                        MISSING
                    } else {
                        UNKNOWN
                    })?;
                    if target
                        .as_ref()
                        .is_some_and(|s| !activity.people.contains_key(s))
                    {
                        return Err("Le technicien n’est plus présent dans le relevé.");
                    }
                    let report = ranking::recommend(&activity, book, &state, &all, t, &skills(a)?)?;
                    if let Some(target) = target {
                        let selected = report["recommendations"]
                            .as_array()
                            .and_then(|v| v.iter().find(|c| c["technicianKey"] == target))
                            .ok_or(INVALID)?;
                        if selected["availableForScenario"] != true
                            && !flag(a, "overrideConfirmed")?
                        {
                            return Err(DENIED);
                        }
                        let minutes = bounded(
                            a,
                            "minutes",
                            30,
                            1,
                            10080,
                            "Valeur numérique hors limites : minutes",
                        )?;
                        add(
                            &mut state,
                            t,
                            &target,
                            minutes,
                            field(a, "note", 1200, "Champ texte invalide : note")?,
                        )?;
                        json!({"saved":true,"localOnly":true})
                    } else {
                        report
                    }
                }
                _ => return Err(BAD),
            }
        }
    };
    if writes(op, a) {
        validate(&state)?;
        book.original_plan = Some(state);
    }
    Ok(result)
}

pub(in crate::ui::original::records_cache) fn csv(
    ctx: &Context<'_>,
    book: &Book,
    a: &Value,
) -> Local<export::File> {
    if a["revision"] != ctx.revision {
        return Err(REV);
    }
    let state = book
        .original_plan
        .clone()
        .unwrap_or_else(|| fresh(ctx.today));
    validate(&state)?;
    let day = date(&state)?;
    let activity = ctx.data.map(Activity::read).unwrap_or_default();
    let all = tickets(ctx, &activity);
    let titles = labels(&all);
    let mut data = String::from("\u{feff}");
    crate::history::csv_row(
        &mut data,
        &[
            "Ticket",
            "Titre / couverture",
            "Technicien proposé",
            "Minutes prévues",
            "Date du scénario",
            "Nature",
            "Note",
        ],
    )?;
    let rows = state["assignments"].as_array().ok_or(INVALID)?;
    for item in rows {
        let text = |field: &str| item[field].as_str().ok_or(INVALID);
        let title = titles
            .get(text("ticketKey")?)
            .copied()
            .unwrap_or("Absent du relevé");
        crate::history::csv_row(
            &mut data,
            &[
                text("ticketId")?,
                title,
                text("technicianKey")?,
                &item["estimatedMinutes"].to_string(),
                &day.to_string(),
                "Proposition locale, non appliquée dans GLPI",
                text("note")?,
            ],
        )?;
    }
    Ok(export::File {
        name: format!("GLPI-Repartition-{}.csv", day.format("%Y%m%d")),
        rows: rows.len(),
        bytes: data.into_bytes(),
    })
}
