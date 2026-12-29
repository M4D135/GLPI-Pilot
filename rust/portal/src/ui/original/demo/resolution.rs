use super::{BAD, Demo, Local};
use glpi_pilot::context::plain;
use serde_json::{Value, json};
use std::collections::BTreeSet;

pub(in crate::ui::original) const OPS: &[&str] = &["library.tickets.total", "library.resolution"];

const SITE: &str = "simulation.glpi-pilot.invalid";
const MAX_TERMS: usize = 12;
const MAX_RESULTS: usize = 8;

const ERR_NO_KEY: &str = "Choisissez une fiche conservée pour chercher ses précédents.";
const ERR_TEXT_LEN: &str = "La recherche de précédents est limitée à 300 caractères.";
const ERR_ABSENT: &str = "Ticket absent de la bibliothèque locale.";

const STOP_WORDS: &[&str] = &[
    "le",
    "la",
    "les",
    "de",
    "des",
    "du",
    "un",
    "une",
    "et",
    "ou",
    "pour",
    "avec",
    "sans",
    "sur",
    "dans",
    "par",
    "au",
    "aux",
    "en",
    "est",
    "sont",
    "ce",
    "ces",
    "cet",
    "cette",
    "mon",
    "ma",
    "mes",
    "son",
    "sa",
    "ses",
    "ne",
    "pas",
    "plus",
    "que",
    "qui",
    "se",
    "si",
    "il",
    "elle",
    "vous",
    "nous",
    "incident",
    "ticket",
    "demande",
    "probleme",
    "erreur",
    "bonjour",
    "merci",
    "besoin",
    "nouveau",
    "nouvelle",
    "urgent",
    "suite",
    "date",
    "description",
    "solution",
    "site",
    "exemple",
    "cas",
    "fictif",
    "the",
    "and",
    "for",
    "with",
    "from",
    "this",
    "that",
    "not",
    "have",
    "was",
    "are",
    "request",
    "issue",
    "problem",
    "error",
    "please",
    "new",
];

fn extract_terms(raw: &str) -> Vec<(String, bool)> {
    let norm = plain(raw);
    let mut seen = BTreeSet::new();
    let mut out: Vec<(String, bool)> = Vec::new();
    for tok in norm.split_whitespace() {
        let is_code = tok.chars().any(|c| c.is_ascii_digit());
        if tok.chars().count() < 3 && !is_code {
            continue;
        }
        if !is_code && STOP_WORDS.contains(&tok) {
            continue;
        }
        if is_code && tok.chars().all(|c| c.is_ascii_digit()) && tok.len() <= 2 {
            continue;
        }
        if seen.insert(tok.to_owned()) {
            out.push((tok.to_owned(), is_code));
        }
    }
    out.sort_by_key(|r| std::cmp::Reverse(r.1));
    out.truncate(MAX_TERMS);
    out
}

fn is_resolved(r: &[String]) -> bool {
    matches!(r[2].as_str(), "Résolu" | "Clos")
}

impl Demo {
    pub(in crate::ui::original) fn resolution(
        &mut self,
        op: &str,
        a: &Value,
        _rev: u64,
    ) -> Local<Value> {
        match op {
            "library.tickets.total" => Ok(unavailable()),
            "library.resolution" => self.library_resolution(a),
            _ => Err(BAD),
        }
    }
}
pub(in crate::ui::original) fn unavailable() -> Value {
    json!({"total":null,"observedAt":null,"indexed":null,"complete":false,"canRefresh":false,"message":"Le total nécessite une source GLPI et une session déverrouillée."})
}
impl Demo {
    fn library_resolution(&self, a: &Value) -> Local<Value> {
        let key = match a.get("key") {
            Some(Value::String(s))
                if !s.trim().is_empty() && s.encode_utf16().count() <= 200 && !s.contains('\0') =>
            {
                s.trim()
            }
            _ => return Err(ERR_NO_KEY),
        };
        let manual_text = match a.get("text") {
            None | Some(Value::Null) => None,
            Some(Value::String(s)) if s.encode_utf16().count() <= 300 && !s.contains('\0') => {
                Some(s.trim())
            }
            _ => return Err(ERR_TEXT_LEN),
        };

        let src_idx = (0..self.table.rows().len())
            .find(|&i| self.key(i) == key)
            .ok_or(ERR_ABSENT)?;
        let src = &self.table.rows()[src_idx];
        let src_ticket = self.calendar_ticket(src_idx);
        let manual = manual_text.is_some();
        let query_source = manual_text.unwrap_or(src[1].as_str());
        let terms_with_code = extract_terms(query_source);
        let terms: Vec<String> = terms_with_code.iter().map(|(t, _)| t.clone()).collect();

        if terms_with_code.is_empty()
            || (!manual && terms_with_code.len() == 1 && !terms_with_code[0].1)
        {
            let msg = if manual {
                "Ajoutez un symptôme, un équipement ou un code d’erreur distinctif."
            } else {
                "Le titre conservé contient trop peu de termes distinctifs. Précisez la recherche ci-dessous."
            };
            return Ok(json!({
                "sourceKey": key,
                "sourceTicket": src_ticket,
                "sourceTitle": src[1],
                "installation": SITE,
                "sourceContentConfirmed": true,
                "manual": manual,
                "terms": terms,
                "available": false,
                "candidatesFound": 0,
                "candidatesExamined": 0,
                "documentsRechecked": 0,
                "limited": false,
                "message": msg,
                "matches": []
            }));
        }

        let observed_at = self.opened.format("%Y-%m-%dT%H:%M:%S").to_string();
        let mut candidates_found = 0usize;
        let mut ranked: Vec<((bool, usize, usize, usize), Value)> = Vec::new();

        for (j, r) in self.table.rows().iter().enumerate() {
            if j == src_idx || !is_resolved(r) {
                continue;
            }
            let title_norm = plain(&r[1]);
            let sections = self.sections(j)?;
            let mut content_parts = vec![plain(&r[18]), plain(&r[22])];
            let mut citations: Vec<(bool, usize, Value)> = Vec::new();

            for sec in &sections {
                for row in &sec.rows {
                    let joined = row.join(" · ");
                    let norm = plain(&joined);
                    let hits = terms.iter().filter(|t| norm.contains(t.as_str())).count();
                    let is_sol =
                        sec.kind != "fields" && row.first().is_some_and(|v| v == "Solution");
                    content_parts.push(norm);
                    if hits > 0 || is_sol {
                        citations.push((
                            is_sol,
                            hits,
                            json!({
                                "section": sec.name,
                                "excerpt": joined.chars().take(400).collect::<String>(),
                                "observedAt": observed_at,
                                "current": true,
                                "isSolution": is_sol
                            }),
                        ));
                    }
                }
            }
            let content_norm = content_parts.join(" ");
            let title_terms: Vec<String> = terms
                .iter()
                .filter(|t| title_norm.contains(t.as_str()))
                .cloned()
                .collect();
            let content_terms: Vec<String> = terms
                .iter()
                .filter(|t| content_norm.contains(t.as_str()))
                .cloned()
                .collect();
            let mut all_matched = BTreeSet::new();
            for t in title_terms.iter().chain(content_terms.iter()) {
                all_matched.insert(t.as_str());
            }
            if all_matched.is_empty() {
                continue;
            }
            candidates_found += 1;
            let same_cat = !src[8].is_empty() && r[8] == src[8];
            let min_needed = if manual || terms.len() <= 1 {
                1
            } else {
                2.min(terms.len())
            };
            if all_matched.len() < min_needed && !same_cat {
                continue;
            }

            citations.sort_by(|a, b| b.0.cmp(&a.0).then_with(|| b.1.cmp(&a.1)));
            let top_citations: Vec<Value> =
                citations.into_iter().take(4).map(|(_, _, v)| v).collect();

            ranked.push((
                (
                    same_cat,
                    all_matched.len(),
                    title_terms.len(),
                    usize::MAX - j,
                ),
                json!({
                    "key": self.key(j),
                    "ticket": self.calendar_ticket(j),
                    "title": r[1],
                    "status": r[2],
                    "category": r[8],
                    "observedAt": observed_at,
                    "titleTerms": title_terms,
                    "contentTerms": content_terms,
                    "sameCategory": same_cat,
                    "citations": top_citations
                }),
            ));
        }

        ranked.sort_by_key(|r| std::cmp::Reverse(r.0));
        let limited = ranked.len() > MAX_RESULTS;
        let matches: Vec<Value> = ranked
            .into_iter()
            .take(MAX_RESULTS)
            .map(|(_, v)| v)
            .collect();
        let rechecked = matches.len();
        let message = if matches.is_empty() {
            "Aucun précédent confirmé ne partage assez de termes dans la portion examinée. Essayez des mots plus précis ou différents."
        } else {
            "Ces tickets partagent les termes indiqués. Vérifiez le contexte et les extraits avant de reprendre une solution."
        };

        Ok(json!({
            "sourceKey": key,
            "sourceTicket": src_ticket,
            "sourceTitle": src[1],
            "installation": SITE,
            "sourceContentConfirmed": true,
            "manual": manual,
            "terms": terms,
            "available": true,
            "candidatesFound": candidates_found,
            "candidatesExamined": candidates_found,
            "documentsRechecked": rechecked,
            "limited": limited,
            "message": message,
            "matches": matches
        }))
    }
}

#[cfg(test)]
mod tests {
    use super::super::time;
    use super::*;

    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    #[test]
    fn tickets_total_and_resolution_find_real_resolved_precedents() {
        let mut d = demo();
        let total = d
            .resolution("library.tickets.total", &json!({}), 1)
            .unwrap();
        assert!(total["total"].is_null());
        assert!(total["indexed"].is_null());
        assert_eq!(total["canRefresh"], false);

        // Ticket 4 (row 3) is resolved and shares its case with other resolved rows.
        let key = d.key(3);
        let res = d
            .resolution("library.resolution", &json!({ "key": key }), 1)
            .unwrap();
        assert_eq!(res["available"], true);
        let matches = res["matches"].as_array().unwrap();
        assert!(!matches.is_empty());
        assert!(matches.iter().all(|m| m["key"] != key));
        assert!(
            matches[0]["citations"]
                .as_array()
                .unwrap()
                .iter()
                .any(|c| c["isSolution"] == true)
        );

        // Reject missing/unknown key and overly long text.
        assert_eq!(
            d.resolution("library.resolution", &json!({ "key": "absent" }), 1)
                .unwrap_err(),
            ERR_ABSENT
        );
        assert_eq!(
            d.resolution(
                "library.resolution",
                &json!({ "key": key, "text": "a".repeat(301) }),
                1
            )
            .unwrap_err(),
            ERR_TEXT_LEN
        );
    }
}
