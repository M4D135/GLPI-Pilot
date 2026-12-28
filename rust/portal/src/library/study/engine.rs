use super::*;
#[derive(Serialize, Deserialize)]
pub(super) struct Job {
    pub(super) subject: String,
    version: String,
    cursor: String,
    read: usize,
    notes: Vec<Note>,
}
#[derive(Serialize, Deserialize)]
pub(super) struct Note {
    pub id: String,
    pub hash: String,
    pub date: Option<i64>,
    pub parts: [Vec<String>; 4],
}
fn classify(text: &str) -> Option<usize> {
    let p = plain(text);
    if !permitted(text)
        || !(8..=500).contains(&len(text))
        || words(text).len() < 2
        || text.contains('?')
        || [
            "merci",
            "bonjour",
            "urgent",
            "svp",
            "echec",
            "impossible",
            "ne fonctionne",
            "ne marche",
            " pas ",
            " jamais ",
            " aucun",
            "sans succes",
            "sans effet",
            "demande de",
            "a faire",
            "a prevoir",
            "a tester",
            "en attente",
            "n'a pas",
            "n’est pas",
            "n'est pas",
            "inutile",
            "echoue",
            "refus",
        ]
        .iter()
        .any(|w| format!(" {p} ").contains(w))
    {
        return None;
    }
    if [
        "cause ",
        "cause :",
        "origine ",
        "provenait ",
        "etait ",
        "du a ",
        "en raison ",
    ]
    .iter()
    .any(|k| p.contains(k))
    {
        return Some(1);
    }
    if [
        "test ",
        "controle ",
        "verification ",
        "validation ",
        "fonctionne ",
        "retabli",
    ]
    .iter()
    .any(|k| p.contains(k))
    {
        return Some(3);
    }
    static ACTION: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"\b(?:effectuee?s?|remplacee?s?|remplacement|reinitialisee?s?|reinitialisation|redemarrage|redemarree?s?|nettoyage|nettoyee?s?|reinstallation|reinstallee?s?|reconfiguration|reconfiguree?s?|reparation|reparee?s?|corrigee?s?|correction|deverrouillage|deverrouillee?s?|restauration|restauree?s?|installee?s?|mise a jour)\b").unwrap()
    });
    ACTION.is_match(&p).then_some(2)
}
fn note(db: &Library, id: &str, keys: &BTreeSet<String>) -> Result<Option<Note>> {
    let doc = db.latest(id)?;
    if !eligible(db, &doc)? {
        return Ok(None);
    }
    let e = doc.searchable()?;
    let Some(answer) = e.single_solution() else {
        return Ok(None);
    };
    let mut terms = words(&e.title);
    terms.extend(words(e.description()));
    if !keys.is_subset(&terms) {
        return Ok(None);
    }
    let authors = doc
        .study_authors()
        .flat_map(words)
        .filter(|w| {
            w.chars().count() >= 3
                && !matches!(
                    w.as_str(),
                    "service"
                        | "technicien"
                        | "technicienne"
                        | "support"
                        | "systeme"
                        | "assistance"
                        | "informatique"
                        | "glpi"
                        | "utilisateur"
                        | "demandeur"
                )
        })
        .collect::<BTreeSet<_>>();
    let names = |s: &str| !authors.is_disjoint(&words(s));
    let mut parts: [Vec<String>; 4] = Default::default();
    let problem = e.description().trim();
    if (8..=500).contains(&len(problem))
        && !names(problem)
        && permitted(problem)
        && !problem.contains('?')
        && words(problem).len() >= 2
    {
        parts[0].push(problem.into())
    }
    for line in answer.lines().map(str::trim) {
        if !names(line)
            && let Some(part) = classify(line)
        {
            parts[part].push(line.into())
        }
    }
    if parts[2].is_empty() {
        return Ok(None);
    }
    Ok(Some(Note {
        id: id.into(),
        hash: doc.content_hash,
        date: doc.seed.last_modified_at.as_deref().and_then(|d| {
            chrono::DateTime::parse_from_rfc3339(d)
                .ok()
                .map(|t| t.timestamp_micros())
        }),
        parts,
    }))
}
pub(super) fn assemble(subject: &str, notes: &mut [Note]) -> Option<Card> {
    if notes.iter().filter(|n| !n.parts[2].is_empty()).count() < 2 {
        return None;
    }
    notes.sort_by(|a, b| b.date.cmp(&a.date).then_with(|| a.id.cmp(&b.id)));
    let merge = |part: usize, max: usize| {
        let mut rows: Vec<Line> = vec![];
        for note in notes.iter() {
            for line in &note.parts[part] {
                if let Some(r) = rows.iter_mut().find(|r| r.text == *line) {
                    if r.tickets.last() != Some(&note.id) {
                        r.tickets.push(note.id.clone())
                    }
                } else {
                    rows.push(Line {
                        text: line.clone(),
                        tickets: vec![note.id.clone()],
                        edited: false,
                    })
                }
            }
        }
        rows.sort_by_key(|r| std::cmp::Reverse(r.tickets.len()));
        rows.truncate(max);
        rows
    };
    Some(Card {
        subject: subject.into(),
        tickets: notes.len(),
        signs: merge(0, 3),
        causes: merge(1, 3),
        gestures: merge(2, 5),
        controls: merge(3, 3),
    })
}
const FULL: &str = "Plus de 250 solutions utilisables. Choisissez un sujet plus précis.";
const FEW: &str = "Moins de deux tickets exploitables. Aucune proposition.";
impl Book {
    pub fn progress(&self) -> String {
        let state = if self.allowed {
            "autorisée sur ce sujet"
        } else {
            "désactivée"
        };
        let stage = self
            .job
            .as_ref()
            .map(|j| {
                format!(
                    "{} • {} tickets lus • {} solutions",
                    j.subject,
                    j.read,
                    j.notes.len()
                )
            })
            .unwrap_or_else(|| self.last.clone());
        format!(
            "Savoir local • {} fiches • reprise au repos {state}\r\n{stage}",
            self.rows.len()
        )
    }
    pub fn queued(&self) -> bool {
        self.job.is_some()
    }
    pub fn start(&mut self, db: &Library, subject: &str) -> Result<()> {
        if self.queued() {
            return Err("Reprenez ou abandonnez d’abord l’étude précédente.");
        }
        if self.rows.len() >= 200 {
            return Err(LIMIT);
        }
        if !permitted(subject) || len(subject) > 120 || topic(subject).is_empty() {
            return Err(PROTECT);
        }
        if self.refused.contains(&topic(subject)) {
            return Err("Ce sujet a été refusé.");
        }
        self.job = Some(Job {
            subject: subject.into(),
            version: db.paper_version(),
            cursor: String::new(),
            read: 0,
            notes: vec![],
        });
        Ok(())
    }
    pub fn discard(&mut self) {
        self.job = None;
        self.last = "Étude abandonnée. Les fiches existantes sont conservées.".into()
    }
    pub fn advance(&mut self, db: &Library, valid: impl Fn() -> bool) -> Result<()> {
        let mut job = self.job.take().ok_or(CHANGE)?;
        if !valid() || db.paper_version() != job.version {
            return Err(CHANGE);
        }
        let reader = db.db.begin_read().map_err(|_| IO)?;
        let table = reader.open_table(TABLE).map_err(|_| IO)?;
        let start = if job.cursor.is_empty() {
            "ticket/"
        } else {
            job.cursor.as_str()
        };
        let mut ids = Vec::new();
        for pair in table.range(start..).map_err(|_| IO)? {
            let (key, _) = pair.map_err(|_| IO)?;
            let Some(id) = key.value().strip_prefix("ticket/") else {
                break;
            };
            if key.value() != job.cursor {
                ids.push(id.to_owned())
            }
            if ids.len() == 9 {
                break;
            }
        }
        let terms = words(&job.subject);
        for id in ids.iter().take(8) {
            if !valid() {
                return Err(CHANGE);
            }
            if let Some(n) = note(db, id, &terms)? {
                job.notes.push(n)
            }
            if job.notes.len() > 250 {
                self.last = FULL.into();
                return Ok(());
            }
            job.read += 1;
            job.cursor = format!("ticket/{id}");
        }
        if ids.len() > 8 {
            self.job = Some(job);
            return Ok(());
        }
        if let Some(card) = assemble(&job.subject, &mut job.notes) {
            for n in &job.notes {
                if !valid() {
                    return Err(CHANGE);
                }
                let doc = db.latest(&n.id)?;
                if !eligible(db, &doc)? || doc.content_hash != n.hash {
                    return Err(CHANGE);
                }
            }
            self.propose(
                card,
                job.notes.into_iter().map(|n| (n.id, n.hash)).collect(),
            )?;
            self.last = "Nouvelle fiche à relire. Aucune réponse automatique.".into()
        } else {
            self.last = FEW.into()
        }
        Ok(())
    }
}
