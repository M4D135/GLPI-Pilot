//! Rank passages, not documents. FTS5 computes its corpus lengths and document
//! frequencies before filtering disabled sources. Only eligible IDs leave this module.
use super::*;
use glpi_pilot::{context::plain, sheets::passage_family};
use std::sync::LazyLock;
const MAX: usize = 32;
static WORD: LazyLock<regex::Regex> =
    LazyLock::new(|| regex::Regex::new(r"[\p{L}\p{N}\p{Co}]+").unwrap());

pub(in crate::guides) fn tokens(s: &str) -> Vec<String> {
    WORD.find_iter(&plain(s))
        .map(|m| m.as_str().to_string())
        .collect()
}
struct Term {
    parts: Vec<String>,
    family: Option<&'static str>,
    prefix: bool,
    documents: usize,
}
impl Term {
    fn new(t: &str, exact: bool) -> Option<Self> {
        let normalized = plain(t);
        let parts = tokens(&normalized);
        if parts.is_empty() {
            return None;
        }
        let family = if exact {
            None
        } else {
            passage_family(&normalized, false)
        };
        let prefix = !exact
            && family.is_none()
            && normalized.encode_utf16().count() >= 4
            && !normalized.chars().any(char::is_numeric);
        Some(Self {
            parts,
            family,
            prefix,
            documents: 0,
        })
    }
    fn count(&self, text: &[String]) -> u16 {
        let mut found = 0;
        for (i, s) in text.iter().enumerate() {
            let phrase = &self.parts[..];
            if self.family.is_some() && self.family == passage_family(s, true)
                || text[i..].starts_with(phrase)
                || self.prefix && phrase.len() == 1 && s.starts_with(&phrase[0])
                || self.family == Some("mail")
                    && s == "e"
                    && text.get(i + 1).is_some_and(|v| v == "mail" || v == "mails")
            {
                found += 1;
            }
        }
        found
    }
}
fn terms(text: &str) -> Vec<Term> {
    let words = content_words(text);
    let code = words
        .iter()
        .any(|w| w.chars().any(char::is_numeric) && w.chars().any(char::is_alphabetic));
    let mut terms = words
        .iter()
        .filter_map(|s| Term::new(s, code))
        .take(MAX)
        .collect::<Vec<_>>();
    if !code && terms.len() < MAX {
        // Also recognize "télé travail" and "télé-travail" in a guide that spells
        // this as a single word. Never join across punctuation or an error code.
        let folded = plain(text);
        let parts = WORD.find_iter(&folded).collect::<Vec<_>>();
        let joinable = |s: &str| {
            s.chars().count() >= 3
                && s.chars().all(char::is_alphabetic)
                && !content_words(s).is_empty()
        };
        for pair in parts.windows(2) {
            if terms.len() == MAX {
                break;
            }
            let separator = &folded[pair[0].end()..pair[1].start()];
            let (left, right) = (pair[0].as_str(), pair[1].as_str());
            if (separator == "-" || separator.trim().is_empty())
                && joinable(left)
                && joinable(right)
                && let Some(term) = Term::new(&format!("{left}{right}"), true)
                && !terms.iter().any(|t| t.parts == term.parts)
            {
                terms.push(term);
            }
        }
    }
    terms
}
fn pages(hub: &Hub, g: &Guide) -> Result<Index> {
    // Old encrypted indexes contain distinct roots only. Never count them
    // as occurrences. Read the verified original until the next preparation.
    if let Some((digest, size)) = &g.index
        && g.frequencies
    {
        let index: Index =
            serde_json::from_slice(&hub.blob(&g.id, "idx", *size, digest)?).map_err(|_| IO)?;
        if index.len() != g.count || index.iter().any(|terms| terms.len() > 900) {
            return Err(IO);
        }
        return Ok(index);
    }
    Ok(index(&hub.parts(&g.id)?))
}
pub(in crate::guides) fn order<'a>(
    hub: &'a Hub,
    q: &str,
    role: &impl Fn() -> Role,
) -> Result<Vec<(&'a String, usize)>> {
    let mut terms = terms(q);
    if terms.is_empty() {
        return Ok(vec![]);
    }
    let mut candidates = vec![];
    let (mut docs, mut length) = (0usize, 0usize);
    for guide in &hub.catalog.items {
        check_scope(role(), hub.role)?;
        let name = tokens(&guide.name);
        let title: Vec<_> = terms.iter().map(|t| t.count(&name)).collect();
        for (i, page) in pages(hub, guide)?.iter().enumerate() {
            if i % 256 == 0 {
                check_scope(role(), hub.role)?;
            }
            docs += 1;
            let size = name.len() + page.len();
            length += size;
            let mut counts = [0u16; MAX];
            let mut matches = false;
            for (j, t) in terms.iter_mut().enumerate() {
                // Keep integral counts by storing twice the weighted frequency.
                counts[j] = 2 * t.count(page) + title[j];
                if counts[j] > 0 {
                    t.documents += 1;
                    matches = true;
                }
            }
            if matches && guide.enabled {
                candidates.push((&guide.id, i, size, counts));
            }
        }
    }
    if candidates.is_empty() {
        return Ok(vec![]);
    }
    let idf: Vec<_> = terms
        .iter()
        .map(|t| {
            let weight = (((docs - t.documents) as f64 + 0.5) / (t.documents as f64 + 0.5)).ln();
            if weight > 0.0 { weight } else { 1e-6 }
        })
        .collect();
    let average = length as f64 / docs as f64;
    let mut ranked = candidates
        .into_iter()
        .map(|(id, i, size, counts)| {
            let k = 1.2 * (0.25 + 0.75 * size as f64 / average);
            let score = idf
                .iter()
                .zip(counts)
                .map(|(idf, n)| {
                    let f = n as f64 * 0.5;
                    idf * ((f * 2.2) / (f + k))
                })
                .sum::<f64>();
            (score, id, i)
        })
        .collect::<Vec<_>>();
    ranked.sort_unstable_by(|a, b| {
        b.0.total_cmp(&a.0)
            .then_with(|| a.1.cmp(b.1))
            .then_with(|| a.2.cmp(&b.2))
    });
    Ok(ranked.into_iter().map(|(_, id, i)| (id, i)).collect())
}
