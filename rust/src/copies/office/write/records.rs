//! Ticket exports are independent from the redacted-copy path. The six static
//! workbook parts reproduce the styles and structure of GLPI Pilot 6.4.
//! Data, formulas, links and filenames from input workbooks are never copied.
use super::*;
use crate::copies::lists::{ExcelValue, List};
use chrono::{Datelike, NaiveDate};
use std::collections::BTreeMap;

#[derive(Default)]
struct Counts {
    short: usize,
    escaped: usize,
}
impl Counts {
    fn clean(&mut self, raw: &str) -> String {
        let mut units = 0;
        let mut end = raw.len();
        for (i, c) in raw.char_indices() {
            units += c.len_utf16();
            if units > 32767 {
                end = i;
                self.short += 1;
                break;
            }
        }
        let mut result = String::new();
        let mut encoded = false;
        for c in text(&raw[..end], true).replace("&#xD;", "\r").chars() {
            if (c < ' ' && c != '\n' && c != '\t') || c == '\u{fffe}' || c == '\u{ffff}' {
                encoded = true;
                let _ = write!(result, "_x{:04X}_", c as u32);
            } else {
                result.push(c);
            }
        }
        self.escaped += usize::from(encoded);
        result
    }
}
fn scalar(v: ExcelValue) -> Option<(u8, f64)> {
    match v {
        ExcelValue::Number(n) if n.is_finite() => Some((4, n)),
        ExcelValue::Date(t) if t.year() >= 1901 => {
            let base = NaiveDate::from_ymd_opt(1899, 12, 30)?.and_hms_opt(0, 0, 0)?;
            Some((
                if t.time() == chrono::NaiveTime::MIN {
                    5
                } else {
                    6
                },
                (t - base).num_milliseconds() as f64 / 86400000.0,
            ))
        }
        _ => None,
    }
}
fn sheet(zip: &mut ZipWriter<Buffer>, n: u8, widths: &[usize], last: usize) -> Result<String> {
    start(zip, &format!("xl/worksheets/sheet{n}.xml"))?;
    let range = format!("A1:{}{last}", letters(widths.len() - 1));
    push(
        zip,
        &format!(
            r#"<worksheet xmlns="{S}"><dimension ref="{range}"/><sheetViews><sheetView workbookViewId="0" showGridLines="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/><selection pane="bottomLeft" activeCell="A2" sqref="A2"/></sheetView></sheetViews><sheetFormatPr defaultRowHeight="18"/><cols>"#
        ),
    )?;
    for (i, w) in widths.iter().enumerate() {
        let j = i + 1;
        push(
            zip,
            &format!(r#"<col min="{j}" max="{j}" width="{w}" customWidth="1"/>"#),
        )?;
    }
    push(zip, "</cols><sheetData>")?;
    Ok(range)
}
fn finish(zip: &mut ZipWriter<Buffer>, filter: Option<&str>) -> Result<()> {
    push(zip, "</sheetData>")?;
    if let Some(range) = filter {
        push(zip, &format!(r#"<autoFilter ref="{range}"/>"#))?
    }
    push(
        zip,
        r#"<pageMargins left="0.3" right="0.3" top="0.5" bottom="0.5" header="0.2" footer="0.2"/></worksheet>"#,
    )
}
fn line<'a>(
    zip: &mut ZipWriter<Buffer>,
    i: usize,
    values: impl Iterator<Item = (&'a str, Option<ExcelValue>)>,
    stats: &mut Counts,
    info: bool,
) -> Result<()> {
    let n = i + 1;
    let height = if i == 0 {
        r#" ht="30" customHeight="1""#
    } else {
        ""
    };
    let mut buffer = format!(r#"<row r="{n}"{height}>"#);
    for (j, (v, kind)) in values.enumerate() {
        let col = letters(j);
        if let Some((style, number)) = kind.and_then(scalar) {
            write!(buffer, r#"<c r="{col}{n}" s="{style}"><v>{number}</v></c>"#)
                .map_err(|_| LARGE)?;
        } else {
            let style = if i == 0 {
                1
            } else if info {
                if j == 0 { 3 } else { 2 }
            } else {
                0
            };
            let text = stats.clean(v);
            write!(buffer,r#"<c r="{col}{n}" s="{style}" t="inlineStr"><is><t xml:space="preserve">{text}</t></is></c>"#).map_err(|_|LARGE)?;
        }
        if buffer.len() > 64 * 1024 * 1024 {
            return Err(LARGE);
        }
    }
    buffer.push_str("</row>");
    push(zip, &buffer)
}

impl List {
    /// 'rows' is the sorted list, not the current page. Indices always refer to
    /// the original source; an export cannot inject arbitrary cells or formulas.
    pub fn record_export(
        &self,
        rows: &[usize],
        columns: &[usize],
        format: &str,
        mut info: Vec<(&str, String)>,
        extracted: chrono::DateTime<chrono::FixedOffset>,
        typed: impl Fn(usize, &str) -> Option<ExcelValue>,
    ) -> Result<(Vec<u8>, usize)> {
        if columns.is_empty()
            || columns.len() > 256
            || columns.iter().any(|&i| i >= self.headers.len())
            || rows.len() > 100000
            || rows.iter().any(|&i| i >= self.rows().len())
            || rows.len().saturating_mul(columns.len()) > 1_000_000
        {
            return Err(BAD);
        }
        let records = std::iter::once(&self.headers).chain(rows.iter().map(|&i| &self.rows()[i]));
        if format == "csv" {
            let mut out = String::from("\u{feff}");
            for row in records {
                for (j, &k) in columns.iter().enumerate() {
                    if j > 0 {
                        out.push(';')
                    }
                    out.push_str(&quoted(&row[k]));
                    if out.len() > 64 * 1024 * 1024 - 2 {
                        return Err(LARGE);
                    }
                }
                out.push_str("\r\n");
            }
            return Ok((out.into_bytes(), 0));
        }
        if format != "xlsx" {
            return Err(BAD);
        }
        let mut zip = ZipWriter::new(Buffer::default());
        let parts: BTreeMap<String, String> =
            serde_json::from_str(include_str!("records-640.json")).map_err(|_| BAD)?;
        for (name, xml) in parts {
            start(&mut zip, &name)?;
            push(&mut zip, &xml)?;
        }
        start(&mut zip, "docProps/core.xml")?;
        let created = extracted.naive_utc().format("%Y-%m-%dT%H:%M:%SZ");
        push(
            &mut zip,
            &format!(
                r#"<cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dc:creator>GLPI Pilot</dc:creator><cp:lastModifiedBy>GLPI Pilot</cp:lastModifiedBy><dcterms:created xsi:type="dcterms:W3CDTF">{created}</dcterms:created></cp:coreProperties>"#
            ),
        )?;
        let mut widths = vec![12; columns.len()];
        for row in records.clone().take(151) {
            for (j, &k) in columns.iter().enumerate() {
                let size = row[k]
                    .lines()
                    .map(|s| s.encode_utf16().count())
                    .max()
                    .unwrap_or_default();
                widths[j] = widths[j].max((size + 3).min(52));
            }
        }
        let mut stats = Counts::default();
        let range = sheet(&mut zip, 1, &widths, rows.len() + 1)?;
        for (i, row) in records.enumerate() {
            line(
                &mut zip,
                i,
                columns.iter().map(|&k| {
                    let raw = row[k].as_str();
                    (
                        raw,
                        if i == 0 || raw.is_empty() {
                            None
                        } else {
                            typed(k, raw)
                        },
                    )
                }),
                &mut stats,
                false,
            )?;
        }
        finish(&mut zip, Some(&range))?;
        info.push(("Cellules tronquées", stats.short.to_string()));
        info.push(("Cellules nettoyées", "0".into()));
        info.push((
            "Cellules avec caractères encodés",
            stats.escaped.to_string(),
        ));
        if stats.short > 0 {
            info.push(("Limite de longueur","Excel limite chaque cellule à 32 767 caractères UTF-16. Les cellules trop longues ont été raccourcies. Le CSV conserve les textes complets.".into()));
        }
        if stats.escaped > 0 {
            info.push(("Caractères de contrôle","Les caractères non représentables directement en XML et les retours chariot sont conservés avec les séquences normalisées SpreadsheetML _xHHHH_. Le CSV natif reste inchangé.".into()));
        }
        sheet(&mut zip, 2, &[29, 100], info.len() + 1)?;
        for (i, (label, value)) in std::iter::once(("Information", String::from("Valeur")))
            .chain(info)
            .enumerate()
        {
            line(
                &mut zip,
                i,
                [(label, None), (value.as_str(), None)].into_iter(),
                &mut stats,
                true,
            )?;
        }
        finish(&mut zip, None)?;
        Ok((zip.finish().map_err(|_| LARGE)?.0.into_inner(), stats.short))
    }
}
