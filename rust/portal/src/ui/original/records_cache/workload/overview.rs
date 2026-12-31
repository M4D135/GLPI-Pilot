//! Overview of the original source. Filters affect counts and lists, never
//! permissions. Selection handles live only in their source instance.
use super::*;
use crate::{policy, team};
use chrono::{DateTime, FixedOffset};
use glpi_pilot::copies::lists::mapping;

mod facts;
mod outages;
#[cfg(test)]
mod session;

const METRICS: [&str; 7] = [
    "active",
    "high",
    "overdue",
    "stale",
    "old",
    "pending",
    "unassigned",
];
const STALE: &str = "Le périmètre a changé. Actualisez les priorités avant d’ouvrir leurs tickets.";
const CHOICE: &str =
    "Un groupe sélectionné n’est plus dans le relevé. Actualisez le choix du périmètre.";

pub(in crate::ui::original) struct Selection {
    handle: String,
    revision: u64,
    epoch: i64,
    role: Role,
    rows: [Vec<usize>; 7],
}

impl Selection {
    fn fetch(&self, a: &Value, revision: u64, role: Role) -> Local<Value> {
        if self.handle != field(a, "token", 64, "Champ texte invalide : token")?
            || self.revision != revision
            || self.epoch != policy::generation()
            || self.role != role
        {
            return Err(STALE);
        }
        let key = field(a, "key", 30, "Champ texte invalide : key")?;
        let i = METRICS
            .iter()
            .position(|v| *v == key)
            .ok_or("Indicateur inconnu.")?;
        Ok(json!({"revision":revision,"rows":self.rows[i]}))
    }
}

// Only WorkScopeRows arguments reach the scope reader. Preview indices,
// baskets, sort order and other GUI state cannot narrow this calculation.
fn scope(file: &LocalFileState, settings: &Value, a: &Value, revision: u64) -> Local<Vec<bool>> {
    let mut args = json!({});
    if let Some(keys) = a.get("focusKeys") {
        args["focusKeys"] = keys.clone()
    } else {
        let focus = field(a, "focusKey", 1200, "Champ texte invalide : focusKey")?;
        if !focus.is_empty() {
            if focus.trim().is_empty() {
                return Err(CHOICE);
            }
            args["focusKeys"] = json!([focus]);
        }
    }
    if let Some(v) = a.get("technicianKeys") {
        args["technicianKeys"] = v.clone()
    }
    if let Some(v) = a.get("mine") {
        if !v.is_boolean() {
            return Err("Choix invalide.");
        }
        args["mine"] = v.clone();
    }
    let count = file.table.rows().len();
    let Some(filtered) = file.scoped(&args, settings, revision)? else {
        return Ok(vec![true; count]);
    };
    let mut allowed = vec![false; count];
    for index in filtered["indices"].as_array().ok_or(STALE)? {
        let i = index
            .as_u64()
            .and_then(|n| usize::try_from(n).ok())
            .ok_or(STALE)?;
        *allowed.get_mut(i).ok_or(STALE)? = true;
    }
    Ok(allowed)
}

fn people(activity: &Activity, d: &Source<'_>, allowed: &[bool]) -> Vec<Value> {
    let mut members = Vec::new();
    for person in activity.people.values() {
        let count = |m: usize| person.rows[m].iter().filter(|&&i| allowed[i]).count();
        let assigned = count(0);
        if assigned == 0 {
            continue;
        }
        let metric = |m| person.count(d, m).map(|_| count(m));
        let active = metric(1);
        let row = json!({"key":person.identity,"name":person.name,"assigned":assigned,"active":active,
            "overdue":metric(4),"high":metric(3)});
        members.push((active, &person.name, row));
    }
    members.sort_by(|x, y| y.0.cmp(&x.0).then_with(|| demo::vues::by_text(x.1, y.1)));
    members.into_iter().map(|(_, _, v)| v).collect()
}

fn priority(file: &LocalFileState, d: &Source<'_>, rows: &[Vec<usize>; 7]) -> Vec<Value> {
    let mut top = Vec::new();
    for &i in &rows[0] {
        let flags = [2, 1, 6, 3, 4].map(|m| rows[m].binary_search(&i).is_ok());
        top.push((std::cmp::Reverse(flags), i));
    }
    if top.len() > 12 {
        top.select_nth_unstable(12);
        top.truncate(12);
    }
    top.sort_unstable();
    top.into_iter()
        .map(|(std::cmp::Reverse(flags), i)| {
            let reasons = flags
                .into_iter()
                .zip([
                    "Échéance dépassée",
                    "Priorité haute",
                    "Sans technicien",
                    "Sans mise à jour récente",
                    "Ancienneté à revoir",
                ])
                .filter_map(|(hit, label)| hit.then_some(label))
                .collect::<Vec<_>>();
            let cell = |k: usize, role: &str| {
                let raw = d.mapped[k].map_or("", |col| file.table.rows()[i][col].trim());
                file.mapping.normalize(role, raw)
            };
            json!({"rowIndex":i,"id":cell(0,"id"),"title":cell(1,"title"),"status":cell(2,"status"),
            "technician":cell(7,"assignee"),"reasons":reasons})
        })
        .collect()
}

fn overview(
    file: &mut LocalFileState,
    session: &Value,
    settings: &Value,
    revision: u64,
    role: Role,
    a: &Value,
) -> Local<Value> {
    let allowed = scope(file, settings, a, revision)?;
    let extracted = DateTime::parse_from_rfc3339(&file.loaded_at).map_err(|_| ERR_BAD_FILE)?;
    let offset = *extracted.offset();
    let at = if file.cached || session["historical"] == true {
        extracted.naive_local()
    } else {
        demo::now()?
    };
    let d = Source::local(&file.table, session, "", at, &file.mapping);
    let activity = Activity::read(&d);
    let facts = facts::read(file, &d, &activity, session, offset, &allowed);
    let selection = Selection {
        handle: team::guid()?,
        role,
        revision,
        epoch: policy::generation(),
        rows: facts.rows,
    };
    let result = json!({"hasSource":true,"revision":revision,"token":selection.handle,
        "metrics":facts.metrics,"priority":priority(file,&d,&selection.rows),"people":people(&activity,&d,&allowed),
        "total":allowed.iter().filter(|v|**v).count(),"sourceTotal":allowed.len(),"grain":facts.grain,
        "extractedAt":file.loaded_at,"personalTechnician":file.calendar_person(settings),
        "assignmentAvailable":d.mapped[7].is_some(),"rosterNote":activity.message,"warnings":facts.warnings});
    file.overview = Some(selection);
    Ok(result)
}

pub(in crate::ui::original) fn request(
    file: Option<&mut LocalFileState>,
    session: &Value,
    settings: &Value,
    revision: u64,
    role: Role,
    op: &str,
    a: &Value,
) -> Local<Value> {
    demo::tableaux::check_access(role, op)?;
    match op {
        "workplace.overview" => match file {
            Some(file) => overview(file, session, settings, revision, role, a),
            None => Ok(json!({"hasSource":false,"revision":revision,
                "personalTechnician":settings["dashboard"]["personalTechnician"].as_str().unwrap_or_default()})),
        },
        "workplace.overview.rows" => file
            .and_then(|f| f.overview.as_ref())
            .ok_or(STALE)?
            .fetch(a, revision, role),
        "workplace.day.outages" => {
            if a["revision"] != revision {
                return Err(REV);
            }
            outages::read(file.ok_or(NONE)?, session, settings, revision)
        }
        _ => Err(NONE),
    }
}
