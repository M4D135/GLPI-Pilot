//! Evidence from the current local library. A proposal is never an answer.
use super::{resolution::words, *};
use glpi_pilot::context::plain;
use regex::Regex;
use std::collections::{BTreeMap, BTreeSet};
use std::sync::LazyLock;
mod engine;
#[cfg(test)]
mod tests;

pub const CHANGE: &str = "La fiche, ses sources ou le profil ont changé. Relisez la fiche.";
const LINES: &str = "Une fiche tient en huit lignes par partie, de 500 caractères chacune.";
const EMPTY: &str = "Gardez au moins un geste, ou choisissez « Fausse ».";
const PROTECT: &str = "Texte sensible ou inexploitable. Retirez les éléments privés et les instructions adressées à l’assistant.";
const LIMIT: &str = "Capacité des fiches de savoir atteinte. Aucune fiche n’a été supprimée.";
fn len(s: &str) -> usize {
    s.encode_utf16().count()
}
fn permitted(s: &str) -> bool {
    static UNSAFE: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"(?i)@|https?://|[<>]|\b(?:token|secret|password|jeton|identifiant|mot de passe|cle api|api[_ -]?key|bearer|authentification|code sms|code pin|confidentiel|ignore[rz]? (?:les|toutes|ces)|instruction[s]? (?:systeme|precedentes?)|prompt|system:|assistant:|monsieur|madame|mme|mlle|docteur|dr)\b|\bm\.\s|\b\d{1,5}\s*(?:bis|ter)?,?\s+(?:rue|avenue|av\.|boulevard|bd|place|chemin|impasse|allee|route|quai|cours|square)\b|\b\d{5}\s+\pL|[\w-]{30,}\d[\w-]{4,}").unwrap()
    });
    !s.is_empty()
        && !s
            .chars()
            .any(|c| c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
        && !UNSAFE.is_match(&plain(s))
        && !glpi_pilot::copies::contains_private_value(s)
}
fn alike(a: &str, b: &str) -> bool {
    let (x, y) = (words(a), words(b));
    let shared = x.intersection(&y).count();
    shared >= 2 && shared * 2 >= x.len() + y.len() - shared
}
#[derive(Clone, Serialize, Deserialize)]
struct Line {
    text: String,
    tickets: Vec<String>,
    edited: bool,
}
#[derive(Clone, Serialize, Deserialize)]
pub struct Card {
    subject: String,
    signs: Vec<Line>,
    causes: Vec<Line>,
    gestures: Vec<Line>,
    controls: Vec<Line>,
    tickets: usize,
}
const LABELS: [&str; 4] = ["Signe", "Cause", "Geste", "Contrôle"];
fn closed(s: &str) -> String {
    if s.ends_with(['.', '!', '?', '…', ':']) {
        s.to_owned()
    } else {
        format!("{s}.")
    }
}
impl Card {
    fn parts(&self) -> [&[Line]; 4] {
        [&self.signs, &self.causes, &self.gestures, &self.controls]
    }
    pub fn lines(&self, proof: bool) -> String {
        let mut out = String::new();
        for (label, rows) in LABELS.into_iter().zip(self.parts()) {
            for row in rows {
                out += &format!("{label} | {}", row.text);
                if proof {
                    if row.edited {
                        out += " • retouchée"
                    }
                    for id in &row.tickets {
                        out += &format!(" #{id}")
                    }
                }
                out += "\r\n";
            }
        }
        out
    }
    pub fn corrected(&self, input: &str) -> Result<Self> {
        let mut parts: [Vec<Line>; 4] = Default::default();
        for text in input.lines().map(str::trim).filter(|s| !s.is_empty()) {
            let (label, text) = text.split_once('|').ok_or(LINES)?;
            let part = LABELS
                .iter()
                .position(|v| *v == label.trim())
                .ok_or(LINES)?;
            let text = text.trim();
            let rows = &mut parts[part];
            if text.is_empty() || rows.iter().any(|r| r.text == text) {
                continue;
            }
            if rows.len() >= 8 || len(text) > 500 {
                return Err(LINES);
            }
            if !permitted(text) {
                return Err(PROTECT);
            }
            let before = self.parts()[part];
            rows.push(
                before
                    .iter()
                    .find(|r| r.text == text)
                    .cloned()
                    .unwrap_or_else(|| Line {
                        text: text.to_owned(),
                        edited: true,
                        tickets: before
                            .iter()
                            .find(|r| alike(&r.text, text))
                            .map(|r| r.tickets.clone())
                            .unwrap_or_default(),
                    }),
            );
        }
        let [signs, causes, gestures, controls] = parts;
        if gestures.is_empty() {
            return Err(EMPTY);
        }
        Ok(Self {
            subject: self.subject.clone(),
            signs,
            causes,
            gestures,
            controls,
            tickets: self.tickets,
        })
    }
    fn answer(&self) -> String {
        let mut text = format!("« {} », d’après {} tickets.", self.subject, self.tickets);
        for (i, line) in self.gestures.iter().enumerate() {
            let mut next = format!(" {}", closed(&line.text));
            if line.tickets.len() > 1 {
                next += &format!(" ({} tickets)", line.tickets.len());
            }
            if i == 0 || len(&text) + len(&next) <= 400 {
                text += &next;
            }
        }
        for (h, ls) in [
            (" Contrôle : ", &self.controls),
            (" Cause relevée : ", &self.causes),
        ] {
            if let Some(line) = ls.first()
                && len(&text) + len(h) + len(&line.text) < 400
            {
                text += h;
                text += &closed(&line.text)
            }
        }
        text
    }
}
#[derive(Serialize, Deserialize, PartialEq, Eq, Clone, Copy)]
#[serde(rename_all = "lowercase")]
enum Status {
    Kept,
    Proposed,
    Wrong,
    Withdrawn,
}
#[derive(Serialize, Deserialize)]
pub struct Row {
    id: String,
    topic: String,
    status: Status,
    reason: String,
    reviewed: bool,
    pub card: Card,
    sources: BTreeMap<String, String>,
    failures: BTreeMap<String, String>,
}
impl Row {
    fn withdraw(&mut self, reason: &str) {
        self.status = Status::Withdrawn;
        self.reason = reason.into()
    }
    fn current(&self, db: &Library) -> Result<bool> {
        for (id, h) in &self.sources {
            if get::<i64>(&db.db, &format!("ticket/{id}"))?.is_none() {
                return Ok(false);
            }
            let doc = db.latest(id)?;
            if !eligible(db, &doc)? || doc.content_hash != *h {
                return Ok(false);
            }
        }
        Ok(true)
    }
    fn label(&self) -> &str {
        match self.status {
            Status::Kept => "validée",
            Status::Proposed => "à relire",
            Status::Wrong => "fausse",
            Status::Withdrawn => match self.reason.as_str() {
                "changed" => "source modifiée",
                "refused" => "sujet refusé",
                "replaced" => "remplacée",
                "refuted" => "deux échecs",
                _ => "retirée",
            },
        }
    }
    pub fn view(&self) -> String {
        format!(
            "savoir:{} • {} • {} • {} tickets\r\n{}\r\n{}",
            self.id,
            self.card.subject,
            self.label(),
            self.card.tickets,
            self.card.lines(true),
            if self.status == Status::Kept {
                self.card.answer()
            } else {
                "Non utilisée dans les réponses.".into()
            }
        )
    }
    pub fn editor(&self) -> String {
        format!("{}\r\n{}", self.id, self.card.lines(false))
    }
}
fn eligible(db: &Library, doc: &Doc) -> Result<bool> {
    Ok(!doc.pending
        && doc.eligible_precedent()
        && get::<Proposal>(&db.db, &format!("pending/{}", doc.seed.ticket.id))?.is_none())
}
#[derive(Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Book {
    pub revision: u64,
    pub allowed: bool,
    rows: Vec<Row>,
    refused: BTreeSet<String>,
    job: Option<engine::Job>,
    last: String,
}
impl Library {
    fn study_key(&self) -> String {
        format!("study/{}", hash(&self.state.site))
    }
    pub fn study(&self, role: Role) -> Result<Book> {
        require(role, false)?;
        Ok(get(&self.db, &self.study_key())?.unwrap_or_default())
    }
    pub fn write_study(
        &self,
        book: &mut Book,
        role: Role,
        active: impl Fn() -> Role,
    ) -> Result<()> {
        require(role, false)?;
        if role != active() || self.study(role)?.revision != book.revision {
            return Err(CHANGE);
        }
        let key = self.study_key();
        book.revision = book.revision.checked_add(1).ok_or(IO)?;
        let bytes = encoded(&key, book)?;
        if bytes.len() > 16 * 1024 * 1024 {
            return Err(LIMIT);
        }
        self.commit(&[(key, bytes)], None, || {
            if active() == role { role } else { Role::User }
        })
    }
}
pub enum Verdict {
    Exact,
    Corrected(Card),
    Wrong,
    Never,
}
impl Book {
    pub fn refresh(&mut self, db: &Library) -> Result<bool> {
        let mut changed = false;
        for row in &mut self.rows {
            if matches!(row.status, Status::Kept | Status::Proposed) && !row.current(db)? {
                row.withdraw("changed");
                changed = true;
            }
        }
        Ok(changed)
    }
    pub fn list(&self) -> String {
        let mut text = self.progress();
        for row in &self.rows {
            text += &format!(
                "\r\n{} • {} • {} • {} tickets",
                row.id,
                row.card.subject,
                row.label(),
                row.card.tickets
            );
        }
        text
    }
    pub fn row(&self, id: &str) -> Result<&Row> {
        self.rows.iter().find(|r| r.id == id).ok_or(CHANGE)
    }
    pub fn response(&self, query: &str, db: &Library) -> Result<String> {
        let keys = words(query);
        if keys.is_empty() {
            return Err("Précisez le symptôme.");
        }
        let mut out = Vec::new();
        for row in self.rows.iter().filter(|r| r.status == Status::Kept) {
            let mut text = words(&row.card.subject);
            for line in &row.card.signs {
                text.extend(words(&line.text))
            }
            if keys.is_subset(&text) && row.current(db)? {
                out.push(format!(
                    "{}\r\nSource locale • savoir:{}",
                    row.card.answer(),
                    row.id
                ));
                if out.len() == 3 {
                    break;
                }
            }
        }
        if out.is_empty() {
            return Err("Aucune fiche relue et à jour pour cette recherche.");
        }
        Ok(out.join("\r\n\r\n"))
    }
    fn propose(&mut self, card: Card, sources: BTreeMap<String, String>) -> Result<()> {
        let topic = topic(&card.subject);
        if self.refused.contains(&topic) {
            return Err("Ce sujet a été refusé.");
        }
        let id = team::guid()?;
        self.rows
            .retain(|r| r.topic != topic || r.status != Status::Proposed);
        if self.rows.len() >= 200 {
            return Err(LIMIT);
        }
        self.rows.insert(
            0,
            Row {
                id,
                topic,
                status: Status::Proposed,
                reason: String::new(),
                reviewed: false,
                card,
                sources,
                failures: BTreeMap::new(),
            },
        );
        Ok(())
    }
    pub fn review(&mut self, id: &str, verdict: Verdict, db: &Library) -> Result<()> {
        let row = self.row(id)?;
        if !matches!(row.status, Status::Proposed | Status::Kept) || !row.current(db)? {
            return Err(CHANGE);
        }
        let topic = row.topic.clone();
        let status = match &verdict {
            Verdict::Wrong => Status::Wrong,
            Verdict::Never => Status::Withdrawn,
            _ => Status::Kept,
        };
        if status == Status::Withdrawn {
            self.refused.insert(topic.clone());
            if self
                .job
                .as_ref()
                .is_some_and(|j| self::topic(&j.subject) == topic)
            {
                self.job = None
            }
        }
        for r in self.rows.iter_mut().filter(|r| r.topic == topic) {
            if r.id == id {
                r.status = status;
                r.reviewed = true;
                r.reason.clear();
                r.failures.clear();
                if let Verdict::Corrected(c) = &verdict {
                    r.card = c.clone()
                }
            } else if status == Status::Kept && r.status == Status::Kept {
                r.withdraw("replaced")
            } else if status == Status::Kept && r.reason == "refuted" {
                // 6.3.1 keeps the original reason. An undo receipt must never
                // resurrect the former answer after another one has been approved.
                r.failures.clear()
            } else if status == Status::Withdrawn
                && matches!(r.status, Status::Proposed | Status::Kept)
            {
                r.withdraw("refused")
            }
        }
        Ok(())
    }
    pub fn feedback(
        &mut self,
        id: &str,
        conversation: &str,
        undo: Option<&str>,
        db: &Library,
    ) -> Result<String> {
        if conversation.is_empty()
            || len(conversation) > 100
            || conversation.chars().any(char::is_control)
        {
            return Err("Indiquez un identifiant de conversation.");
        }
        let by = hash(conversation);
        let r = self.rows.iter_mut().find(|r| r.id == id).ok_or(CHANGE)?;
        if self.refused.contains(&r.topic) || !r.current(db)? {
            return Err(CHANGE);
        }
        if let Some(receipt) = undo {
            if !(r.status == Status::Kept || r.reason == "refuted")
                || !team::identifier(receipt)
                || r.failures.get(&by).is_none_or(|v| *v != hash(receipt))
            {
                return Err(CHANGE);
            }
            r.failures.remove(&by);
            r.status = Status::Kept;
            r.reason.clear();
            return Ok("Retour annulé.".into());
        }
        if r.status != Status::Kept {
            return Err(CHANGE);
        }
        if r.failures.contains_key(&by) {
            return Ok(String::new());
        }
        let receipt = team::guid()?;
        r.failures.insert(by, hash(&receipt));
        if r.failures.len() >= 2 {
            r.withdraw("refuted")
        }
        Ok(receipt)
    }
}
fn topic(subject: &str) -> String {
    words(subject).into_iter().collect::<Vec<_>>().join(" ")
}
