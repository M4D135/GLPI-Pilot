//! Text and Markdown ingestion. All visible limits and boundaries are UTF-16 units.
pub(super) mod pdf;
use super::{BAD, Part, Result, hash};
use std::path::Path;
pub(super) fn format(name: &str) -> Result<String> {
    if name.is_empty()
        || name.encode_utf16().count() > 240
        || name.chars().any(|c| c.is_control() || "/\\:".contains(c))
    {
        return Err(BAD);
    }
    match Path::new(name)
        .extension()
        .and_then(|v| v.to_str())
        .unwrap_or_default()
        .to_ascii_lowercase()
        .as_str()
    {
        "md" | "markdown" => Ok("md".into()),
        "txt" => Ok("txt".into()),
        "docx" => Ok("docx".into()),
        "xlsx" => Ok("xlsx".into()),
        "pdf" => Ok("pdf".into()),
        _ => Err("Formats pris en charge : DOCX, PDF, MD, TXT et XLSX."),
    }
}
use crate::codec::{decode, legacy};
const MAX: usize = 900;
fn add(parts: &mut Vec<Part>, start: usize, last: usize, s: &str) -> Result<()> {
    let location = if start == last {
        format!("Ligne {start}")
    } else {
        format!("Lignes {start}–{last}")
    };
    split_at(parts, location, s)
}
pub(crate) fn docx(bytes: &[u8]) -> Result<(Vec<Part>, bool)> {
    let (paragraphs, images) = glpi_pilot::copies::office::paragraphs(bytes)?;
    let mut parts = Vec::new();
    for (location, body) in paragraphs {
        split_at(&mut parts, location, &body)?
    }
    Ok((parts, images))
}
pub(super) struct Reading {
    pub parts: Vec<Part>,
    pub warning: bool,
    pub pages: usize,
    pub warnings: Vec<String>,
}
pub(super) fn read(bytes: &[u8], format: &str) -> Result<Reading> {
    if format == "pdf" {
        return pdf::read(bytes);
    }
    if format == "xlsx" {
        let book = glpi_pilot::copies::office::guides::workbook(bytes)?;
        let mut parts = vec![];
        for (location, text) in book.sections {
            split_at(&mut parts, location, &text)?;
        }
        return Ok(Reading {
            parts,
            warning: false,
            pages: book.sheets,
            warnings: book.warnings,
        });
    }
    let (parts, warning) = if format == "docx" {
        docx(bytes)?
    } else {
        extract(bytes)?
    };
    Ok(Reading {
        parts,
        warning,
        pages: 0,
        warnings: vec![],
    })
}
fn split_at(parts: &mut Vec<Part>, location: String, s: &str) -> Result<()> {
    let mut body = s.trim();
    let split = body.encode_utf16().count() > MAX;
    let mut number = 0;
    while !body.is_empty() {
        let mut units = 0;
        let mut boundary = None;
        let mut end = body.len();
        for (i, c) in body.char_indices() {
            if units + c.len_utf16() > MAX {
                end = boundary.unwrap_or(i);
                break;
            }
            if units > MAX / 2 && matches!(c, ' ' | '\t' | '\n') {
                boundary = Some(i + c.len_utf8())
            }
            units += c.len_utf16();
        }
        let piece = body[..end].trim();
        if !piece.is_empty() {
            if parts.len() >= 10000 {
                return Err("Le document dépasse 10 000 passages.");
            }
            number += 1;
            let source = if split {
                format!("{location} · partie {number}")
            } else {
                location.clone()
            };
            parts.push(Part {
                source,
                hash: hash(piece.as_bytes()),
                text: piece.to_owned(),
            });
        }
        body = &body[end..];
    }
    Ok(())
}
pub(super) fn extract(bytes: &[u8]) -> Result<(Vec<Part>, bool)> {
    if bytes.is_empty() || bytes.len() > 16_000_004 {
        return Err(BAD);
    }
    let decoded = decode(bytes, true);
    let fallback = decoded.is_none();
    let body = decoded.unwrap_or_else(|| legacy(bytes));
    let count = body.encode_utf16().count();
    if count > 4_000_000
        || body.contains('\0')
        || body
            .chars()
            .filter(|c| c.is_control() && !matches!(c, '\n' | '\t' | '\r' | '\u{c}'))
            .count()
            > (count / 500).max(2)
    {
        return Err(BAD);
    }
    let normalized = body.replace("\r\n", "\n").replace('\r', "\n");
    let (mut block, mut first, mut last, mut size) = (String::new(), 1, 1, 0usize);
    let mut parts = vec![];
    for (i, line) in normalized.split('\n').enumerate() {
        let len = line.encode_utf16().count();
        if size != 0 && size + 1 + len > MAX {
            add(&mut parts, first, last, &block)?;
            block.clear();
            size = 0;
        }
        if size == 0 {
            first = i + 1
        } else {
            block.push('\n');
            size += 1
        }
        block.push_str(line);
        size += len;
        last = i + 1;
        if size >= MAX || line.trim().is_empty() {
            add(&mut parts, first, last, &block)?;
            block.clear();
            size = 0;
        }
    }
    add(&mut parts, first, last, &block)?;
    if parts.is_empty() {
        return Err(BAD);
    }
    Ok((parts, fallback))
}
