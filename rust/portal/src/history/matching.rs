//! Same-scope comparisons of confirmed local observations. No requests and no writes.
use super::{History, INVALID, Result, Snapshot};
use crate::{harvest::Run, signals::status};
use glpi_pilot::context::plain;
use std::cmp::Reverse;
use std::collections::{BTreeMap, BTreeSet};
use std::fmt::Write;
const MISSING: &str = "Ticket absent de ce relevé vérifié.";
const SHORT: &str = "Titre sans terme distinctif.";
const FIRST: &str = "Archivez le relevé courant avant de rechercher les récurrences.";
const LIMIT: &str = "Les rapprochements ne prouvent ni un doublon ni une cause commune. Une absence ne prouve pas une clôture.";
pub const ACTIONS: &[&str] = &[
    "Tickets • rapprocher les titres et solutions",
    "Tickets • récurrences sur les relevés archivés",
];
pub fn hint(op: usize) -> &'static str {
    if op == 112 {
        "Numéro de ticket dans ce relevé. Jusqu’à 50 rapprochements avec les solutions publiques uniques déjà lues."
    } else {
        "Numéro de ticket. Archiver d’abord le relevé courant. Même titre ou équipement sur les vingt dernières archives du même périmètre."
    }
}
fn norm(s: &str) -> String {
    plain(s)
        .split(|c: char| !c.is_alphanumeric() || c.len_utf16() > 1)
        .filter(|v| !v.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
fn tokens(title: &str) -> BTreeSet<&str> {
    title
        .split(' ')
        .filter(|s| {
            s.len() > 1
                && !matches!(
                    *s,
                    "le" | "la"
                        | "les"
                        | "de"
                        | "des"
                        | "du"
                        | "un"
                        | "une"
                        | "et"
                        | "pour"
                        | "avec"
                        | "sur"
                        | "a"
                        | "au"
                        | "aux"
                        | "en"
                        | "est"
                        | "incident"
                        | "ticket"
                        | "demande"
                )
        })
        .collect()
}
struct Hit {
    index: usize,
    id: u64,
    score: u32,
    label: &'static str,
    category: bool,
    city: bool,
    shared: usize,
    solution: bool,
}
fn related(run: &Run, id: u64) -> Result<(usize, Vec<Hit>)> {
    if run.step() != crate::harvest::Step::Done {
        return Err(INVALID);
    }
    let rows = run.entries();
    let index = rows
        .binary_search_by_key(&id, |e| e.id)
        .map_err(|_| MISSING)?;
    let title = norm(&rows[index].title);
    let want = tokens(&title);
    if want.is_empty() {
        return Err(SHORT);
    }
    let (category, city, _) = run.match_fields(index)?;
    let cat = norm(category);
    let town = norm(city);
    let mut hits = Vec::new();
    for (i, e) in rows.iter().enumerate() {
        if index == i {
            continue;
        }
        let t = norm(&e.title);
        let other = tokens(&t);
        let shared = want.intersection(&other).count();
        let union = want.len() + other.len() - shared;
        let exact = title == t;
        if !exact && (shared < 2 || shared * 2 < union) {
            continue;
        }
        let (kind, place, _) = run.match_fields(i)?;
        let category = !cat.is_empty() && cat == norm(kind);
        let city = !town.is_empty() && town == norm(place);
        let score = if exact {
            55
        } else {
            (shared as f64 / union as f64 * 45.).round_ties_even() as u32
        } + 20 * u32::from(category)
            + 20 * u32::from(city);
        let label = if exact && (category || city) {
            "Récurrence possible"
        } else if exact {
            "Titre identique"
        } else {
            "Titre proche"
        };
        let solution = matches!(status(&e.status), 5 | 6) && e.single_solution().is_some();
        hits.push(Hit {
            index: i,
            id: e.id,
            score,
            label,
            category,
            city,
            shared,
            solution,
        })
    }
    let n = hits.len();
    hits.sort_by_key(|h| (Reverse(h.score), Reverse(h.solution), h.index));
    hits.truncate(50);
    Ok((n, hits))
}
pub fn show(run: &Run, id: u64) -> Result<String> {
    let (n, hits) = related(run, id)?;
    let mut out = format!(
        "Ticket #{id} • {n} rapprochement(s) sur {} lignes • {} affichés\r\n{LIMIT}",
        run.entries().len(),
        hits.len()
    );
    for h in hits {
        let e = &run.entries()[h.index];
        write!(
            out,
            "\r\n\r\n#{} • {} • score {} • {}\r\n{} terme(s) commun(s){}{} • {}",
            h.id,
            h.label,
            h.score,
            short(&e.title),
            h.shared,
            if h.category {
                " • même catégorie"
            } else {
                ""
            },
            if h.city { " • même ville" } else { "" },
            short(&e.status)
        )
        .unwrap();
        if h.solution
            && let Some(s) = e.single_solution()
        {
            write!(out, "\r\nSolution publique lue • {s}").unwrap()
        }
    }
    Ok(out)
}
fn short(s: &str) -> String {
    s.chars()
        .take(250)
        .map(|c| if c.is_control() { ' ' } else { c })
        .collect()
}
struct Incident<'a> {
    id: u64,
    title: &'a str,
    category: &'a str,
    asset: &'a str,
    first: usize,
    last: usize,
    observed: usize,
    order: usize,
}
struct Report<'a> {
    sources: Vec<&'a Snapshot>,
    total: usize,
    repeats: usize,
    skipped: usize,
    items: Vec<Incident<'a>>,
}
impl History {
    fn related_history(&self, id: u64, seq: u64) -> Result<Report<'_>> {
        if self.records.last().is_none_or(|s| s.sequence != seq) {
            return Err(FIRST);
        }
        let mut sources = Vec::new();
        let mut size = 0;
        for src in self.records.iter().rev().take(20) {
            if size + src.rows.len() > 500_000 {
                break;
            }
            size += src.rows.len();
            sources.push(src)
        }
        sources.reverse();
        let mut found = BTreeMap::<u64, Incident<'_>>::new();
        for (i, s) in sources.iter().enumerate() {
            if s.rows.len() != s.context.len() {
                return Err(INVALID);
            }
            for (row, [cat, asset]) in s.rows.iter().zip(&s.context) {
                let key = super::number(row);
                let order = found.len();
                let rec = found.entry(key).or_insert(Incident {
                    id: key,
                    title: "",
                    category: "",
                    asset: "",
                    first: i,
                    last: i,
                    observed: 0,
                    order,
                });
                rec.title = &row[1];
                rec.category = cat;
                rec.asset = asset;
                rec.last = i;
                rec.observed += 1;
            }
        }
        let target = found.get(&id).ok_or(MISSING)?;
        let title = norm(target.title);
        let asset = norm(target.asset);
        let cat = norm(target.category);
        let mut items = found
            .into_values()
            .filter(|v| {
                if v.id == id {
                    return true;
                }
                let same = (!asset.is_empty() && asset == norm(v.asset))
                    || (title.encode_utf16().count() > 3 && title == norm(v.title));
                let c = norm(v.category);
                same && (cat.is_empty() || c.is_empty() || cat == c)
            })
            .collect::<Vec<_>>();
        let repeats = items.iter().map(|r| r.observed - 1).sum();
        let total = items.len();
        items.sort_by_key(|r| (Reverse(r.last), r.order));
        items.truncate(200);
        Ok(Report {
            skipped: self.records.len() - sources.len(),
            sources,
            total,
            repeats,
            items,
        })
    }
    pub fn recurrence(&self, key: &str, id: u64, seq: u64) -> Result<String> {
        self.ensure(key)?;
        let report = self.related_history(id, seq)?;
        let mut out = format!(
            "Ticket #{id} • {} dossier(s) distinct(s) sur {} relevé(s) • {} observation(s) répétée(s) • {} relevé(s) hors limites\r\nMême équipement explicite ou même titre normalisé de plus de trois caractères, sans catégorie contradictoire.\r\n{LIMIT}\r\n{} affichés sur {}.",
            report.total,
            report.sources.len(),
            report.repeats,
            report.skipped,
            report.items.len(),
            report.total
        );
        for item in report.items {
            let f = report.sources[item.first];
            let l = report.sources[item.last];
            write!(out,"\r\n\r\n#{} • {} • {} observation(s)\r\nPremière • {} (relevé {}) • dernière • {} (relevé {})",item.id,short(item.title),item.observed,f.date,f.sequence,l.date,l.sequence).unwrap();
            if !item.category.is_empty() {
                write!(out, "\r\nCatégorie • {}", short(item.category)).unwrap()
            }
            if !item.asset.is_empty() {
                write!(out, "\r\nÉquipement • {}", short(item.asset)).unwrap()
            }
        }
        Ok(out)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::harvest::Step;
    use serde_json::{Value, json};
    fn fixture() -> Value {
        serde_json::from_str(include_str!("../../../parity/matching.json")).unwrap()
    }
    fn headers() -> [String; 6] {
        ["ID", "Titre", "Statut", "Catégorie", "Ville", "Équipement"].map(String::from)
    }
    fn run(rows: &[Vec<String>]) -> Run {
        let mut r = Run::default();
        r.titles_only();
        for _ in 0..2 {
            r.page(&headers(), rows, Some(rows.len()), false).unwrap()
        }
        assert_eq!(r.step(), Step::Done);
        r
    }
    #[test]
    fn matching_ten_targets_and_two_receipts_631() {
        let f = fixture();
        let first: Vec<Vec<String>> = serde_json::from_value(f["first"].clone()).unwrap();
        let second: Vec<Vec<String>> = serde_json::from_value(f["second"].clone()).unwrap();
        let a = run(&first);
        let b = run(&second);
        let mut history = History::default();
        history.capture_run("A", 1, 100, "2026-03-01", &a).unwrap();
        history.capture_run("A", 2, 200, "2026-03-02", &b).unwrap();
        let cases = f["cases"].as_array().unwrap();
        assert_eq!(cases.len(), 10);
        for case in cases {
            let id = case["n"].as_str().unwrap().parse().unwrap();
            let result = related(&a, id);
            assert_eq!(result.is_ok(), case["available"]);
            if let Ok((total, hits)) = result {
                assert_eq!(first.len(), case["comparedRows"]);
                assert_eq!(total, hits.len());
                let projection=hits.iter().map(|h|json!({"id":h.id.to_string(),"score":h.score,"relationship":h.label,"sourceIndex":h.index})).collect::<Vec<_>>();
                assert_eq!(json!(projection), case["related"], "target {id}")
            }
            let report = history.related_history(id, 2);
            if id == 99 {
                assert!(report.is_err());
                assert_eq!(case["distinctTickets"], 0);
                continue;
            }
            let report = report.unwrap();
            assert_eq!(report.sources.len(), case["sources"]);
            assert_eq!(report.total, case["distinctTickets"]);
            assert_eq!(report.repeats, case["repeatedObservations"]);
            let values=report.items.iter().map(|i|json!({"id":i.id.to_string(),"title":i.title,"equipment":i.asset,"category":i.category,"observations":i.observed})).collect::<Vec<_>>();
            assert_eq!(json!(values), case["observations"], "target {id}");
        }
        assert!(history.recurrence("B", 10, 2).is_err());
        assert!(history.recurrence("A", 10, 1).is_err());
    }
    #[test]
    fn matching_city_and_asset_drift_are_blocking() {
        let f = fixture();
        let rows: Vec<Vec<String>> = serde_json::from_value(f["first"].clone()).unwrap();
        for col in [3, 4, 5] {
            let mut r = Run::default();
            r.titles_only();
            r.page(&headers(), &rows, Some(rows.len()), false).unwrap();
            let mut altered = rows.clone();
            altered[1][col].push('x');
            assert!(
                r.page(&headers(), &altered, Some(rows.len()), false)
                    .is_err()
            );
            assert!(show(&r, 10).is_err());
            assert!(
                History::default()
                    .capture_run("A", 1, 1, "2026-01-01", &r)
                    .is_err()
            )
        }
    }
    #[test]
    fn matching_truncates_display_not_counts() {
        let rows = (1..=230)
            .map(|id| {
                vec![
                    id.to_string(),
                    "Batterie bloquée".into(),
                    "Clos".into(),
                    "Matériel".into(),
                    "".into(),
                    "".into(),
                ]
            })
            .collect::<Vec<_>>();
        let r = run(&rows);
        let (n, s) = related(&r, 1).unwrap();
        assert_eq!(n, 229);
        assert_eq!(s.len(), 50);
        let mut h = History::default();
        for i in 1..=21 {
            h.capture_run("A", i, i, "2026-01-01", &r).unwrap();
        }
        let rep = h.related_history(1, 21).unwrap();
        assert_eq!(
            (
                rep.sources.len(),
                rep.skipped,
                rep.total,
                rep.items.len(),
                rep.repeats
            ),
            (20, 1, 230, 200, 230 * 19)
        );
    }
}
