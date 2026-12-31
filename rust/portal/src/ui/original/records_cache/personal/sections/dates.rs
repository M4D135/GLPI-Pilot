//! Filter arguments use invariant DateTimeOffset. Timeline cells use French
//! dates. A filter keeps the date in the *supplied* offset.
use super::*;
use chrono::{NaiveDate, NaiveDateTime, Timelike};
use glpi_pilot::history::parse_date;

fn offset(s: &str) -> Option<DateTime<FixedOffset>> {
    DateTime::parse_from_rfc3339(s)
        .ok()
        .or_else(|| {
            [
                "%Y-%m-%dT%H:%M%:z",
                "%Y-%m-%d %H:%M:%S %:z",
                "%m/%d/%Y %H:%M:%S %:z",
            ]
            .iter()
            .find_map(|fmt| DateTime::parse_from_str(s, fmt).ok())
        })
        .filter(|t| t.offset().local_minus_utc().abs() <= 14 * 3600)
}
fn invariant(s: &str) -> Option<NaiveDateTime> {
    if s.as_bytes().get(4) == Some(&b'-') {
        return parse_date(s);
    }
    for fmt in ["%m/%d/%Y %H:%M", "%m/%d/%Y %H:%M:%S"] {
        if let Ok(v) = NaiveDateTime::parse_from_str(s, fmt) {
            return Some(v);
        }
    }
    NaiveDate::parse_from_str(s, "%m/%d/%Y")
        .ok()?
        .and_hms_opt(0, 0, 0)
}
pub(super) fn bound(a: &Value, key: &str) -> Local<Option<NaiveDate>> {
    let raw = text(a, key)?;
    if raw.is_empty() {
        return Ok(None);
    }
    let s = raw.trim();
    offset(s)
        .map(|d| d.date_naive())
        .or_else(|| invariant(s).map(|d| d.date()))
        .map(Some)
        .ok_or(if key == "from" {
            "Date invalide : from"
        } else {
            "Date invalide : to"
        })
}
pub(in crate::ui::original::records_cache::personal) fn timestamp(
    raw: &str,
) -> Option<DateTime<FixedOffset>> {
    let s = raw.trim();
    if let Some(t) = offset(s) {
        return Some(t);
    }
    let local = invariant(s)?;
    let seconds = crate::schedule::fixed(local).ok()??;
    Some(DateTime::from_timestamp(seconds, local.nanosecond())?.fixed_offset())
}

fn display(at: NaiveDateTime, suffix: &str) -> String {
    let mut stamp = at.format("%Y-%m-%dT%H:%M:%S").to_string();
    if at.nanosecond() >= 100 {
        let fraction = format!("{:07}", at.nanosecond() / 100);
        stamp.push('.');
        stamp.push_str(fraction.trim_end_matches('0'));
    }
    stamp.push_str(suffix);
    stamp
}

pub(in crate::ui::original::records_cache::personal) fn occurrence(
    raw: &str,
) -> Option<(NaiveDate, String)> {
    let s = raw.trim();
    if s.is_empty() {
        return None;
    }
    if let Some(at) = parse_date(s) {
        return Some((at.date(), display(at, "")));
    }
    let at = offset(s)?;
    let local = crate::schedule::local_time(at.timestamp())?
        .with_nanosecond(at.timestamp_subsec_nanos())?;
    let zone = FixedOffset::east_opt(
        (local.and_utc().timestamp() - at.timestamp())
            .try_into()
            .ok()?,
    )?;
    Some((local.date(), display(local, &zone.to_string())))
}
