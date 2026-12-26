//! Local formatting from web/js/pages/assistant/mots.js. JavaScript strings
//! are sequences of UTF-16 units, including possible unmatched surrogates.

/// Replace only ASCII spaces before : ; ? ! » or after «.
pub fn spaced(text: &[u16]) -> Vec<u16> {
    let mut result = text.to_vec();
    for (i, pair) in text.windows(2).enumerate() {
        match (pair[0], pair[1]) {
            (0x20, 0x3a | 0x3b | 0x3f | 0x21 | 0xbb) => result[i] = 0xa0,
            (0xab, 0x20) => result[i + 1] = 0xa0,
            _ => {}
        }
    }
    result
}

// ECMAScript WhiteSpace + LineTerminator, used by both \s and trimEnd.
// Unlike Unicode White_Space, this includes U+FEFF and excludes U+0085.
fn js_space(unit: u16) -> bool {
    matches!(unit, 0x09..=0x0d | 0x20 | 0xa0 | 0x1680 | 0x2000..=0x200a |
        0x2028 | 0x2029 | 0x202f | 0x205f | 0x3000 | 0xfeff)
}

/// Find (^|\s)N[.)]\s for successive N starting at 1. Keep the one
/// whitespace unit after each marker, even when it is a line break.
pub fn stepped(text: &[u16]) -> Vec<u16> {
    let mut rest = text;
    let mut shown = Vec::with_capacity(text.len());
    let mut step = 1usize;
    loop {
        let digits = step.to_string();
        let width = digits.len() + 2;
        let found = rest.windows(width).enumerate().find(|(i, part)| {
            (*i == 0 || js_space(rest[*i - 1]))
                && matches!(part[width - 2], 0x2e | 0x29)
                && js_space(part[width - 1])
                && part[..digits.len()]
                    .iter()
                    .copied()
                    .eq(digits.bytes().map(u16::from))
        });
        let Some((at, marker)) = found else {
            if step <= 2 {
                shown.clear();
                rest = text;
            }
            shown.extend_from_slice(rest);
            return shown;
        };
        let mut end = at;
        while end > 0 && js_space(rest[end - 1]) {
            end -= 1;
        }
        shown.extend_from_slice(&rest[..end]);
        if at != 0 || step > 1 {
            shown.push(u16::from(b'\n'));
        }
        shown.extend_from_slice(marker);
        rest = &rest[at + width..];
        step += 1;
    }
}

fn plural(digits: &str, one: &str, many: &str) -> String {
    let mut line = String::new();
    for (index, digit) in digits.bytes().enumerate() {
        if index != 0 && (digits.len() - index).is_multiple_of(3) {
            line.push('\u{202f}');
        }
        line.push(digit as char);
    }
    line.push(' ');
    line.push_str(if digits == "1" { one } else { many });
    line
}

pub fn work_line(read: u32, kept: Option<u32>, removed: u32) -> String {
    if read == 0 {
        return "Aucun ticket lu".into();
    }
    let mut line = plural(&read.to_string(), "ticket lu", "tickets lus");
    match kept {
        None => {}
        Some(0) => line.push_str(", aucun retenu"),
        Some(n) => {
            line.push_str(", ");
            line.push_str(&plural(&n.to_string(), "retenu", "retenus"));
        }
    }
    if removed > 0 {
        line.push_str(", ");
        line.push_str(&plural(
            &removed.to_string(),
            "phrase retirée",
            "phrases retirées",
        ));
    }
    line
}

pub fn seconds(ms: f64) -> String {
    // Intl.NumberFormat receives zero for NaN via formatNumber. The suffix stays singular.
    if ms.is_nan() {
        return "0 seconde".to_owned();
    }
    if ms == f64::INFINITY {
        return "∞ secondes".to_owned();
    }
    // All negative intervals are clamped to 1, so JS and Rust only need to
    // agree on how to round positive ties. Keep large counts out of u32.
    let count = (ms / 1000.0).round().max(1.0);
    plural(&count.to_string(), "seconde", "secondes")
}

#[cfg(test)]
mod tests {
    use super::*;

    fn units(s: &str) -> Vec<u16> {
        s.encode_utf16().collect()
    }

    #[test]
    fn spacing_only_changes_targeted_ascii_spaces() {
        for (text, expected) in [
            ("", ""),
            ("« : ; ? ! »", "«\u{a0}:\u{a0};\u{a0}?\u{a0}!\u{a0}»"),
            ("«  été  !  »", "«\u{a0} été \u{a0}! \u{a0}»"),
            (
                "💬 東京\t? مرحبا\u{202f}! \n: ..",
                "💬 東京\t? مرحبا\u{202f}! \n: ..",
            ),
        ] {
            let result = spaced(&units(text));
            assert_eq!(result, units(expected));
            assert_eq!(spaced(&result), result);
        }
    }

    #[test]
    fn require_two_successive_markers_and_stop_at_first_gap() {
        for text in [
            "",
            "1.",
            "1. seul",
            "1. seul 3. suite",
            "1. seul 2.",
            "1. seul 2.suite",
            "a1. A 2. B",
            "01. A 2. B",
        ] {
            assert_eq!(stepped(&units(text)), units(text));
        }
        for (text, expected) in [
            (
                "Avant : 1. un  2) deux 4. quatre",
                "Avant :\n1. un\n2) deux 4. quatre",
            ),
            ("  1. un 2) deux", "\n1. un\n2) deux"),
            ("1. 2. ", "1. \n2. "),
            ("1.\r\nA \r\n2)\tB\n", "1.\r\nA\n2)\tB\n"),
            ("1. A 3. B 2. C 3. D", "1. A 3. B\n2. C\n3. D"),
        ] {
            assert_eq!(stepped(&units(text)), units(expected));
        }
        let steps: Vec<_> = (1..=12).map(|i| format!("{i}) 続き")).collect();
        assert_eq!(stepped(&units(&steps.join(" "))), units(&steps.join("\n")));
    }

    #[test]
    fn ecmascript_whitespace_and_unpaired_surrogates_preserved() {
        for ch in [
            '\u{feff}', '\u{a0}', '\u{2028}', '\u{2029}', '\u{200a}', '\u{202f}', '\u{b}', '\u{c}',
            '\u{3000}',
        ] {
            let text = format!("1){ch}α{ch}2.{ch}💬");
            assert_eq!(stepped(&units(&text)), units(&format!("1){ch}α\n2.{ch}💬")));
        }
        for ch in ['\u{85}', '\u{180e}', '\u{200b}', '\u{2060}'] {
            let text = units(&format!("1. α{ch}2. 💬"));
            assert_eq!(stepped(&text), text);
        }
        assert_eq!(spaced(&[0xd800, 32, 63, 0xdc00]), [0xd800, 160, 63, 0xdc00]);
        assert_eq!(
            stepped(&[49, 46, 32, 0xd800, 32, 50, 41, 32, 0xdc00]),
            [49, 46, 32, 0xd800, 10, 50, 41, 32, 0xdc00]
        );
    }

    #[test]
    fn counts_keep_unknown_and_zero_distinct() {
        assert_eq!(work_line(0, Some(3), 2), "Aucun ticket lu");
        assert_eq!(work_line(1, None, 0), "1 ticket lu");
        assert_eq!(work_line(2, Some(0), 0), "2 tickets lus, aucun retenu");
        assert_eq!(
            work_line(9, Some(1), 1),
            "9 tickets lus, 1 retenu, 1 phrase retirée"
        );
        assert_eq!(
            work_line(u32::MAX, Some(1000), 2048),
            "4\u{202f}294\u{202f}967\u{202f}295 tickets lus, 1\u{202f}000 retenus, 2\u{202f}048 phrases retirées"
        );
    }

    #[test]
    fn duration_rounds_then_clamps_without_a_u32_overflow() {
        for ms in [-1500., 0., 499.99, 500., 1499.999] {
            assert_eq!(seconds(ms), "1 seconde");
        }
        assert_eq!(seconds(1500.), "2 secondes");
        assert_eq!(seconds(2499.99), "2 secondes");
        assert_eq!(seconds(2500.), "3 secondes");
        assert_eq!(seconds(999500.), "1\u{202f}000 secondes");
        assert_eq!(
            seconds(4294967296000.),
            "4\u{202f}294\u{202f}967\u{202f}296 secondes"
        );
    }
}
