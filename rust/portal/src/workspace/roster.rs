//! Per-site, per-register resource preferences. These records never enter the team outbox.
mod calendar;
mod identity;
use super::*;
use crate::document::hash;
use chrono::{Datelike, NaiveDate};
pub(crate) use identity::People;
use std::collections::{BTreeMap, BTreeSet};
const BAD: &str = "Vérifiez la ressource, le fuseau, les plages de présence et les capacités.";
const STALE: &str = "Version des ressources modifiée. Rechargez la liste.";
const MISSING: &str = "Choisissez la clé exacte d’une ressource active.";
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Period {
    day: u8,
    start_minute: u16,
    end_minute: u16,
    capacity_minutes: Option<u16>,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Capacity {
    date: String,
    morning_minutes: Option<u16>,
    afternoon_minutes: Option<u16>,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Resource {
    key: String,
    label: String,
    time_zone_id: String,
    active: bool,
    #[serde(default)]
    team_keys: Vec<String>,
    #[serde(default)]
    work_periods: Vec<Period>,
    #[serde(default)]
    capacity_days: Vec<Capacity>,
}
fn text(s: &str, n: usize) -> bool {
    !s.trim().is_empty()
        && s.trim() == s
        && s.encode_utf16().count() <= n
        && !s.chars().any(char::is_control)
}
impl Resource {
    fn id(&self) -> String {
        hash(format!("calendar-resource:{}", self.key))[..32].to_owned()
    }
    fn check(&self) -> Result<()> {
        if !text(&self.key, 500)
            // GLPI's structured identity may be « Nom, Prénom ».
            || self.key.contains(';')
            || !text(&self.label, 300)
            || self.team_keys.len() > 100
            || self.team_keys.iter().any(|k| !text(k, 500))
            || self.work_periods.len() > 28
            || self.capacity_days.len() > 732
            || self.time_zone_id != "Romance Standard Time"
                && self.time_zone_id.parse::<chrono_tz::Tz>().is_err()
        {
            return Err(BAD);
        }
        let mut periods = self.work_periods.iter().collect::<Vec<_>>();
        periods.sort_by_key(|p| (p.day, p.start_minute));
        let mut prev = (0, 0);
        for p in periods {
            if !(1..=7).contains(&p.day)
                || p.end_minute > 1440
                || p.start_minute >= p.end_minute
                || p.capacity_minutes
                    .is_some_and(|m| m > p.end_minute - p.start_minute)
                || prev.0 == p.day && prev.1 > p.start_minute
            {
                return Err(BAD);
            }
            prev = (p.day, p.end_minute)
        }
        let mut seen = BTreeSet::new();
        for d in &self.capacity_days {
            let date = NaiveDate::parse_from_str(&d.date, "%Y-%m-%d").map_err(|_| BAD)?;
            if date.to_string() != d.date
                || !(2000..=2100).contains(&date.year())
                || !seen.insert(date)
                || d.morning_minutes.is_none() && d.afternoon_minutes.is_none()
                || d.morning_minutes
                    .max(d.afternoon_minutes)
                    .is_some_and(|m| m > 720)
            {
                return Err(BAD);
            }
        }
        Ok(())
    }
}
#[derive(Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Roster {
    scope: String,
    revision: u64,
    personal: Option<String>,
    people: BTreeMap<String, Resource>,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    calendar_revisions: BTreeMap<String, u64>,
}
/// Minute ranges on a single local date. A daily exception supersedes the
/// whole capacity of any period intersecting it, without guessing a split.
#[derive(Default)]
pub(crate) struct Presence {
    declared: bool,
    periods: Vec<(i64, i64)>,
    limits: Vec<(i64, i64, i64)>,
}
impl Presence {
    pub(crate) fn accepts(&self, start: i64, end: i64, work: &[(i64, i64)]) -> bool {
        let overlap = |a: i64, b: i64, c: i64, d: i64| (b.min(d) - a.max(c)).max(0);
        if self.declared
            && self
                .periods
                .iter()
                .map(|&(a, b)| overlap(a, b, start, end))
                .sum::<i64>()
                < end - start
        {
            return false;
        }
        self.limits.iter().all(|&(a, b, cap)| {
            let proposed = overlap(a, b, start, end);
            proposed == 0
                || proposed + work.iter().map(|&(x, y)| overlap(a, b, x, y)).sum::<i64>() <= cap
        })
    }
    pub(crate) fn weekend(&self) -> bool {
        !self.periods.is_empty()
    }
}
impl Roster {
    pub(crate) fn presence(
        &self,
        who: &str,
        d: NaiveDate,
        tz: chrono_tz::Tz,
    ) -> Result<Option<Presence>> {
        let Some(p) = self.people.get(who) else {
            return Ok(None);
        };
        if !p.active {
            return Err(MISSING);
        }
        let zone = if p.time_zone_id == "Romance Standard Time" {
            chrono_tz::Europe::Paris
        } else {
            p.time_zone_id.parse().map_err(|_| BAD)?
        };
        if tz != zone {
            return Err("Utilisez le fuseau de la ressource pour chercher des créneaux.");
        }
        let mut rule = Presence {
            declared: !p.work_periods.is_empty(),
            ..Default::default()
        };
        let date = d.to_string();
        let change = p.capacity_days.iter().find(|c| c.date == date);
        let am = change.and_then(|c| c.morning_minutes);
        let pm = change.and_then(|c| c.afternoon_minutes);
        if let Some(cap) = am {
            rule.limits.push((0, 720, cap.into()))
        }
        if let Some(cap) = pm {
            rule.limits.push((720, 1440, cap.into()))
        }
        for period in p
            .work_periods
            .iter()
            .filter(|x| u32::from(x.day) == d.weekday().number_from_monday())
        {
            let a = i64::from(period.start_minute);
            let b = i64::from(period.end_minute);
            rule.periods.push((a, b));
            if a < 720 && am.is_some() || b > 720 && pm.is_some() {
                continue;
            }
            if let Some(cap) = period.capacity_minutes {
                rule.limits.push((a, b, cap.into()))
            }
        }
        Ok(Some(rule))
    }
}

impl Roster {
    pub fn help(op: usize) -> &'static str {
        match op {
            41..=45 => identity::help(op),
            37 => {
                "Ressources locales de ce registre. Clé facultative pour recharger la fiche dans la zone de saisie. Les plages et capacités sont déclaratives."
            }
            38 => {
                r#"Première ligne • révision de la liste locale (0 au départ). Deuxième ligne • fiche JSON. Rechargez une fiche avant de la remplacer. Exemple
{"key":"Alice","label":"Alice","active":true,"timeZoneId":"Europe/Paris","workPeriods":[{"day":1,"startMinute":480,"endMinute":720,"capacityMinutes":180}]}"#
            }
            39 => {
                "Révision de la liste;clé active • choisir mon identité locale pour les rappels. Une clé vide efface le choix."
            }
            _ => {
                "Mes rappels du registre local • 2026-10-01;2026-10-31;Europe/Paris. Aucune notification envoyée."
            }
        }
    }
    pub fn personal(&self) -> Result<&str> {
        self.personal
            .as_deref()
            .filter(|k| self.people.get(*k).is_some_and(|p| p.active))
            .ok_or(MISSING)
    }
    pub fn form(&self, k: &str) -> Result<String> {
        let row = self.people.get(k).ok_or(MISSING)?;
        Ok(format!(
            "{}\r\n{}",
            self.revision,
            serde_json::to_string(row).map_err(|_| BAD)?
        ))
    }
    pub fn summary(&self) -> String {
        let mut s = format!(
            "Ressources locales • révision {} • {} fiches • mon identité • {}",
            self.revision,
            self.people.len(),
            self.personal().unwrap_or("aucune")
        );
        for (k, v) in &self.people {
            if s.len() > 46_000 {
                s.push_str("\r\nListe tronquée. Utilisez la clé exacte.");
                break;
            }
            s.push_str(&format!(
                "\r\n{k} • {} • {} • {} • {} plage(s) • {} exception(s)",
                v.label,
                v.time_zone_id,
                if v.active { "active" } else { "inactive" },
                v.work_periods.len(),
                v.capacity_days.len()
            ))
        }
        s
    }
    pub fn update(&mut self, op: usize, input: &str) -> Result<String> {
        let (rev, raw) = input
            .split_once(if op == 38 { '\n' } else { ';' })
            .ok_or(BAD)?;
        if rev.trim().parse() != Ok(self.revision) {
            return Err(STALE);
        }
        let raw = raw.trim();
        let msg = match op {
            38 => {
                let r: Resource = serde_json::from_str(raw).map_err(|_| BAD)?;
                // Retain the old text-command restriction on comma-delimited input.
                if r.key.contains(',') {
                    return Err(BAD);
                }
                r.check()?;
                let exists = self.people.contains_key(&r.key);
                if self.people.len() >= 2000 && !exists {
                    return Err(BAD);
                }
                let action = if exists {
                    "Remplacer la fiche locale"
                } else {
                    "Créer une fiche locale"
                };
                let msg = format!(
                    "{action} • {} • {} • {} ?\n{} • {} • {} plage(s) • {} exception(s).",
                    r.key,
                    r.label,
                    r.id(),
                    r.time_zone_id,
                    if r.active { "active" } else { "inactive" },
                    r.work_periods.len(),
                    r.capacity_days.len()
                );
                if !r.active && self.personal.as_ref() == Some(&r.key) {
                    return Err("Retirez d’abord le choix de votre identité.");
                }
                if let Some(rev) = self.calendar_revisions.get_mut(&r.key) {
                    *rev = rev.checked_add(1).ok_or(BAD)?;
                }
                self.people.insert(r.key.clone(), r);
                msg
            }
            39 if raw.is_empty() => {
                self.personal = None;
                "Effacer mon identité locale ?".into()
            }
            39 if self.people.get(raw).is_some_and(|p| p.active) => {
                self.personal = Some(raw.into());
                format!("Utiliser {raw} pour mes rappels ?")
            }
            _ => return Err(MISSING),
        };
        self.revision = self.revision.checked_add(1).ok_or(BAD)?;
        Ok(msg)
    }
}
impl Store {
    fn roster_path(&self, role: Role) -> Result<(String, PathBuf)> {
        require(role, false)?;
        let identity = &self.data.cache.identity;
        if identity.is_empty() {
            return Err("Associez un registre partagé.");
        }
        let key = hash(format!("{}\n{identity}", self.data.site));
        Ok((key.clone(), self.root.join(format!("agenda-{key}.v1"))))
    }
    pub fn roster(&self, role: Role) -> Result<Roster> {
        let (scope, path) = self.roster_path(role)?;
        Self::read_roster(scope, path)
    }
    fn read_roster(scope: String, path: PathBuf) -> Result<Roster> {
        if !path.try_exists().map_err(|_| IO)? {
            return Ok(Roster {
                scope,
                ..Default::default()
            });
        }
        let r: Roster = decode(&path)?;
        if r.scope != scope
            || r.people.len() > 2000
            || r.calendar_revisions
                .iter()
                .any(|(key, n)| *n == 0 || !r.people.contains_key(key))
            || r.personal.is_some() && r.calendar_personal().is_err()
        {
            return Err(BAD);
        }
        for (k, v) in &r.people {
            if k != &v.key {
                return Err(BAD);
            }
            v.check()?
        }
        Ok(r)
    }
    pub fn save_roster(&self, role: Role, r: &Roster) -> Result<()> {
        let (scope, path) = self.roster_path(role)?;
        if scope != r.scope || self.roster(role)?.revision.checked_add(1) != Some(r.revision) {
            return Err(STALE);
        }
        let bytes = sealed(r)?;
        if bytes.len() > 16 * 1024 * 1024 {
            return Err(BAD);
        }
        team::write(&path, &bytes, true)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn resources_validation_ids_and_personal_scope() {
        let fixture: serde_json::Value =
            serde_json::from_str(include_str!("../../../parity/agenda.json")).unwrap();
        let cases = fixture["resources"].as_array().unwrap();
        assert_eq!(cases.len(), 10);
        for case in cases {
            let r: Resource = serde_json::from_value(case["item"].clone()).unwrap();
            assert_eq!(r.check().is_ok(), case["valid"].as_bool().unwrap());
            assert_eq!(r.id(), case["id"]);
        }
        let root = std::env::temp_dir().join(format!("GLPI agenda {}", team::guid().unwrap()));
        std::fs::create_dir(&root).unwrap();
        {
            let mut store = Store::open(&root, "https://one.example/", Role::Tech).unwrap();
            assert!(store.roster(Role::Tech).is_err());
            store.data.cache.identity = "team1".into();
            let mut r = store.roster(Role::Tech).unwrap();
            let input = format!("0\n{}", cases[0]["item"]);
            r.update(38, &input).unwrap();
            assert!(r.update(38, &input).is_err());
            assert!(store.save_roster(Role::User, &r).is_err());
            store.save_roster(Role::Tech, &r).unwrap();
            assert!(store.save_roster(Role::Tech, &r).is_err());
            assert!(r.update(39, "1;missing").is_err());
            r.update(39, "1;alice").unwrap();
            store.save_roster(Role::Tech, &r).unwrap();
            assert_eq!(
                store.roster(Role::Tech).unwrap().personal().unwrap(),
                "alice"
            );
            assert!(r.form("alice").unwrap().starts_with("2\r\n"));
            store.data.cache.identity = "team2".into();
            assert!(store.roster(Role::Tech).unwrap().personal().is_err());
            assert!(store.save_roster(Role::Tech, &r).is_err());
            assert!(store.data.cache.pending.is_empty());
        }
        std::fs::remove_dir_all(root).unwrap()
    }
}
