//! Local rules from WorkingDays and InterventionCalendarService. Recurrences yield
//! original wall-clock starts. The host resolves each against its actual time zone.

use chrono::{
    DateTime, Datelike, Days, MappedLocalTime, Months, NaiveDate, NaiveDateTime, Offset, TimeDelta,
    TimeZone, Utc, Weekday,
};
use serde::{Deserialize, Serialize};
use std::cmp::Reverse;
use std::collections::HashSet;

/// Anonymous Gregorian algorithm (Meeus, Jones, Butcher) within the DateOnly domain.
pub fn easter(year: i32) -> Option<NaiveDate> {
    if !(1..=9999).contains(&year) {
        return None;
    }
    let (a, b, c) = (year % 19, year / 100, year % 100);
    let (d, e, g) = (b / 4, b % 4, (8 * b + 13) / 25);
    let h = (19 * a + b - d - g + 15) % 30;
    let (i, k) = (c / 4, c % 4);
    let l = (32 + 2 * e + 2 * i - h - k) % 7;
    let m = (a + 11 * h + 22 * l) / 451;
    let sum = (h + l - 7 * m + 114) as u32;
    NaiveDate::from_ymd_opt(year, sum / 31, sum % 31 + 1)
}

/// Metropolitan French calendar as defined by GLPI-Pilot. Fixed dates take precedence.
pub fn holiday(day: NaiveDate) -> Option<&'static str> {
    let sunday = easter(day.year())?;
    match (day.month(), day.day()) {
        (1, 1) => Some("Jour de l’an"),
        (5, 1) => Some("Fête du travail"),
        (5, 8) => Some("8 mai"),
        (7, 14) => Some("Fête nationale"),
        (8, 15) => Some("Assomption"),
        (11, 1) => Some("Toussaint"),
        (11, 11) => Some("11 novembre"),
        (12, 25) => Some("Noël"),
        _ => match (day - sunday).num_days() {
            1 => Some("Lundi de Pâques"),
            39 => Some("Ascension"),
            50 => Some("Lundi de Pentecôte"),
            _ => None,
        },
    }
}

pub fn is_weekend(day: NaiveDate) -> bool {
    matches!(day.weekday(), Weekday::Sat | Weekday::Sun)
}

/// SuggestSlots demotes a holiday even with confirmed presence. The warning never
/// prevents proposing the slot when it is the only one available.
pub fn off_day_warning(
    day: NaiveDate,
    assigned: bool,
    unknown_availability: bool,
) -> Option<String> {
    if let Some(name) = holiday(day) {
        return Some(format!("Jour férié : {name}."));
    }
    (is_weekend(day) && (!assigned || unknown_availability))
        .then(|| "Week-end, sans présence déclarée.".into())
}

const LOCAL: &str = "%Y-%m-%dT%H:%M";
const INVALID_RULE: &str =
    "Récurrence invalide : fréquence, intervalle, jours, nombre ou date de fin à vérifier.";

pub fn format_local(value: NaiveDateTime) -> String {
    value.format(LOCAL).to_string()
}

pub fn parse_local(value: &str) -> Result<NaiveDateTime, &'static str> {
    NaiveDateTime::parse_from_str(value, LOCAL)
        .ok()
        .filter(|t| (2000..=2100).contains(&t.year()) && format_local(*t) == value)
        .ok_or("L’horaire doit être une date locale entre 2000 et 2100 au format AAAA-MM-JJTHH:mm.")
}

/// Obtain the zone from the host. A stored summer offset must not override ordinary
/// winter time, and an ambiguous time requires an explicit matching offset.
pub fn resolve_local<T: TimeZone>(
    local: NaiveDateTime,
    zone: &T,
    ambiguous_offset_minutes: Option<i32>,
) -> Result<DateTime<Utc>, &'static str> {
    resolve_choice(zone.from_local_datetime(&local), ambiguous_offset_minutes)
}

fn resolve_choice<T: TimeZone>(
    choices: MappedLocalTime<DateTime<T>>,
    minutes: Option<i32>,
) -> Result<DateTime<Utc>, &'static str> {
    match choices {
        MappedLocalTime::None => Err("Cet horaire n’existe pas dans ce fuseau."),
        MappedLocalTime::Single(time) => Ok(time.to_utc()),
        MappedLocalTime::Ambiguous(first, second) => [first, second]
            .into_iter()
            .find(|time| {
                Some(time.offset().fix().local_minus_utc())
                    == minutes.and_then(|m| m.checked_mul(60))
            })
            .map(|time| time.to_utc())
            .ok_or("Cet horaire apparaît deux fois. Précisez son décalage UTC en minutes."),
    }
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Deserialize, Serialize)]
#[serde(rename_all = "lowercase")]
pub enum Frequency {
    Daily,
    #[default]
    Weekly,
    Monthly,
}

/// Wire names and defaults of CalendarRecurrence.
#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Recurrence {
    pub frequency: Frequency,
    pub interval: u32,
    pub week_days: Vec<u32>,
    pub until: String,
    pub count: Option<usize>,
}

impl Default for Recurrence {
    fn default() -> Self {
        Self {
            frequency: Frequency::Weekly,
            interval: 1,
            week_days: vec![],
            until: String::new(),
            count: None,
        }
    }
}

impl Recurrence {
    fn validate(&self, anchor: NaiveDate) -> Result<NaiveDate, &'static str> {
        if !(1..=366).contains(&self.interval)
            || self.count.is_some_and(|n| !(1..=10_000).contains(&n))
        {
            return Err(INVALID_RULE);
        }
        let mut seen = [false; 7];
        for &day in &self.week_days {
            if !(1..=7).contains(&day) || std::mem::replace(&mut seen[day as usize - 1], true) {
                return Err(INVALID_RULE);
            }
        }
        if !self.week_days.is_empty() {
            if self.frequency != Frequency::Weekly {
                return Err(
                    "Les jours de semaine s’appliquent uniquement à une récurrence hebdomadaire.",
                );
            }
            if !self
                .week_days
                .contains(&anchor.weekday().number_from_monday())
            {
                return Err(
                    "Le jour de la première intervention doit faire partie des jours de la récurrence hebdomadaire.",
                );
            }
        }
        if self.until.is_empty() {
            return Ok(NaiveDate::from_ymd_opt(2100, 12, 31).unwrap());
        }
        NaiveDate::parse_from_str(&self.until, "%Y-%m-%d")
            .ok()
            .filter(|day| day.to_string() == self.until && *day >= anchor && day.year() <= 2100)
            .ok_or(INVALID_RULE)
    }
}

/// Inclusive local upper bound, before exceptions, cancellations and conversion to UTC.
/// Enumerate before filtering by the visible window so the original ordinal stays stable.
pub fn starts(
    start_local: &str,
    rule: Option<&Recurrence>,
    through: NaiveDateTime,
) -> Result<Box<dyn Iterator<Item = NaiveDateTime>>, &'static str> {
    let start = parse_local(start_local)?;
    let Some(rule) = rule else {
        return Ok(Box::new(
            std::iter::once(start).filter(move |s| *s <= through),
        ));
    };
    let last = rule.validate(start.date())?;
    let end = through.min(last.and_hms_opt(23, 59, 0).unwrap());
    let limit = rule.count.unwrap_or(usize::MAX);
    let interval = rule.interval;

    if rule.frequency == Frequency::Monthly {
        // Step on the first of each month. AddMonths on the 31st would clamp
        // to February's last day and shift every subsequent intervention.
        let first = start.with_day(1).unwrap();
        let months = std::iter::successors(Some(first), move |t| {
            t.checked_add_months(Months::new(interval))
        });
        return Ok(Box::new(
            months
                .take_while(move |t| *t <= end)
                .filter_map(move |first| first.with_day(start.day()))
                .take_while(move |t| *t <= end)
                .take(limit),
        ));
    }

    let weekly = rule.frequency == Frequency::Weekly;
    let stride = Days::new(if weekly { 1 } else { u64::from(interval) });
    let monday = start.date() - Days::new(u64::from(start.weekday().num_days_from_monday()));
    let mut days = rule.week_days.clone();
    if days.is_empty() {
        days.push(start.weekday().number_from_monday());
    }
    let candidates = std::iter::successors(Some(start), move |t| t.checked_add_days(stride));
    Ok(Box::new(
        candidates
            .take_while(move |t| *t <= end)
            .filter(move |t| {
                !weekly
                    || days.contains(&t.weekday().number_from_monday())
                        && (t.date() - monday).num_weeks() % i64::from(interval) == 0
            })
            .take(limit),
    ))
}

/// The fields needed by the constraints engine after local times have been resolved.
/// Ticket keys include the installation. Distinct GLPI sites may use the same number.
#[derive(Clone, Copy)]
pub struct Occurrence<'a> {
    pub key: &'a str,
    pub kind: &'a str,
    pub state: &'a str,
    pub participants: &'a [&'a str],
    pub tickets: &'a [&'a str],
    pub site_id: &'a str,
    pub start_utc: DateTime<Utc>,
    pub end_utc: DateTime<Utc>,
}

#[derive(Debug, Default, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct CalendarSummary {
    pub interventions: usize,
    pub unavailabilities: usize,
    pub completed: usize,
    pub cancelled: usize,
    pub unassigned: usize,
    pub linked_tickets: usize,
    pub intervention_hours: f64,
    pub person_hours: f64,
    pub unavailability_hours: f64,
}

pub fn summarize(occurrences: &[Occurrence<'_>]) -> CalendarSummary {
    let mut summary = CalendarSummary::default();
    let (mut seen, mut tickets) = (HashSet::new(), HashSet::new());
    let (mut work, mut people, mut unavailable) = (0.0, 0.0, 0.0);
    for item in occurrences {
        if !seen.insert(item.key) {
            continue;
        }
        if item.state == "cancelled" {
            summary.cancelled += 1;
            continue;
        }
        let minutes = (item.end_utc - item.start_utc).as_seconds_f64() / 60.0;
        if item.kind == "unavailability" {
            summary.unavailabilities += 1;
            unavailable += minutes;
            continue;
        }
        summary.interventions += 1;
        summary.completed += usize::from(item.state == "done");
        summary.unassigned += usize::from(item.participants.is_empty());
        tickets.extend(item.tickets.iter().copied());
        work += minutes;
        people += minutes * item.participants.iter().collect::<HashSet<_>>().len() as f64;
    }
    summary.linked_tickets = tickets.len();
    summary.intervention_hours = work / 60.0;
    summary.person_hours = people / 60.0;
    summary.unavailability_hours = unavailable / 60.0;
    summary
}

/// A candidate already cleared by the host's overlap, resource and skill checks.
/// Each remaining informational conflict carries its kind and its displayed message.
pub struct EligibleSlot<'a> {
    pub start_local: NaiveDateTime,
    pub occurrence: Occurrence<'a>,
    pub information: &'a [(&'a str, &'a str)],
}

pub struct RankedSlot {
    pub index: usize,
    pub score: i32,
    pub warnings: Vec<String>,
    pub reasons: Vec<&'static str>,
}

/// The final scoring and selection stage of SuggestSlots. Closeness to the requested
/// hour uses local time, but travel and separation use actual elapsed time.
pub fn rank_slots(
    requested: NaiveDateTime,
    candidates: &[EligibleSlot<'_>],
    existing: &[Occurrence<'_>],
    maximum: usize,
) -> Result<Vec<RankedSlot>, &'static str> {
    if !(1..=50).contains(&maximum) {
        return Err("Choisissez entre 1 et 50 créneaux.");
    }
    let mut ranked = Vec::new();
    for (index, slot) in candidates.iter().enumerate() {
        let item = slot.occurrence;
        let assigned = !item.participants.is_empty();
        let unknown = slot
            .information
            .iter()
            .any(|(kind, _)| *kind == "unknownAvailability");
        let mut messages = HashSet::new();
        let mut warnings: Vec<_> = slot
            .information
            .iter()
            .filter(|(_, message)| messages.insert(*message))
            .map(|(_, message)| message.to_string())
            .collect();
        if !assigned {
            warnings
                .push("Aucun technicien affecté : les disponibilités restent à vérifier.".into());
        }
        let warning = off_day_warning(slot.start_local.date(), assigned, unknown);
        let off = warning.is_some();
        warnings.extend(warning);
        let mut reasons = vec!["Aucun chevauchement avec les réservations connues."];
        let mut score = if warnings.is_empty() {
            reasons.push("Créneau inclus dans les plages de présence déclarées.");
            100
        } else {
            60
        };
        let near = !item.site_id.is_empty()
            && existing.iter().any(|visit| {
                visit.state != "cancelled"
                    && visit.site_id == item.site_id
                    && visit
                        .participants
                        .iter()
                        .any(|key| item.participants.contains(key))
                    && (visit.end_utc - item.start_utc)
                        .abs()
                        .min((visit.start_utc - item.end_utc).abs())
                        <= TimeDelta::minutes(90)
            });
        if near {
            score += 20;
            reasons.push(
                "Déjà sur place ce jour-là : une intervention proche est prévue sur ce site.",
            );
        }
        let same_site = near && !off;
        let order = (
            off,
            !same_site,
            (slot.start_local - requested).abs(),
            Reverse(score),
            item.start_utc,
        );
        ranked.push((
            order,
            same_site,
            RankedSlot {
                index,
                score,
                warnings,
                reasons,
            },
        ));
    }
    ranked.sort_by_key(|row| row.0);
    let mut nearby = 0;
    let mut selected: Vec<RankedSlot> = Vec::new();
    for (_, same_site, slot) in ranked {
        let start = candidates[slot.index].occurrence.start_utc;
        if same_site && nearby == 2
            || selected.iter().any(|s| {
                (candidates[s.index].occurrence.start_utc - start).abs() < TimeDelta::minutes(30)
            })
        {
            continue;
        }
        nearby += usize::from(same_site);
        selected.push(slot);
        if selected.len() == maximum {
            break;
        }
    }
    Ok(selected)
}

#[cfg(test)]
mod tests {
    use super::*;
    use chrono::FixedOffset;

    fn date(year: i32, month: u32, day: u32) -> NaiveDate {
        NaiveDate::from_ymd_opt(year, month, day).unwrap()
    }

    fn local(value: &str) -> NaiveDateTime {
        parse_local(value).unwrap()
    }

    fn visit(start: &str) -> Occurrence<'static> {
        let start_utc = local(start).and_utc();
        Occurrence {
            key: "visite",
            kind: "intervention",
            state: "planned",
            participants: &["a"],
            tickets: &[],
            site_id: "site-a",
            start_utc,
            end_utc: start_utc + TimeDelta::hours(1),
        }
    }

    #[test]
    fn joint_visit_counts_people_once_and_keeps_distinct_ticket_installations() {
        let mut work = visit("2026-10-26T08:00");
        work.end_utc += TimeDelta::minutes(30);
        work.participants = &["a", "b", "a"];
        work.tickets = &["site-a:1", "site-b:1", "site-a:2", "site-a:1"];
        work.state = "done";
        let absence = Occurrence {
            key: "indisponibilité",
            kind: "unavailability",
            ..work
        };
        let cancelled = Occurrence {
            key: "annulation",
            state: "cancelled",
            ..work
        };
        let free = Occurrence {
            key: "libre",
            participants: &[],
            ..visit("2026-10-26T10:00")
        };
        let sum = summarize(&[work, work, absence, cancelled, free]);
        assert_eq!(
            (sum.interventions, sum.unassigned, sum.unavailabilities),
            (2, 1, 1)
        );
        assert_eq!(
            (sum.completed, sum.cancelled, sum.linked_tickets),
            (1, 1, 3)
        );
        assert_eq!(
            (
                sum.intervention_hours,
                sum.person_hours,
                sum.unavailability_hours
            ),
            (2.5, 3.0, 1.5)
        );
    }

    fn slot(at: &str) -> EligibleSlot<'static> {
        EligibleSlot {
            start_local: local(at),
            occurrence: visit(at),
            information: &[],
        }
    }

    #[test]
    fn two_nearby_visits_come_first_then_the_requested_hour_then_the_holiday() {
        let existing = visit("2026-11-12T14:00");
        let slots = [
            slot("2026-11-09T09:00"),
            slot("2026-11-11T09:00"),
            slot("2026-11-12T11:30"),
            slot("2026-11-12T11:45"),
            slot("2026-11-12T12:00"),
            slot("2026-11-12T13:00"),
            slot("2026-11-12T11:29"),
        ];
        let ranked = rank_slots(slots[0].start_local, &slots, &[existing], 6).unwrap();
        assert_eq!(
            ranked.iter().map(|s| s.index).collect::<Vec<_>>(),
            [2, 4, 0, 1]
        );
        assert_eq!(ranked[0].score, 120);
        assert!(
            ranked[1]
                .reasons
                .iter()
                .any(|text| text.starts_with("Déjà sur place"))
        );
        assert_eq!(ranked[3].warnings, ["Jour férié : 11 novembre."]);
    }

    #[test]
    fn unknown_presence_warns_once_and_a_cancelled_visit_adds_no_priority() {
        let mut saturday = slot("2026-11-14T09:00");
        saturday.information = &[
            ("unknownAvailability", "À vérifier."),
            ("unknownAvailability", "À vérifier."),
        ];
        let requested = saturday.start_local;
        let cancelled = Occurrence {
            state: "cancelled",
            ..visit("2026-11-14T10:00")
        };
        let slots = [saturday, slot("2026-11-16T08:00")];
        let ranked = rank_slots(requested, &slots, &[cancelled], 2).unwrap();
        assert_eq!(ranked[0].index, 1);
        assert_eq!(ranked[1].warnings.len(), 2);
        assert_eq!(ranked[1].score, 60);
        assert!(rank_slots(requested, &slots, &[], 0).is_err());
        assert!(rank_slots(requested, &slots, &[], 51).is_err());
    }

    #[test]
    fn fixed_holidays_and_an_ascension_collision() {
        for (month, day, label) in [
            (1, 1, "Jour de l’an"),
            (5, 1, "Fête du travail"),
            (5, 8, "8 mai"),
            (7, 14, "Fête nationale"),
            (8, 15, "Assomption"),
            (11, 1, "Toussaint"),
            (11, 11, "11 novembre"),
            (12, 25, "Noël"),
        ] {
            assert_eq!(holiday(date(2026, month, day)), Some(label));
        }
        let ascension = easter(2008).unwrap() + Days::new(39);
        assert_eq!(ascension, date(2008, 5, 1));
        assert_eq!(holiday(ascension), Some("Fête du travail"));
    }

    #[test]
    fn movable_holidays_match_calendar_checks_and_extreme_easters() {
        assert_eq!(holiday(date(2026, 4, 6)), Some("Lundi de Pâques"));
        assert_eq!(holiday(date(2026, 5, 14)), Some("Ascension"));
        assert_eq!(holiday(date(2027, 5, 17)), Some("Lundi de Pentecôte"));
        assert_eq!(holiday(date(2026, 11, 12)), None);
        assert_eq!(holiday(date(2026, 4, 5)), None);
        assert_eq!(easter(1818), Some(date(1818, 3, 22)));
        assert_eq!(easter(1943), Some(date(1943, 4, 25)));
        assert_eq!(easter(0), None);
        assert_eq!(easter(10000), None);
        for year in 1..=9999 {
            let sunday = easter(year).unwrap();
            assert_eq!(sunday.weekday(), Weekday::Sun);
            assert!((date(year, 3, 22)..=date(year, 4, 25)).contains(&sunday));
        }
    }

    #[test]
    fn only_a_declared_weekend_can_avoid_the_warning() {
        let saturday = date(2026, 11, 14);
        assert!(is_weekend(saturday));
        assert!(is_weekend(date(2026, 11, 15)));
        assert!(!is_weekend(date(2026, 11, 16)));
        assert!(off_day_warning(saturday, true, false).is_none());
        assert!(off_day_warning(saturday, true, true).is_some());
        assert!(off_day_warning(saturday, false, false).is_some());
        assert!(off_day_warning(date(2026, 11, 16), false, true).is_none());
        assert_eq!(
            off_day_warning(date(2026, 11, 11), true, false).as_deref(),
            Some("Jour férié : 11 novembre.")
        );
        assert_eq!(
            off_day_warning(date(2026, 8, 15), false, true).as_deref(),
            Some("Jour férié : Assomption.")
        );
    }

    #[test]
    fn local_format_is_strict_and_bounded() {
        for value in ["2000-01-01T00:00", "2000-02-29T23:59", "2100-12-31T23:59"] {
            assert_eq!(format_local(local(value)), value);
        }
        for value in [
            "1999-12-31T23:59",
            "2101-01-01T00:00",
            "2100-02-29T00:00",
            "2026-1-12T10:00",
            "2026-10-12T7:00",
            "2026-10-12T07:00Z",
            "2026-10-12T07:00:00",
            "2026-10-12T24:00",
        ] {
            assert!(parse_local(value).is_err(), "{value}");
        }
    }

    #[test]
    fn nonexistent_ambiguous_and_normal_local_times() {
        let winter = FixedOffset::east_opt(3600).unwrap();
        let summer = FixedOffset::east_opt(7200).unwrap();
        let repeated = |time| {
            MappedLocalTime::Ambiguous(
                summer.from_local_datetime(&time).unwrap(),
                winter.from_local_datetime(&time).unwrap(),
            )
        };
        let earlier = repeated(local("2026-10-25T02:15"));
        let later = repeated(local("2026-10-25T02:45"));
        assert!(resolve_choice::<FixedOffset>(MappedLocalTime::None, Some(60)).is_err());
        assert!(resolve_choice(earlier, None).is_err());
        assert!(resolve_choice(earlier, Some(0)).is_err());
        assert_eq!(
            (resolve_choice(later, Some(60)).unwrap()
                - resolve_choice(earlier, Some(120)).unwrap())
            .num_minutes(),
            90
        );
        assert_eq!(
            (resolve_choice(earlier, Some(60)).unwrap()
                - resolve_choice(later, Some(120)).unwrap())
            .num_minutes(),
            30
        );
        let ordinary = local("2026-10-26T09:00");
        assert_eq!(
            resolve_local(ordinary, &winter, Some(120))
                .unwrap()
                .naive_utc(),
            local("2026-10-26T08:00")
        );
    }

    fn schedule(anchor: &str, rule: &str, through: &str) -> Vec<String> {
        let rule = serde_json::from_str::<Recurrence>(rule).unwrap();
        starts(anchor, Some(&rule), local(through))
            .unwrap()
            .map(format_local)
            .collect()
    }

    #[test]
    fn recurring_weekdays_follow_the_anchor_monday_across_the_year_boundary() {
        let once = schedule(
            "2026-10-26T09:00",
            r#"{"weekDays":[1,3],"count":4}"#,
            "2026-12-01T00:00",
        );
        assert_eq!(
            once,
            [
                "2026-10-26T09:00",
                "2026-10-28T09:00",
                "2026-11-02T09:00",
                "2026-11-04T09:00"
            ]
        );
        let twice = schedule(
            "2026-10-26T09:00",
            r#"{"weekDays":[1,3],"interval":2,"count":3}"#,
            "2026-12-01T00:00",
        );
        assert_eq!(twice[2], "2026-11-09T09:00");
        let sunday = schedule(
            "2026-12-27T09:00",
            r#"{"weekDays":[1,7],"interval":2}"#,
            "2027-01-05T00:00",
        );
        assert_eq!(sunday, ["2026-12-27T09:00", "2027-01-04T09:00"]);
    }

    #[test]
    fn monthly_skips_invalid_days_without_changing_the_anchor_or_count() {
        let months = schedule(
            "2026-01-31T09:00",
            r#"{"frequency":"monthly","count":3}"#,
            "2026-07-01T00:00",
        );
        assert_eq!(
            months,
            ["2026-01-31T09:00", "2026-03-31T09:00", "2026-05-31T09:00"]
        );
        let leap = schedule(
            "2024-02-29T09:00",
            r#"{"frequency":"monthly","interval":12,"count":2}"#,
            "2030-01-01T00:00",
        );
        assert_eq!(leap, ["2024-02-29T09:00", "2028-02-29T09:00"]);
    }

    #[test]
    fn inclusive_bounds_count_and_local_clock_are_preserved() {
        let anchor = "2026-10-23T09:00";
        assert_eq!(starts(anchor, None, local(anchor)).unwrap().count(), 1);
        assert_eq!(
            starts(anchor, None, local("2026-10-23T08:59"))
                .unwrap()
                .count(),
            0
        );
        let daily = r#"{"frequency":"daily","until":"2026-10-25"}"#;
        assert_eq!(schedule(anchor, daily, "2026-10-25T08:59").len(), 2);
        assert_eq!(
            schedule(anchor, daily, "2026-10-30T00:00"),
            [anchor, "2026-10-24T09:00", "2026-10-25T09:00"]
        );
        let last = schedule(
            "2100-12-30T23:59",
            r#"{"frequency":"daily"}"#,
            "2100-12-31T23:59",
        );
        assert_eq!(last.len(), 2);
        let open = Recurrence {
            frequency: Frequency::Daily,
            ..Default::default()
        };
        let count = starts("2000-01-01T09:00", Some(&open), NaiveDateTime::MAX)
            .unwrap()
            .count();
        assert_eq!(
            count,
            (date(2101, 1, 1) - date(2000, 1, 1)).num_days() as usize
        );
    }

    #[test]
    fn invalid_recurrence_limits_and_missing_anchor_day_are_refused() {
        for invalid in [
            r#"{"interval":0}"#,
            r#"{"interval":367}"#,
            r#"{"count":0}"#,
            r#"{"count":10001}"#,
            r#"{"weekDays":[1,1]}"#,
            r#"{"weekDays":[0]}"#,
            r#"{"weekDays":[8]}"#,
            r#"{"weekDays":[2]}"#,
            r#"{"frequency":"daily","weekDays":[1]}"#,
            r#"{"until":"2026-10-25"}"#,
            r#"{"until":"2101-01-01"}"#,
            r#"{"until":"2026-13-01"}"#,
        ] {
            let rule = serde_json::from_str::<Recurrence>(invalid).unwrap();
            assert!(
                starts("2026-10-26T09:00", Some(&rule), NaiveDateTime::MAX).is_err(),
                "{invalid}"
            );
        }
    }
}
