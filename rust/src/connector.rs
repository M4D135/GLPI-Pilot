//! Native GLPI ticket reads. The browser owns the origin, session, and
//! independent verification of the form returned by GLPI.
use serde::Deserialize;

#[derive(Clone, Copy, Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum SearchMode {
    Live,
    Recent,
    Index,
    IndexNoDefault,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Criterion {
    pub field: String,
    pub operator: String,
    pub value: String,
    pub link: String,
    pub group: i32,
}

// Uri.EscapeDataString on .NET 10 leaves only RFC 3986 unreserved bytes.
// Escaping a pair at once would allow a literal '&' to create a parameter.
fn pair(name: &str, value: &str) -> String {
    const HEX: &[u8] = b"0123456789ABCDEF";
    let mut result = String::with_capacity(name.len() + 1 + value.len());
    for (i, part) in [name, value].into_iter().enumerate() {
        if i == 1 {
            result.push('=');
        }
        for b in part.bytes() {
            if b.is_ascii_alphanumeric() || matches!(b, b'-' | b'_' | b'.' | b'~') {
                result.push(char::from(b));
            } else {
                result.push('%');
                result.push(char::from(HEX[usize::from(b >> 4)]));
                result.push(char::from(HEX[usize::from(b & 15)]));
            }
        }
    }
    result
}

pub fn search_pairs(mode: SearchMode, start: u32, criteria: &[Criterion]) -> Vec<String> {
    let mut pairs = vec![
        "reset=reset".into(),
        "is_deleted=0".into(),
        "as_map=0".into(),
        "browse=0".into(),
    ];
    let index = matches!(mode, SearchMode::Index | SearchMode::IndexNoDefault);
    if index {
        pairs.extend(["sort=2".into(), "order=ASC".into()]);
    }
    pairs.push(format!("start={start}"));
    match mode {
        SearchMode::Recent => pairs.extend(["sort=19".into(), "order=DESC".into()]),
        SearchMode::IndexNoDefault => pairs.push("nodefault=1".into()),
        _ => {}
    }
    // Only contiguous members share a group. Index reads always use flat
    // criteria, including when a live-search filter has a group number.
    let (mut place, mut inside, mut group) = (0, 0, 0);
    for (i, c) in criteria.iter().enumerate() {
        let next = if index { 0 } else { c.group };
        if next == 0 || next != group {
            place += usize::from(i != 0);
            inside = 0;
        }
        group = next;
        let mut prefix = format!("criteria[{place}]");
        if group != 0 {
            if inside == 0 {
                pairs.push(pair(&format!("{prefix}[link]"), "AND"));
            }
            prefix = format!("{prefix}[criteria][{inside}]");
            inside += 1;
        }
        pairs.push(pair(&format!("{prefix}[field]"), &c.field));
        pairs.push(pair(&format!("{prefix}[searchtype]"), &c.operator));
        pairs.push(pair(&format!("{prefix}[value]"), &c.value));
        if i != 0 {
            pairs.push(pair(&format!("{prefix}[link]"), &c.link));
        }
    }
    pairs
}

#[derive(Debug, PartialEq)]
pub enum IdError {
    Groups,
    Digits,
}

/// Navigation requires exactly one positive decimal identity, never a
/// reference inferred from prose or a title.
pub fn read_id(text: &str) -> Result<u64, IdError> {
    let text = text.trim();
    if text.is_empty() || text.encode_utf16().count() > 64 {
        return Err(IdError::Digits);
    }
    let mut groups = text
        .split([' ', '\u{00a0}', '\u{202f}', '\u{2007}'])
        .filter(|s| !s.is_empty());
    let first = groups.next().ok_or(IdError::Digits)?;
    let mut digits = first.to_owned();
    for group in groups {
        if first.encode_utf16().count() > 3 || group.encode_utf16().count() != 3 {
            return Err(IdError::Groups);
        }
        digits.push_str(group);
    }
    if !digits.bytes().all(|b| b.is_ascii_digit()) {
        return Err(IdError::Digits);
    }
    digits
        .parse()
        .ok()
        .filter(|&n| n != 0)
        .ok_or(IdError::Digits)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn criterion(group: i32) -> Criterion {
        Criterion {
            field: "1".into(),
            operator: "contains".into(),
            value: "é &=".into(),
            link: "OR".into(),
            group,
        }
    }

    #[test]
    fn component_escaping_is_not_form_plus_encoding() {
        assert_eq!(
            pair("a[b]", "x y+%&=é~!'()*"),
            "a%5Bb%5D=x%20y%2B%25%26%3D%C3%A9~%21%27%28%29%2A"
        );
        assert_eq!(pair("", "😀"), "=%F0%9F%98%80");
    }

    #[test]
    fn live_groups_restarting_after_a_break_get_a_new_parent() {
        let rows = [1, 1, 0, 1].map(criterion);
        let pairs = search_pairs(SearchMode::Recent, 25, &rows);
        assert_eq!(&pairs[4..7], ["start=25", "sort=19", "order=DESC"]);
        assert_eq!(pairs[7], "criteria%5B0%5D%5Blink%5D=AND");
        assert_eq!(
            pairs[10],
            "criteria%5B0%5D%5Bcriteria%5D%5B0%5D%5Bvalue%5D=%C3%A9%20%26%3D"
        );
        assert_eq!(
            pairs[11],
            "criteria%5B0%5D%5Bcriteria%5D%5B1%5D%5Bfield%5D=1"
        );
        assert!(pairs.contains(&"criteria%5B2%5D%5Blink%5D=AND".to_owned()));
        assert_eq!(pairs.iter().filter(|p| p.ends_with("=AND")).count(), 2);
    }

    #[test]
    fn flat_index_uses_id_order_and_explicit_default_filter_setting() {
        let rows = [3, 3].map(criterion);
        let pairs = search_pairs(SearchMode::IndexNoDefault, 1000, &rows);
        assert_eq!(
            &pairs[4..8],
            ["sort=2", "order=ASC", "start=1000", "nodefault=1"]
        );
        assert_eq!(pairs.len(), 15);
        assert_eq!(pairs[14], "criteria%5B1%5D%5Blink%5D=OR");
        assert!(!pairs.iter().any(|p| p.contains("%5Bcriteria%5D")));
        assert!(
            !search_pairs(SearchMode::Index, 0, &[])
                .iter()
                .any(|p| p.starts_with("nodefault="))
        );
        assert_eq!(search_pairs(SearchMode::Live, 0, &[]).len(), 5);
    }

    #[test]
    fn browser_ids_are_not_free_text() {
        assert_eq!(read_id(" 001\u{202f}234 "), Ok(1234));
        assert_eq!(read_id("1  234\u{00a0}567"), Ok(1234567));
        assert_eq!(read_id("18446744073709551615"), Ok(u64::MAX));
        assert_eq!(read_id("1 23"), Err(IdError::Groups));
        assert_eq!(read_id("1234 567"), Err(IdError::Groups));
        for s in [
            "0",
            "000",
            "",
            "#42",
            "ticket 42",
            "+1",
            "-1",
            "1\t234",
            "４２",
            "18446744073709551616",
        ] {
            assert!(read_id(s).is_err());
        }
        assert!(read_id(&("0".repeat(64) + "1")).is_err());
    }
}
