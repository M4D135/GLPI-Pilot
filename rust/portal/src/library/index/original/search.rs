//! The title index ranks title/category/list metadata with the FTS5
//! coefficients 5/2/1. Neither a body nor text from a prior revision is used.
use super::*;
use crate::library::history::WORDS;
use glpi_pilot::context::plain;
use std::{collections::BTreeSet, sync::LazyLock};
const BAD_TEXT: &str = "Champ texte invalide : text";
const BAD_ID: &str = "L’identifiant du ticket doit contenir uniquement des chiffres et être strictement positif. Aucun numéro n’est déduit d’un titre.";
const OUTSIDE: &str = "Ce ticket ne figure plus dans l’index de ce périmètre.";
struct Match {
    id: u64,
    revision: i64,
    ordinal: usize,
    weight: f64,
    length: usize,
    counts: Vec<u32>,
}
fn text<'a>(a: &'a Value, k: &str, n: usize) -> Result<&'a str> {
    if a[k].is_null() {
        return Ok("");
    }
    a[k].as_str()
        .filter(|v| v.encode_utf16().count() <= n)
        .ok_or(if k == "id" {
            "Champ texte invalide : id"
        } else {
            BAD_TEXT
        })
}
fn terms(text: &str) -> Vec<String> {
    static PATTERN: LazyLock<regex::Regex> =
        LazyLock::new(|| regex::Regex::new(r"[\p{L}\p{N}]{2,64}|\p{N}").unwrap());
    let mut used = BTreeSet::new();
    PATTERN
        .find_iter(&plain(text))
        .map(|m| m.as_str().to_string())
        .filter(|s| used.insert(s.clone()))
        .take(24)
        .collect()
}
fn page(a: &Value) -> Result<(usize, usize)> {
    let limit = a.get("limit").map_or(Ok(30), |v| {
        v.as_u64()
            .filter(|n| (1..=100).contains(n))
            .ok_or("Valeur numérique hors limites : limit")
    })?;
    let offset = a.get("offset").map_or(Ok(0), |v| {
        v.as_u64()
            .filter(|n| *n <= 1_000_000)
            .ok_or("Valeur numérique hors limites : offset")
    })?;
    Ok((limit as usize, offset as usize))
}
impl Library {
    fn approved_seed(&self, id: u64, revision: i64) -> Result<crate::document::Seed> {
        let id = id.to_string();
        let d = self.latest(&id)?;
        if d.central_revision != revision
            || d.pending
            || !self.keys(&format!("alternative/{id}/"))?.is_empty()
        {
            return Err(STALE);
        }
        let current = self.local_copy(&id)?.ok_or(STALE)?;
        if current.central_revision != revision
            || d.content_hash != current.content_hash
            || current.pending
        {
            return Err(STALE);
        }
        Ok(d.seed)
    }
    pub(super) fn indexed_number(&self, a: &Value, role: impl Fn() -> Role) -> Result<u64> {
        let wanted = glpi_pilot::ticket::normalize_id(text(a, "id", 20)?).ok_or(BAD_ID)?;
        let mut result = None;
        self.visit_index(&role, |hit| {
            if hit.id.to_string() == wanted {
                self.approved_seed(hit.id, hit.revision)?;
                result = Some(hit.id);
            }
            Ok(())
        })
        .map_err(|e| if e == EMPTY { OUTSIDE } else { e })?;
        result.ok_or(OUTSIDE)
    }
    pub(super) fn original_search(&self, a: &Value, role: impl Fn() -> Role) -> Result<Value> {
        let query = text(a, "text", 2000)?.trim();
        let (limit, offset) = page(a)?;
        let active = role();
        let exact = if query.len() <= 20 && query.bytes().all(|v| v.is_ascii_digit()) {
            query.trim_start_matches('0')
        } else {
            ""
        };
        let tokens = if exact.is_empty() {
            terms(query)
        } else {
            vec![]
        };
        let mut docs = 0usize;
        let mut total_words = 0usize;
        let mut seen = vec![0usize; tokens.len()];
        let mut matches = Vec::new();
        let h = self.visit_index(&role, |hit| {
            docs += 1;
            if !exact.is_empty() && hit.id.to_string() != exact {
                return Ok(());
            }
            let mut item = Match {
                id: hit.id,
                revision: hit.revision,
                ordinal: docs,
                weight: 0.,
                length: 0,
                counts: vec![0; tokens.len()],
            };
            if !tokens.is_empty() {
                let seed = self.approved_seed(hit.id, hit.revision)?;
                let fallback = if seed.index_values.is_empty() {
                    Some(serde_json::to_value(&seed).map_err(|_| IO)?)
                } else {
                    None
                };
                let fields = fallback
                    .as_ref()
                    .and_then(|v| v["fields"].as_object())
                    .into_iter()
                    .flat_map(|v| v.values())
                    .filter_map(Value::as_str);
                let metadata = seed.index_values.iter().map(String::as_str).chain(fields);
                for (value, weight) in [(seed.title.as_str(), 5), (seed.category.as_str(), 2)]
                    .into_iter()
                    .chain(metadata.map(|s| (s, 1)))
                {
                    let folded = plain(value);
                    for w in WORDS.find_iter(&folded) {
                        total_words += 1;
                        item.length += 1;
                        if let Some(i) = tokens.iter().position(|t| t == w.as_str()) {
                            if item.counts[i] == 0 {
                                seen[i] += 1;
                            }
                            item.counts[i] += weight;
                        }
                    }
                }
                if item.counts.iter().all(|n| *n == 0) {
                    return Ok(());
                }
            }
            matches.push(item);
            Ok(())
        });
        let h = match h {
            Ok(h) => h,
            Err(EMPTY) => {
                return Ok(
                    json!({"state":idle(&self.index_prefix(active)?),"total":0,"items":[],"indexOnly":true}),
                );
            }
            Err(e) => return Err(e),
        };
        let mean = (total_words as f64 / docs.max(1) as f64).max(1.);
        for item in &mut matches {
            let k = 1.2 * (0.25 + 0.75 * item.length as f64 / mean);
            for (&df, &freq) in seen.iter().zip(&item.counts) {
                let w = (((docs - df) as f64 + 0.5) / (df as f64 + 0.5)).ln();
                let idf = if w > 0. { w } else { 1e-6 };
                let n = f64::from(freq);
                item.weight += idf * (n * 2.2) / (n + k);
            }
        }
        matches.sort_unstable_by(|a, b| {
            b.weight
                .total_cmp(&a.weight)
                .then_with(|| b.ordinal.cmp(&a.ordinal))
        });
        let total = matches.len();
        let mut items = Vec::new();
        for hit in matches.into_iter().skip(offset).take(limit) {
            check(active, &role)?;
            let seed = self.approved_seed(hit.id, hit.revision)?;
            let d = self.latest(&hit.id.to_string())?;
            let mut row = json!(seed);
            row.as_object_mut().ok_or(IO)?.remove("fields");
            let text = vectors::text(&d);
            items.push(json!({"key":d.key,"seed":row,"textHash":hash(&text),"embeddingText":text,"score":0,"indexOnly":true}));
        }
        check(active, &role)?;
        Ok(
            json!({"total":total,"items":items,"state":state(&self.state.site,&h,self.embedding_count(&h)?),"indexOnly":true}),
        )
    }
}
