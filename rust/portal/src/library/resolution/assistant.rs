//! Cited library answers for the original Relais window. Search only the latest
//! complete, conflict-free revision. Do not mix incidents and public solutions.
use super::{Evidence, Library, Result, Role, Word, require, terms};
use serde_json::{Value, json};
use std::cmp::Reverse;
const STALE: &str = "Cette source n’est plus dans la conversation. Posez de nouveau la question.";
const MAX_HITS: usize = 5;

struct Hit {
    score: (usize, usize, usize),
    number: u64,
    source: Value,
}
pub(crate) struct Search {
    terms: Vec<Word>,
    hits: Vec<Hit>,
    limit: usize,
    count: usize,
}
impl Search {
    pub(crate) fn new(q: &str) -> Result<Self> {
        if q.trim().is_empty() || q.encode_utf16().count() > 4000 {
            return Err("Saisissez une demande.");
        }
        let mut words = terms(q);
        words.sort_by_key(|t| !t.code);
        words.truncate(12);
        Ok(Self {
            terms: words,
            hits: Vec::new(),
            limit: MAX_HITS,
            count: 0,
        })
    }
    pub(crate) fn offer(
        &mut self,
        key: &str,
        ticket: Value,
        item: &Evidence,
        body: impl Iterator<Item = impl AsRef<str>>,
    ) {
        if item.solution.trim().is_empty() || self.terms.is_empty() {
            return;
        }
        let title = super::words(&item.title);
        let mut present: Vec<_> = self.terms.iter().map(|t| title.contains(&t.key)).collect();
        let in_title = present.iter().filter(|v| **v).count();
        for part in body {
            if present.iter().all(|v| *v) {
                break;
            }
            for word in terms(part.as_ref()) {
                if let Some(i) = self.terms.iter().position(|t| t.key == word.key) {
                    present[i] = true;
                }
            }
        }
        let count = present.iter().filter(|v| **v).count();
        let codes = self
            .terms
            .iter()
            .zip(present)
            .filter(|(t, ok)| t.code && *ok)
            .count();
        if count == 0 || (count == 1 && self.terms.len() > 1 && codes == 0) {
            return;
        }
        self.count += 1;
        let number = item.number;
        let score = (codes, count, in_title);
        let source = json!({"key":key,"ticket":ticket,"title":item.title,"revision":item.revision,
            "excerpt":item.solution,"section":"Solution","verifiedSolution":true});
        self.hits.push(Hit {
            score,
            number,
            source,
        });
        self.hits
            .sort_by_key(|h| (Reverse(h.score), Reverse(h.number)));
        self.hits.truncate(self.limit);
    }
    pub(crate) fn answer(self, simulation: bool) -> Value {
        let sources: Vec<_> = self.hits.into_iter().map(|h| h.source).collect();
        let points: Vec<_> = sources
            .iter()
            .map(|s| json!({"sourceKey":s["key"],"quote":s["excerpt"]}))
            .collect();
        let title = if simulation {
            "Simulation locale"
        } else {
            "Bibliothèque locale"
        };
        let message = if points.is_empty() {
            format!("{title} · Aucune solution confirmée ne correspond à la question.")
        } else {
            format!(
                "{title} · {} solution(s) affichée(s) sur {} correspondance(s).",
                points.len(),
                self.count
            )
        };
        json!({"simulated":simulation,"usedModel":false,"mode":if points.is_empty(){"empty"}else{"solutions"},
            "points":points,"sources":sources,"message":message,"total":self.count,
            "notice":"Recherche locale par termes, sans génération ni consultation de GLPI."})
    }
}

impl Library {
    // Copy prevention only. No ticket, identifier or passage leaves the visitor.
    pub(crate) fn memory_contains(
        &self,
        role: Role,
        check: &dyn Fn() -> Result<()>,
        matches: impl Fn(&str) -> bool,
    ) -> Result<bool> {
        require(role, false)?;
        check()?;
        let started = std::time::Instant::now();
        for id in self.local_ids()? {
            check()?;
            if started.elapsed() > std::time::Duration::from_secs(3) {
                return Err("Vérification des copies incomplète. Aucun souvenir enregistré.");
            }
            let doc = self.local_copy(&id)?.ok_or(STALE)?;
            let entry = doc.searchable()?;
            if matches(&entry.title) || entry.visible_passages().any(&matches) {
                return Ok(true);
            }
        }
        check()?;
        Ok(false)
    }

    pub(crate) fn local_answer(
        &self,
        q: &str,
        role: Role,
        check: impl Fn() -> Result<()>,
    ) -> Result<Value> {
        self.filtered_answer(q, role, check, |_| false, false)
    }

    /// The exam never offers its solution, copies or later tickets to the reader.
    pub(crate) fn filtered_answer(
        &self,
        q: &str,
        role: Role,
        check: impl Fn() -> Result<()>,
        hidden: impl Fn(&str) -> bool,
        wide: bool,
    ) -> Result<Value> {
        require(role, false)?;
        check()?;
        let mut search = Search::new(q)?;
        if wide {
            search.limit = 10;
        }
        if !search.terms.is_empty() {
            for name in self.keys("ticket/")? {
                check()?;
                let id = name.strip_prefix("ticket/").ok_or(STALE)?;
                if hidden(id) {
                    continue;
                }
                let doc = self.latest(id)?;
                if !doc.eligible_precedent()
                    || doc.pending
                    || doc.central_revision < 1
                    || !self.keys(&format!("alternative/{id}/"))?.is_empty()
                {
                    continue;
                }
                let Some(current) = self.local_copy(id)? else {
                    continue;
                };
                if current.content_hash != doc.content_hash
                    || current.central_revision != doc.central_revision
                    || !current.eligible_precedent()
                    || current.pending
                {
                    continue;
                }
                let passages = doc.searchable()?;
                let Some(text) = passages.single_solution() else {
                    continue;
                };
                if passages.title.encode_utf16().count() > 300 {
                    continue;
                }
                let evidence = Evidence {
                    number: id.parse().map_err(|_| STALE)?,
                    revision: doc.central_revision,
                    title: passages.title.clone(),
                    solution: text.into(),
                };
                search.offer(
                    &doc.key,
                    json!({"id":id,"key":doc.key}),
                    &evidence,
                    passages.visible_passages(),
                );
            }
        }
        check()?;
        Ok(search.answer(false))
    }
    pub(crate) fn cited_solution(&self, role: Role, key: &str, id: u64) -> Result<Evidence> {
        require(role, false)?;
        let number = id.to_string();
        let doc = self.latest(&number)?;
        if doc.key != key
            || self.local_copy(&number)?.is_none_or(|d| {
                d.content_hash != doc.content_hash
                    || d.central_revision != doc.central_revision
                    || !d.eligible_precedent()
                    || d.pending
            })
            || !self.keys(&format!("alternative/{number}/"))?.is_empty()
        {
            return Err(STALE);
        }
        self.evidence(id, role)
    }
}
