//! Evidence only, from the latest complete, confirmed public revision.
//! No application prompt or remote request is constructed here.
pub(crate) mod assistant;
use super::*;
use glpi_pilot::{connector, context::plain};
use std::{cmp::Reverse, collections::HashSet, fmt::Write, sync::LazyLock};
const STOP: &str = "le la les de des du un une et ou pour avec sans sur dans par a au aux en est sont ce ces cet cette mon ma mes son sa ses ne pas plus que qui se si il elle vous nous incident ticket demande probleme erreur bonjour merci besoin nouveau nouvelle urgent suite date description solution the and or for with from this that not have has was are request issue problem error please new";
pub const HELP: &str = "Numéro d’une fiche reçue ; symptôme facultatif. Seules les révisions résolues ou closes, complètes et confirmées de cette installation servent de précédents.";
#[derive(Debug)]
pub(super) struct Word {
    pub(super) key: String,
    pub(super) code: bool,
    pub(super) text: String,
}
pub(super) fn terms(text: &str) -> Vec<Word> {
    static WORD: LazyLock<regex::Regex> = LazyLock::new(|| {
        regex::Regex::new(r"(?:[0-9]{1,3}\.){3}[0-9]{1,3}|(?:\p{L}\p{M}*\.)+\p{L}\p{M}*\.?|[\p{L}\p{N}][\p{L}\p{N}\p{M}]*(?:[-_][\p{L}\p{N}][\p{L}\p{N}\p{M}]*)*").unwrap()
    });
    static SKIP: LazyLock<HashSet<&str>> = LazyLock::new(|| STOP.split_whitespace().collect());
    let mut seen = HashSet::new();
    WORD.find_iter(text)
        .filter_map(|m| {
            let raw = m.as_str();
            let letters = raw.chars().any(char::is_alphabetic);
            let mut key = plain(raw);
            if letters {
                key.retain(|c| c != '.')
            }
            if !(2..=64).contains(&key.encode_utf16().count())
                || SKIP.contains(key.as_str())
                || !seen.insert(key.clone())
            {
                return None;
            }
            Some(Word {
                text: if letters {
                    raw.replace('.', "")
                } else {
                    raw.to_owned()
                },
                key,
                code: raw.chars().any(char::is_numeric) && (letters || raw.contains('.')),
            })
        })
        .collect()
}
pub(super) fn words(text: &str) -> std::collections::BTreeSet<String> {
    terms(text).into_iter().map(|w| w.key).collect()
}
struct Match {
    key: String,
    id: String,
    title: String,
    codes: usize,
    matching: Vec<String>,
    in_title: usize,
    same_category: bool,
    solution: Option<String>,
}
pub const ASK_HELP: &str = "Numéro d’un ticket résolu ; question de 600 caractères maximum. Une solution publique unique de 500 caractères maximum est requise.";
#[derive(PartialEq, Eq)]
pub struct Evidence {
    pub number: u64,
    pub revision: i64,
    pub title: String,
    pub solution: String,
}
impl Evidence {
    pub fn preview(&self, question: &str) -> String {
        format!(
            "Interroger Relais sur ce poste avec ces trois éléments ? Aucun envoi vers GLPI.\n\nQuestion\n{question}\n\nTitre du ticket #{} • R{}\n{}\n\nSolution publique\n{}",
            self.number, self.revision, self.title, self.solution
        )
    }
    pub fn answer(self, question: &str, active: Role, role: &dyn Fn() -> Role) -> Result<String> {
        require(active, false)?;
        if role() != active {
            return Err(IO);
        }
        let text = crate::assistant::answer_ticket(question, &self.title, &self.solution, || {
            role() != active
        })?;
        if role() != active {
            return Err(IO);
        }
        Ok(format!(
            "{text}\r\n\r\nSource locale • #{} • R{} • {}\r\nSolution publique d’origine\r\n{}",
            self.number, self.revision, self.title, self.solution
        ))
    }
}
impl Library {
    pub fn evidence(&self, number: u64, role: Role) -> Result<Evidence> {
        require(role, false)?;
        let d = self.latest(&number.to_string())?;
        if !d.eligible_precedent() || d.pending || d.central_revision < 1 {
            return Err(
                "Choisissez une révision reçue, résolue ou close, complète et confirmée sans conflit.",
            );
        }
        let e = d.searchable()?;
        let solution = e.single_solution().ok_or(ASK_HELP)?.to_owned();
        if e.title.encode_utf16().count() > 300 {
            return Err("Le titre dépasse 300 caractères.");
        }
        Ok(Evidence {
            number,
            revision: d.central_revision,
            title: e.title,
            solution,
        })
    }
    fn precedents(
        &self,
        source: &Doc,
        text: Option<&str>,
        role: impl Fn() -> Role,
    ) -> Result<(Vec<Match>, bool)> {
        let active = role();
        require(active, false)?;
        if text.is_some_and(|s| s.encode_utf16().count() > 300) {
            return Err(HELP);
        }
        let mut words = terms(text.unwrap_or(&source.seed.title));
        words.sort_by_key(|word| !word.code);
        words.truncate(12);
        if words.is_empty() || text.is_none() && words.len() == 1 && !words[0].code {
            return Ok((vec![], false));
        }
        let mut candidates = Vec::new();
        let mut limited = false;
        for key in self.keys("ticket/")? {
            if role() != active {
                return Err(IO);
            }
            let id = key.strip_prefix("ticket/").ok_or(IO)?;
            if id == source.seed.ticket.id {
                continue;
            }
            let doc = self.latest(id)?;
            if !doc.eligible_precedent() {
                continue;
            }
            let e = doc.searchable()?;
            let title: HashSet<_> = terms(&e.title).into_iter().map(|w| w.key).collect();
            let mut in_body = HashSet::new();
            for paragraph in e.visible_passages() {
                if role() != active {
                    return Err(IO);
                }
                for w in terms(paragraph) {
                    if words.iter().any(|q| q.key == w.key) {
                        in_body.insert(w.key);
                    }
                }
            }
            let mut matching = Vec::new();
            let (mut codes, mut in_title) = (0, 0);
            for w in &words {
                if title.contains(&w.key) || in_body.contains(&w.key) {
                    codes += usize::from(w.code);
                    in_title += usize::from(title.contains(&w.key));
                    matching.push(w.key.clone());
                }
            }
            if matching.len() < 2
                && codes == 0
                && !(text.is_some() && words.len() == 1 && matching.len() == 1)
            {
                continue;
            }
            if candidates.len() == 100 {
                limited = true;
                break;
            }
            let same_category = !source.seed.category.trim().is_empty()
                && plain(&source.seed.category) == plain(&doc.seed.category);
            let solution = e.solution_excerpt();
            candidates.push(Match {
                key: doc.key,
                id: id.into(),
                title: e.title,
                codes,
                matching,
                in_title,
                same_category,
                solution,
            });
        }
        candidates.sort_by(|a, b| {
            let rank =
                |v: &Match| Reverse((v.codes, v.in_title, v.matching.len(), v.same_category));
            rank(a).cmp(&rank(b)).then(a.key.cmp(&b.key))
        });
        limited |= candidates.len() > 8;
        candidates.truncate(8);
        if role() != active {
            return Err(IO);
        }
        Ok((candidates, limited))
    }
    pub fn resolution(&self, input: &str, role: impl Fn() -> Role) -> Result<String> {
        let active = role();
        require(active, false)?;
        let (id, term) = input
            .split_once(';')
            .map_or((input, None), |(id, term)| (id, Some(term.trim())));
        let source = self.latest(&connector::read_id(id).map_err(|_| HELP)?.to_string())?;
        let (found, limited) = self.precedents(&source, term, &role)?;
        if role() != active {
            return Err(IO);
        }
        if found.is_empty() {
            return Ok(
                "Aucun précédent confirmé. Essayez un symptôme ou un code plus précis.".into(),
            );
        }
        let mut out = format!(
            "Précédents de #{} • Vérifiez les extraits avant de reprendre une solution.",
            source.seed.ticket.id
        );
        for m in found {
            let _ = write!(
                out,
                "\r\n\r\n#{} • {} • termes communs • {}",
                m.id,
                m.title,
                m.matching.join(", ")
            );
            if let Some(excerpt) = m.solution {
                let _ = write!(out, "\r\nSolution visible • {excerpt}");
            }
        }
        if limited {
            out.push_str("\r\nRésultats limités aux huit premiers précédents classés parmi cent candidats au maximum.")
        }
        Ok(out)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    #[test]
    fn reference_631_confirmed_precedents() {
        let data: Value = serde_json::from_str(include_str!("../../../parity/index.json")).unwrap();
        let cases = &data["cases"];
        let dir = std::env::temp_dir().join(format!("glpi-previous-{}", team::guid().unwrap()));
        let mut db = Library::open(&dir, "https://fixture.example/glpi", Role::Tech).unwrap();
        let tech = || Role::Tech;
        for seed in cases["seeds"].as_array().unwrap() {
            let mut doc = crate::document::precedent_example(seed);
            db.state.cursor += 1;
            let rev = db.state.cursor;
            doc.central_revision = rev;
            let rows = Library::revision_rows(
                &mut db.state,
                rev,
                central::Change {
                    document: doc,
                    incoming: None,
                    reason: "fictif".into(),
                },
                true,
            )
            .unwrap();
            db.commit(&rows, None, tech).unwrap()
        }
        let source = db.latest("1").unwrap();
        for row in cases["result"].as_array().unwrap() {
            let (matches, _) = db.precedents(&source, row["term"].as_str(), tech).unwrap();
            assert_eq!(
                json!(matches.iter().map(|m| &m.id).collect::<Vec<_>>()),
                row["ids"],
                "{row}"
            );
        }
        let n = cases["seeds"]
            .as_array()
            .unwrap()
            .iter()
            .find(|s| matches!(s["status"].as_i64(), Some(5 | 6)))
            .unwrap()["n"]
            .as_u64()
            .unwrap();
        assert!(db.evidence(n, Role::User).is_err());
        let source = db.evidence(n, Role::Tech).unwrap();
        let reply = db
            .local_answer(&source.title, Role::Tech, || Ok(()))
            .unwrap();
        let entries = reply["sources"].as_array().unwrap();
        let expected = n.to_string();
        let citation = entries
            .iter()
            .find(|r| r["ticket"]["id"] == expected)
            .expect("confirmed answer");
        let key = citation["key"].as_str().unwrap();
        assert_eq!(citation["excerpt"], source.solution);
        assert!(db.cited_solution(Role::Tech, key, n).unwrap() == source);
        assert!(db.cited_solution(Role::Tech, "wrong", n).is_err());
        assert!(
            db.local_answer(&source.title, Role::User, || Ok(()))
                .is_err()
        );
        assert!(
            db.local_answer(&source.title, Role::Tech, || Err("stop"))
                .is_err()
        );
        assert_eq!(
            db.local_answer("bonjour problème", Role::Tech, || Ok(()))
                .unwrap()["mode"],
            "empty"
        );
        assert!(source.preview("Exemple").contains("Intervention effectuée"));
        {
            let store =
                crate::workspace::Store::open(&dir, "https://fixture.example/glpi", Role::Tech)
                    .unwrap();
            let original = store.ratings(Role::Tech).unwrap();
            let mut rating = original.clone();
            rating
                .rate(&source, "Incident réseau", Some(false))
                .unwrap();
            store.save_ratings(Role::Tech, &original, &rating).unwrap();
            assert!(
                store
                    .ratings(Role::Tech)
                    .unwrap()
                    .status(&db.evidence(n, Role::Tech).unwrap(), "INCIDENT RESEAU")
                    .unwrap()
                    .contains("sans effet")
            );
        }
        assert!(
            source
                .answer("Exemple", Role::Tech, &|| Role::User)
                .is_err()
        );
        let text = db.resolution("1", tech).unwrap();
        assert!(text.contains("Intervention effectuée") && !text.contains("#6"));
        assert!(db.resolution("1", || Role::User).is_err());
        assert!(
            db.resolution(&format!("1;{}", "x".repeat(301)), tech)
                .is_err()
        );
        drop(db);
        std::fs::remove_dir_all(dir).unwrap();
    }
}
