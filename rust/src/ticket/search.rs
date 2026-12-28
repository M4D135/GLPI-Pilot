//! SearchText for ticket tables and retained personal dossiers.
//! Each word may be in a different cell; quoted phrases stay in one cell.
use super::parse;
use unicode_normalization::UnicodeNormalization;

pub struct Search(Vec<String>);

impl Search {
    pub fn new(query: &str) -> Self {
        let term = query.trim();
        let quoted = term
            .strip_prefix('"')
            .and_then(|s| s.strip_suffix('"'))
            .or_else(|| term.strip_prefix('«').and_then(|s| s.strip_suffix('»')))
            .filter(|s| !s.is_empty());
        let term = quoted.unwrap_or(term).trim();
        if !term.as_bytes().first().is_some_and(u8::is_ascii_digit)
            && let Some(number) = parse(term)
        {
            return Self(vec![number]);
        }
        let folded = fold(term);
        if quoted.is_some() || term.contains('\n') {
            return Self(vec![folded]);
        }
        let mut words: Vec<String> = Vec::new();
        for word in folded.split(' ').filter(|s| !s.is_empty()) {
            let word = word
                .strip_prefix('#')
                .filter(|s| s.as_bytes().first().is_some_and(u8::is_ascii_digit))
                .unwrap_or(word);
            if word.encode_utf16().count() == 1
                && let Some(last) = words.last_mut()
            {
                last.push(' ');
                last.push_str(word);
            } else {
                words.push(word.into());
            }
        }
        Self(words)
    }

    /// Every required trigram must occur in a matching cell. This cheap
    /// prefilter may admit extra records. Always verify with matches().
    pub fn candidate(&self, bits: &[u64; 32]) -> bool {
        self.0.iter().all(|word| {
            word.as_bytes().windows(3).all(|part| {
                let (slot, mask) = trigram(part);
                bits[slot] & mask != 0
            })
        })
    }
    pub fn signature<'a>(cells: impl IntoIterator<Item = &'a str>) -> [u64; 32] {
        let mut bits = [0; 32];
        for cell in cells {
            for part in fold(cell).as_bytes().windows(3) {
                let (slot, mask) = trigram(part);
                bits[slot] |= mask;
            }
        }
        bits
    }
    pub fn matches<'a>(&self, cells: impl IntoIterator<Item = &'a str>) -> bool {
        let mut missing: Vec<_> = self.0.iter().collect();
        if missing.is_empty() {
            return true;
        }
        for cell in cells.into_iter().filter(|s| !s.is_empty()) {
            let text = fold(cell);
            missing.retain(|word| !text.contains(word.as_str()));
            if missing.is_empty() {
                return true;
            }
        }
        false
    }
}

fn trigram(triple: &[u8]) -> (usize, u64) {
    let value = u32::from_be_bytes([0, triple[0], triple[1], triple[2]]);
    let index = (value.wrapping_mul(0x9e3779b1) >> 21) as usize;
    (index >> 6, 1_u64 << (index & 63))
}

#[cfg(test)]
#[test]
fn candidate_cannot_discard_an_exact_match() {
    let cells = [
        "Écran bleu",
        "Ticket #12345",
        "cœur d’entreprise",
        r"C:\Temp\office",
    ];
    let bits = Search::signature(cells);
    for term in [
        "",
        "écran bleu",
        "E\u{301}cran",
        "#12345",
        "office",
        "x",
        "«Écran bleu»",
        "cœur",
        "d’entreprise",
    ] {
        let query = Search::new(term);
        if query.matches(cells) {
            assert!(query.candidate(&bits), "{term}");
        }
    }
    assert!(!Search::new("mot_introuvable").candidate(&bits));
}

fn fold(text: &str) -> String {
    let mut result = String::with_capacity(text.len());
    let mut group = 0;
    for (i, c) in text.char_indices() {
        let value = match c {
            '\u{300}'..='\u{36f}' => continue,
            '\n' => '\n',
            '’' | 'ʼ' => '\'',
            'œ' | 'Œ' => 'o',
            'æ' | 'Æ' => 'a',
            c if c.is_whitespace() => ' ',
            // C# preserves both UTF-16 surrogate code units.
            c if c.len_utf16() > 1 => c,
            c if c.is_ascii() => c.to_ascii_lowercase(),
            c => std::iter::once(c)
                .nfd()
                .next()
                .unwrap_or(c)
                .to_lowercase()
                .next()
                .unwrap_or(c),
        };
        if value.is_ascii_digit() {
            group = (group + 1).min(4);
        } else {
            let digits = &text.as_bytes()[i + c.len_utf8()..];
            let joined = value == ' '
                && (1..=3).contains(&group)
                && digits
                    .get(..3)
                    .is_some_and(|s| s.iter().all(u8::is_ascii_digit))
                && !digits.get(3).is_some_and(u8::is_ascii_digit);
            group = 0;
            if joined {
                continue;
            }
        }
        result.push(value);
        if matches!(c, 'œ' | 'Œ' | 'æ' | 'Æ') {
            result.push('e');
        }
    }
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn text_number_and_location() {
        let row = [
            "N° 1\u{202f}234",
            "Cœur du bâtiment A",
            "RE\u{301}SEAU",
            "L’imprimante",
        ];
        for query in [
            "",
            "reseau coeur",
            "#1234",
            "nº 001234",
            "BATIMENT A",
            "«cœur du»",
            "L'imprimante",
        ] {
            assert!(Search::new(query).matches(row), "{query}");
        }
        for query in ["bâtiment B", "\"coeur reseau\"", "réseau\ncoeur"] {
            assert!(!Search::new(query).matches(row), "{query}");
        }
        assert_eq!(fold("12 345 678 1234 567"), "12345678 1234 567");
    }
}
