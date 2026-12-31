//! Rank literal fragments using the 6.4 FTS5 bm25 weights. No new cleartext
//! index or temporary SQLite database. Only the requested page gets citations.
use super::*;
use glpi_pilot::{context::plain, sheets::passage_family};
use regex::Regex;
use std::{cmp::Reverse, sync::LazyLock};
static TERMS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"[\p{L}\p{N}]{2,64}|\p{N}").unwrap());
use crate::library::history::WORDS;
struct Term {
    word: String,
    family: Option<&'static str>,
    documents: usize,
    idf: f64,
}
pub(super) struct Query {
    terms: Vec<Term>,
    exact: String,
    empty: bool,
    related: bool,
    average: f64,
}
struct Frequency {
    length: usize,
    counts: [usize; 24],
    all: bool,
    related: bool,
}
#[derive(Default, Clone, Copy)]
struct Score {
    weight: f64,
    all: bool,
    related: bool,
}
impl Query {
    fn new(raw: &str) -> Self {
        let text = raw.trim();
        let exact = if text.len() <= 20 && text.bytes().all(|c| c.is_ascii_digit()) {
            text.trim_start_matches('0')
        } else {
            ""
        };
        let raw = if exact.is_empty() { text } else { exact };
        let mut seen = BTreeSet::new();
        let terms: Vec<_> = TERMS
            .find_iter(raw)
            .filter_map(|term| {
                if !seen.insert(term.as_str().to_lowercase()) {
                    return None;
                }
                let word = plain(term.as_str());
                Some(Term {
                    family: passage_family(&word, false),
                    word,
                    documents: 0,
                    idf: 0.0,
                })
            })
            .take(24)
            .collect();
        let related = terms.len() > 1
            && terms.iter().any(|t| t.family.is_some())
            && !terms.iter().any(|t| t.word.chars().any(char::is_numeric));
        Query {
            terms,
            related,
            empty: text.is_empty(),
            exact: exact.into(),
            average: 1.0,
        }
    }
    fn frequencies(&self, body: &str) -> Frequency {
        let mut length = 0;
        let mut counts = [0usize; 24];
        let mut coverage = 0u32;
        for token in WORDS.find_iter(&plain(body)) {
            length += 1;
            let word = token.as_str();
            let family = if self.related {
                passage_family(word, true)
            } else {
                None
            };
            for (i, t) in self.terms.iter().enumerate() {
                if t.word == word {
                    counts[i] += 1;
                    coverage |= 1 << i
                } else if family.is_some() && family == t.family {
                    coverage |= 1 << i
                }
            }
        }
        let all = self.terms.len() > 1 && counts[..self.terms.len()].iter().all(|&n| n > 0);
        let related = self.related && coverage.count_ones() as usize == self.terms.len();
        Frequency {
            length,
            counts,
            all,
            related,
        }
    }
    fn statistics(
        &mut self,
        db: &Library,
        ids: &mut BTreeSet<String>,
        role: Role,
        check: &impl Fn() -> Result<()>,
    ) -> Result<()> {
        if self.terms.is_empty() {
            return Ok(());
        }
        let terms = self
            .terms
            .iter()
            .map(|t| t.word.as_str())
            .collect::<Vec<_>>();
        let (mut docs, mut tokens) = db.exclude_misses(ids, role, &terms, &self.exact, check)?;
        // FTS computes these statistics over the full installation, including
        // tickets outside a status filter. The site boundary is never crossed.
        for id in ids.iter() {
            check()?;
            db.shelf_doc(id)?.visit_fragments(check, |fragment| {
                let f = self.frequencies(fragment["text"].as_str().ok_or(BAD)?);
                docs += 1;
                tokens += f.length;
                for (n, t) in self.terms.iter_mut().enumerate() {
                    t.documents += usize::from(f.counts[n] > 0)
                }
                Ok(())
            })?;
        }
        if docs > 0 && tokens > 0 {
            self.average = tokens as f64 / docs as f64
        }
        for t in &mut self.terms {
            let idf = (((docs - t.documents) as f64 + 0.5) / (t.documents as f64 + 0.5)).ln();
            t.idf = if idf > 0.0 { idf } else { 1e-6 };
        }
        Ok(())
    }
    fn score(&self, text: &str) -> Score {
        if self.terms.is_empty() {
            return Score::default();
        }
        let f = self.frequencies(text);
        let k = 1.2 * (0.25 + 0.75 * f.length as f64 / self.average);
        let mut weight = 0.0;
        for (i, t) in self.terms.iter().enumerate() {
            let freq = f.counts[i] as f64;
            weight += t.idf * ((freq * 2.2) / (freq + k));
        }
        Score {
            weight,
            all: f.all,
            related: f.related,
        }
    }
    fn row_score(&self, d: &Doc, check: &impl Fn() -> Result<()>) -> Result<Score> {
        let mut best = Score::default();
        if !self.empty {
            d.visit_fragments(check, |f| {
                let score = self.score(f["text"].as_str().ok_or(BAD)?);
                best.all |= score.all;
                best.related |= score.related;
                best.weight = best.weight.max(score.weight);
                Ok(())
            })?;
        }
        Ok(best)
    }
}
type Proofs = BTreeSet<(String, String, usize)>;
fn history(d: &Doc, role: Role) -> Result<Proofs> {
    if !d.eligible_precedent() {
        return Ok(BTreeSet::new());
    }
    let ticket = serde_json::from_value(json!(d)).map_err(|_| BAD)?;
    Ok(glpi_pilot::history::confirmed_locations(&ticket, role)
        .into_iter()
        .collect())
}
fn audience(headers: &[Value], row: &[Value]) -> bool {
    headers.len() >= 6
        && headers[0] == "Type"
        && headers[3] == "Contenu"
        && headers[4] == "Informations"
        && headers[5] == "Visibilité"
        && !headers[6..]
            .iter()
            .any(|v| v.as_str().is_some_and(|s| s.to_lowercase() == "visibilité"))
        && row.len() >= 6
        && row[5] == "Publique"
        && row[4].as_str().is_some_and(|s| {
            !s.split(['\n', '\r'])
                .any(|s| matches!(s.trim().to_lowercase().as_str(), "privé" | "private"))
        })
}
struct Evidence {
    citation: Value,
    kind: String,
    confirmed: bool,
}
fn citation(d: &Doc, fragment: &Value, proofs: &Proofs, body_only: bool) -> Result<Evidence> {
    let mut v = fragment["citation"].clone();
    v["chunkKey"] = fragment["chunkKey"].clone();
    v["key"] = json!(d.key);
    v["excerpt"] = fragment["text"].clone();
    v["isPublicSolution"] = json!(false);
    v["current"] = json!(d.confirmed());
    let solution = v["isSolution"] == true && d.eligible_precedent();
    v["isSolution"] = json!(solution);
    let mut kind = String::new();
    if let Some((headers, row)) = d.shelf_line(&v) {
        kind = row
            .first()
            .and_then(Value::as_str)
            .unwrap_or_default()
            .into();
        let body = row.get(3).and_then(Value::as_str).unwrap_or_default();
        if solution && kind.eq_ignore_ascii_case("solution") {
            v["isPublicSolution"] = json!(audience(headers, row));
        } else if kind.eq_ignore_ascii_case("solution")
            && d.eligible_precedent()
            && glpi_pilot::history::administrative_closure(body)
            && v["excerpt"].as_str().is_some_and(|s| body.contains(s))
        {
            v["isAdministrativeClosure"] = json!(true);
        } else if matches!(kind.as_str(), "Suivi" | "Tâche") {
            let origin = (
                v["section"].as_str().ok_or(BAD)?.to_owned(),
                v["sectionKey"].as_str().ok_or(BAD)?.to_owned(),
                v["row"].as_u64().ok_or(BAD)? as usize,
            );
            let excerpt = v["excerpt"].as_str().ok_or(BAD)?;
            if proofs.contains(&origin)
                && excerpt.starts_with(&format!("Type: {kind}\n"))
                && excerpt.contains(&format!("\nContenu: {body}"))
            {
                v["resolutionOrigin"] = json!(kind);
                if body_only {
                    v["excerpt"] = json!(body)
                }
            }
        }
    }
    let confirmed = v["resolutionOrigin"].is_string() || solution;
    Ok(Evidence {
        citation: v,
        kind,
        confirmed,
    })
}
fn page_row(
    d: &Doc,
    q: &Query,
    resolved: bool,
    role: Role,
    check: &impl Fn() -> Result<()>,
) -> Result<Value> {
    let mut picked = Vec::new();
    let mut i = 0usize;
    d.visit_fragments(check, |f| {
        i += 1;
        let score = q.score(f["text"].as_str().ok_or(BAD)?);
        if !q.empty && score.weight == 0.0 {
            return Ok(());
        }
        let solution = (resolved || q.empty) && f["citation"]["isSolution"] == true;
        let rank = (
            Reverse((solution, score.all, score.related, score.weight.to_bits())),
            i,
        );
        if picked.len() < 4 || picked.last().is_some_and(|(key, _, _)| rank < *key) {
            picked.push((rank, score.weight, f.clone()));
            picked.sort_unstable_by_key(|r| r.0);
            picked.truncate(4);
        }
        Ok(())
    })?;
    let proofs = history(d, role)?;
    let mut citations = vec![];
    let mut weight = 0.0f64;
    for (_, score, fragment) in picked {
        let e = citation(d, &fragment, &proofs, resolved)?;
        if resolved && !e.confirmed && matches!(e.kind.as_str(), "Suivi" | "Tâche") {
            continue;
        }
        weight = weight.max(score);
        citations.push(e.citation);
    }
    let s = &d.seed;
    let score = if weight == 0.0 {
        json!(0)
    } else {
        json!(weight.min(1_000_000.0))
    };
    Ok(
        json!({"key":d.key,"ticket":s.ticket,"installation":d.installation,"title":s.title,"status":s.status,
        "statusCode":s.status_code,"category":s.category,"lastModifiedRaw":s.last_modified_raw,"lastModifiedAt":s.last_modified_at,
        "readAt":d.read_at,"detailComplete":d.complete(),"detailsCurrent":d.confirmed(),"pending":d.pending,"conflicts":d.conflict_count(),"score":score,"citations":citations}),
    )
}
impl Library {
    pub(super) fn shelf_search(
        &self,
        a: &Value,
        role: Role,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Value> {
        let query = text(a, "text", 2000)?;
        let site = text(a, "installation", 3000)?;
        let resolved = flag(a, "resolvedOnly")?;
        let (offset, limit) = page(a, 25)?;
        let mut q = Query::new(query);
        if !site.is_empty() && site != self.state.site || !q.empty && q.terms.is_empty() {
            return Ok(json!({"offset":offset,"limit":limit,"total":0,"rows":[]}));
        }
        self.search_page(&mut q, resolved, role, offset, limit, check)
    }
    pub(super) fn search_page(
        &self,
        q: &mut Query,
        resolved: bool,
        role: Role,
        offset: usize,
        limit: usize,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Value> {
        access(role)?;
        let mut ids = self.local_ids()?;
        q.statistics(self, &mut ids, role, check)?;
        let mut hits = BTreeSet::new();
        let mut total = 0usize;
        for id in ids {
            check()?;
            let d = self.shelf_doc(&id)?;
            if resolved && !d.eligible_precedent() {
                continue;
            }
            let score = q.row_score(&d, check)?;
            let exact = q.exact == id;
            if !q.empty && !exact && score.weight == 0.0 {
                continue;
            }
            total += 1;
            let rank = Reverse((exact, score.all, score.related, score.weight.to_bits()));
            hits.insert((rank, d.seed.title.to_ascii_lowercase(), id));
            if hits.len() > offset + limit {
                hits.pop_last();
            }
        }
        let mut rows = Vec::new();
        for (_, _, id) in hits.into_iter().skip(offset) {
            check()?;
            let d = self.shelf_doc(&id)?;
            if resolved && !d.eligible_precedent() {
                return Err(BAD);
            }
            rows.push(page_row(&d, q, resolved, role, check)?);
        }
        Ok(json!({"offset":offset,"limit":limit,"total":total,"rows":rows}))
    }
}
impl Query {
    pub(super) fn resolution(raw: &str) -> Self {
        Self::new(raw)
    }
    /// Search citations are provisional. Read the selected document again,
    /// apply the audience and administrative closure checks, and keep up to
    /// two remedies plus two additional matching passages.
    pub(super) fn recheck(
        &self,
        d: &Doc,
        role: Role,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Vec<Value>> {
        access(role)?;
        if !d.eligible_precedent() {
            return Err(BAD);
        }
        let proofs = history(d, role)?;
        let mut remedies = vec![];
        let mut matches = vec![];
        let mut i = 0usize;
        d.visit_fragments(check, |fragment| {
            i += 1;
            if fragment["citation"]["sectionKey"] == "index" {
                return Ok(());
            }
            let score = self.score(fragment["text"].as_str().ok_or(BAD)?);
            let e = citation(d, fragment, &proofs, true)?;
            if e.citation["isAdministrativeClosure"] == true
                || (!e.confirmed && matches!(e.kind.as_str(), "Suivi" | "Tâche" | "Solution"))
            {
                return Ok(());
            }
            if e.confirmed {
                remedies.push((e.citation["isSolution"] != true, i, e.citation.clone()));
                remedies.sort_unstable_by_key(|r| (r.0, r.1));
                remedies.truncate(2);
            }
            if score.weight > 0.0 {
                matches.push((Reverse(score.weight.to_bits()), i, e.citation));
                matches.sort_unstable_by_key(|r| (r.0, r.1));
                matches.truncate(4);
            }
            Ok(())
        })?;
        let mut rows: Vec<_> = remedies.into_iter().map(|(_, _, v)| v).collect();
        let ids: BTreeSet<_> = rows
            .iter()
            .filter_map(|v| v["chunkKey"].as_str().map(str::to_owned))
            .collect();
        rows.extend(
            matches
                .into_iter()
                .map(|(_, _, v)| v)
                .filter(|v| v["chunkKey"].as_str().is_some_and(|k| !ids.contains(k)))
                .take(2),
        );
        Ok(rows)
    }
}
