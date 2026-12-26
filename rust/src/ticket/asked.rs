use super::{
    grammar::*,
    references::{names_another, referenced_ids},
};
use regex::Regex;
use std::sync::LazyLock;
use unicode_normalization::UnicodeNormalization;

fn plain(text: &str) -> String {
    static HASH: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"#\s*([0-9])").unwrap());
    normalize(&HASH.replace_all(text, " ticket $1"))
}

pub(super) fn normalize(text: &str) -> String {
    static MARKS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"\p{Mn}").unwrap());
    static SIGNS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"[^\p{L}\p{Nd}]+").unwrap());
    let decomposed: String = text.nfd().collect();
    let words = MARKS.replace_all(&decomposed, "");
    SIGNS.replace_all(&words, " ").trim().to_lowercase()
}

fn foreign(sentence: &str) -> usize {
    sentence
        .split_whitespace()
        .filter(|word| {
            ![
                &NEUTRAL, &PEOPLE, &STUCK, &SUMMARY, &EVENTS, &CONTENT, &MOVED, &PERFORMED,
                &SETTLED,
            ]
            .iter()
            .any(|set| set.contains(*word))
        })
        .count()
}

// A past participle is evidence only when preceded by an auxiliary.
// "Ferme le ticket" must not be interpreted as a request for its history.
fn strength(sentence: &str, strangers: usize) -> usize {
    if TOSOMEBODY.is_match(sentence) {
        return 0;
    }
    let mut sentence = sentence.to_string();
    for (pattern, word) in TURNS.iter() {
        if let std::borrow::Cow::Owned(changed) = pattern.replace_all(&sentence, *word) {
            sentence = changed;
        }
    }
    let words: Vec<_> = sentence.split_whitespace().collect();
    let asks = words.iter().any(|w| ASKING.contains(*w));
    let (mut value, mut unknown, mut people) = (0, 0, false);
    for (i, &word) in words.iter().enumerate() {
        if MOVED.contains(word) || PERFORMED.contains(word) || SETTLED.contains(word) {
            if !words[i.saturating_sub(4)..i]
                .iter()
                .any(|w| AUXILIARY.contains(*w))
            {
                return 0;
            }
            if MOVED.contains(word) {
                value = value.max(3);
            } else if asks {
                value = value.max(if PERFORMED.contains(word) || ITWAS.is_match(&sentence) {
                    3
                } else {
                    2
                });
            }
        } else if word == "contenance" {
            value = value.max(1);
        } else if SUMMARY.contains(word) {
            value = 4;
        } else if EVENTS.contains(word) {
            value = value.max(3);
        } else if CONTENT.contains(word) || asks && STUCK.contains(word) {
            value = value.max(2);
        } else if PEOPLE.contains(word) {
            people = true;
        } else if !NEUTRAL.contains(word) && !STUCK.contains(word) {
            unknown += 1;
        }
    }
    if people && value < 3 || unknown > 0 && (value != 4 || unknown > strangers) {
        0
    } else {
        value
    }
}

/// Select the ticket to summarize. An empty held ID means no ticket is open.
/// Quoted instructions, multiple references and mixed actions are not summaries.
pub fn asked(question: &str, held: &str) -> Option<String> {
    if question.encode_utf16().count() > 300
        || question.contains(['«', '"', '“'])
        || ALSO.is_match(question)
    {
        return None;
    }
    let ids = referenced_ids(question);
    if ids.len() > 1 {
        return None;
    }
    let number = ids.first().map(String::as_str);
    // Never recover an excluded or non-ticket number from normalized text,
    // which has already lost date separators and units.
    if number.is_none() && super::references::has_numeric_mention(question) {
        return None;
    }
    let held = if names_another(question) {
        None
    } else {
        super::parse(held)
    };
    if let Some(order) = ORDER.captures(&plain(question)) {
        let bare = order
            .iter()
            .skip(1)
            .flatten()
            .next()
            .map(|m| m.as_str().trim_start_matches('0'));
        if let Some(id) = bare {
            if id.is_empty() || number.is_some_and(|n| n != id) {
                return None;
            }
            return super::parse(id);
        }
        return number.map(str::to_owned).or(held);
    }
    let sentences: Vec<_> = SENTENCES
        .split(question)
        .map(plain)
        .filter(|s| !s.is_empty())
        .collect();
    for (index, sentence) in sentences.iter().enumerate() {
        let named = |s: &str| number.is_none_or(|n| n == s.trim_start_matches('0'));
        let (rest, ticket, least, strangers) =
            if let Some(id) = number.filter(|_| REFERENCE.is_match(sentence)) {
                (
                    REFERENCE.replace_all(sentence, " ").to_string(),
                    id.to_owned(),
                    1,
                    1,
                )
            } else if index == 0
                && let Some(label) = LABEL.captures(question).filter(|m| named(&m[1]))
            {
                let (_, rest) = sentence.split_once(&label[1])?;
                (rest.to_owned(), super::parse(&label[1])?, 2, 1)
            } else if let Some(bare) = BARE.captures(sentence).filter(|m| named(&m[1])) {
                (
                    BARE.replace(sentence, "").to_string(),
                    super::parse(&bare[1])?,
                    2,
                    1,
                )
            } else if number.is_none()
                && index == 0
                && held.is_some()
                && !sentence.bytes().any(|b| b.is_ascii_digit())
            {
                (
                    sentence.clone(),
                    held.clone()?,
                    if MEANT.is_match(sentence) { 1 } else { 3 },
                    0,
                )
            } else {
                continue;
            };
        if OTHER.is_match(sentence)
            || sentences[..index].iter().map(|s| foreign(s)).sum::<usize>() > 2
        {
            return None;
        }
        let mut rest = rest.split_whitespace().collect::<Vec<_>>().join(" ");
        if COURTESY.replace(&format!("{rest} "), "").trim().is_empty()
            && let Some(next) = sentences.get(index + 1)
        {
            rest = next.clone();
        }
        let combined = format!("{} {}", rest, sentences[index + 1..].join(" "));
        return (least < 3 && BEGINS.is_match(&rest)
            || strength(&rest, strangers) >= least
            || strength(combined.trim(), strangers) >= least)
            .then_some(ticket);
    }
    None
}
