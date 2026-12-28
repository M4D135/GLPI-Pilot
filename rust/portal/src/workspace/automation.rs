//! Explicit desktop scheduling. Never logs on, changes sites or installs a service.
use super::Result;
use crate::schedule;
use chrono::{Datelike, NaiveDateTime, NaiveTime, Timelike};
use serde::{Deserialize, Serialize};
use std::collections::BTreeSet;

const TIME: &str = "Les horaires fixes utilisent HH:mm, séparés par des points-virgules.";
const DAY: &str = "Jours : 1 = lundi à 7 = dimanche, séparés par des virgules.";
const ZONE: &str = "Fuseau Windows inaccessible.";
const FIRST: &str = "La recette commence par une seule extraction sans condition ; elle comporte au maximum 20 étapes.";
const INVALID: &str = "Une étape ou condition de recette n’est pas reconnue.";
const NONE: &str = "Aucun horaire valide dans les huit prochains jours.";
pub const DISABLED: &str =
    "Planification désactivée. Réglez d’abord la collecte dans Sources GLPI.";
pub const UNAVAILABLE: &str = "Cette recette contient des étapes non disponibles en mode natif. Désactivez les étapes autres que extract, quality, archive et alerts. Aucune exécution.";

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Step {
    pub kind: String,
    condition: String,
    minimum_rows: i32,
    pub enabled: bool,
}
impl Step {
    pub fn applies(&self, rows: usize, complete: bool) -> bool {
        self.enabled
            && (self.kind == "extract"
                || rows >= self.minimum_rows as usize
                    && match self.condition.as_str() {
                        "always" => true,
                        "complete" => complete,
                        "incomplete" => !complete,
                        _ => false,
                    })
    }
}
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Policy {
    collect_on_startup: bool,
    pub scheduled_extraction: bool,
    interval_minutes: i32,
    pub run_campaign: bool,
    freshness_hours: i32,
    quiet_start_hour: i32,
    quiet_end_hour: i32,
    quiet_hours: bool,
    automatic_pagination_fallback: bool,
    sso_remember_me: bool,
    sso_profile_menu_navigation: bool,
    sso_automation_max_actions: i32,
    fixed_times: String,
    week_days: String,
    resume_after_reconnect: bool,
    recipe: String,
    recipe_requires_complete: bool,
    failure_alert_threshold: i32,
    pub use_recipe: bool,
    pub steps: Vec<Step>,
}
impl Default for Policy {
    fn default() -> Self {
        Self {
            collect_on_startup: true,
            scheduled_extraction: false,
            interval_minutes: 60,
            run_campaign: false,
            freshness_hours: 24,
            quiet_start_hour: 20,
            quiet_end_hour: 8,
            quiet_hours: true,
            automatic_pagination_fallback: true,
            sso_remember_me: true,
            sso_profile_menu_navigation: true,
            sso_automation_max_actions: 8,
            fixed_times: String::new(),
            week_days: "1,2,3,4,5".into(),
            resume_after_reconnect: true,
            recipe: "extract,quality,enrich,archive,alerts,xlsx".into(),
            recipe_requires_complete: false,
            failure_alert_threshold: 3,
            use_recipe: false,
            steps: ["extract", "quality", "enrich", "archive", "xlsx", "alerts"]
                .into_iter()
                .map(|kind| Step {
                    kind: kind.into(),
                    condition: "always".into(),
                    minimum_rows: 0,
                    enabled: true,
                })
                .collect(),
        }
    }
}
impl Policy {
    pub fn exercise() -> Self {
        let mut p = Self {
            quiet_hours: false,
            use_recipe: true,
            scheduled_extraction: true,
            ..Self::default()
        };
        p.steps
            .retain(|v| matches!(v.kind.as_str(), "extract" | "quality" | "alerts"));
        p
    }
    fn times(&self) -> Result<BTreeSet<NaiveTime>> {
        let parts = self
            .fixed_times
            .split([',', ';', ' '])
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .collect::<Vec<_>>();
        if parts.len() > 24 {
            return Err("Choisissez au maximum 24 horaires par jour.");
        }
        parts
            .into_iter()
            .map(|s| {
                if s.len() != 5
                    || s.as_bytes()[2] != b':'
                    || !s
                        .bytes()
                        .enumerate()
                        .all(|(i, d)| i == 2 || d.is_ascii_digit())
                {
                    return Err(TIME);
                }
                NaiveTime::parse_from_str(s, "%H:%M").map_err(|_| TIME)
            })
            .collect()
    }
    fn days(&self) -> Result<BTreeSet<u32>> {
        let days = self
            .week_days
            .split(',')
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(|s| {
                s.parse::<u32>()
                    .ok()
                    .filter(|n| (1..=7).contains(n))
                    .ok_or(DAY)
            })
            .collect::<Result<BTreeSet<_>>>()?;
        if days.is_empty() {
            return Err("Choisissez au moins un jour de lancement.");
        }
        Ok(days)
    }
    pub fn normalize(mut self) -> Result<Self> {
        self.times()?;
        self.days()?;
        let mut active = self.steps.iter().filter(|s| s.enabled);
        let first = active.next().ok_or(FIRST)?;
        if self.steps.len() > 20
            || first.kind != "extract"
            || first.condition != "always"
            || first.minimum_rows != 0
            || active.any(|s| s.kind == "extract")
        {
            return Err(FIRST);
        }
        for step in &self.steps {
            if !matches!(
                step.kind.as_str(),
                "extract" | "quality" | "enrich" | "archive" | "csv" | "xlsx" | "alerts"
            ) || !matches!(
                step.condition.as_str(),
                "always" | "complete" | "incomplete"
            ) || !(0..=1_000_000).contains(&step.minimum_rows)
            {
                return Err(INVALID);
            }
        }
        if [&self.fixed_times, &self.week_days, &self.recipe]
            .into_iter()
            .any(|s| s.len() > 1024 || s.chars().any(char::is_control))
        {
            return Err(INVALID);
        }
        self.interval_minutes = self.interval_minutes.clamp(5, 10080);
        self.freshness_hours = self.freshness_hours.clamp(1, 720);
        self.quiet_start_hour = self.quiet_start_hour.clamp(0, 23);
        self.quiet_end_hour = self.quiet_end_hour.clamp(0, 23);
        self.failure_alert_threshold = self.failure_alert_threshold.clamp(1, 20);
        self.sso_automation_max_actions = self.sso_automation_max_actions.clamp(0, 12);
        Ok(self)
    }
    pub fn executable(&self) -> Result<()> {
        if self.steps.iter().any(|s| {
            s.enabled
                && !matches!(
                    s.kind.as_str(),
                    "extract" | "quality" | "archive" | "alerts"
                )
        }) {
            return Err(UNAVAILABLE);
        }
        Ok(())
    }
    fn quiet_at(&self, local: NaiveDateTime) -> bool {
        let h = local.hour() as i32;
        let (a, b) = (self.quiet_start_hour, self.quiet_end_hour);
        self.quiet_hours
            && if a < b {
                h >= a && h < b
            } else {
                h >= a || h < b
            }
    }
    pub fn quiet(&self, stamp: i64) -> Result<bool> {
        Ok(self.quiet_at(schedule::local_time(stamp).ok_or(ZONE)?))
    }
    pub fn next(&self, after: i64) -> Result<i64> {
        self.next_in(
            after,
            schedule::local_time(after).ok_or(ZONE)?,
            schedule::fixed,
        )
    }
    fn next_in(
        &self,
        after: i64,
        local: NaiveDateTime,
        convert: impl Fn(NaiveDateTime) -> Result<Option<i64>>,
    ) -> Result<i64> {
        let times = self.times()?;
        if times.is_empty() {
            return after
                .checked_add(i64::from(self.interval_minutes) * 60)
                .ok_or(NONE);
        }
        let days = self.days()?;
        for i in 0..=8 {
            let date = local
                .date()
                .checked_add_days(chrono::Days::new(i))
                .ok_or(NONE)?;
            if !days.contains(&date.weekday().number_from_monday()) {
                continue;
            }
            for &time in &times {
                if let Some(t) = convert(date.and_time(time))?
                    && t > after
                {
                    return Ok(t);
                }
            }
        }
        Err(NONE)
    }
    pub fn summary(&self, now: i64) -> Result<String> {
        let next = if self.scheduled_extraction {
            format!(
                "prochain départ après activation • {}",
                schedule::show(self.next(now)?)
            )
        } else {
            "désactivée".into()
        };
        let mode = if self.use_recipe {
            "recette"
        } else if self.run_campaign {
            "campagne indisponible"
        } else {
            "collecte"
        };
        let quiet = if self.quiet(now)? {
            "période silencieuse"
        } else {
            "hors période silencieuse"
        };
        let actions = self
            .steps
            .iter()
            .filter(|v| v.enabled)
            .map(|v| v.kind.as_str())
            .collect::<Vec<_>>()
            .join(" → ");
        let state = self.executable().err().unwrap_or("Recette disponible.");
        Ok(format!(
            "Planification • {next}\r\nMode • {mode} • {quiet}\r\nÉtapes • {actions}\r\n{state}\r\nActivez explicitement la surveillance dans le volet de collecte. Aucun service en arrière-plan."
        ))
    }
}
pub fn now() -> i64 {
    chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now()).timestamp()
}

#[cfg(test)]
mod tests {
    use super::*;
    use chrono::TimeZone;
    use serde_json::{Value, json};
    #[test]
    fn published_automation_paris_transitions_conditions_and_refusals() {
        let cases: Vec<Value> =
            serde_json::from_str(include_str!("../../../parity/automation.json")).unwrap();
        let paris = chrono_tz::Europe::Paris;
        assert_eq!(cases.len(), 32);
        assert_eq!(json!(Policy::default()), cases[0]["settings"]);
        for (i, c) in cases.iter().enumerate() {
            let policy: Policy = serde_json::from_value(c["settings"].clone()).unwrap();
            let result = policy.normalize();
            if let Some(error) = c["error"].as_str() {
                assert_eq!(result.unwrap_err(), error, "{i}");
                continue;
            }
            let p = result.unwrap();
            assert_eq!(json!(p), c["recipe"]);
            assert_eq!(json!(p.days().unwrap()), c["days"]);
            assert_eq!(
                json!(
                    p.times()
                        .unwrap()
                        .iter()
                        .map(|s| s.format("%H:%M").to_string())
                        .collect::<Vec<_>>()
                ),
                c["times"]
            );
            let at = c["at"].as_i64().unwrap();
            let local = paris.timestamp_opt(at, 0).unwrap().naive_local();
            assert_eq!(p.quiet_at(local), c["quiet"]);
            let due = p
                .next_in(at, local, |t| {
                    Ok(paris
                        .from_local_datetime(&t)
                        .latest()
                        .map(|d| d.timestamp()))
                })
                .unwrap();
            assert_eq!(due, c["due"].as_i64().unwrap(), "case {i}");
            let mut rows = Vec::new();
            for full in [false, true] {
                for n in [0, 2, 3] {
                    rows.push(
                        p.steps
                            .iter()
                            .map(|v| v.applies(n, full))
                            .collect::<Vec<_>>(),
                    )
                }
            }
            assert_eq!(json!(rows), c["steps"]);
        }
    }
    #[test]
    fn windows_fixed_time_and_no_silent_fallback() {
        let p = Policy {
            fixed_times: "12:20".into(),
            week_days: "1,2,3,4,5,6,7".into(),
            ..Policy::default()
        };
        let stamp = schedule::parse("2030-01-15 12:20").unwrap();
        assert_eq!(
            p.next(stamp).unwrap(),
            schedule::parse("2030-01-16 12:20").unwrap()
        );
        assert_eq!(p.executable(), Err(UNAVAILABLE));
        assert_eq!(Policy::default().next(stamp), Ok(stamp + 3600));
    }
}
