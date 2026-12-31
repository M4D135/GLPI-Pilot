//! TicketIntelligenceService.Analyze on a single local receipt. The host supplies
//! the active mapping, source metadata and already authorised in-memory reads.
//! Neither request filters nor links typed by the caller participate in the join.
use super::*;
use glpi_pilot::copies::lists::mapping::norm;
use std::cmp::Reverse;
use url::Url;

#[cfg(test)]
mod tests;

const MAX_RELATED: usize = 50;
const NO_SOURCE: &str = "Chargez un relevé ou la démonstration pour ouvrir cet espace.";
const WRONG: &str = "L’identité de la fiche ne correspond pas à ce ticket.";
const INSTALLATION: &str = "Le relevé courant ne permet pas de confirmer la même installation GLPI que cette fiche. Chargez le relevé correspondant.";
const COLUMNS: &str = "Associez une colonne d’identifiant et une colonne de titre uniques pour rapprocher les tickets.";
const TARGET: &str = "La fiche n’a pas d’identifiant unique dans le relevé courant. Aucun rapprochement n’est déduit d’un autre ticket.";
const GENERIC: &str =
    "Le titre ne contient pas assez de termes distinctifs pour un rapprochement local.";

// A path prefix alone does not distinguish two GLPI installations served by
// the same host. Compare the last /front/ boundary, including the origin.
fn source_url(session: &Value) -> Option<Url> {
    let source = session["sourceUrl"]
        .as_str()
        .or_else(|| session["provenance"]["requestedUrl"].as_str())?;
    let mut url = Url::parse(source).ok()?;
    if !matches!(url.scheme(), "http" | "https")
        || !url.username().is_empty()
        || url.password().is_some()
    {
        return None;
    }
    url.set_query(None);
    url.set_fragment(None);
    Some(url)
}

fn same_ticket_form(source: &Url, raw: &str) -> Option<Url> {
    let url = Url::parse(raw).ok()?;
    if source.origin() != url.origin()
        || !url.username().is_empty()
        || url.password().is_some()
        || !url.path().ends_with("/front/ticket.form.php")
        || source.path().rsplit_once("/front/")?.0 != url.path().rsplit_once("/front/")?.0
    {
        return None;
    }
    Some(url)
}

// The row identifier accepts the same thousands separators as a ticket URL,
// but Analyze has no 64-unit text cap. Avoid allocating long runs of zeroes.
fn identity(value: &str) -> Option<u64> {
    let mut groups = value
        .trim()
        .split([' ', '\u{a0}', '\u{202f}', '\u{2007}'])
        .filter(|s| !s.is_empty())
        .peekable();
    let first = groups.next()?;
    if first.len() > 3 && groups.peek().is_some() {
        return None;
    }
    let mut id = 0u64;
    for (i, group) in std::iter::once(first).chain(groups).enumerate() {
        if i > 0 && group.len() != 3 {
            return None;
        }
        for digit in group.bytes() {
            if !digit.is_ascii_digit() {
                return None;
            }
            id = id.checked_mul(10)?.checked_add((digit - b'0').into())?;
        }
    }
    (id > 0).then_some(id)
}

fn terms(title: &str) -> BTreeSet<&str> {
    title
        .split(' ')
        .filter(|s| {
            s.encode_utf16().nth(1).is_some()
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

fn solution_header(header: &str) -> bool {
    matches!(
        norm(header).as_str(),
        "solution"
            | "texte de la solution"
            | "description de la solution"
            | "contenu de la solution"
            | "solution content"
    )
}

// Use the newest read of a given ticket in this installation, even when
// the older read contains more rows. No look-up in offline storage here.
fn cached<'a>(source: &Url, details: &'a Value) -> BTreeMap<&'a str, &'a Value> {
    let mut result: BTreeMap<&str, &Value> = BTreeMap::new();
    for detail in details.as_object().into_iter().flat_map(|map| map.values()) {
        let ticket = &detail["ticket"];
        let (Some(id), Some(raw), Some(at)) = (
            ticket["id"].as_str(),
            ticket["url"].as_str(),
            instant(&detail["readAt"]),
        ) else {
            continue;
        };
        if same_ticket_form(source, raw).is_none() {
            continue;
        }
        if result
            .get(id)
            .and_then(|d| instant(&d["readAt"]))
            .is_none_or(|old| at > old)
        {
            result.insert(id, detail);
        }
    }
    result
}

fn timeline_solution(detail: &Value) -> Option<(&str, &str)> {
    let mut best = None;
    let mut best_date = None;
    for section in detail["sections"].as_array()? {
        if section["kind"] != "timeline" {
            continue;
        }
        for row in section["data"]["rows"].as_array().into_iter().flatten() {
            if !row[0]
                .as_str()
                .is_some_and(|kind| kind.eq_ignore_ascii_case("Solution"))
            {
                continue;
            }
            let Some(text) = row[3].as_str().filter(|s| !s.trim().is_empty()) else {
                continue;
            };
            let raw = row[1].as_str().unwrap_or_default();
            let date = sections::dates::occurrence(raw).and_then(|(_, stamp)| {
                glpi_pilot::history::parse_date(&stamp).or_else(|| {
                    DateTime::parse_from_rfc3339(&stamp)
                        .ok()
                        .map(|t| t.naive_local())
                })
            });
            // .NET's stable descending sort keeps the first row at equal
            // dates, including when every solution lacks a readable date.
            if best.is_none() || date > best_date {
                best = Some((text, raw));
                best_date = date;
            }
        }
    }
    best
}

struct Solution<'a> {
    text: &'a str,
    source: String,
    observed: &'a str,
}

fn solution<'a>(
    status: &str,
    detail: Option<&'a Value>,
    column: Option<(&str, &'a str)>,
    extracted: &'a str,
) -> Solution<'a> {
    if !matches!(crate::signals::status(status), 5 | 6) {
        return Solution {
            text: "",
            source: "Le relevé ne confirme pas un ticket résolu ou clos".into(),
            observed: extracted,
        };
    }
    if let Some(detail) = detail
        && let Some((text, raw)) = timeline_solution(detail)
        && let Some(observed) = detail["readAt"].as_str()
    {
        let stamp = if raw.is_empty() { "absente" } else { raw };
        return Solution {
            text,
            source: format!("Chronologie lue · date affichée : {stamp}"),
            observed,
        };
    }
    if let Some((name, text)) = column.filter(|(_, text)| !text.is_empty()) {
        return Solution {
            text,
            source: format!("Colonne « {name} » du relevé"),
            observed: extracted,
        };
    }
    Solution {
        text: "",
        source: "Texte de solution non collecté".into(),
        observed: extracted,
    }
}

struct Similarity {
    exact: bool,
    shared: usize,
    ratio: f64,
    category: Option<bool>,
    city: Option<bool>,
}

impl Similarity {
    fn score(&self) -> u8 {
        // Math.Round(double) rounds midpoint scores to even.
        let base = if self.exact {
            55
        } else {
            (self.ratio * 45.0).round_ties_even() as u8
        };
        base + u8::from(self.category == Some(true)) * 20 + u8::from(self.city == Some(true)) * 20
    }

    fn relationship(&self) -> &'static str {
        if !self.exact {
            "Titre proche"
        } else if self.category == Some(true) || self.city == Some(true) {
            "Récurrence possible"
        } else {
            "Titre identique"
        }
    }

    fn evidence(&self) -> String {
        let mut s = if self.exact {
            "Titre normalisé identique".to_owned()
        } else {
            format!(
                "{} termes distinctifs communs ; similarité lexicale {:.0} %",
                self.shared,
                self.ratio * 100.0
            )
        };
        s.push_str(match self.category {
            Some(true) => " · même catégorie",
            Some(false) => " · catégorie différente ou vide",
            None => " · catégorie indisponible",
        });
        s.push_str(match self.city {
            Some(true) => " · même ville",
            Some(false) => " · ville différente ou vide",
            None => " · ville indisponible",
        });
        s.push_str(
            ". Proposition de rapprochement, pas une preuve de doublon ni de cause commune.",
        );
        s
    }
}

fn note(count: usize, rows: usize, complete: bool, ambiguous: bool) -> String {
    use workload::grouped;
    let mut message = format!(
        "{} rapprochements possibles dans {} lignes · {} affichés, limite 50. Le titre conserve ses nombres ; seuls accents, casse et ponctuation sont normalisés. Les solutions proviennent de textes effectivement collectés sur des tickets résolus ou clos dans ce relevé.",
        grouped(count),
        grouped(rows),
        count.min(MAX_RELATED)
    );
    if !complete {
        message.push_str(" Le relevé est partiel ou sa complétude n’est pas confirmée.");
    }
    if ambiguous {
        message.push_str(" Plusieurs colonnes Solution : leurs textes ne sont pas utilisés tant que le choix est ambigu.");
    }
    message
}

fn cell(row: &[String], column: Option<usize>) -> &str {
    column
        .and_then(|index| row.get(index))
        .map_or("", String::as_str)
}

pub(super) fn request(
    work: &Work<'_>,
    a: &Value,
    doc: &Value,
    details: &Value,
    session: &Value,
) -> Local<Value> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    if work
        .file
        .is_some_and(|f| !f.cached && !f.test_mode && f.browser.is_none())
    {
        return Err(FILE_DETAIL);
    }
    if a["ticketKey"].is_null() {
        return Err(MISSING);
    }
    let record = &doc["tickets"][index(doc, a)?];
    let key = record["key"].as_str().ok_or(BAD)?;
    let target = details.get(key).filter(|v| !v.is_null()).ok_or(NOT_READ)?;
    let ticket = &target["ticket"];
    if ticket["id"] != record["id"] || ticket["url"] != record["url"] {
        return Err(WRONG);
    }
    let file = work.file.ok_or(NO_SOURCE)?;
    let extracted = file.workload_date();
    let source = source_url(session);
    let response = |available: bool, message: &str, related: Vec<Value>, rows: usize| {
        json!({"revision":work.revision,"available":available,"message":message,
            "related":related,"comparedRows":rows,"extractedAt":extracted,
            "sourceUrl":source.as_ref().map_or("",Url::as_str)})
    };
    let missing = |message: &str| Ok(response(false, message, vec![], 0));
    let Some(source) = source.as_ref() else {
        return missing(INSTALLATION);
    };
    let Some(mut form) = same_ticket_form(source, ticket["url"].as_str().ok_or(BAD)?) else {
        return missing(INSTALLATION);
    };
    form.set_fragment(None);
    let headers = &file.table.headers;
    let rows = file.table.rows();
    let cols = file.mapping.indices(headers);
    let (Some(&id_col), Some(&title_col)) = (cols.get("id"), cols.get("title")) else {
        return missing(COLUMNS);
    };
    let mut unique = BTreeMap::new();
    for (index, row) in rows.iter().enumerate() {
        if let Some(id) = identity(cell(row, Some(id_col))) {
            unique
                .entry(id)
                .and_modify(|previous| *previous = None)
                .or_insert(Some(index));
        }
    }
    let raw = ticket["id"].as_str().ok_or(BAD)?;
    let Some(id) = raw.parse::<u64>().ok().filter(|n| n.to_string() == raw) else {
        return missing(TARGET);
    };
    let Some(Some(target_index)) = unique.remove(&id) else {
        return missing(TARGET);
    };
    let target = &rows[target_index];
    let title = norm(cell(target, Some(title_col)));
    let words = terms(&title);
    if words.is_empty() {
        return missing(GENERIC);
    }

    let category = cols.get("category").copied();
    let city = cols.get("city").copied();
    let target_category = norm(cell(target, category));
    let target_city = norm(cell(target, city));
    let mut solutions = headers
        .iter()
        .enumerate()
        .filter(|(_, name)| solution_header(name));
    let first = solutions.next();
    let ambiguous = solutions.next().is_some();
    let column = first.filter(|_| !ambiguous);
    let cache = cached(source, details);
    let mut count = 0;
    let mut ranked = BTreeMap::new();
    for (candidate, index) in unique {
        let Some(i) = index else {
            continue;
        };
        let row = &rows[i];
        let candidate_title = cell(row, Some(title_col));
        let normalized = norm(candidate_title);
        let tokens = terms(&normalized);
        let shared = words.intersection(&tokens).count();
        let ratio = shared as f64 / (words.len() + tokens.len() - shared) as f64;
        let exact = title == normalized;
        if !exact && (shared < 2 || ratio < 0.5) {
            continue;
        }
        count += 1;
        let matching = Similarity {
            exact,
            shared,
            ratio,
            category: category.map(|c| {
                !target_category.is_empty() && target_category == norm(cell(row, Some(c)))
            }),
            city: city.map(|c| !target_city.is_empty() && target_city == norm(cell(row, Some(c)))),
        };
        let score = matching.score();
        let status = cell(row, cols.get("status").copied());
        let id = candidate.to_string();
        let solution = solution(
            status,
            cache.get(id.as_str()).copied(),
            column.map(|(c, name)| (name.as_str(), cell(row, Some(c)))),
            extracted,
        );
        let has_solution = !solution.text.is_empty();
        let rank = (Reverse(score), Reverse(has_solution), i);
        // Keep only the best 50 projections while counting every qualifying
        // row. The original source index, never the ID, breaks remaining ties.
        if ranked.len() == MAX_RELATED {
            if ranked
                .last_key_value()
                .is_some_and(|(worst, _)| rank > *worst)
            {
                continue;
            }
            ranked.pop_last();
        }
        form.set_query(Some(&format!("id={id}")));
        ranked.insert(rank,json!({
            "ticket":{"id":id,"url":form.as_str()},"sourceIndex":i,"title":candidate_title,"status":status,
            "category":cell(row,category),"city":cell(row,city),"score":score,
            "relationship":matching.relationship(),"evidence":matching.evidence(),
            "resolvedDate":cell(row,cols.get("resolved").copied()),"solution":solution.text,
            "solutionSource":solution.source,"observedAt":solution.observed,"id":id,"hasSolution":has_solution,
        }));
    }
    let message = note(count, rows.len(), session["complete"] == true, ambiguous);
    Ok(response(
        true,
        &message,
        ranked.into_values().collect(),
        rows.len(),
    ))
}
