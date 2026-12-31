//! Local field planning. A canonical ticket is assigned to exactly one site.
//! Stored tours contain ticket numbers and evidence hashes, not conversations.
use super::{Run, Step};
use crate::{
    analytics::{self, INVALID, Result, STALE},
    atlas::{self, Atlas, Place},
    signals::status,
    team,
};
use chrono::{Datelike, NaiveDate};
use glpi_pilot::{context::plain, ticket::Search};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};
use std::fmt::Write;
mod agenda;
pub(crate) use agenda::resolve_wall;
mod commands;
pub(crate) mod share;
pub use commands::{CHOICES, Outcome, help};
#[cfg(test)]
mod tests;

const BAD: &str = "Vérifiez les dates, les créneaux, les durées et les identifiants de la tournée.";
const ABSENT: &str = "Ticket absent du relevé actuel. Son absence ne prouve pas sa suppression.";
const PLACE: &str = "Chaque ticket doit avoir un lieu correspondant à un seul repère. Vérifiez la carte et la colonne Lieu.";
const SHIFT: &str =
    "La tournée ou ses étapes ont changé. Vérifiez le rapprochement et reconstruisez les étapes.";
const LOCK: &str = "Déverrouillez les étapes concernées avant de modifier leur position, leur date ou leur affectation.";
const NO_DRAFT: &str = "Créez ou ouvrez une tournée de ce contexte.";
const LIMIT: &str = "Sélectionnez de 1 à 2 000 tickets, répartis sur 500 étapes au plus.";
const MISSING: &str = "Tournée introuvable dans ce contexte.";
const CAP: &str = "Créneau ou capacité insuffisante. Aucune affectation modifiée.";

fn day(v: &str) -> Result<String> {
    let d = NaiveDate::parse_from_str(v, "%Y-%m-%d").map_err(|_| BAD)?;
    if !(2000..=2100).contains(&d.year()) || d.to_string() != v {
        return Err(BAD);
    }
    Ok(v.to_owned())
}
fn minutes(v: &str) -> Result<u32> {
    if v.len() != 5
        || v.as_bytes()[2] != b':'
        || !v.replace(':', "").bytes().all(|c| c.is_ascii_digit())
    {
        return Err(BAD);
    }
    let (a, b) = v.split_once(':').ok_or(BAD)?;
    let h = a.parse::<u32>().map_err(|_| BAD)?;
    let m = b.parse::<u32>().map_err(|_| BAD)?;
    if h >= 24 || m >= 60 {
        return Err(BAD);
    }
    Ok(60 * h + m)
}
fn clock(m: u32) -> String {
    let carry = if m >= 1440 {
        format!(" J+{}", m / 1440)
    } else {
        String::new()
    };
    format!("{:02}:{:02}{carry}", m / 60 % 24, m % 60)
}
fn person(raw: &str) -> Result<String> {
    let who = raw
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
        .to_uppercase();
    if who.is_empty() || who.contains([';', ',']) || !analytics::text(&who, 160) {
        return Err(BAD);
    }
    Ok(who)
}
fn tag(s: &str) -> Result<()> {
    if s.contains(';') || !analytics::text(s, 120) {
        return Err(BAD);
    }
    Ok(())
}
#[derive(Clone, Copy, Debug, Serialize, Deserialize, PartialEq, Eq)]
enum State {
    Draft,
    Ready,
    Done,
}
impl State {
    fn label(self) -> &'static str {
        match self {
            Self::Draft => "Brouillon",
            Self::Ready => "Prête",
            Self::Done => "Effectuée",
        }
    }
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Evidence {
    status: u8,
    stamp: String,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Stop {
    place: String,
    ids: Vec<u64>,
    tech: String,
    date: String,
    travel: u32,
    work: u32,
    earliest: Option<u32>,
    latest: Option<u32>,
    locked: bool,
}
impl Stop {
    fn check(&self) -> Result<()> {
        if self.place.is_empty()
            || self.ids.is_empty()
            || !(1..=1440).contains(&self.work)
            || self.travel > 1440
            || self.earliest.is_some_and(|x| x >= 1440)
            || self.latest.is_some_and(|x| x >= 1440)
            || self.earliest.unwrap_or(0) > self.latest.unwrap_or(1439)
            || person(&self.tech)? != self.tech
        {
            return Err(BAD);
        }
        day(&self.date)?;
        Ok(())
    }
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Tour {
    id: String,
    name: String,
    date: String,
    begin: u32,
    end: u32,
    back: u32,
    stops: Vec<Stop>,
    baseline: BTreeMap<u64, Evidence>,
    state: State,
    history: Vec<String>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Book {
    pub key: String,
    pub revision: u64,
    saved: Vec<Tour>,
    order: Vec<String>,
}
impl Book {
    /// Group each saved tour by appointment day and assignee before filtering.
    pub(crate) fn day_items(&self, day: &str) -> Vec<serde_json::Value> {
        let mut out = Vec::new();
        for tour in &self.saved {
            let mut owners: Vec<(&str, Vec<String>)> = Vec::new();
            for stop in tour.stops.iter().filter(|s| s.date == day) {
                let pos = owners
                    .iter()
                    .position(|(k, _)| *k == stop.tech)
                    .unwrap_or_else(|| {
                        owners.push((&stop.tech, Vec::new()));
                        owners.len() - 1
                    });
                owners[pos].1.extend(stop.ids.iter().map(u64::to_string));
            }
            let state = match tour.state {
                State::Draft => "draft",
                State::Ready => "ready",
                State::Done => "done",
            };
            for (tech, ids) in owners {
                out.push(serde_json::json!({"tourId":tour.id,"name":tour.name,"date":day,"state":state,
                    "startTime":clock(tour.begin),"endTime":clock(tour.end),"technicianKey":tech,"ticketIds":ids}));
            }
        }
        out
    }
    pub(crate) fn calendar_ids(&self, from: &str, to: &str, ahead: &str) -> BTreeSet<u64> {
        self.saved
            .iter()
            .filter(|tour| tour.state != State::Done)
            .flat_map(|tour| tour.stops.iter())
            .filter(|s| {
                let date = s.date.as_str();
                date >= ahead || date >= from && date < to
            })
            .flat_map(|s| s.ids.iter().copied())
            .collect()
    }
    pub(crate) fn scheduled_people(&self) -> impl Iterator<Item = String> + '_ {
        self.saved
            .iter()
            .flat_map(|t| t.stops.iter())
            .map(|s| s.tech.clone())
            .filter(|s| !s.is_empty())
    }
    pub fn new(key: &str) -> Self {
        Self {
            key: key.into(),
            revision: 0,
            saved: vec![],
            order: vec![],
        }
    }
    pub fn validate(&self, key: &str) -> Result<()> {
        let mut ids = HashSet::new();
        if key != self.key
            || self.saved.len() > 5000
            || self.order.len() > 500
            || self.order.iter().collect::<HashSet<_>>().len() != self.order.len()
        {
            return Err(INVALID);
        }
        for t in &self.saved {
            if !ids.insert(&t.id) {
                return Err(INVALID);
            }
            t.validate()?;
        }
        if serde_json::to_vec(self).map_err(|_| INVALID)?.len() > 8 * 1024 * 1024 {
            return Err("Tournées limitées à 8 Mio par contexte.");
        }
        Ok(())
    }
    fn find(&self, key: &str) -> Result<&Tour> {
        self.saved.iter().find(|t| t.id == key).ok_or(MISSING)
    }
    fn keep(&mut self, t: &Tour) -> Result<()> {
        t.validate()?;
        if let Some(old) = self.saved.iter_mut().find(|item| item.id == t.id) {
            *old = t.clone()
        } else {
            self.saved.push(t.clone())
        }
        Ok(())
    }
}
#[derive(Clone, Default, PartialEq, Eq)]
pub struct Desk {
    selected: BTreeSet<u64>,
    projection: Vec<(String, usize)>,
    map: String,
    draft: Option<Tour>,
    baseline: Option<u64>,
    dirty: bool,
    briefing: Option<(String, String)>,
}
impl Desk {
    pub fn check_agenda(
        &self,
        run: &Run,
        atlas: &Atlas,
        cache: &crate::team::Cache,
        timezone: &str,
    ) -> Result<String> {
        let t = self.current()?;
        let src = Source::new(run, atlas)?;
        if !src.changes(t).is_empty() {
            return Err(SHIFT);
        }
        let zone = timezone.parse::<chrono_tz::Tz>().map_err(|_| BAD)?;
        let schedule = t.schedule(None);
        let mut visits = Vec::new();
        for (s, v) in t.stops.iter().zip(&schedule.visits) {
            let base = NaiveDate::parse_from_str(&s.date, "%Y-%m-%d")
                .map_err(|_| BAD)?
                .and_time(chrono::NaiveTime::MIN);
            let instant = |min: u32| {
                glpi_pilot::calendar::resolve_local(
                    base + chrono::Duration::minutes(min.into()),
                    &zone,
                    None,
                )
            };
            let load = schedule
                .loads
                .get(&(s.date.as_str(), s.tech.as_str()))
                .ok_or(BAD)?;
            let end = if v.finish + t.back == load.finish {
                load.finish
            } else {
                v.finish
            };
            visits.push((
                s.tech.clone(),
                instant(v.arrival - s.travel)?,
                instant(end)?,
            ));
        }
        cache.check_visits(&visits)
    }
    pub fn dirty(&self) -> bool {
        self.dirty
    }
    fn current(&self) -> Result<&Tour> {
        self.draft.as_ref().ok_or(NO_DRAFT)
    }
}
struct Source<'a> {
    run: &'a Run,
    sites: HashMap<&'a str, &'a Place>,
    names: HashMap<String, Option<&'a Place>>,
}
impl<'a> Source<'a> {
    fn new(run: &'a Run, atlas: &'a Atlas) -> Result<Self> {
        if run.step() != Step::Done {
            return Err(STALE);
        }
        atlas.validate()?;
        let mut sites = HashMap::new();
        let mut names = HashMap::new();
        for p in &atlas.places {
            sites.insert(p.id.as_str(), p);
            names
                .entry(plain(p.name.trim()))
                .and_modify(|v| *v = None)
                .or_insert(Some(p));
        }
        Ok(Self { run, sites, names })
    }
    fn row(&self, id: u64) -> Result<usize> {
        self.run
            .entries
            .binary_search_by_key(&id, |e| e.id)
            .map_err(|_| ABSENT)
    }
    fn site(&self, i: usize) -> Result<&'a Place> {
        let name = plain(self.run.locations[i].trim());
        if name.is_empty() {
            return Err(PLACE);
        }
        self.names.get(&name).copied().flatten().ok_or(PLACE)
    }
    fn ticket(&self, id: u64) -> Result<(&'a Place, Evidence)> {
        let i = self.row(id)?;
        let e = &self.run.entries[i];
        let p = self.site(i)?;
        let stamp = crate::document::hash(
            serde_json::to_vec(&(
                p,
                &e.title,
                &e.status,
                &self.run.modified[i],
                &self.run.owners[i],
            ))
            .map_err(|_| INVALID)?,
        );
        Ok((
            p,
            Evidence {
                status: status(&e.status),
                stamp,
            },
        ))
    }
    fn hits(&self, term: &str) -> Result<Vec<u64>> {
        if term.encode_utf16().count() > 500 {
            return Err(BAD);
        }
        let search = Search::new(term);
        Ok(self
            .run
            .entries
            .iter()
            .enumerate()
            .filter(|(i, e)| {
                search.matches([
                    e.title.as_str(),
                    e.status.as_str(),
                    &self.run.locations[*i],
                    &self.run.owners[*i][0],
                    &e.id.to_string(),
                ])
            })
            .map(|(_, e)| e.id)
            .collect())
    }
    fn changes(&self, t: &Tour) -> Vec<(u64, &'static str)> {
        let mut rows = Vec::new();
        for s in &t.stops {
            for &id in &s.ids {
                let base = &t.baseline[&id];
                let state = match self.ticket(id) {
                    Err(ABSENT) => "Absent du relevé",
                    Err(_) => "Lieu indéterminé",
                    Ok((p, _)) if p.id != s.place => "Lieu modifié",
                    Ok((_, now))
                        if matches!(now.status, 5 | 6) && !matches!(base.status, 5 | 6) =>
                    {
                        "Terminé depuis"
                    }
                    Ok((_, now)) if &now != base => "Ticket modifié",
                    _ => continue,
                };
                rows.push((id, state));
            }
        }
        rows
    }
    fn create(&self, ids: &[u64], name: &str, date: &str, tech: &str) -> Result<Tour> {
        tag(name)?;
        let tech = person(tech)?;
        let mut t = Tour {
            id: team::guid()?,
            name: name.into(),
            date: day(date)?,
            begin: 510,
            end: 1050,
            back: 0,
            stops: vec![],
            baseline: BTreeMap::new(),
            state: State::Draft,
            history: vec![],
        };
        let mut group = HashMap::new();
        for &id in ids {
            if t.baseline.contains_key(&id) {
                continue;
            }
            if t.baseline.len() >= 2000 {
                return Err(LIMIT);
            }
            let (place, e) = self.ticket(id)?;
            let pos = *group.entry(place.id.as_str()).or_insert_with(|| {
                t.stops.push(Stop {
                    place: place.id.clone(),
                    ids: vec![],
                    tech: tech.clone(),
                    date: t.date.clone(),
                    travel: 15,
                    work: 30,
                    earliest: None,
                    latest: None,
                    locked: false,
                });
                t.stops.len() - 1
            });
            t.stops[pos].ids.push(id);
            t.baseline.insert(id, e);
        }
        t.validate()?;
        Ok(t)
    }
    fn rebuild(&self, t: &Tour, completed: bool, absent: bool) -> Result<Tour> {
        let mut ids = vec![];
        for stop in &t.stops {
            for &id in &stop.ids {
                match self.ticket(id) {
                    Err(ABSENT) if absent && !stop.locked => continue,
                    Ok((_, ev)) if completed && !stop.locked && matches!(ev.status, 5 | 6) => {
                        continue;
                    }
                    Ok((place, _)) if stop.locked && place.id != stop.place => return Err(LOCK),
                    Err(e) => return Err(e),
                    _ => ids.push(id),
                }
            }
        }
        let mut built = self.create(&ids, &t.name, &t.date, &t.stops[0].tech)?;
        for (i, s) in t.stops.iter().enumerate() {
            if let Some((j, next)) = built
                .stops
                .iter_mut()
                .enumerate()
                .find(|(_, p)| p.place == s.place)
            {
                if s.locked && (i != j || next.ids != s.ids) {
                    return Err(LOCK);
                }
                let ids = std::mem::take(&mut next.ids);
                *next = s.clone();
                next.ids = ids;
            } else if s.locked {
                return Err(LOCK);
            }
        }
        let mut draft = t.clone();
        draft.baseline = built.baseline;
        draft.stops = built.stops;
        draft.edit();
        draft.validate()?;
        Ok(draft)
    }
}
impl Tour {
    fn validate(&self) -> Result<()> {
        if self.stops.is_empty() || self.stops.len() > 500 || self.baseline.len() > 2000 {
            return Err(LIMIT);
        }
        tag(&self.name)?;
        day(&self.date)?;
        if !analytics::guid(&self.id)
            || self.end >= 1440
            || self.end <= self.begin
            || self.back > 1440
            || self.history.len() > 100
            || self.history.iter().any(|e| !analytics::text(e, 1200))
        {
            return Err(BAD);
        }
        let mut seen = HashSet::new();
        let mut sites = HashSet::new();
        for s in &self.stops {
            s.check()?;
            if !sites.insert(&s.place) {
                return Err(BAD);
            }
            for &id in &s.ids {
                let ev = self.baseline.get(&id).ok_or(BAD)?;
                if id == 0
                    || !seen.insert(id)
                    || ev.status > 6
                    || ev.stamp.len() != 64
                    || !ev.stamp.bytes().all(|c| c.is_ascii_hexdigit())
                {
                    return Err(BAD);
                }
            }
        }
        if seen.len() != self.baseline.len() {
            return Err(BAD);
        }
        Ok(())
    }
    fn record(&mut self, target: State, reason: &str) {
        self.history.push(format!(
            "{} → {} • {reason}",
            self.state.label(),
            target.label()
        ));
        if self.history.len() > 100 {
            self.history.remove(0);
        }
        self.state = target;
    }
    fn edit(&mut self) {
        if self.state != State::Draft {
            self.record(State::Draft, "Modification de la tournée")
        }
    }
    fn duplicate(&self, name: &str) -> Result<Self> {
        tag(name)?;
        let mut copy = self.clone();
        copy.id = team::guid()?;
        copy.name = name.into();
        copy.history.clear();
        copy.state = State::Draft;
        Ok(copy)
    }
    fn shift(&mut self, index: usize, delta: i32) -> Result<()> {
        if !matches!(delta, -1 | 1) || index >= self.stops.len() {
            return Err(BAD);
        }
        let Some(next) = index
            .checked_add_signed(delta as isize)
            .filter(|&j| j < self.stops.len())
        else {
            return Ok(());
        };
        if self.stops[index].locked || self.stops[next].locked {
            return Err(LOCK);
        }
        self.stops.swap(index, next);
        self.edit();
        Ok(())
    }
    fn allocate(&mut self, names: &str) -> Result<()> {
        let mut load = BTreeMap::new();
        for s in names.split(',') {
            load.insert(person(s)?, 0u32);
        }
        if load.is_empty() || load.len() > 32 {
            return Err(BAD);
        }
        for s in self.stops.iter().filter(|s| s.locked) {
            *load.get_mut(&s.tech).ok_or(LOCK)? += s.travel + s.work;
        }
        let mut order: Vec<_> = self.stops.iter_mut().filter(|s| !s.locked).collect();
        order.sort_by_key(|s| std::cmp::Reverse(s.travel + s.work));
        for s in order {
            let (name, used) = load.iter_mut().min_by_key(|(_, m)| **m).ok_or(BAD)?;
            s.tech.clone_from(name);
            *used += s.travel + s.work;
        }
        self.edit();
        Ok(())
    }
    fn transition(&mut self, src: &Source<'_>, to: State, reason: &str, today: &str) -> Result<()> {
        if !analytics::text(reason, 1000)
            || !matches!(
                (self.state, to),
                (State::Draft, State::Ready)
                    | (State::Ready, State::Done | State::Draft)
                    | (State::Done, State::Draft)
            )
        {
            return Err(
                "Indiquez un motif. Seule une tournée prête peut être déclarée effectuée. Revenez au brouillon pour la modifier.",
            );
        }
        if to != State::Draft && !src.changes(self).is_empty() {
            return Err(SHIFT);
        }
        if to == State::Ready && !self.schedule(None).fits() {
            return Err(CAP);
        }
        if to == State::Done && self.stops.iter().any(|s| s.date.as_str() > today) {
            return Err("Une visite future ne peut pas être déclarée effectuée.");
        }
        self.record(to, reason);
        Ok(())
    }
    fn calendar(&self, src: &Source<'_>, zone: &str) -> Result<Vec<u8>> {
        use glpi_pilot::calendar::resolve_local;
        let tz = zone
            .parse::<chrono_tz::Tz>()
            .map_err(|_| "Indiquez le fuseau horaire IANA, par exemple Europe/Paris.")?;
        if !src.changes(self).is_empty() {
            return Err(SHIFT);
        }
        let mut events = vec![];
        for (s, v) in self.stops.iter().zip(self.schedule(None).visits) {
            let base = NaiveDate::parse_from_str(&s.date, "%Y-%m-%d")
                .map_err(|_| BAD)?
                .and_time(chrono::NaiveTime::MIN);
            let utc = |n: u32| resolve_local(base + chrono::Duration::minutes(n.into()), &tz, None);
            let site = src.sites.get(s.place.as_str()).ok_or(PLACE)?;
            events.push(crate::ical::Event {
                key: format!("tour/{}/{}", self.id, s.place),
                title: format!("{} · {}", self.name, site.name),
                place: site.name.clone(),
                from: utc(v.start)?,
                to: utc(v.finish)?,
                cancelled: false,
                confirmed: false,
                dates: None,
                reminder: None,
                revision: 0,
                description: format!(
                    "Technicien • {}\nTickets • {}\nDurées de trajet estimées. {}",
                    s.tech,
                    s.ids
                        .iter()
                        .map(u64::to_string)
                        .collect::<Vec<_>>()
                        .join(", "),
                    if v.late { "Fenêtre dépassée." } else { "" }
                ),
            })
        }
        crate::ical::render(events)
    }
    fn schedule(&self, delay: Option<(usize, u32)>) -> Schedule<'_> {
        let mut schedule = Schedule::default();
        for (i, s) in self.stops.iter().enumerate() {
            let l = schedule.loads.entry((&s.date, &s.tech)).or_insert(Load {
                finish: self.begin,
                ..Default::default()
            });
            let arrival =
                l.finish + s.travel + delay.filter(|(index, _)| *index == i).map_or(0, |(_, n)| n);
            let start = arrival.max(s.earliest.unwrap_or(0));
            let finish = start + s.work;
            l.visits += 1;
            l.tickets += s.ids.len() as u32;
            l.work += s.work;
            l.travel += s.travel;
            l.wait += start - arrival;
            l.finish = finish;
            schedule.visits.push(Visit {
                arrival,
                start,
                finish,
                late: s.latest.is_some_and(|m| finish > m),
            });
        }
        for l in schedule.loads.values_mut() {
            l.travel += self.back;
            l.finish += self.back;
            l.outside = l.finish > self.end
        }
        schedule
    }
}
#[derive(Default)]
struct Schedule<'a> {
    visits: Vec<Visit>,
    loads: BTreeMap<(&'a str, &'a str), Load>,
}
struct Visit {
    arrival: u32,
    start: u32,
    finish: u32,
    late: bool,
}
#[derive(Default)]
struct Load {
    visits: u32,
    tickets: u32,
    work: u32,
    travel: u32,
    wait: u32,
    finish: u32,
    outside: bool,
}
impl Schedule<'_> {
    fn fits(&self) -> bool {
        !self.visits.iter().any(|v| v.late) && !self.loads.values().any(|l| l.outside)
    }
}
