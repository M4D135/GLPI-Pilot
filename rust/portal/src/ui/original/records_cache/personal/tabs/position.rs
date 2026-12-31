//! TicketReadingPosition is deserialized case-insensitively. Unknown settings
//! never enter the stored document, and omitted fields revert to defaults.
use super::*;
use chrono::{NaiveDate, NaiveTime, Timelike};
const INVALID: &str = "La position de lecture est invalide.";

pub(super) fn parse(raw: &Value) -> Local<Value> {
    if raw.is_null() {
        return Err("Données absentes ou illisibles.");
    }
    let mut fields = json!({});
    let mut dates = json!({});
    for (name, value) in raw.as_object().ok_or(INVALID)? {
        if let Some(key) = [
            "sectionKey",
            "search",
            "wholeTicketSearch",
            "intelligenceSearch",
            "type",
            "author",
            "viewMode",
            "rowIndex",
            "pageIndex",
            "scrollOffset",
            "from",
            "to",
        ]
        .into_iter()
        .find(|k| k.eq_ignore_ascii_case(name))
        {
            if matches!(key, "from" | "to") {
                dates[key] = if value.is_null() {
                    Value::Null
                } else {
                    json!(date(value.as_str().ok_or(INVALID)?).ok_or(INVALID)?)
                };
            } else {
                fields[key] = value.clone();
            }
        }
    }
    let mut position = demo::personal::position(&fields)?;
    for key in ["from", "to"] {
        position[key] = dates[key].clone();
    }
    // System.Text.Json emits integral double values such as 0 without ".0".
    let offset = position["scrollOffset"].as_f64().ok_or(INVALID)?;
    if offset.fract() == 0. && offset < 1e16 {
        position["scrollOffset"] = json!(offset as u64);
    }
    Ok(position)
}

// System.Text.Json DateTime distinguishes unspecified local wall time, UTC,
// and an explicit offset converted to the Windows time zone at that instant.
fn date(raw: &str) -> Option<String> {
    if !raw.is_ascii() || !(10..=42).contains(&raw.len()) {
        return None;
    }
    let (day, time) = raw.split_once('T').unwrap_or((raw, "00:00:00"));
    if day.len() != 10 || day.starts_with("0000") || &day[4..5] != "-" || &day[7..8] != "-" {
        return None;
    }
    let day = NaiveDate::parse_from_str(day, "%Y-%m-%d").ok()?;
    let (clock, zone) = time.split_at(time.find(['Z', '+', '-']).unwrap_or(time.len()));
    let (hms, fraction) = match clock.split_once('.') {
        Some((hms, f))
            if hms.len() == 8
                && (1..=16).contains(&f.len())
                && f.bytes().all(|n| n.is_ascii_digit()) =>
        {
            (hms, f)
        }
        Some(_) => return None,
        None => (clock, ""),
    };
    if !matches!(hms.len(), 5 | 8)
        || hms.bytes().enumerate().any(|(i, b)| {
            if i == 2 || i == 5 {
                b != b':'
            } else {
                !b.is_ascii_digit()
            }
        })
    {
        return None;
    }
    let clock =
        NaiveTime::parse_from_str(hms, if hms.len() == 5 { "%H:%M" } else { "%H:%M:%S" }).ok()?;
    if clock.nanosecond() != 0 {
        return None;
    }
    let mut timestamp = day.and_time(clock);
    let mut suffix = zone.to_owned();
    if !matches!(zone, "" | "Z") {
        if !zone.starts_with(['+', '-'])
            || !matches!(zone.len(), 3 | 6)
            || zone[1..].bytes().enumerate().any(|(i, b)| {
                if i == 2 {
                    b != b':'
                } else {
                    !b.is_ascii_digit()
                }
            })
        {
            return None;
        }
        let hours = zone[1..3].parse::<u8>().ok()?;
        let minutes = if zone.len() == 6 {
            zone[4..].parse::<u8>().ok()?
        } else {
            0
        };
        if minutes > 59 || hours > 14 || (hours == 14 && minutes > 0) {
            return None;
        }
        let offset = (i64::from(hours) * 60 + i64::from(minutes)) * 60;
        let seconds = timestamp.and_utc().timestamp()
            + if zone.starts_with('-') {
                offset
            } else {
                -offset
            };
        timestamp = crate::schedule::local_time(seconds)?;
        suffix = FixedOffset::east_opt(
            (timestamp.and_utc().timestamp() - seconds)
                .try_into()
                .ok()?,
        )?
        .to_string();
    }
    let mut output = timestamp.format("%Y-%m-%dT%H:%M:%S").to_string();
    let fraction = fraction[..fraction.len().min(7)].trim_end_matches('0');
    if !fraction.is_empty() {
        output.push('.');
        output.push_str(fraction);
    }
    output.push_str(&suffix);
    Some(output)
}
