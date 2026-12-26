//! Explicit identity extraction, before evaluating the grammar of a request.
use crate::context::plain;
use regex::Regex;
use std::collections::HashSet;
use std::sync::LazyLock;

macro_rules! patterns {
    ($($name:ident = $pattern:literal;)+) => {
        $(pub(super) static $name: LazyLock<Regex> =
            LazyLock::new(|| Regex::new($pattern).expect(stringify!($name)));)+
    };
}
patterns! {
    MAIL = r"(?im)^\W*(?:(?:objet|sujet|subject)\s*:\s*)?(?:(?:re|tr|fw|fwd)\s*:\s*)*\[[^\]\[#\r\n]{0,60}#\s*([0-9]{1,10})\s*\]";
    AMBIGUOUS = r"\b(?:[0-9]{1,3}(?:\.[0-9]{1,3}){3}|[0-9]{1,2}(?:\s*[/.-]\s*)[0-9]{1,2}(?:\s*[/.-]\s*)[0-9]{2,4}|[0-9]{4}(?:\s*[/.-]\s*)[0-9]{1,2}(?:\s*[/.-]\s*)[0-9]{1,2}|[0-9]{2}(?:[\s.-]+[0-9]{2}){4}|[0-9]{3}[\s.-]+[0-9]{3}[\s.-]+[0-9]{4})\b";
    QUALIFIED = r"\b(?:codes?(?:\s+d['’]erreurs?)?|erreurs?)\s*(?:n[o°º]\s*)?[:=]?\s*$";
    MENTION = r"(?:\b(?:tickets?|dossiers?|incidents?|demandes?|fiches?|interventions?)\s*(?:glpi\s*)?(?:n[o°º]?\s*|numero\s*)?\s*#?\s*|#\s*)([0-9]{1,3}(?:[ .][0-9]{3})+|[0-9]{1,20})\b";
    NEXT = r"^\s*(?:,|et|ou)\s*#?\s*([0-9]{1,3}(?:[ .][0-9]{3})+|[0-9]{1,20})\b";
    QUANTITY = r"^[0-9]{1,2}\s+[a-z]{4,}";
    UNIT = r"(?i)^\s*(?:(?:mm|cm|go|mo|px|dpi|euros?)\b|[€%])";
    EXCLUDED = r"\b(?:pas|ni|sauf|hormis|hors|excepte?|exclu(?:re|s|e|es|ant|ons|ez|ent)?)\s+(?:(?:de|du|des|le|la|les|ce|cet|ces|pour|au|aux)\s+)*$";
    KEEP = r"\b(?:(?:oubli|ignor|ecart|exclu|omet|ferm|clos|clotur|rouvr|supprim|modifi|chang|touch|comment|affect|assign|attribu|valid|annul|archiv|trait|trouv|retrouv|vois|voit|voyez|compren|connai)\w*\s+(?:surtout\s+)?pas|(?:pas|sans)\s+(?:oubli|ignor|ecart|exclu|omet)\w*|n'est-(?:ce|il|elle)\s+pas)\s+(?:(?:de|du|des|le|la|les|ce|cet|ces|pour|au|aux)\s+)*$";
    UNREAD = r"(?i)^\W*(?:\p{L}{2,10}\s*[:#]?\s*)?[0-9]{3,10}\s*[:–—-]\s|^\W*tickets?\s*(?::|id)\s*[0-9]{3,10}\b|\(\s*[0-9]{3,10}\s*\)\W*$";
}

fn id(value: &str) -> Option<String> {
    let digits: String = value
        .chars()
        .filter(char::is_ascii_digit)
        .skip_while(|&c| c == '0')
        .collect();
    (!digits.is_empty()).then_some(digits)
}

/// Numbers explicitly cited as tickets. A GLPI mail subject takes priority.
/// Do not infer identity from a date, an error code or a printer's paper width.
pub fn referenced_ids(question: &str) -> Vec<String> {
    if let Some(sent) = MAIL.captures(question).and_then(|caps| id(&caps[1])) {
        return vec![sent];
    }
    let text = plain(question);
    let mut ids = Vec::new();
    let mut excluded = HashSet::new();
    let spans: Vec<_> = AMBIGUOUS.find_iter(&text).collect();
    let mut cursor = 0;
    while let Some(caps) = MENTION.captures_at(&text, cursor) {
        let mention = caps.get(0).unwrap();
        cursor = mention.end();
        let before = &text[..mention.start()];
        if mention.as_str().starts_with('#') && QUALIFIED.is_match(before) {
            continue;
        }
        let omit = EXCLUDED.is_match(before) && !KEEP.is_match(before);
        let mut start = caps.get(1).unwrap().start();
        loop {
            let tail = &text[cursor..];
            if !spans.iter().any(|m| start < m.end() && cursor > m.start())
                && !UNIT.is_match(tail)
                && let Some(number) = id(&text[start..cursor])
            {
                if omit {
                    excluded.insert(number);
                } else if !ids.contains(&number) {
                    ids.push(number);
                }
            }
            let Some(next) = NEXT.captures(tail) else {
                break;
            };
            let next = next.get(1).unwrap();
            if QUANTITY.is_match(&tail[next.start()..]) {
                break;
            }
            start = cursor + next.start();
            cursor += next.end();
        }
    }
    ids.retain(|number| !excluded.contains(number));
    ids
}

pub(super) fn has_numeric_mention(question: &str) -> bool {
    MENTION.is_match(&plain(question))
}

pub(super) fn names_another(question: &str) -> bool {
    UNREAD.is_match(question) || has_numeric_mention(question)
}
