//! Rank only complete, current local solutions, then re-read the actual
//! evidence before offering the user a precedent. No model or write involved.
use super::search::Query;
use super::*;
use crate::library::resolution::{Word, terms, words};
use glpi_pilot::context::plain;
use std::cmp::Reverse;
const CANDIDATES: usize = 100;
const RECHECK: usize = 16;
const LIMIT: usize = 8;
struct Match {
    key: String,
    title: Vec<String>,
    content: Vec<String>,
    same: bool,
    codes: usize,
}
impl Match {
    fn count(&self) -> usize {
        self.title.len() + self.content.len()
    }
    fn accept(&self, manual: bool, count: usize) -> bool {
        self.count() >= 2 || self.codes > 0 || manual && count == 1 && self.count() == 1
    }
    fn rank(&self) -> (usize, usize, usize, bool) {
        (self.codes, self.title.len(), self.count(), self.same)
    }
}
fn compare(
    key: &str,
    title: &str,
    category: &str,
    citations: &[Value],
    source: &Doc,
    wanted: &[Word],
) -> Match {
    let title = words(title);
    let mut body = BTreeSet::new();
    for citation in citations {
        if citation["sectionKey"] != "index"
            && citation["current"] == true
            && let Some(s) = citation["excerpt"].as_str()
        {
            body.extend(words(s));
        }
    }
    let category_matches =
        !source.seed.category.trim().is_empty() && plain(&source.seed.category) == plain(category);
    let mut result = Match {
        key: key.into(),
        title: vec![],
        content: vec![],
        same: category_matches,
        codes: 0,
    };
    for word in wanted {
        if title.contains(&word.key) {
            result.title.push(word.text.clone())
        } else if body.contains(&word.key) {
            result.content.push(word.text.clone())
        } else {
            continue;
        }
        result.codes += usize::from(word.code)
    }
    result
}
impl Library {
    pub(super) fn shelf_resolution(
        &self,
        a: &Value,
        role: Role,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Value> {
        access(role)?;
        let key = text(a, "key", 200)?;
        let manual = a.get("text").is_some();
        let raw = text(a, "text", 300)?;
        if key.is_empty() {
            return Err("Choisissez une fiche conservée pour chercher ses précédents.");
        }
        let source = self.shelf_find(key)?.ok_or(MISSING)?;
        let mut wanted = terms(if manual { raw } else { &source.seed.title });
        wanted.sort_by_key(|word| !word.code);
        wanted.truncate(12);
        let labels: Vec<_> = wanted.iter().map(|word| word.text.as_str()).collect();
        let mut answer = json!({
            "sourceKey":key,"sourceTicket":source.seed.ticket,"sourceTitle":source.seed.title,
            "installation":source.installation,"sourceContentConfirmed":source.confirmed()&&source.complete(),
            "manual":manual,"available":false,"terms":labels,"candidatesFound":0,"candidatesExamined":0,
            "documentsRechecked":0,"candidateLimit":CANDIDATES,"resultLimit":LIMIT,"limited":false,"matches":[]
        });
        if wanted.is_empty() || (!manual && wanted.len() == 1 && !wanted[0].code) {
            answer["message"] = json!(if manual {
                "Ajoutez un symptôme, un équipement ou un code d’erreur distinctif."
            } else {
                "Le titre conservé contient trop peu de termes distinctifs. Précisez la recherche ci-dessous."
            });
            return Ok(answer);
        }
        let mut query = Query::resolution(&labels.join(" "));
        let page = self.search_page(&mut query, true, role, 0, CANDIDATES, check)?;
        let rows = page["rows"].as_array().ok_or(BAD)?;
        let mut ranked = Vec::new();
        for row in rows {
            check()?;
            if row["key"] == key
                || row["installation"] != source.installation
                || row["detailsCurrent"] != true
                || row["detailComplete"] != true
                || !matches!(row["statusCode"].as_i64(), Some(5 | 6))
            {
                continue;
            }
            let rank = compare(
                row["key"].as_str().ok_or(BAD)?,
                row["title"].as_str().ok_or(BAD)?,
                row["category"].as_str().ok_or(BAD)?,
                row["citations"].as_array().ok_or(BAD)?,
                &source,
                &wanted,
            );
            if rank.accept(manual, wanted.len()) {
                ranked.push(rank)
            }
        }
        ranked.sort_by(|a, b| {
            Reverse(a.rank())
                .cmp(&Reverse(b.rank()))
                .then_with(|| a.key.cmp(&b.key))
        });
        let mut matches = Vec::new();
        let mut checked = 0usize;
        for preliminary in ranked.iter().take(RECHECK) {
            check()?;
            checked += 1;
            let Some(d) = self.shelf_find(&preliminary.key)? else {
                continue;
            };
            if !d.eligible_precedent()
                || d.installation != source.installation
                || d.key == source.key
            {
                continue;
            }
            let citations = query.recheck(&d, role, check)?;
            let chosen = compare(
                &d.key,
                &d.seed.title,
                &d.seed.category,
                &citations,
                &source,
                &wanted,
            );
            if !chosen.accept(manual, wanted.len()) {
                continue;
            }
            matches.push(json!({"key":d.key,"ticket":d.seed.ticket,"title":d.seed.title,"status":d.seed.status,
                "category":d.seed.category,"observedAt":d.read_at,"titleTerms":chosen.title,"contentTerms":chosen.content,
                "sameCategory":chosen.same,"citations":citations}));
            if matches.len() >= LIMIT {
                break;
            }
        }
        let total = page["total"].as_u64().ok_or(BAD)?;
        answer["available"] = json!(true);
        answer["candidatesFound"] = json!(total);
        answer["candidatesExamined"] = json!(rows.len());
        answer["documentsRechecked"] = json!(checked);
        answer["limited"] = json!(total > rows.len() as u64 || ranked.len() > matches.len());
        answer["message"] = json!(if matches.is_empty() {
            "Aucun précédent confirmé ne partage assez de termes dans la portion examinée. Essayez des mots plus précis ou différents."
        } else {
            "Ces tickets partagent les termes indiqués. Vérifiez le contexte et les extraits avant de reprendre une solution."
        });
        answer["matches"] = Value::Array(matches);
        Ok(answer)
    }
}
