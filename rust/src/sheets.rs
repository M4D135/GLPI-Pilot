//! Local help sheets. Keep the search, key numbering and binary format aligned
//! with Core/RelaisSheets.cs and Core/RelaisShippedVectors.cs.

mod vectors;
mod words;

pub use vectors::{DIMENSION, Vectors, cosine, pack, shipped_vectors};
pub(crate) use words::distinctive;
pub use words::{content_words, passage_family};

use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::{HashMap, HashSet};
use std::sync::LazyLock;

const SOURCE: &str = include_str!("../../src/GlpiPilot/Resources/fiches-generales.json");
const DEPTH: usize = 60;
const MERGE_CONSTANT: f64 = 20.0;
pub const SHEET_THRESHOLD: f64 = 0.55;

#[derive(Debug, Deserialize)]
struct Entry {
    titre: String,
    #[serde(default)]
    questions: Option<Vec<String>>,
    reponse: String,
}

#[derive(Debug, Serialize)]
pub struct Sheet {
    pub key: String,
    pub title: String,
    pub questions: Vec<String>,
    pub answer: String,
    #[serde(skip)]
    pub vector_text: String,
    #[serde(skip)]
    pub content_hash: String,
    #[serde(skip)]
    digest: [u8; 32],
    #[serde(skip)]
    weights: HashMap<String, usize>,
    #[serde(skip)]
    length: usize,
    #[serde(skip)]
    pub title_words: Vec<String>,
    #[serde(skip)]
    pub topics: HashSet<String>,
}

// String.Length in the original code counts UTF-16 code units.
fn cut(text: &str, limit: usize) -> &str {
    if text.len() <= limit {
        return text;
    }
    let mut room = limit;
    for (offset, c) in text.char_indices() {
        if c.len_utf16() > room {
            return &text[..offset];
        }
        room -= c.len_utf16();
    }
    text
}

impl Sheet {
    fn new(number: usize, entry: Entry) -> Self {
        let Entry {
            titre: title,
            questions,
            reponse: answer,
        } = entry;
        let questions = questions.unwrap_or_default();
        let asked = questions.join(" ");
        let vector_text = cut(&format!("{title}. {asked} {answer}"), 900).to_owned();
        let digest = Sha256::digest(&vector_text);
        let title_words = content_words(&title);
        let topics = content_words(&format!("{title} {asked}"))
            .into_iter()
            .collect();
        let mut weights = HashMap::new();
        // Repetition within one field counts once, across fields the weights add up.
        for (words, weight) in [
            (title_words.clone(), 3),
            (content_words(&asked), 2),
            (content_words(&answer), 1),
        ] {
            for word in words {
                *weights.entry(word).or_default() += weight;
            }
        }
        let length = weights.values().sum();
        Self {
            key: format!("fiche:{number}"),
            title,
            answer,
            questions,
            vector_text,
            content_hash: format!("{digest:x}"),
            digest: digest.into(),
            title_words,
            topics,
            weights,
            length,
        }
    }

    pub fn weights(&self) -> &HashMap<String, usize> {
        &self.weights
    }

    pub fn weight(&self, word: &str) -> usize {
        self.weights.get(word).copied().unwrap_or_default()
    }

    pub fn is_about(&self, word: &str) -> bool {
        self.weight(word) >= 2
    }

    pub fn named_by(&self, message: &str, all: &[Sheet]) -> bool {
        let words = content_words(message);
        self.title_words.iter().any(|key| {
            key.encode_utf16().count() >= 5
                && words.contains(key)
                && all
                    .iter()
                    .filter(|sheet| sheet.title_words.contains(key))
                    .take(3)
                    .count()
                    <= 2
        })
    }
}

/// Read the original case-insensitive JSON format. A sheet's number is its one-based position.
pub fn parse(json: &str) -> serde_json::Result<Vec<Sheet>> {
    let rows = serde_json::from_str::<Option<Vec<serde_json::Value>>>(
        json.trim_start_matches('\u{feff}'),
    )?
    .unwrap_or_default();
    rows.into_iter()
        .enumerate()
        .map(|(index, mut row)| {
            if let Some(fields) = row.as_object_mut() {
                *fields = std::mem::take(fields)
                    .into_iter()
                    .map(|(k, v)| (k.to_ascii_lowercase(), v))
                    .collect();
            }
            serde_json::from_value(row).map(|entry| Sheet::new(index + 1, entry))
        })
        .collect()
}

pub fn all() -> &'static [Sheet] {
    static ALL: LazyLock<Vec<Sheet>> =
        LazyLock::new(|| parse(SOURCE).expect("Invalid embedded help sheets"));
    &ALL
}

/// BM25 on the supplied subset. A stable sort preserves file order on ties.
pub fn by_words<'a>(sheets: &'a [Sheet], text: &str) -> Vec<&'a Sheet> {
    by_words_in(&sheets.iter().collect::<Vec<_>>(), text)
}

fn by_words_in<'a>(sheets: &[&'a Sheet], text: &str) -> Vec<&'a Sheet> {
    if sheets.is_empty() {
        return vec![];
    }
    let words = content_words(text);
    let average =
        (sheets.iter().map(|s| s.length).sum::<usize>() as f64 / sheets.len() as f64).max(1.0);
    let mut scores = vec![0.0; sheets.len()];
    for word in words {
        let holders = sheets.iter().filter(|s| s.weight(&word) > 0).count();
        let rarity = (1.0 + ((sheets.len() - holders) as f64 + 0.5) / (holders as f64 + 0.5)).ln();
        for (sheet, score) in sheets.iter().zip(&mut scores) {
            let count = sheet.weight(&word) as f64;
            if count > 0.0 {
                *score += rarity * count * 2.2
                    / (count + 1.2 * (0.25 + 0.75 * sheet.length as f64 / average));
            }
        }
    }
    let mut scored: Vec<_> = sheets
        .iter()
        .copied()
        .zip(scores)
        .filter(|(_, score)| *score > 0.0)
        .collect();
    scored.sort_by(|a, b| b.1.total_cmp(&a.1));
    scored.into_iter().map(|(sheet, _)| sheet).collect()
}

#[derive(Clone, Copy, Debug, Serialize)]
pub struct Hit<'a> {
    pub sheet: &'a Sheet,
    pub closeness: Option<f64>,
}

/// Previously computed BGE-M3 vectors for this installation, indexed by sheet key.
/// A cached vector is trusted only while the sheet has the same content hash.
#[derive(Default)]
pub struct SearchOptions<'a> {
    pub cache: HashMap<&'a str, (&'a str, &'a [u8])>,
    pub worked: &'a [&'a str],
    pub failed: &'a [&'a str],
    pub widened: &'a [&'a str],
}

pub fn rank<'a>(sheets: &'a [Sheet], text: &str, vector: Option<&[u8]>) -> Vec<Hit<'a>> {
    rank_with(sheets, text, vector, &SearchOptions::default())
}

/// LibraryInquiry's first question on a workstation without tickets, live
/// articles, a reranker or any previous attempts. Only public help is offered.
pub fn suggestions<'a>(sheets: &'a [Sheet], text: &str, vector: Option<&[u8]>) -> Vec<Hit<'a>> {
    suggestions_after(sheets, text, vector, &[])
}

/// Keep the original question on a retry. Remove attempted keys (including
/// the first offer when rejected) before computing BM25 statistics and ranks.
pub fn suggestions_after<'a>(
    sheets: &'a [Sheet],
    text: &str,
    vector: Option<&[u8]>,
    tried: &[&str],
) -> Vec<Hit<'a>> {
    let remaining: Vec<_> = sheets
        .iter()
        .filter(|s| !tried.contains(&s.key.as_str()))
        .collect();
    let context = crate::context::RemedyContext::new(text, true);
    let searched = cut(text, 2000);
    let asked = distinctive(searched);
    let mut close: Vec<_> = rank_subset(&remaining, searched, vector, &SearchOptions::default())
        .into_iter()
        .filter(|hit| match hit.closeness {
            Some(score) => score >= SHEET_THRESHOLD,
            None => {
                !asked.is_empty()
                    && asked.iter().filter(|word| hit.sheet.is_about(word)).count()
                        >= asked.len().min(2)
            }
        })
        .take(4)
        .filter(|hit| context.fits(&hit.sheet.answer, &hit.sheet.title))
        .collect();
    if let Some(first) = close.first().and_then(|hit| hit.closeness) {
        close.retain(|hit| hit.closeness.is_none_or(|score| first - score <= 0.02));
    }
    close.truncate(2);
    close
}

/// Fuse lexical and semantic ranks. No embedding is fabricated when the caller
/// has no model. These are candidates, before any presentation thresholds.
pub fn rank_with<'a>(
    sheets: &'a [Sheet],
    text: &str,
    vector: Option<&[u8]>,
    options: &SearchOptions<'_>,
) -> Vec<Hit<'a>> {
    rank_subset(&sheets.iter().collect::<Vec<_>>(), text, vector, options)
}

fn rank_subset<'a>(
    sheets: &[&'a Sheet],
    text: &str,
    vector: Option<&[u8]>,
    options: &SearchOptions<'_>,
) -> Vec<Hit<'a>> {
    let known: HashMap<_, _> = sheets
        .iter()
        .enumerate()
        .map(|(i, s)| (s.key.as_str(), i))
        .collect();
    let mut meaning = Vec::new();
    let mut closeness = vec![None; sheets.len()];
    if let Some(query) = vector {
        for (i, sheet) in sheets.iter().enumerate() {
            let stored = options
                .cache
                .get(sheet.key.as_str())
                .filter(|(hash, _)| *hash == sheet.content_hash);
            let candidate = stored.map(|(_, value)| *value).or_else(|| {
                if query.len() == DIMENSION {
                    shipped_vectors().get_digest(&sheet.digest)
                } else {
                    None
                }
            });
            if let Some(values) = candidate {
                let score = cosine(query, values);
                meaning.push((i, score, stored.is_some()));
                closeness[i] = Some(score);
            }
        }
        // The original search visits local rows first, then fills gaps from
        // the embedded index. Preserve that order on identical cosines.
        meaning.sort_by(|a, b| b.1.total_cmp(&a.1).then_with(|| b.2.cmp(&a.2)));
    }
    let widened = if options.widened.is_empty() {
        None
    } else {
        Some(format!("{} {}", text, options.widened.join(" ")))
    };
    let lexical = by_words_in(sheets, widened.as_deref().unwrap_or(text));
    let mut scores = vec![0.0; sheets.len()];
    let mut order = Vec::new();
    let mut add = |ranking: Vec<usize>, weight: f64| {
        for (position, index) in ranking.into_iter().take(DEPTH).enumerate() {
            if scores[index] == 0.0 {
                order.push(index);
            }
            scores[index] += weight / (MERGE_CONSTANT + position as f64);
        }
    };
    add(
        options
            .worked
            .iter()
            .filter_map(|key| known.get(key).copied())
            .collect(),
        0.7,
    );
    add(lexical.iter().map(|s| known[s.key.as_str()]).collect(), 0.5);
    add(meaning.iter().map(|&(i, _, _)| i).collect(), 1.0);
    order.sort_by(|&a, &b| scores[b].total_cmp(&scores[a]));
    order
        .into_iter()
        .filter(|&i| !options.failed.contains(&sheets[i].key.as_str()))
        .map(|i| Hit {
            sheet: sheets[i],
            closeness: closeness[i],
        })
        .collect()
}

/// Apply a real reranker to the first ten eligible candidates. A missing, partial
/// or invalid result leaves the entire order unchanged, as in RelaisRankRun.
pub fn rerank(
    hits: &mut [Hit<'_>],
    text: &str,
    score: impl FnOnce(&str, &[&str]) -> Option<Vec<f32>>,
) {
    if text.trim().is_empty() {
        return;
    }
    let pool: Vec<_> = hits
        .iter()
        .copied()
        .enumerate()
        .filter(|(_, hit)| {
            !hit.closeness.is_some_and(|c| c < SHEET_THRESHOLD)
                && !hit.sheet.vector_text.trim().is_empty()
        })
        .take(10)
        .collect();
    if pool.is_empty() {
        return;
    }
    let passages: Vec<_> = pool
        .iter()
        .map(|(_, hit)| cut(&hit.sheet.vector_text, 1200))
        .collect();
    let Some(scores) = score(cut(text, 4096), &passages) else {
        return;
    };
    if scores.len() != pool.len() || !scores.iter().all(|n| n.is_finite()) {
        return;
    }
    let mut order: Vec<_> = (0..pool.len()).collect();
    order.sort_by(|&a, &b| scores[b].partial_cmp(&scores[a]).unwrap());
    for ((slot, _), source) in pool.iter().zip(order) {
        hits[*slot] = pool[source].1;
    }
}

#[cfg(test)]
mod tests;
