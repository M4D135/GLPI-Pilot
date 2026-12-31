//! Ticket identities and read-only summary requests. A match does not grant
//! permission to open a ticket or to modify anything in GLPI.
pub mod actions;
mod asked;
mod grammar;
mod references;
mod route_patterns;
mod routing;
mod search;
pub mod treatment;
pub use routing::{assistant_reads, requests_action, ticket_to_tell};
pub use search::Search;

pub use asked::asked;
pub use references::referenced_ids;

/// A number typed into the ticket input, with optional prefixes and thousands separators.
pub fn parse(text: &str) -> Option<String> {
    let mut rest = text.trim();
    for prefix in ["ticket", "#", "n°", "nº", "no.", "no"] {
        if rest
            .get(..prefix.len())
            .is_some_and(|s| s.eq_ignore_ascii_case(prefix))
        {
            rest = rest[prefix.len()..].trim_start();
        }
    }
    let mut digits = String::new();
    let mut group = 0;
    let mut grouped = false;
    for c in rest.chars() {
        if c.is_whitespace() {
            if group == 0 || group > 3 || grouped && group != 3 {
                return None;
            }
            grouped = true;
            group = 0;
        } else {
            if !c.is_ascii_digit() || digits.len() == 18 {
                return None;
            }
            group += 1;
            if c != '0' || !digits.is_empty() {
                digits.push(c);
            }
        }
    }
    (!digits.is_empty() && (!grouped || group == 3)).then_some(digits)
}

pub fn same(text: &str, number: &str) -> bool {
    parse(text).as_deref() == Some(number)
}

/// A cell from a verified ID column has a stricter grammar than typed input.
/// Its numeric domain is UInt64, as in TicketReferenceResolver.NormalizeId.
pub fn normalize_id(value: &str) -> Option<String> {
    let value = value.trim();
    if value.is_empty() || value.encode_utf16().count() > 64 {
        return None;
    }
    let groups: Vec<_> = value
        .split([' ', '\u{a0}', '\u{202f}', '\u{2007}'])
        .filter(|s| !s.is_empty())
        .collect();
    if groups.len() > 1 && (groups[0].len() > 3 || groups[1..].iter().any(|g| g.len() != 3)) {
        return None;
    }
    let digits = groups.concat();
    if !digits.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    digits
        .parse::<u64>()
        .ok()
        .filter(|n| *n > 0)
        .map(|id| id.to_string())
}

/// Require exactly one ID column. An explicitly configured name uses an exact,
/// case-sensitive match. Do not recover numbers from ticket titles.
pub fn row_id(headers: &[&str], row: &[&str], configured: &str) -> Option<String> {
    if headers.len() != row.len() {
        return None;
    }
    let mut columns = headers.iter().enumerate().filter(|(_, header)| {
        if !configured.is_empty() {
            return **header == configured;
        }
        let name = header.split_whitespace().collect::<Vec<_>>().join(" ");
        matches!(
            name.to_ascii_lowercase().as_str(),
            "id" | "identifiant" | "ticket id"
        )
    });
    let (index, _) = columns.next()?;
    if columns.next().is_some() {
        return None;
    }
    normalize_id(row[index])
}

/// Decode a GLPI query component once. This does not validate the source,
/// origin or installation of a complete URL.
pub fn parse_query(query: &str) -> Option<Vec<(String, String)>> {
    fn decode(part: &str) -> Option<String> {
        let mut bytes = part.bytes();
        let mut output = Vec::with_capacity(part.len());
        while let Some(c) = bytes.next() {
            output.push(match c {
                b'+' => b' ',
                b'%' => {
                    let hi = char::from(bytes.next()?).to_digit(16)?;
                    let lo = char::from(bytes.next()?).to_digit(16)?;
                    (16 * hi + lo) as u8
                }
                other => other,
            });
        }
        let value = String::from_utf8(output).ok()?;
        (!value.chars().any(char::is_control)).then_some(value)
    }

    let mut names = std::collections::HashSet::new();
    let mut result = Vec::new();
    for pair in query
        .trim_start_matches('?')
        .split('&')
        .filter(|part| !part.is_empty())
    {
        let (key, value) = pair.split_once('=').unwrap_or((pair, ""));
        let key = decode(key)?;
        if key.is_empty() || !names.insert(key.to_lowercase()) {
            return None;
        }
        result.push((key, decode(value)?));
    }
    Some(result)
}

pub fn is_business_parameter(name: &str) -> bool {
    let key = name
        .split('[')
        .next()
        .unwrap_or("")
        .trim_start_matches('_')
        .to_ascii_lowercase();
    matches!(
        key.as_str(),
        "action"
            | "actions"
            | "delete"
            | "purge"
            | "update"
            | "restore"
            | "add"
            | "save"
            | "submit"
            | "massiveaction"
            | "massive_action"
            | "delete_document"
            | "sla_delete"
            | "ola_delete"
    ) || ["delete_", "purge_", "update_", "addme_"]
        .iter()
        .any(|pre| key.starts_with(pre))
}

#[cfg(test)]
mod tests;
