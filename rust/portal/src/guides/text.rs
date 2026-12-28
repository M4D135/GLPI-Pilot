//! Text and Markdown ingestion. All visible limits and boundaries are UTF-16 units.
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
        _ => {
            Err("Utilisez TXT ou Markdown. Pour un PDF scanné, ouvrez la reconnaissance de texte.")
        }
    }
}
fn decode(b: &[u8]) -> Option<String> {
    for (bom, be) in [([255, 254, 0, 0], false), ([0, 0, 254, 255], true)] {
        if let Some(raw) = b.strip_prefix(&bom) {
            if !raw.len().is_multiple_of(4) {
                return None;
            }
            return raw
                .chunks_exact(4)
                .map(|p| {
                    let word = p.try_into().ok()?;
                    char::from_u32(if be {
                        u32::from_be_bytes(word)
                    } else {
                        u32::from_le_bytes(word)
                    })
                })
                .collect();
        }
    }
    for (bom, be) in [([255, 254], false), ([254, 255], true)] {
        if let Some(raw) = b.strip_prefix(&bom) {
            if !raw.len().is_multiple_of(2) {
                return None;
            }
            return char::decode_utf16(raw.chunks_exact(2).map(|p| {
                if be {
                    u16::from_be_bytes([p[0], p[1]])
                } else {
                    u16::from_le_bytes([p[0], p[1]])
                }
            }))
            .collect::<std::result::Result<String, _>>()
            .ok();
        }
    }
    std::str::from_utf8(b.strip_prefix(&[239, 187, 191]).unwrap_or(b))
        .ok()
        .map(str::to_owned)
}
const MAX: usize = 900;
fn add(parts: &mut Vec<Part>, start: usize, last: usize, s: &str) -> Result<()> {
    let mut body = s.trim();
    let location = if start == last {
        format!("Ligne {start}")
    } else {
        format!("Lignes {start}–{last}")
    };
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
    let decoded = decode(bytes);
    let fallback = decoded.is_none();
    let body = decoded.unwrap_or_else(|| {
        let table: Vec<char> = "€\u{81}‚ƒ„…†‡ˆ‰Š‹Œ\u{8d}Ž\u{8f}\u{90}‘’“”•–—˜™š›œ\u{9d}žŸ"
            .chars()
            .collect();
        bytes
            .iter()
            .map(|&b| {
                if (128..160).contains(&b) {
                    table[(b - 128) as usize]
                } else {
                    char::from(b)
                }
            })
            .collect()
    });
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
