//! Windows time zone rules for the year of each reminder. Accept a wall
//! time only when exactly one possible offset round-trips through Windows.
use chrono::{DateTime, Datelike, NaiveDateTime, TimeDelta, Timelike};
use glpi_pilot::calendar;
use windows_sys::Win32::{Foundation::SYSTEMTIME, System::Time::*};
fn zone(year: i32) -> Option<TIME_ZONE_INFORMATION> {
    let mut system = DYNAMIC_TIME_ZONE_INFORMATION::default();
    let mut rules = TIME_ZONE_INFORMATION::default();
    unsafe {
        if GetDynamicTimeZoneInformation(&mut system) == u32::MAX
            || GetTimeZoneInformationForYear(year.try_into().ok()?, &system, &mut rules) == 0
        {
            return None;
        }
    }
    Some(rules)
}
pub(crate) fn wall(utc: NaiveDateTime, rules: &TIME_ZONE_INFORMATION) -> Option<NaiveDateTime> {
    let source = SYSTEMTIME {
        wYear: utc.year() as u16,
        wMonth: utc.month() as u16,
        wDay: utc.day() as u16,
        wHour: utc.hour() as u16,
        wMinute: utc.minute() as u16,
        ..Default::default()
    };
    let mut dt = SYSTEMTIME::default();
    if unsafe { SystemTimeToTzSpecificLocalTime(rules, &source, &mut dt) } == 0 {
        return None;
    }
    chrono::NaiveDate::from_ymd_opt(dt.wYear.into(), dt.wMonth.into(), dt.wDay.into())?.and_hms_opt(
        dt.wHour.into(),
        dt.wMinute.into(),
        0,
    )
}
pub fn local_time(seconds: i64) -> Option<NaiveDateTime> {
    let dt = DateTime::from_timestamp(seconds, 0)?;
    wall(dt.naive_utc(), &zone(dt.year())?)?.with_second(dt.second())
}
/// Like TimeZoneInfo.ConvertTimeToUtc, prefer the standard offset at a fold.
/// A local time in the spring gap has no corresponding instant.
pub fn fixed(local: NaiveDateTime) -> Result<Option<i64>, &'static str> {
    let rules = zone(local.year()).ok_or("Fuseau Windows inaccessible.")?;
    for bias in [rules.StandardBias, rules.DaylightBias] {
        let utc = local + TimeDelta::minutes(i64::from(rules.Bias) + i64::from(bias));
        if wall(utc, &rules) == Some(local) {
            return Ok(Some(utc.and_utc().timestamp()));
        }
    }
    Ok(None)
}
pub fn parse(input: &str) -> Result<i64, &'static str> {
    let local = calendar::parse_local(&input.trim().replace(' ', "T"))?;
    let rules = zone(local.year()).ok_or("Fuseau Windows inaccessible.")?;
    let mut candidates = Vec::new();
    for offset in [rules.StandardBias, rules.DaylightBias] {
        let utc = local + TimeDelta::minutes(i64::from(rules.Bias) + i64::from(offset));
        if wall(utc, &rules) == Some(local) && !candidates.contains(&utc) {
            candidates.push(utc)
        }
    }
    let [utc] = candidates.as_slice() else {
        return Err("Heure locale absente ou ambiguë. Choisissez une autre heure.");
    };
    Ok(utc.and_utc().timestamp())
}
pub fn show(t: i64) -> String {
    let Some(local) =
        DateTime::from_timestamp(t, 0).and_then(|d| wall(d.naive_utc(), &zone(d.year())?))
    else {
        return "Horaire inconnu".into();
    };
    let warning = calendar::off_day_warning(local.date(), false, true).unwrap_or_default();
    format!("{} {warning}", local.format("%d/%m/%Y %H:%M"))
}
#[cfg(test)]
mod tests {
    #[test]
    fn local_date_roundtrip() {
        for date in ["2030-01-15 12:45", "2030-07-15 12:45"] {
            let stamp = super::parse(date).unwrap();
            assert!(super::show(stamp).contains("12:45"));
        }
        assert!(super::parse("2030-02-29 17:00").is_err());
    }
}
