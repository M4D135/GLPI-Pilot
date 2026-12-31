//! Territorial coverage and emergency replacement for the observed workload.
//! The catalog is built by LocalFileState for this revision only. A row may
//! count towards a person's load without being a reliable dispatch target.
use super::*;
use chrono::{Datelike, Days};
use demo::vues::by_text;

#[cfg(test)]
mod session;

const ALL: &str = "Toute spécialité";
const SKILL: &str = "Champ texte invalide : skill";
const DAYS: &str = "Valeur numérique hors limites : days";
type Capacity = [Option<u32>; 3];

pub(super) struct Ticket<'a> {
    pub(super) row: usize,
    pub(super) id: &'a str,
    pub(super) key: &'a str,
    pub(super) category: &'a str,
    pub(super) territory: &'a str,
}

// calendar_catalog already excludes every occurrence of a repeated ticket.
// Unlike the calendar, dispatch cannot fall back to a file-local identifier.
pub(super) fn dispatch<'a>(ctx: &'a Context<'_>) -> Vec<Ticket<'a>> {
    let Some(data) = ctx
        .data
        .filter(|d| !d.cached && !d.test && d.demo.is_none())
    else {
        return Vec::new();
    };
    ctx.catalog
        .iter()
        .filter_map(|v| {
            if v["url"].as_str()?.is_empty() {
                return None;
            }
            let row = usize::try_from(v["rowIndex"].as_u64()?).ok()?;
            if row >= data.table.rows().len() || crate::signals::status(data.cell(row, 2)) >= 5 {
                return None;
            }
            Some(Ticket {
                row,
                id: v["id"].as_str()?,
                key: v["key"].as_str()?,
                category: data.cell(row, 8),
                territory: v["location"].as_str().unwrap_or_else(|| data.cell(row, 19)),
            })
        })
        .collect()
}

// The matrix normalizes spaces. Relief uses ordinal case-insensitive matches
// on the original labels instead. Neither comparison discards accents.
fn label(v: &str) -> String {
    v.trim()
        .split(' ')
        .filter(|s| !s.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
        .to_uppercase()
}
pub(super) fn values<'a>(p: &'a Value, k: &str) -> impl Iterator<Item = &'a str> {
    p[k].as_array()
        .into_iter()
        .flatten()
        .filter_map(Value::as_str)
}
pub(super) fn distinct<'a>(list: impl Iterator<Item = &'a str>, limit: usize) -> Vec<String> {
    let mut seen = BTreeSet::new();
    list.filter(|s| seen.insert(s.to_uppercase()))
        .take(limit)
        .map(str::to_owned)
        .collect()
}

struct Member<'a> {
    person: &'a Worker,
    pref: Value,
    primary: BTreeSet<String>,
    backup: BTreeSet<String>,
    skills: BTreeSet<String>,
    capacity: BTreeMap<NaiveDate, Capacity>,
}

impl<'a> Member<'a> {
    fn new(person: &'a Worker, pref: Value) -> Self {
        let labels = |key: &str| values(&pref, key).map(label).collect();
        Self {
            person,
            primary: labels("primaryTerritories"),
            backup: labels("backupTerritories"),
            skills: labels("skills"),
            pref,
            capacity: BTreeMap::new(),
        }
    }
    fn on(&mut self, day: NaiveDate) -> Local<Capacity> {
        if self.pref.is_null() {
            return Ok([None; 3]);
        }
        if let Some(cap) = self.capacity.get(&day) {
            return Ok(*cap);
        }
        let result = prefs::capacities(&self.pref, day)?;
        self.capacity.insert(day, result);
        Ok(result)
    }
}

pub(super) struct Roster<'a> {
    members: Vec<Member<'a>>,
    skills: Vec<String>,
    pub(super) territories: Vec<String>,
}
impl<'a> Roster<'a> {
    pub(super) fn read(
        activity: &'a Activity,
        book: &Book,
        tickets: &[Ticket<'_>],
        relief: bool,
    ) -> Local<Self> {
        let mut declarations = BTreeMap::new();
        for identity in book.preferred_people() {
            declarations.insert(identity.clone(), book.workload_preference(&identity)?);
        }
        let ordered = book.preferred_people().collect::<Vec<_>>();
        let skills = distinct(
            ordered
                .iter()
                .filter_map(|k| declarations.get(k))
                .flat_map(|p| values(p, "skills")),
            if relief { usize::MAX } else { 50 },
        );
        let territories = distinct(
            ordered
                .iter()
                .filter_map(|k| declarations.get(k))
                .flat_map(|p| values(p, "primaryTerritories").chain(values(p, "backupTerritories")))
                .chain(tickets.iter().map(|t| t.territory))
                .filter(|s| !s.is_empty()),
            200,
        );
        let mut members = activity
            .people
            .values()
            .filter_map(|w| {
                let pref = declarations.remove(&w.identity);
                // Without a declared sector a person cannot appear in the matrix.
                if !relief && pref.is_none() {
                    return None;
                }
                Some(Member::new(w, pref.unwrap_or_default()))
            })
            .collect::<Vec<_>>();
        members.sort_by(|x, y| by_text(&x.person.name, &y.person.name));
        Ok(Self {
            members,
            skills,
            territories,
        })
    }

    pub(super) fn summary(&mut self, date: NaiveDate) -> Local<Vec<Value>> {
        let mut ordered = self
            .territories
            .iter()
            .filter(|s| !s.trim().is_empty())
            .collect::<Vec<_>>();
        ordered.sort_by(|a, b| by_text(a, b));
        let mut summary = Vec::with_capacity(ordered.len());
        for territory in ordered {
            let normalized = label(territory);
            let mut primary = Vec::new();
            let mut backup = Vec::new();
            let mut present = Vec::new();
            let mut alternate = Vec::new();
            for member in &mut self.members {
                let p = member.primary.contains(&normalized);
                let b = member.backup.contains(&normalized);
                if !p && !b {
                    continue;
                }
                let name = member.person.name.as_str();
                if p {
                    primary.push(name)
                }
                if b {
                    backup.push(name)
                }
                if member.on(date)?[2] != Some(0) {
                    if p {
                        present.push(name)
                    } else {
                        alternate.push(name)
                    }
                }
            }
            present.extend(alternate);
            let gaps = if primary.is_empty() && backup.is_empty() {
                "Aucun secteur déclaré"
            } else if present.is_empty() {
                "Tous les intervenants déclarés indisponibles"
            } else if backup.is_empty() {
                "Aucun remplaçant déclaré"
            } else {
                "Couverture déclarée ; présence non vérifiée"
            };
            summary.push(json!({"territory":territory,"primary":primary.join(", "),"backup":backup.join(", "),
                "availableDeclared":present.join(", "),"gaps":gaps}));
        }
        Ok(summary)
    }

    fn cell(
        &mut self,
        territory: &str,
        skill: &str,
        date: NaiveDate,
        period: usize,
    ) -> Local<Value> {
        let sector = label(territory);
        let required = label(skill);
        let mut names = Vec::new();
        let mut minutes = Some(0u64);
        for member in &mut self.members {
            if !(member.primary.contains(&sector) || member.backup.contains(&sector))
                || (skill != ALL && !member.skills.contains(&required))
            {
                continue;
            }
            let cap = member.on(date)?;
            if cap[2] == Some(0) || cap[period] == Some(0) {
                continue;
            }
            names.push(member.person.name.as_str());
            minutes = minutes.zip(cap[period]).map(|(a, b)| a + u64::from(b));
        }
        let evidence = if names.is_empty() {
            "Aucune couverture déclarée"
        } else {
            "Capacité partagée entre secteurs et compétences ; ne pas additionner les cellules"
        };
        Ok(
            json!({"territory":territory,"skill":skill,"date":format!("{date}T00:00:00"),
            "period":(["Matin","Après-midi"][period]),"technicians":names.join(", "),
            "capacityMinutes":minutes,"evidence":evidence}),
        )
    }

    fn matrix(&mut self, a: &Value, revision: u64, date: NaiveDate) -> Local<Value> {
        let skill = field(a, "skill", 160, SKILL)?;
        let territory = field(a, "territory", 160, "Champ texte invalide : territory")?;
        let days = match a.get("days") {
            None => 7,
            Some(v) => v.as_u64().filter(|n| (1..=31).contains(n)).ok_or(DAYS)? as usize,
        };
        let (page, size) = page(a)?;
        let skills = if skill.is_empty() {
            self.skills.clone()
        } else {
            vec![skill.to_owned()]
        };
        let mut columns = skills
            .iter()
            .map(String::as_str)
            .filter(|s| !s.trim().is_empty())
            .collect::<Vec<_>>();
        if columns.is_empty() {
            columns.push(ALL)
        }
        let sectors = if territory.is_empty() {
            self.territories.clone()
        } else {
            vec![territory.to_owned()]
        };
        let sectors = sectors
            .iter()
            .filter(|s| !s.trim().is_empty())
            .collect::<Vec<_>>();
        let total = sectors.len() * columns.len() * days * 2;
        if total > 0
            && date
                .checked_add_days(Days::new(days as u64 - 1))
                .is_none_or(|d| d.year() > 9999)
        {
            return Err(DATE);
        }
        // Decode the original nested-loop order directly, without allocating
        // up to 620,000 cells to return a page of at most 100.
        let mut rows = Vec::new();
        let start = page * size;
        for i in start..total.min(start + size) {
            let t = i / 2 / days;
            let day = date
                .checked_add_days(Days::new((i / 2 % days) as u64))
                .ok_or(DATE)?;
            rows.push(self.cell(
                sectors[t / columns.len()],
                columns[t % columns.len()],
                day,
                i % 2,
            )?);
        }
        let coverage = self.summary(date)?;
        Ok(
            json!({"revision":revision,"territories":self.territories,"skills":skills,
            "page":page,"pageSize":size,"total":total,"rows":rows,"coverage":coverage}),
        )
    }
}

fn estimate(p: &Value, category: &str) -> Option<i64> {
    let category = category.trim().to_uppercase();
    p["categoryEstimates"]
        .as_array()
        .into_iter()
        .flatten()
        .find(|e| {
            e["category"]
                .as_str()
                .is_some_and(|s| s.trim().to_uppercase() == category)
        })
        .map_or_else(
            || p["estimatedTicketMinutes"].as_i64(),
            |e| e["minutes"].as_i64(),
        )
}

// Count every known active assignment once, including rows that have no
// unambiguous dispatch key. Those rows get the default estimate, as in 6.4.
fn free_minutes(
    person: &Worker,
    data: &Source<'_>,
    pref: &Value,
    capacity: Option<u32>,
    categories: &BTreeMap<usize, &str>,
) -> Option<i64> {
    person.count(data, 1)?;
    let free = i64::from(capacity?);
    person.rows[1].iter().try_fold(free, |left, index| {
        left.checked_sub(estimate(
            pref,
            categories.get(index).copied().unwrap_or_default(),
        )?)
    })
}

fn relief(
    roster: &mut Roster<'_>,
    tickets: &[Ticket<'_>],
    data: &Source<'_>,
    a: &Value,
    date: NaiveDate,
) -> Local<Value> {
    let identity = field(a, "technicianKey", 2048, KEY)?;
    let absent = roster
        .members
        .iter_mut()
        .find(|m| m.person.identity == identity)
        .ok_or("Sequence contains no matching element")?;
    if absent.on(date)?[2] != Some(0) {
        return Err("Aucune absence déclarée à cette date.");
    }
    let urgent = absent.person.rows[3]
        .iter()
        .chain(&absent.person.rows[4])
        .copied()
        .collect::<BTreeSet<_>>();
    let targets = tickets
        .iter()
        .filter(|t| urgent.contains(&t.row))
        .collect::<Vec<_>>();
    let selected = field(a, "ticketKey", 2048, "Champ texte invalide : ticketKey")?;
    let Some(ticket) = targets
        .iter()
        .find(|t| selected.is_empty() || selected == t.key)
    else {
        return Ok(json!({"empty":true}));
    };
    let skill = if a["skill"].is_null() {
        ticket.category
    } else {
        field(a, "skill", 160, SKILL)?
    };
    let category = skill.to_uppercase();
    let sector = ticket.territory.to_uppercase();
    let categories = tickets
        .iter()
        .map(|t| (t.row, t.category))
        .collect::<BTreeMap<_, _>>();
    let mut candidates = Vec::new();
    for member in &mut roster.members {
        let capacity = member.on(date)?[2];
        let worker = member.person;
        let pref = &member.pref;
        let free = free_minutes(worker, data, pref, capacity, &categories);
        let minutes = estimate(pref, ticket.category);
        let mut reasons = Vec::new();
        if capacity == Some(0) {
            reasons.push("indisponible")
        }
        if worker.rows[0].binary_search(&ticket.row).is_ok() {
            reasons.push("déjà affecté")
        }
        if skill.is_empty() || !values(pref, "skills").any(|s| s.to_uppercase() == category) {
            reasons.push("compétence non déclarée")
        }
        if sector.is_empty()
            || !values(pref, "primaryTerritories")
                .chain(values(pref, "backupTerritories"))
                .any(|s| s.to_uppercase() == sector)
        {
            reasons.push("site non couvert")
        }
        match free.zip(minutes) {
            None => reasons.push("charge ou durée inconnue"),
            Some(_) if worker.samples[1] < worker.rows[0].len() => {
                reasons.push("charge ou durée inconnue")
            }
            Some((available, needed)) if available < needed => {
                reasons.push("capacité insuffisante")
            }
            _ => {}
        }
        let allowed = reasons.is_empty();
        let reason = if allowed {
            "Compétence, site et capacité compatibles".to_owned()
        } else {
            reasons.join(", ")
        };
        let row = json!({"name":worker.name,"free":free,"minutes":minutes,"allowed":allowed,"reason":reason});
        candidates.push((allowed, free, row));
    }
    candidates.sort_by_key(|(allowed, free, _)| std::cmp::Reverse((*allowed, *free)));
    let candidates = candidates
        .into_iter()
        .map(|(_, _, row)| row)
        .collect::<Vec<_>>();
    let skills = distinct(
        roster
            .skills
            .iter()
            .map(String::as_str)
            .chain(std::iter::once(ticket.category)),
        usize::MAX,
    );
    let list = targets
        .iter()
        .map(|t| json!({"id":t.id,"key":t.key,"category":t.category,"territory":t.territory}))
        .collect::<Vec<_>>();
    Ok(
        json!({"tickets":list,"key":ticket.key,"territory":ticket.territory,"skill":skill,
        "candidates":candidates,"skills":skills,"complete":data.complete}),
    )
}

pub(super) fn request(ctx: &Context<'_>, book: &Book, op: &str, a: &Value) -> Local<Value> {
    let date = super::export::day(a, ctx.today)?;
    let tickets = dispatch(ctx);
    let activity = ctx.data.map(Activity::read).unwrap_or_default();
    let mut roster = Roster::read(
        &activity,
        book,
        &tickets,
        op == "workplace.technicians.relief",
    )?;
    match op {
        "workplace.technicians.coverage" => roster.matrix(a, ctx.revision, date),
        "workplace.technicians.relief" => relief(
            &mut roster,
            &tickets,
            ctx.data.ok_or("Relevé nécessaire.")?,
            a,
            date,
        ),
        _ => Err(NONE),
    }
}
