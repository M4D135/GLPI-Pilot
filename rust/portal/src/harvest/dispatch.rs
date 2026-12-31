//! Local dispatch scenarios for a verified harvest. The source GLPI is never edited.
use super::{Run, Step};
use crate::{
    analytics::{self, INVALID, Result, STALE},
    history::csv_row,
    signals::status,
};
use chrono::{Datelike, NaiveDate};
use glpi_pilot::context::{plain, technician_display};
use serde::{Deserialize, Serialize};
use std::collections::{BTreeMap, BTreeSet, HashSet};
use std::fmt::Write;
use std::sync::LazyLock;
pub(crate) mod calendar;
mod commands;
mod daily;
pub(crate) mod original;
mod workload;
pub use commands::{CHOICES, Outcome, help};
#[cfg(test)]
mod tests;
const BAD: &str = "Vérifiez les dates, les durées, les objectifs ou les horaires de la fiche.";
const PERSON: &str = "Choisissez la clé complète d’un technicien présent dans le relevé.";
const MOVED: &str = "Une affectation ou un ticket a changé. Vérifiez les écarts et retirez les propositions périmées.";
const UNKNOWN: &str = "Indéterminé";
const LOCAL: &str = "Simulation locale sur le relevé vérifié. Aucune affectation GLPI.";
fn day(s: &str) -> Result<NaiveDate> {
    let d = s.parse::<NaiveDate>().map_err(|_| BAD)?;
    if d.to_string() != s || !(1900..=2200).contains(&d.year()) {
        return Err(BAD);
    }
    Ok(d)
}
fn key(s: &str) -> String {
    technician_display(s).to_uppercase()
}
pub(crate) fn label_parts(s: &str) -> impl Iterator<Item = &str> {
    static SEP: LazyLock<regex::Regex> =
        LazyLock::new(|| regex::Regex::new(r"(?i)[\r\n;]|\s+\|\s+|<br\s*/?>").unwrap());
    SEP.split(s)
}
pub(crate) fn labels(s: &str) -> Vec<String> {
    let mut seen = HashSet::new();
    label_parts(s)
        .map(technician_display)
        .filter(|name| {
            let clean = plain(name)
                .split(|c: char| !c.is_alphanumeric())
                .filter(|v| !v.is_empty())
                .collect::<Vec<_>>()
                .join(" ");
            !matches!(
                clean.as_str(),
                "" | "aucun"
                    | "aucune"
                    | "none"
                    | "null"
                    | "non renseigne"
                    | "non renseignee"
                    | "non attribue"
                    | "non attribuee"
                    | "non affecte"
                    | "non affectee"
                    | "n a"
                    | "n d"
                    | "0"
            ) && seen.insert(key(name))
        })
        .collect()
}
fn optional(v: Option<u32>) -> String {
    v.map(|n| n.to_string()).unwrap_or_else(|| UNKNOWN.into())
}
fn valid_label(s: &str, n: usize) -> bool {
    analytics::text(s, n)
        && s.trim() == s
        && !s
            .chars()
            .any(|c| matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
}
fn valid_note(s: &str) -> bool {
    s.encode_utf16().count() <= 1200
        && !s
            .chars()
            .any(|c| c.is_control() && !matches!(c, '\r' | '\n' | '\t'))
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Period {
    day: u32,
    start_minute: u32,
    end_minute: u32,
    capacity_minutes: u32,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Exception {
    date: String,
    morning_minutes: Option<u32>,
    afternoon_minutes: Option<u32>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Estimate {
    category: String,
    minimum_minutes: u32,
    minutes: u32,
    maximum_minutes: u32,
}
#[derive(Default, Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(default, deny_unknown_fields, rename_all = "camelCase")]
struct Preference {
    favorite: bool,
    active_target: Option<u32>,
    notes: String,
    skills: Vec<String>,
    primary_territories: Vec<String>,
    backup_territories: Vec<String>,
    daily_capacity_minutes: Option<u32>,
    estimated_ticket_minutes: Option<u32>,
    unavailable_from: Option<String>,
    unavailable_until: Option<String>,
    availability_note: String,
    work_periods: Vec<Period>,
    capacity_days: Vec<Exception>,
    category_estimates: Vec<Estimate>,
}
impl Preference {
    fn clean(&mut self) -> Result<()> {
        self.notes = self
            .notes
            .replace("\r\n", "\n")
            .replace('\r', "\n")
            .trim()
            .into();
        self.availability_note = self.availability_note.trim().into();
        for list in [
            &mut self.skills,
            &mut self.primary_territories,
            &mut self.backup_territories,
        ] {
            if list.len() > 50
                || list
                    .iter()
                    .any(|s| s.encode_utf16().count() > 160 || s.chars().any(char::is_control))
            {
                return Err(BAD);
            }
            let mut seen = HashSet::new();
            for label in list.iter_mut() {
                *label = label.trim().into()
            }
            list.retain(|s| !s.is_empty() && seen.insert(s.to_uppercase()))
        }
        if !valid_note(&self.notes)
            || !valid_note(&self.availability_note)
            || self
                .active_target
                .is_some_and(|v| !(1..=100_000).contains(&v))
            || self.daily_capacity_minutes.is_some_and(|m| m > 1440)
            || self
                .estimated_ticket_minutes
                .is_some_and(|m| !(1..=10080).contains(&m))
            || self.work_periods.len() > 28
            || self.capacity_days.len() > 732
            || self.category_estimates.len() > 200
        {
            return Err(BAD);
        }
        match (&self.unavailable_from, &self.unavailable_until) {
            (None, None) => (),
            (Some(a), Some(b)) if day(a)? <= day(b)? => (),
            _ => return Err(BAD),
        }
        let mut periods = self.work_periods.iter().collect::<Vec<_>>();
        periods.sort_by_key(|p| (p.day, p.start_minute));
        let mut last = None;
        for p in periods {
            if p.day > 6
                || p.start_minute >= p.end_minute
                || p.end_minute > 1440
                || p.capacity_minutes > p.end_minute - p.start_minute
                || last.is_some_and(|(d, e)| d == p.day && e > p.start_minute)
            {
                return Err(BAD);
            }
            last = Some((p.day, p.end_minute))
        }
        let mut dates = HashSet::new();
        for c in &self.capacity_days {
            if !dates.insert(day(&c.date)?)
                || c.morning_minutes
                    .max(c.afternoon_minutes)
                    .is_none_or(|m| m > 720)
            {
                return Err(BAD);
            }
        }
        let mut categories = HashSet::new();
        for e in &self.category_estimates {
            if !valid_label(&e.category, 300)
                || !categories.insert(e.category.to_uppercase())
                || e.minimum_minutes == 0
                || e.maximum_minutes > 10080
                || !(e.minimum_minutes..=e.maximum_minutes).contains(&e.minutes)
            {
                return Err(BAD);
            }
        }
        Ok(())
    }
    fn capacity(&self, d: NaiveDate) -> [Option<u32>; 3] {
        let date = d.to_string();
        if self
            .unavailable_from
            .as_ref()
            .zip(self.unavailable_until.as_ref())
            .is_some_and(|(a, b)| a <= &date && &date <= b)
        {
            return [Some(0); 3];
        }
        let change = self.capacity_days.iter().find(|x| x.date == date);
        let part = |morning: bool| {
            let override_value = change.and_then(|c| {
                if morning {
                    c.morning_minutes
                } else {
                    c.afternoon_minutes
                }
            });
            if override_value.is_some() || self.work_periods.is_empty() {
                return override_value;
            }
            let (start, end) = if morning { (0, 720) } else { (720, 1440) };
            Some(
                self.work_periods
                    .iter()
                    .filter(|p| p.day == d.weekday().num_days_from_sunday())
                    .map(|p| {
                        let interval = p
                            .end_minute
                            .min(end)
                            .saturating_sub(p.start_minute.max(start));
                        p.capacity_minutes * interval / (p.end_minute - p.start_minute)
                    })
                    .sum::<u32>(),
            )
        };
        let am = part(true);
        let pm = part(false);
        let total = match (am, pm) {
            (Some(a), Some(b)) => Some(a + b),
            _ if change.is_some() => None,
            _ => self.daily_capacity_minutes,
        };
        [am, pm, total]
    }
    fn estimate(&self, category: &str) -> Load {
        let cat = category.trim().to_uppercase();
        if let Some(e) = self
            .category_estimates
            .iter()
            .find(|e| e.category.to_uppercase() == cat)
        {
            Load {
                middle: Some(e.minutes),
                low: Some(e.minimum_minutes),
                high: Some(e.maximum_minutes),
            }
        } else {
            Load {
                middle: self.estimated_ticket_minutes,
                low: None,
                high: None,
            }
        }
    }
    fn sector(&self, place: &str) -> u32 {
        if place.is_empty() {
            return 0;
        }
        let contains = |list: &[String]| list.iter().any(|v| key(v) == key(place));
        if contains(&self.primary_territories) {
            40
        } else if contains(&self.backup_territories) {
            20
        } else {
            0
        }
    }
    fn knows(&self, skill: &str) -> bool {
        self.skills.iter().any(|s| key(s) == key(skill))
    }
}
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
struct Load {
    middle: Option<u32>,
    low: Option<u32>,
    high: Option<u32>,
}
impl Load {
    fn zero() -> Self {
        Self {
            middle: Some(0),
            low: Some(0),
            high: Some(0),
        }
    }
    fn update(&mut self, v: Self, remove: bool) {
        let change = |a: Option<u32>, b: Option<u32>| {
            a.zip(b)
                .map(|(x, y)| if remove { x.saturating_sub(y) } else { x + y })
        };
        self.middle = change(self.middle, v.middle);
        self.low = change(self.low, v.low);
        self.high = change(self.high, v.high)
    }
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Proposal {
    tech: String,
    minutes: u32,
    note: String,
    evidence: String,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Book {
    pub key: String,
    pub revision: u64,
    me: String,
    preferences: BTreeMap<String, Preference>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    preference_order: Vec<String>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub(crate) original_plan: Option<serde_json::Value>,
    date: String,
    name: String,
    proposals: BTreeMap<u64, Proposal>,
}
impl Book {
    pub fn new(key: &str) -> Self {
        Self {
            key: key.into(),
            revision: 0,
            me: String::new(),
            preferences: BTreeMap::new(),
            preference_order: Vec::new(),
            original_plan: None,
            date: String::new(),
            name: "Répartition préparée".into(),
            proposals: BTreeMap::new(),
        }
    }
    pub(crate) fn preferred_people(&self) -> impl Iterator<Item = String> + '_ {
        let mut keys = BTreeSet::new();
        self.preference_order
            .iter()
            .chain(self.preferences.keys())
            .filter(move |s| self.preferences.contains_key(*s) && keys.insert(*s))
            .cloned()
    }
    pub(crate) fn with_agenda(&self, person: Option<&str>) -> Self {
        let mut view = self.clone();
        if view.me.is_empty()
            && let Some(label) = person
        {
            view.me = key(label)
        }
        view
    }
    fn preference(&self, who: &str) -> Preference {
        self.preferences.get(who).cloned().unwrap_or_default()
    }
    pub fn check(&self, scope: &str) -> Result<()> {
        if scope != self.key
            || !valid_label(&self.name, 200)
            || self.preference_order.len() > 2000
            || self.preferences.len() > 2000
            || self.proposals.len() > 5000
        {
            return Err(INVALID);
        }
        if !self.date.is_empty() {
            day(&self.date)?;
        } else if !self.proposals.is_empty() {
            return Err(INVALID);
        }
        let identity = |s: &str| valid_label(s, 400) && key(s) == s;
        if !self.me.is_empty() && !identity(&self.me) {
            return Err(INVALID);
        }
        for (k, v) in &self.preferences {
            let mut canonical = v.clone();
            canonical.clean()?;
            if !identity(k) || canonical != *v {
                return Err(INVALID);
            }
        }
        for (&id, p) in &self.proposals {
            if id == 0
                || !identity(&p.tech)
                || !valid_note(&p.note)
                || !(1..=10080).contains(&p.minutes)
                || p.evidence.len() != 64
                || !p.evidence.bytes().all(|b| b.is_ascii_hexdigit())
            {
                return Err(INVALID);
            }
        }
        analytics::bytes(self, 4 * 1024 * 1024)?;
        Ok(())
    }
}

#[derive(Default)]
struct Tech {
    name: String,
    rows: Vec<usize>,
    active: Vec<usize>,
    unknown: usize,
    multiple: usize,
    pref: Preference,
    before: Load,
}
impl Tech {
    fn count(&self) -> Option<u32> {
        (self.unknown < self.rows.len()).then_some(self.active.len() as u32)
    }
    fn percent(&self) -> Option<f64> {
        self.count()
            .zip(self.pref.active_target)
            .map(|(x, y)| 100. * x as f64 / y as f64)
    }
}
struct Team<'a> {
    run: &'a Run,
    people: BTreeMap<String, Tech>,
    owners: Vec<Vec<String>>,
    ids: BTreeMap<u64, usize>,
}
type Forecast = BTreeMap<String, (Load, u32)>;
#[derive(Debug)]
struct Choice<'a> {
    who: &'a str,
    eligible: bool,
    score: u32,
    load: Option<u32>,
    cap: Option<u32>,
}
impl<'a> Team<'a> {
    fn new(run: &'a Run, book: &Book) -> Result<Self> {
        if run.step() != Step::Done {
            return Err(STALE);
        }
        run.require_owners(true, false)?;
        super::column(&run.columns, super::CATEGORY)?;
        super::location(&run.columns)?;
        run.sample(1, true)?.cohort("total")?;
        book.check(&book.key)?;
        let mut people = BTreeMap::<String, Tech>::new();
        let mut ids = BTreeMap::new();
        let mut owners = Vec::new();
        let mut links = 0;
        for (i, e) in run.entries().iter().enumerate() {
            ids.insert(e.id, i);
            let names = labels(&run.owners()[i][0]);
            let multiple = names.len() > 1;
            links += names.len();
            if names.len() > 100 || links > 250_000 {
                return Err(INVALID);
            }
            let mut keys = Vec::new();
            for name in names {
                let k = key(&name);
                if !valid_label(&k, 400) {
                    return Err(PERSON);
                }
                let t = people.entry(k.clone()).or_insert_with(|| Tech {
                    name,
                    pref: book.preference(&k),
                    ..Tech::default()
                });
                t.rows.push(i);
                match status(&e.status) {
                    1..=4 => t.active.push(i),
                    0 => t.unknown += 1,
                    _ => (),
                }
                t.multiple += usize::from(multiple);
                keys.push(k)
            }
            if people.len() > 2000 {
                return Err(INVALID);
            }
            owners.push(keys);
        }
        for t in people.values_mut() {
            if t.count().is_some() {
                t.before = Load::zero();
                for &i in &t.active {
                    t.before.update(t.pref.estimate(&run.categories[i]), false)
                }
            }
        }
        Ok(Self {
            run,
            people,
            owners,
            ids,
        })
    }
    fn tech(&self, who: &str) -> Result<&Tech> {
        self.people.get(who).ok_or(PERSON)
    }
    fn evidence(&self, i: usize) -> Result<String> {
        let r = self.run;
        let e = &r.entries()[i];
        Ok(crate::document::hash(
            serde_json::to_vec(&(
                e.id,
                &e.title,
                &e.status,
                &r.modified[i],
                &r.categories[i],
                &r.locations[i],
                &self.owners[i],
            ))
            .map_err(|_| INVALID)?,
        ))
    }
    fn active(&self, id: u64) -> Result<usize> {
        let &i = self.ids.get(&id).ok_or(MOVED)?;
        if !(1..=4).contains(&status(&self.run.entries()[i].status)) {
            return Err("Choisissez un ticket actif de statut connu.");
        }
        Ok(i)
    }
    fn apply(&self, loads: &mut Forecast, id: u64, p: &Proposal) -> Result<()> {
        let i = self.active(id)?;
        if self.evidence(i)? != p.evidence {
            return Err(MOVED);
        }
        for k in &self.owners[i] {
            let old = self.tech(k)?.pref.estimate(&self.run.categories[i]);
            loads.get_mut(k).ok_or(MOVED)?.0.update(old, true)
        }
        let (load, count) = loads.get_mut(&p.tech).ok_or(MOVED)?;
        load.update(
            Load {
                middle: Some(p.minutes),
                ..Load::default()
            },
            false,
        );
        *count += 1;
        Ok(())
    }
    fn forecast(&self, b: &Book, skip: Option<u64>) -> Result<Forecast> {
        let mut loads = self
            .people
            .iter()
            .map(|(k, t)| (k.clone(), (t.before, 0)))
            .collect();
        for (&id, p) in &b.proposals {
            if Some(id) != skip {
                self.apply(&mut loads, id, p)?
            }
        }
        Ok(loads)
    }
    fn rank(&self, i: usize, d: NaiveDate, required: &[&str], loads: &Forecast) -> Vec<Choice<'_>> {
        let skills = required
            .iter()
            .filter(|s| !s.trim().is_empty())
            .map(|s| key(s))
            .collect::<BTreeSet<_>>();
        let mut rows = Vec::new();
        for (k, t) in &self.people {
            let p = &t.pref;
            let load = loads[k].0.middle;
            let cap = p.capacity(d)[2];
            let known = skills.iter().filter(|s| p.knows(s)).count();
            let spare = match (load, cap) {
                (Some(x), Some(y)) if y > 0 => {
                    (20. * (1. - x as f64 / y as f64).max(0.)).round_ties_even() as u32
                }
                _ => 0,
            };
            let score = 20 * known as u32 + p.sector(&self.run.locations[i]) + spare;
            rows.push(Choice {
                who: k,
                eligible: known == skills.len() && cap != Some(0),
                score,
                load,
                cap,
            })
        }
        rows.sort_by_key(|x| std::cmp::Reverse((x.eligible, x.score)));
        rows
    }
    fn coverage(
        &self,
        d: NaiveDate,
        part: usize,
        sector: &str,
        skill: &str,
    ) -> (String, Option<u32>) {
        let mut names = Vec::new();
        let mut capacity = Some(0);
        for t in self.people.values() {
            let p = &t.pref;
            let cap = p.capacity(d);
            let m = cap[part];
            if cap[2] != Some(0)
                && m != Some(0)
                && p.sector(sector) > 0
                && (skill.is_empty() || skill == "Toute spécialité" || p.knows(skill))
            {
                names.push(t.name.as_str());
                capacity = capacity.zip(m).map(|(x, y)| x + y)
            }
        }
        (names.join(", "), capacity)
    }
    // A handover simulation never overrides a manual proposal or infers missing time.
    fn handover(&self, b: &mut Book, who: &str, skills: &[&str]) -> Result<String> {
        let d = day(&b.date)?;
        let mut loads = self.forecast(b, None)?;
        let person = self.tech(who)?;
        if person.active.len() > 500 || person.active.len() * self.people.len() > 50000 {
            return Err("Réduisez le périmètre avant la relève.");
        }
        let mut report = String::new();
        for &i in &person.active {
            let id = self.run.entries()[i].id;
            if b.proposals.contains_key(&id) {
                writeln!(report, "#{id} • proposition conservée").unwrap();
                continue;
            }
            let candidate = self.rank(i, d, skills, &loads).into_iter().find_map(|r| {
                let t = &self.people[r.who];
                if !r.eligible
                    || t.unknown > 0
                    || self.owners[i].iter().any(|k| k == r.who)
                    || t.pref.sector(&self.run.locations[i]) == 0
                {
                    return None;
                }
                let m = t.pref.estimate(&self.run.categories[i]).middle?;
                (r.load? + m <= r.cap?).then_some((r.who, m))
            });
            if let Some((tech, minutes)) = candidate {
                let p = Proposal {
                    tech: tech.into(),
                    minutes,
                    evidence: self.evidence(i)?,
                    note: format!("Relève de {who}"),
                };
                self.apply(&mut loads, id, &p)?;
                b.proposals.insert(id, p);
                writeln!(report, "#{id} → {tech} • {minutes} min").unwrap();
            } else {
                writeln!(report, "#{id} • sans remplaçant confirmé").unwrap()
            }
        }
        Ok(report)
    }
}
