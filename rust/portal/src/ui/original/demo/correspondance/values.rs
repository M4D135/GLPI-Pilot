//! Interpret imported cells with the same cultures as the original column editor.
use super::MappingSettings;
use chrono::{DateTime, Datelike, FixedOffset, NaiveDate, NaiveDateTime, TimeZone};
use glpi_pilot::copies::lists::mapping;
use std::collections::BTreeSet;

fn local_time(s: &str, culture: &str) -> Option<NaiveDateTime> {
    let parse = |format: &str| NaiveDateTime::parse_from_str(s, format).ok();
    let midnight = |format: &str| {
        NaiveDate::parse_from_str(s, format)
            .ok()?
            .and_hms_opt(0, 0, 0)
    };
    if s.as_bytes().get(4) == Some(&b'-') {
        return [
            "%Y-%m-%d %H:%M:%S%.f",
            "%Y-%m-%dT%H:%M:%S%.f",
            "%Y-%m-%d %H:%M",
            "%Y-%m-%dT%H:%M",
        ]
        .iter()
        .find_map(|fmt| parse(fmt))
        .or_else(|| midnight("%Y-%m-%d"));
    }
    if culture == "invariant" {
        return None;
    }
    let patterns = if culture == "en-US" {
        ["%m/%d/%Y", "%m-%d-%Y"]
    } else {
        ["%d/%m/%Y", "%d-%m-%Y"]
    };
    for prefix in patterns {
        if let Some(dt) = midnight(prefix).or_else(|| {
            [" %H:%M", " %H:%M:%S", " %I:%M %p", " %I:%M:%S %p"]
                .iter()
                .filter(|f| !f.contains("%p") || prefix.contains('/'))
                .find_map(|suffix| parse(&format!("{prefix}{suffix}")))
        }) {
            return Some(dt);
        }
    }
    let parts: Vec<_> = s.split_whitespace().collect();
    if !(3..=4).contains(&parts.len()) || parts[2].len() != 4 {
        return None;
    }
    let month = if culture == "fr-FR" {
        [
            "janvier",
            "février",
            "mars",
            "avril",
            "mai",
            "juin",
            "juillet",
            "août",
            "septembre",
            "octobre",
            "novembre",
            "décembre",
        ]
    } else {
        [
            "january",
            "february",
            "march",
            "april",
            "may",
            "june",
            "july",
            "august",
            "september",
            "october",
            "november",
            "december",
        ]
    };
    let short = if culture == "fr-FR" {
        [
            "janv.", "févr.", "mars", "avr.", "mai", "juin", "juil.", "août", "sept.", "oct.",
            "nov.", "déc.",
        ]
    } else {
        [
            "jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec",
        ]
    };
    let label = parts[1].to_lowercase();
    let m = month.iter().zip(short).position(|(long, short)| {
        *long == label
            || short == label
            || (label == "sept" && culture == "en-GB" && short == "sep")
    })? as u32
        + 1;
    let d = NaiveDate::from_ymd_opt(parts[2].parse().ok()?, m, parts[0].parse().ok()?)?;
    let time = parts.get(3).copied().unwrap_or("00:00");
    Some(d.and_time(chrono::NaiveTime::parse_from_str(time, "%H:%M").ok()?))
}
pub(super) fn date(raw: &str, s: &MappingSettings, offset: FixedOffset) -> Option<NaiveDateTime> {
    let raw = raw.trim();
    if raw.encode_utf16().count() > 100 {
        return None;
    }
    let text = raw.replace(['\u{a0}', '\u{202f}'], " ");
    // GLPI also emits UTC dates without seconds. The %z parser expects
    // a signed offset, while RFC 3339 requires a seconds component.
    let text = match text.strip_suffix(['Z', 'z']) {
        Some(utc) if utc.as_bytes().get(4) == Some(&b'-') => format!("{utc}+00:00"),
        _ => text,
    };
    let allowed = |d: &NaiveDateTime| (1900..2200).contains(&d.year());
    if let Some(t) = DateTime::parse_from_rfc3339(&text).ok().or_else(|| {
        [
            "%Y-%m-%d %H:%M:%S%.f%z",
            "%Y-%m-%dT%H:%M:%S%.f%z",
            "%Y-%m-%d %H:%M%z",
            "%Y-%m-%dT%H:%M%z",
        ]
        .iter()
        .find_map(|f| DateTime::parse_from_str(&text, f).ok())
    }) {
        return allowed(&t.naive_local()).then(|| t.with_timezone(&offset).naive_local());
    }
    let dt = local_time(&text, &s.date_culture).filter(allowed)?;
    if s.source_time_zone.is_empty() {
        return Some(dt);
    }
    let zone = s.source_time_zone.parse::<chrono_tz::Tz>().ok()?;
    // Refuse ambiguous wall times and the missing hour at the DST boundary.
    Some(
        zone.from_local_datetime(&dt)
            .single()?
            .with_timezone(&offset)
            .naive_local(),
    )
}

pub(super) fn number(raw: &str, culture: &str) -> Option<f64> {
    if raw.encode_utf16().count() > 200 {
        return None;
    }
    let input = raw.trim().replace(['\u{a0}', '\u{202f}'], " ");
    let (decimal, group) = match culture {
        "fr-FR" => (
            if input.contains('.') && !input.contains(',') {
                '.'
            } else {
                ','
            },
            ' ',
        ),
        "de-DE" => (',', '.'),
        _ => ('.', ','),
    };
    let unsigned = input.strip_prefix(['+', '-']).unwrap_or(&input);
    let valid = |v: &str| !v.is_empty() && v.bytes().all(|b| b.is_ascii_digit());
    let (mantissa, exponent) = if let Some((n, e)) = unsigned.split_once(['e', 'E']) {
        let digits = e.strip_prefix(['+', '-']).unwrap_or(e);
        if !valid(digits) || digits.len() > 4 {
            return None;
        }
        (n, format!("e{e}"))
    } else {
        (unsigned, String::new())
    };
    let (integer, fraction) = if let Some((i, f)) = mantissa.split_once(decimal) {
        if !valid(f) {
            return None;
        }
        (if i.is_empty() { "0" } else { i }, format!(".{f}"))
    } else {
        (mantissa, String::new())
    };
    let mut groups = integer.split(group);
    let head = groups.next()?;
    if !valid(head)
        || (integer.contains(group) && head.len() > 3)
        || groups.any(|g| g.len() != 3 || !valid(g))
    {
        return None;
    }
    let sign = if input.starts_with('-') { "-" } else { "" };
    format!("{sign}{}{fraction}{exponent}", integer.replace(group, ""))
        .parse::<f64>()
        .ok()
        .filter(|v| v.is_finite())
}
pub(super) fn display(n: f64) -> String {
    if n == 0.0 || (1e-4..1e17).contains(&n.abs()) {
        return n.to_string();
    }
    let value = format!("{n:e}");
    let Some((base, e)) = value.split_once('e') else {
        return value;
    };
    let power = e.parse::<i32>().unwrap_or_default();
    format!("{base}E{power:+03}")
}
pub(super) fn members(value: &str, separator: &str) -> Vec<String> {
    if separator.is_empty() || separator == ";\n|" {
        return crate::harvest::dispatch::labels(value);
    }
    let mut seen = BTreeSet::new();
    value
        .split(|c| separator.contains(c))
        .map(str::trim)
        .filter(|s| {
            !matches!(
                mapping::norm(s).as_str(),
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
            ) && seen.insert(s.to_uppercase())
        })
        .map(str::to_owned)
        .collect()
}
pub(super) fn interpret(raw: &str, role: &str, s: &MappingSettings, offset: FixedOffset) -> String {
    if raw.is_empty() {
        return "Non renseigné".into();
    }
    if matches!(role, "created" | "updated" | "resolved" | "closed" | "due") {
        return date(raw, s, offset)
            .map(|d| d.format("%Y-%m-%d %H:%M:%S").to_string())
            .unwrap_or_else(|| "Date non interprétable".into());
    }
    let value = s
        .value_dictionaries
        .get(role)
        .and_then(|d| d.get(raw))
        .map_or(raw, String::as_str);
    match role {
        "assignee" | "group" => members(value, &s.multi_value_separators).join(" | "),
        "satisfaction" => number(value, &s.number_culture)
            .map(display)
            .unwrap_or_else(|| "Nombre non interprétable".into()),
        _ => value.into(),
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_640_cultures_and_datetimes() {
        let fixture: serde_json::Value =
            serde_json::from_str(include_str!("../../../../../../parity/cells-640.json")).unwrap();
        let cases = fixture["values"].as_array().unwrap();
        assert_eq!(cases.len(), 152);
        for case in cases {
            let text = |key: &str| case[key].as_str().unwrap();
            let settings = MappingSettings {
                date_culture: text("dates").into(),
                number_culture: text("culture").into(),
                source_time_zone: text("zone").into(),
                multi_value_separators: text("separators").into(),
                ..Default::default()
            };
            assert_eq!(
                interpret(
                    text("raw"),
                    text("role"),
                    &settings,
                    chrono::Offset::fix(&chrono::Utc)
                ),
                text("result"),
                "{case}"
            );
        }
        let offset = FixedOffset::east_opt(7200).unwrap();
        assert_eq!(
            interpret(
                "2026-03-21T23:15:00Z",
                "created",
                &Default::default(),
                offset
            ),
            "2026-03-22 01:15:00"
        );
    }
}
