//! Selection and scoring never pass solutions, identifiers or hidden tickets
//! to the assistant. All source material lives in this site's local library.
use super::resolution::words;
use super::*;
use regex::Regex;
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, BTreeSet, VecDeque},
    sync::LazyLock,
};
type Words = BTreeSet<String>;
const LIMIT: &str =
    "Bibliothèque trop grande pour le banc local. Aucun jeu tronqué n’a été chargé.";
pub(crate) const EMPTY: &str = "Aucune solution publique confirmée exploitable pour cette série.";
struct Row {
    id: String,
    title: String,
    category: String,
    date: Option<chrono::DateTime<chrono::FixedOffset>>,
    problem: String,
    remedy: Words,
}
impl Row {
    fn number(&self) -> u64 {
        self.id.parse().unwrap_or_default()
    }
    fn chronology(&self) -> (Option<chrono::DateTime<chrono::FixedOffset>>, usize, &str) {
        (self.date, self.id.len(), &self.id)
    }
}
pub(crate) struct Item {
    pub id: String,
    pub question: String,
    pub source: String,
    copies: Words,
    precedents: Words,
    remedy: BTreeMap<String, f64>,
}
impl Item {
    fn history(i: usize, row: &Row) -> Self {
        Self {
            id: format!("hist-{:04}", i + 1),
            question: format!("Cherche une solution pour {}", history_title(&row.title)),
            source: row.id.clone(),
            copies: Words::new(),
            precedents: Words::new(),
            remedy: BTreeMap::new(),
        }
    }
    pub fn exam(&self) -> bool {
        !self.remedy.is_empty()
    }
}
static REF: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)(?:\b(?:ticket|demande|incident)\s*)?(?:#|\bn[°º])\s*[0-9]+\b").unwrap()
});
fn collapse(raw: &str) -> String {
    REF.replace_all(&raw.replace(char::is_control, " "), " ")
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
}
fn prefix(s: &str, n: usize) -> &str {
    let mut len = 0;
    for (i, c) in s.char_indices() {
        len += c.len_utf16();
        if len > n {
            return &s[..i];
        }
    }
    s
}
fn history_title(raw: &str) -> String {
    let t = collapse(raw);
    let s = t.trim_matches([' ', '-', '–', '—', ':', ';', ',', '.', '|', '/']);
    let part = prefix(s, 160);
    if part == s {
        return s.into();
    }
    let end = if s[part.len()..].starts_with(' ') {
        part
    } else {
        part.rsplit_once(' ')
            .map(|p| p.0)
            .filter(|p| p.encode_utf16().count() > 80)
            .unwrap_or(part)
    };
    end.trim_end_matches([' ', '-', '–', '—', ':', ';', ','])
        .into()
}
fn category(r: &Row) -> Vec<u16> {
    r.category.trim().encode_utf16().collect()
}
fn history(rows: &[Row], max: usize) -> Vec<Item> {
    let mut groups = BTreeMap::new();
    let mut seen = BTreeSet::new();
    for row in rows {
        if !(1..=12).contains(&row.id.len())
            || !row.id.bytes().all(|c| c.is_ascii_digit())
            || history_title(&row.title).encode_utf16().count() < 3
            || !seen.insert(&row.id)
        {
            continue;
        }
        groups
            .entry(category(row))
            .or_insert_with(Vec::new)
            .push(row);
    }
    let mut quota = vec![0; groups.len()];
    let mut left = max.min(seen.len());
    while left > 0 {
        for (size, group) in quota.iter_mut().zip(groups.values()) {
            if *size < group.len() {
                *size += 1;
                left -= 1;
                if left == 0 {
                    break;
                }
            }
        }
    }
    let mut selection = Vec::new();
    for (n, mut group) in quota.into_iter().zip(groups.into_values()) {
        group.sort_by(|a, b| a.chronology().cmp(&b.chronology()));
        for i in 0..n {
            selection.push(group[(2 * i + 1) * group.len() / (2 * n)]);
        }
    }
    selection.sort_by(|a, b| a.chronology().cmp(&b.chronology()));
    selection
        .into_iter()
        .enumerate()
        .map(|(i, row)| Item::history(i, row))
        .collect()
}

fn question(title: &str, description: &str) -> String {
    static HELLO: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?i)\A(?:(?:bonjour|bonsoir|salut|hello|madame|monsieur|mesdames|messieurs|chers?|chère|à tous|toutes|tous|et|l[’']équipe)\b|[\s,!./-])+").unwrap()
    });
    static END: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?im)(?:^|[\s,;]+|[.!?]\s*)(?:(?:(?:bien |très )?cordialement|cdlt|cdt|bien à vous|sincères salutations|salutations|respectueusement|merci (?:d[’']avance|par avance|de votre|pour votre|beaucoup|bien)|(?:bonne|belle) (?:journée|soirée|réception))\b|merci[\s.!]*(?:\z|[\r\n])|-- ?$|_{4,}|-{4,}|de ?: .{0,80}@|envoyé (?:de mon|depuis)\b|from ?:|sent ?:|t[ée]l(?:éphone)?\.? ?:|-+ ?message (?:d[’']origine|transféré))").unwrap()
    });
    static MASK: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?i)https?://\S+|[\w.+-]+@[\w-]+(?:\.[\w-]+)+|\b(?:\d{1,3}\.){3}\d{1,3}\b|(?:\+\d{1,3}[ .]?|0)\d(?:[ .-]?\d){7,12}\b|\[(?:lien|adresse|ip|numéro)\]").unwrap()
    });
    let raw = description.replace('\u{a0}', " ");
    let text = HELLO.replace(&raw, "");
    let end = END.find(&text).map_or(text.len(), |m| {
        m.start() + usize::from(m.as_str().starts_with(['.', '!', '?']))
    });
    let clean = collapse(&MASK.replace_all(&text[..end], " "))
        .replace(" ,", ",")
        .replace(" .", ".");
    let mut q = clean
        .trim_matches([' ', '-', '–', '—', ':', ';', ',', '|', '/'])
        .to_owned();
    if words(&q).len() < 3 {
        let label = history_title(title);
        q = if q.is_empty() {
            label
        } else {
            format!("{label}. {q}")
        };
    }
    if words(&q).len() < 2 {
        return String::new();
    }
    let part = prefix(&q, 500);
    if part == q {
        return q;
    }
    if let Some(i) = part.rfind(['.', '!', '?'])
        && part[..i].encode_utf16().count() >= 166
    {
        return part[..=i].to_owned();
    }
    part.rsplit_once(' ').map_or(part, |p| p.0).into()
}
struct LibraryIndex<'a> {
    rows: &'a [Row],
    // Posting lists are ordered by ticket number, never by arrival date on this PC.
    tellers: BTreeMap<&'a str, Vec<usize>>,
}
impl<'a> LibraryIndex<'a> {
    fn new(rows: &'a [Row]) -> Self {
        let mut tellers = BTreeMap::new();
        for (i, row) in rows.iter().enumerate() {
            for word in &row.remedy {
                tellers
                    .entry(word.as_str())
                    .or_insert_with(Vec::new)
                    .push(i)
            }
        }
        Self { rows, tellers }
    }
    fn item(&self, i: usize) -> Option<Item> {
        let row = &self.rows[i];
        let query = question(&row.title, &row.problem);
        if query.is_empty() {
            return None;
        }
        let asked = words(&format!("{query} {}", row.title));
        let category = words(&row.category);
        let mut remedy = BTreeMap::new();
        for word in row
            .remedy
            .difference(&asked)
            .filter(|w| !category.contains(*w))
        {
            let count = self.tellers[word.as_str()].len();
            let weight = (1. + (self.rows.len() + 1) as f64 / (count + 1) as f64).ln();
            remedy.insert(word.clone(), weight);
        }
        if remedy.len() < 2 || remedy.len() * 2 < row.remedy.len() {
            return None;
        }
        let mut copies = Words::new();
        for old in self.rows[..i]
            .iter()
            .rev()
            .take_while(|r| r.number() >= row.number().saturating_sub(30))
        {
            let shared = row.remedy.intersection(&old.remedy).count();
            if shared > 0 && shared * 5 >= 4 * (row.remedy.len() + old.remedy.len() - shared) {
                copies.insert(old.id.clone());
            }
        }
        let mut weights = BTreeMap::new();
        for (word, weight) in &remedy {
            for &j in self.tellers[word.as_str()].iter().take_while(|&&n| n < i) {
                *weights.entry(j).or_insert(0.) += weight;
            }
        }
        let threshold = remedy.values().sum::<f64>() * 0.5;
        let precedents = weights
            .into_iter()
            .filter(|(_, w)| *w >= threshold)
            .map(|(j, _)| &self.rows[j])
            .filter(|old| !copies.contains(&old.id) && !words(&old.title).is_disjoint(&asked))
            .map(|r| r.id.clone())
            .collect();
        Some(Item {
            id: String::new(),
            source: row.id.clone(),
            question: query,
            copies,
            precedents,
            remedy,
        })
    }
    fn exam(
        &self,
        count: usize,
        number: usize,
        check: &impl Fn() -> Result<()>,
    ) -> Result<Vec<Item>> {
        let n = self.rows.len();
        let start = n.saturating_sub((4 * count).max(n / 3));
        let mut groups = BTreeMap::new();
        for i in start..n {
            groups
                .entry(category(&self.rows[i]))
                .or_insert_with(VecDeque::new)
                .push_back(i)
        }
        for group in groups.values_mut() {
            group
                .make_contiguous()
                .sort_by_cached_key(|&i| hash(format!("{number}:{}", self.rows[i].id)))
        }
        let mut known = Vec::new();
        let mut unknown = Vec::new();
        let mut left = (40 * count).min(n - start);
        let alone = count / 4;
        while left > 0 && (known.len() < count - alone || unknown.len() < alone) {
            for group in groups.values_mut() {
                if left == 0 {
                    break;
                }
                let Some(i) = group.pop_front() else { continue };
                left -= 1;
                check()?;
                if let Some(item) = self.item(i) {
                    let bucket = if item.precedents.is_empty() {
                        &mut unknown
                    } else {
                        &mut known
                    };
                    if bucket.len() < count {
                        bucket.push(item)
                    }
                }
            }
        }
        known.truncate(count - alone.min(unknown.len()));
        known.extend(unknown.into_iter().take(count - known.len()));
        known.sort_by_key(|r| r.source.parse::<u64>().unwrap_or_default());
        for (i, row) in known.iter_mut().enumerate() {
            row.id = format!("examen-{:03}", i + 1)
        }
        Ok(known)
    }
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Trace {
    answer: String,
    candidates: Vec<String>,
    read: Vec<String>,
    cited: Vec<String>,
    claims: bool,
    refused: bool,
    timed_out: bool,
    failed: bool,
}
impl Item {
    pub(crate) fn hidden(&self, id: &str) -> bool {
        id.is_empty()
            || !id.bytes().all(|c| c.is_ascii_digit())
            || id.parse::<u64>().is_err()
            || self.exam()
                && (id.parse::<u64>().unwrap_or_default()
                    >= self.source.parse::<u64>().unwrap_or_default()
                    || self.copies.contains(id))
    }
    fn mark(&self, t: &Trace) -> Value {
        if !self.exam() {
            return json!({"citationAttendue":t.cited.contains(&self.source),"sources":t.cited.len()});
        }
        let known = !self.precedents.is_empty();
        let rank = known.then(|| {
            t.candidates
                .iter()
                .position(|id| self.precedents.contains(id))
                .map_or(0, |i| i + 1)
        });
        let answer = words(&t.answer);
        let hit = self
            .remedy
            .iter()
            .filter(|(k, _)| answer.contains(*k))
            .map(|(_, v)| v)
            .sum::<f64>();
        let share = (1000. * (hit / self.remedy.values().sum::<f64>())).round_ties_even() / 1000.;
        let leak = t
            .candidates
            .iter()
            .chain(&t.read)
            .chain(&t.cited)
            .any(|s| !s.is_empty() && self.hidden(s));
        let read = t.read.iter().any(|id| self.precedents.contains(id));
        let cited = t.cited.iter().any(|id| self.precedents.contains(id));
        let (verdict, cause) = if leak {
            ("nul", "")
        } else if t.failed || t.answer.trim().is_empty() && !t.refused && !t.timed_out {
            ("manque", "erreur")
        } else if share >= 0.5 || cited && share >= 0.25 {
            ("retrouve", "")
        } else {
            let why = if !known {
                "sans-precedent"
            } else if cited {
                "non-retenu"
            } else if t.timed_out {
                "temps"
            } else if rank == Some(0) && !read {
                "introuvable"
            } else if !read {
                "non-lu"
            } else if t.refused {
                "refuse"
            } else {
                "non-retenu"
            };
            let v = if share >= 0.25 || cited {
                "partiel"
            } else if t.claims {
                "autre"
            } else if known {
                "manque"
            } else {
                "honnete"
            };
            (v, why)
        };
        json!({"verdict":verdict,"cause":cause,"part":share,"rang":rank,"avecPrecedent":known,"precedents":self.precedents.len(),"copies":self.copies.len(),"cachesRencontres":0})
    }
}
pub(crate) fn totals(marks: &[Value]) -> Value {
    let mut verdicts = BTreeMap::from([
        ("retrouve", 0),
        ("partiel", 0),
        ("honnete", 0),
        ("manque", 0),
        ("autre", 0),
        ("nul", 0),
    ]);
    let mut causes = BTreeMap::from([
        ("sans-precedent", 0),
        ("introuvable", 0),
        ("non-lu", 0),
        ("non-retenu", 0),
        ("refuse", 0),
        ("temps", 0),
        ("erreur", 0),
    ]);
    let (mut known, mut found, mut top) = (0, 0, 0);
    for m in marks {
        let v = m["verdict"].as_str().unwrap_or_default();
        if let Some(n) = verdicts.get_mut(v) {
            *n += 1;
        }
        if v == "nul" {
            continue;
        }
        if let Some(n) = causes.get_mut(m["cause"].as_str().unwrap_or_default()) {
            *n += 1;
        }
        if m["avecPrecedent"] == true {
            known += 1;
            if let Some(n @ 1..) = m["rang"].as_u64() {
                found += 1;
                top += i32::from(n <= 3)
            }
        }
    }
    let count = marks.len() - verdicts["nul"];
    let points = 100 * (verdicts["retrouve"] + verdicts["honnete"]) + 50 * verdicts["partiel"];
    let grade = (count > 0).then(|| (points as f64 / count as f64).round_ties_even() as usize);
    json!({"questions":marks.len(),"comptees":count,"note":grade,"verdicts":verdicts,"causes":causes,"avecPrecedent":known,"precedentTrouve":found,"precedentEnTete":top})
}

pub(crate) struct Paper {
    pub items: Vec<Item>,
    version: String,
    pub setting: Option<(usize, usize)>,
    encounters: Vec<usize>,
}
impl Library {
    pub fn assessment(&self, n: usize, role: impl Fn() -> Role) -> Result<Option<Paper>> {
        match self.paper(Some((n, 1)), role) {
            Ok(p) => Ok(Some(p)),
            Err(EMPTY) => Ok(None),
            Err(e) => Err(e),
        }
    }
    pub(crate) fn has_sources(&self) -> bool {
        self.state.count > 0
    }
    pub(crate) fn bench_stamp(&self) -> Result<String> {
        // Also invalidate a previously approved answer when an import or a
        // capture changed the local overlay without moving the central cursor.
        let read = self.db.begin_read().map_err(|_| IO)?;
        let table = read.open_table(TABLE).map_err(|_| IO)?;
        let mut stamp = self.paper_version();
        for key in [capture::CATALOG, history::IMPORT_EPOCH] {
            if let Some(record) = table.get(key).map_err(|_| IO)? {
                stamp.push_str(&hash(record.value()));
            }
        }
        Ok(hash(stamp))
    }
    pub fn paper_version(&self) -> String {
        hash(format!(
            "{}\n{}\n{}\n{}",
            self.state.site, self.state.identity, self.state.anchor, self.state.cursor
        ))
    }
    fn study_rows(&self, check: &impl Fn() -> Result<()>) -> Result<Vec<Row>> {
        let mut rows = Vec::new();
        let mut size = 0;
        for key in self.keys("ticket/")? {
            check()?;
            let id = key.strip_prefix("ticket/").ok_or(IO)?;
            let doc = self.latest(id)?;
            if doc.pending || !doc.eligible_precedent() {
                continue;
            }
            let e = doc.searchable()?;
            let Some(answer) = e.single_solution() else {
                continue;
            };
            let remedy = words(answer);
            if remedy.len() < 2 {
                continue;
            }
            let problem = e.description().to_owned();
            size += problem.len() + e.title.len() + doc.seed.category.len() + answer.len();
            if rows.len() >= 25_000 || size > 16 * 1024 * 1024 {
                return Err(LIMIT);
            }
            rows.push(Row {
                id: id.into(),
                title: e.title,
                category: doc.seed.category,
                problem,
                date: doc
                    .seed
                    .last_modified_at
                    .as_deref()
                    .and_then(|s| chrono::DateTime::parse_from_rfc3339(s).ok()),
                remedy,
            });
        }
        rows.sort_by_key(Row::number);
        Ok(rows)
    }
    pub fn paper(&self, setting: Option<(usize, usize)>, role: impl Fn() -> Role) -> Result<Paper> {
        let active = role();
        require(active, false)?;
        let check = || if role() == active { Ok(()) } else { Err(IO) };
        if let Some((count, n)) = setting
            && (!(1..=60).contains(&count) || !(1..=9999).contains(&n))
        {
            return Err(BAD);
        }
        let rows = self.study_rows(&check)?;
        let items = match setting {
            None => history(&rows, 200),
            Some((count, number)) => LibraryIndex::new(&rows).exam(count, number, &check)?,
        };
        check()?;
        if items.is_empty() {
            return Err(EMPTY);
        }
        // Count only encounters matching the exercise topic, once per hidden
        // ticket, from the title/description index. The engine never receives it.
        let mut encounters = vec![0; items.len()];
        if setting.is_some() {
            let queries = items.iter().map(|q| words(&q.question)).collect::<Vec<_>>();
            for r in &rows {
                check()?;
                let title = words(&r.title);
                let topic = words(&r.problem);
                for (i, q) in items.iter().enumerate() {
                    let asked = &queries[i];
                    if q.hidden(&r.id)
                        && (!asked.is_disjoint(&title)
                            || asked.intersection(&topic).nth(1).is_some())
                    {
                        encounters[i] += 1;
                    }
                }
            }
        }
        Ok(Paper {
            encounters,
            items,
            setting,
            version: self.paper_version(),
        })
    }
}
type AssessmentMark = (&'static str, &'static str, &'static str);
impl Paper {
    pub(crate) fn grade(
        &self,
        index: usize,
        answer: &str,
        candidates: &[String],
        cited: &[String],
        failed: bool,
    ) -> Result<Value> {
        let q = self.items.get(index).filter(|q| q.exam()).ok_or(BAD)?;
        let mut mark = q.mark(&Trace {
            answer: answer.to_owned(),
            candidates: candidates.to_vec(),
            read: candidates.to_vec(),
            cited: cited.to_vec(),
            claims: !cited.is_empty(),
            failed,
            ..Trace::default()
        });
        mark["cachesRencontres"] = json!(self.encounters[index]);
        Ok(mark)
    }
    pub(crate) fn contains_code(q: &str) -> bool {
        super::resolution::terms(q).iter().any(|w| w.code)
    }
    pub fn assess(
        &self,
        i: usize,
        db: &Library,
        role: impl Fn() -> Role,
    ) -> Result<(String, AssessmentMark)> {
        self.check(db)?;
        let current = role();
        require(current, false)?;
        let q = self.items.get(i).ok_or(BAD)?;
        if !q.exam() {
            return Err(BAD);
        }
        let trace = db.search_past(&q.question, |id| q.hidden(id), || role() == current)?;
        if role() != current {
            return Err(IO);
        }
        let hidden = trace
            .candidates
            .iter()
            .chain(&trace.read)
            .chain(&trace.cited)
            .any(|s| q.hidden(s));
        let answer = words(&trace.answer);
        let covered = q
            .remedy
            .iter()
            .filter(|(k, _)| answer.contains(*k))
            .map(|(_, v)| v)
            .sum::<f64>();
        let correct = trace.cited.iter().any(|id| q.precedents.contains(id))
            || covered >= 0.5 * q.remedy.values().sum::<f64>();
        let grade = if hidden {
            ("nul", "aucune", "sans-objet")
        } else if correct {
            ("reussi", "aucune", "premier")
        } else if q.precedents.is_empty() && trace.refused {
            ("reussi", "aucune", "aucun-cas")
        } else if q.precedents.is_empty() {
            ("a-relire", "discutable", "absent")
        } else if trace.candidates.iter().any(|id| q.precedents.contains(id)) {
            ("echec", "classement", "absent")
        } else {
            ("echec", "recherche", "absent")
        };
        let shown = if hidden {
            "Réponse masquée • question annulée.".into()
        } else if trace.refused {
            "Aucun précédent public suffisamment proche.".into()
        } else {
            trace.answer
        };
        Ok((
            format!(
                "Ticket masqué • #{}\r\nCopies masquées • {}\r\nPrécédents • {}\r\n{}",
                q.source,
                q.copies.len(),
                q.precedents.len(),
                shown
            ),
            grade,
        ))
    }

    pub fn check(&self, db: &Library) -> Result<()> {
        if db.paper_version() != self.version {
            return Err("Bibliothèque modifiée. Recréez la série.");
        }
        Ok(())
    }
    // Only the sanitized prompt and the exclusion predicate reach retrieval.
    pub fn step(&self, i: usize, db: &Library, role: impl Fn() -> Role) -> Result<(String, Value)> {
        self.check(db)?;
        let current = role();
        require(current, false)?;
        let item = self.items.get(i).ok_or(BAD)?;
        let trace = db.search_past(&item.question, |id| item.hidden(id), || role() == current)?;
        if role() != current {
            return Err(IO);
        }
        let grade = item.mark(&trace);
        let result = if item.exam() {
            format!(
                "Verdict • {}",
                grade["verdict"].as_str().unwrap_or_default()
            )
        } else if grade["citationAttendue"] == true {
            "Ticket attendu cité".into()
        } else {
            "Ticket attendu absent".into()
        };
        let cited = trace
            .cited
            .first()
            .map_or_else(String::new, |id| format!("\r\nSource publique • #{id}"));
        let reply = if trace.refused {
            "Aucun précédent public suffisamment proche."
        } else {
            &trace.answer
        };
        Ok((
            format!(
                "{} • {result}\r\n{}\r\n\r\n{reply}{cited}",
                item.id, item.question
            ),
            grade,
        ))
    }
}
impl Library {
    fn search_past(
        &self,
        query: &str,
        hidden: impl Fn(&str) -> bool,
        valid: impl Fn() -> bool,
    ) -> Result<Trace> {
        let query = words(query);
        let mut choices = Vec::new();
        for key in self.keys("ticket/")? {
            if !valid() {
                return Err(IO);
            }
            let id = key.strip_prefix("ticket/").ok_or(IO)?;
            if hidden(id) {
                continue;
            }
            let doc = self.latest(id)?;
            if doc.pending || !doc.eligible_precedent() {
                continue;
            }
            let e = doc.searchable()?;
            let Some(answer) = e.single_solution() else {
                continue;
            };
            let title = words(&e.title);
            let topic = words(e.description());
            let title_hits = query.intersection(&title).count();
            let score = 2 * title_hits + query.intersection(&topic).count();
            if score < 2 || words(answer).len() < 2 {
                continue;
            }
            choices.push((score, e.id, id.to_owned(), answer.to_owned()));
            if choices.len() > 25_000 {
                return Err(LIMIT);
            }
        }
        choices.sort_by_key(|row| std::cmp::Reverse((row.0, row.1)));
        let mut trace = Trace::default();
        for (_, _, id, _) in choices.iter().take(12) {
            trace.candidates.push(id.clone())
        }
        if let Some((_, _, id, text)) = choices.into_iter().next() {
            trace.read.push(id.clone());
            trace.cited.push(id);
            trace.claims = true;
            trace.answer = text
        } else {
            trace.refused = true
        }
        Ok(trace)
    }
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;
    fn cases() -> Value {
        serde_json::from_str(include_str!("../../../parity/paper.json")).unwrap()
    }
    fn s<'a>(j: &'a Value, k: &str) -> &'a str {
        j[k].as_str().unwrap()
    }
    fn sample(j: &Value) -> Vec<Row> {
        j["rows"]
            .as_array()
            .unwrap()
            .iter()
            .map(|r| Row {
                id: s(r, "id").into(),
                title: s(r, "title").into(),
                problem: s(r, "problem").into(),
                category: s(r, "category").into(),
                date: None,
                remedy: words(s(r, "solution")),
            })
            .collect()
    }
    #[test]
    fn published_history_question_selection_and_title() {
        let j = cases();
        let rows = j["tickets"]
            .as_array()
            .unwrap()
            .iter()
            .map(|t| Row {
                id: s(t, "Id").into(),
                title: s(t, "Title").into(),
                category: s(t, "Category").into(),
                date: t["Date"]
                    .as_str()
                    .map(|v| chrono::DateTime::parse_from_rfc3339(v).unwrap()),
                problem: String::new(),
                remedy: Words::new(),
            })
            .collect::<Vec<_>>();
        let sets = j["sets"].as_array().unwrap();
        assert_eq!(sets.len(), 6);
        for case in sets {
            let items = history(&rows, case["limit"].as_u64().unwrap() as usize);
            let actual=items.iter().map(|r| json!({"Id":r.id,"Question":r.question,"Category":"historique","Confidential":true,"SameConversation":false,"source":r.source})).collect::<Vec<_>>();
            assert_eq!(json!(actual), case["rows"]);
        }
        let long = history_title(&format!("{}🚲fin", "a".repeat(159)));
        assert_eq!(long.len(), 159);
    }
    #[test]
    fn published_cleaning_balancing_and_hidden_sets() {
        let j = cases();
        let clean = j["cleaned"].as_array().unwrap();
        assert_eq!(clean.len(), 8);
        for r in clean {
            assert_eq!(
                question("Accès portail Atlas", s(r, "problem")),
                r["question"],
                "{r}"
            )
        }
        let rows = sample(&j);
        let library = LibraryIndex::new(&rows);
        let exams = j["exams"].as_array().unwrap();
        assert_eq!(exams.len(), 5);
        for r in exams {
            let items = library
                .exam(
                    r["count"].as_u64().unwrap() as usize,
                    r["number"].as_u64().unwrap() as usize,
                    &|| Ok(()),
                )
                .unwrap();
            let actual=items.iter().map(|it|json!({"Id":it.id,"Question":it.question,"source":it.source,"copies":it.copies,"precedents":it.precedents})).collect::<Vec<_>>();
            assert_eq!(json!(actual), r["items"]);
        }
        assert!(library.exam(3, 1, &|| Err(IO)).is_err());
    }
    #[test]
    fn published_marks_void_on_leak_and_anonymous_totals() {
        let j = cases();
        let rows = sample(&j);
        let lib = LibraryIndex::new(&rows);
        let item = lib.item(3).unwrap();
        let traces = j["traces"].as_array().unwrap();
        assert_eq!(traces.len(), 12);
        let mut results = vec![];
        for (i, t) in traces.iter().enumerate() {
            let mark = item.mark(&serde_json::from_value(t.clone()).unwrap());
            let mut expected = j["marks"][i].clone();
            expected["part"] = json!(expected["part"].as_f64().unwrap());
            assert_eq!(mark, expected, "{t}");
            results.push(mark)
        }
        assert_eq!(totals(&results), j["totals"]);
        assert!(totals(&results[8..])["note"].is_null());
        let honest = lib.item(0).unwrap().mark(&Trace {
            refused: true,
            ..Default::default()
        });
        assert_eq!(honest["verdict"], "honnete");
        assert_eq!(totals(&[honest])["note"], 100);
    }
    pub(crate) fn insert(db: &mut Library, id: u64, status: u8) {
        let doc = crate::document::precedent_example(
            &json!({"n":id,"title":"Atlas bloqué","category":"Test","status":status}),
        );
        insert_document(db, doc);
    }
    pub(crate) fn insert_document(db: &mut Library, mut doc: Doc) {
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
        db.commit(&rows, None, || Role::Tech).unwrap();
    }
    #[test]
    fn blind_search_excludes_same_newer_and_copied_solutions_before_reading() {
        let dir = std::env::temp_dir().join(format!("glpi-epreuve-{}", team::guid().unwrap()));
        let mut db = Library::open(&dir, "https://fixture.example/glpi", Role::Tech).unwrap();
        let tech = || Role::Tech;
        assert!(db.paper(None, tech).is_err());
        for (n, status) in [(1, 5), (11, 1), (98, 6), (100, 5), (110, 6)] {
            insert(&mut db, n, status)
        }
        assert!(db.paper(None, || Role::User).is_err());
        assert!(db.paper(Some((61, 1)), tech).is_err());
        let h = db.paper(None, tech).unwrap();
        assert_eq!(h.items.len(), 4);
        let p = db.paper(Some((20, 1)), tech).unwrap();
        let i = p.items.iter().position(|it| it.source == "100").unwrap();
        let item = &p.items[i];
        assert!(!item.hidden("1") && item.hidden("98") && item.hidden("100") && item.hidden("110"));
        assert!(p.step(i, &db, || Role::User).is_err());
        let (reply, mark) = p.step(i, &db, tech).unwrap();
        assert!(reply.ends_with("• #1"), "{reply}");
        assert_eq!(mark["verdict"], "retrouve");
        let (reply, mark) = p.step(0, &db, tech).unwrap();
        assert!(!reply.contains("Intervention"));
        assert_eq!(mark["verdict"], "honnete");
        insert(&mut db, 112, 5);
        assert!(p.step(i, &db, tech).is_err());
        drop(db);
        std::fs::remove_dir_all(dir).unwrap()
    }
}
