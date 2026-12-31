//! Display only stored values. OLE dates before 1899-12-30 encode
//! the time as an absolute fraction of the day, even for negative values.
use super::*;
use chrono::{Duration, NaiveDate};
use std::sync::LazyLock;
const NO_STRING: &str = "Une chaîne partagée du classeur est absente.";

fn date(number: f64, epoch: bool) -> Option<String> {
    if !epoch && (60.0..61.0).contains(&number) {
        return Some("1900-02-29 (date historique Excel)".into());
    }
    let raw = number
        + if epoch {
            1462.0
        } else if number < 60.0 {
            1.0
        } else {
            0.0
        };
    if raw <= -657435.0 || raw >= 2958466.0 {
        return None;
    }
    const DAY: i64 = 86400000;
    let mut ms = (raw * DAY as f64).round() as i64;
    if ms < 0 {
        ms -= 2 * (ms % DAY);
    }
    let time = NaiveDate::from_ymd_opt(1899, 12, 30)?
        .and_hms_opt(0, 0, 0)?
        .checked_add_signed(Duration::milliseconds(ms))?;
    if time.date() > NaiveDate::from_ymd_opt(9999, 12, 31)? {
        return None;
    }
    Some(time.format("%Y-%m-%d %H:%M:%S").to_string())
}

fn general(n: f64) -> String {
    if !n.is_finite() {
        return if n.is_sign_negative() {
            "-Infinity"
        } else {
            "Infinity"
        }
        .into();
    }
    let repr = format!("{n:.14e}");
    let Some((mantissa, e)) = repr.split_once('e') else {
        return repr;
    };
    let exp = e.parse::<i32>().unwrap_or_default();
    if !(-4..15).contains(&exp) {
        let number = mantissa.trim_end_matches('0').trim_end_matches('.');
        return format!("{number}E{exp:+03}");
    }
    let decimals = (14 - exp) as usize;
    let fixed = format!("{n:.decimals$}");
    if decimals == 0 {
        fixed
    } else {
        fixed.trim_end_matches('0').trim_end_matches('.').into()
    }
}

impl Cells {
    fn number(&self, raw: &str, index: usize) -> String {
        let Ok(n) = raw.trim().parse::<f64>() else {
            return raw.into();
        };
        if !n.is_finite() {
            return raw.into();
        }
        let id = self.styles.get(index).copied().unwrap_or_default();
        let style = self.formats.get(&id).map_or("", String::as_str);
        static HIDDEN: LazyLock<regex::Regex> =
            LazyLock::new(|| regex::Regex::new(r#""[^"]*"|\\.|\[[^\]]*\]"#).unwrap());
        let shown = HIDDEN.replace_all(style, "");
        if matches!(id, 14..=17 | 22) || shown.contains(['y', 'd', 'Y', 'D']) {
            return date(n, self.epoch).unwrap_or_else(|| raw.into());
        }
        if matches!(id, 9 | 10) || shown.contains('%') {
            return format!("{} %", general(n * 100.0));
        }
        if (2..=32).contains(&style.len())
            && style.bytes().all(|c| c == b'0')
            && let Ok(x) = raw.trim().parse::<u64>()
        {
            let width = style.len();
            return format!("{x:0width$}");
        }
        raw.into()
    }

    pub(super) fn value(&mut self, cell: Node<'_, '_>) -> Result<String> {
        let kind = cell.attribute("t").unwrap_or("n");
        let cached = named(cell, "v");
        let raw = cached.and_then(|n| n.text()).unwrap_or_default();
        let formula = named(cell, "f").is_some();
        if formula {
            self.formulas += 1;
            if cached.is_none() || raw.trim().is_empty() && !matches!(kind, "str" | "inlineStr") {
                self.missing += 1;
                return Ok("[formule sans résultat enregistré]".into());
            }
        }
        let mut value = match kind {
            "s" => {
                let at = raw.trim().parse::<usize>().map_err(|_| NO_STRING)?;
                self.shared.get(at).ok_or(NO_STRING)?.clone()
            }
            "inlineStr" => named(cell, "is").map(rich).transpose()?.unwrap_or_default(),
            "b" => match raw {
                "1" => "Vrai",
                "0" => "Faux",
                _ => raw,
            }
            .into(),
            "n" => {
                let index = cell
                    .attribute("s")
                    .unwrap_or("0")
                    .trim()
                    .parse::<i32>()
                    .map_err(|_| INVALID)?;
                self.number(raw, index as usize)
            }
            _ => book::decode(raw)?,
        };
        if formula && !value.trim().is_empty() {
            value.push_str(" [valeur enregistrée, formule non recalculée]");
        }
        Ok(value)
    }
}
