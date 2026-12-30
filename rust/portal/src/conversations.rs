//! Session-only search. No credentials, attachments, or private case records.
use chrono::{DateTime, NaiveDate, NaiveDateTime};
use glpi_pilot::ticket::{Search, treatment::Section};
use std::collections::BTreeMap;

const HELP: &str =
    "Saisissez symptôme ; début ; fin. Dates incluses au format AAAA-MM-JJ ou JJ/MM/AAAA.";
type Result<T> = std::result::Result<T, &'static str>;

pub(crate) fn date(s: &str) -> Option<NaiveDate> {
    let s = s.trim();
    if s.is_empty() {
        return None;
    }
    if let Ok(d) = DateTime::parse_from_rfc3339(s) {
        return Some(d.date_naive());
    }
    for format in ["%Y-%m-%d", "%d/%m/%Y", "%d-%m-%Y", "%d.%m.%Y"] {
        if let Ok(d) = NaiveDate::parse_from_str(s, format) {
            return Some(d);
        }
        for suffix in [" %H:%M", " %H:%M:%S%.f", "T%H:%M", "T%H:%M:%S%.f"] {
            if let Ok(d) = NaiveDateTime::parse_from_str(s, &format!("{format}{suffix}")) {
                return Some(d.date());
            }
        }
    }
    None
}

#[derive(Debug)]
pub struct Entry {
    pub id: u64,
    pub title: String,
    pub opened: String,
    pub status: String,
    pub body: Vec<Passage>,
    pub limited: bool,
    pub hidden: usize,
}
#[derive(Debug)]
pub struct Passage {
    kind: String,
    date: String,
    text: String,
    // Bind live citations to the original public author and confirmation
    // without retaining their clear text in search results.
    #[cfg(windows)]
    provenance: String,
    section: usize,
    line: usize,
}
impl Entry {
    #[cfg(windows)]
    pub(crate) fn visible_passages(&self) -> impl Iterator<Item = &str> {
        self.body.iter().map(|p| p.text.as_str())
    }
    #[cfg(windows)]
    pub(crate) fn solution_excerpt(&self) -> Option<String> {
        self.body
            .iter()
            .find(|p| p.kind == "Solution")
            .map(|p| p.text.chars().take(500).collect())
    }
    #[cfg(windows)]
    pub(crate) fn description(&self) -> &str {
        self.body
            .iter()
            .find(|p| p.kind == "Description initiale")
            .or_else(|| self.body.iter().find(|p| p.kind == "Description"))
            .map_or("", |p| p.text.as_str())
    }
    #[cfg(windows)]
    pub(crate) fn single_solution(&self) -> Option<&str> {
        if self.limited || self.hidden != 0 {
            return None;
        }
        let mut rows = self.body.iter().filter(|p| p.kind == "Solution");
        let text = rows.next()?.text.as_str();
        (rows.next().is_none() && text.encode_utf16().count() <= 500).then_some(text)
    }
    pub fn has_solution(&self) -> bool {
        self.body.iter().any(|p| p.kind == "Solution")
    }
    #[cfg(windows)]
    pub(crate) fn signature(&self) -> [u64; 32] {
        Search::signature(
            std::iter::once(self.title.as_str()).chain(self.body.iter().map(|p| p.text.as_str())),
        )
    }
    pub fn new(id: u64, title: &str, opened: &str, status: &str) -> Result<Self> {
        if id == 0
            || title.trim().is_empty()
            || [title, opened, status]
                .iter()
                .any(|s| s.len() > 16384 || s.contains('\0'))
        {
            return Err("Titre ou numéro de ticket manquant.");
        }
        Ok(Self {
            id,
            title: title.trim().into(),
            opened: opened.into(),
            status: status.into(),
            body: vec![],
            limited: false,
            hidden: 0,
        })
    }
    pub fn read_sections(&mut self, sections: &[Section], limited: bool) {
        let mut timeline = false;
        for (i, s) in sections.iter().enumerate() {
            if s.kind == "timeline" {
                let labels = s.headers.iter().map(String::as_str).collect::<Vec<_>>();
                if !matches!(
                    labels.as_slice(),
                    ["Type", "Date", "Auteur", "Contenu"]
                        | [
                            "Type",
                            "Date",
                            "Auteur",
                            "Contenu",
                            "Informations",
                            "Visibilité"
                        ]
                ) {
                    self.limited = true;
                    continue;
                }
                timeline = true
            }
            for (j, row) in s.rows.iter().enumerate() {
                if s.kind == "timeline" && row.len() != s.headers.len() {
                    self.limited = true;
                    continue;
                }
                let (kind, when, text) = match (s.kind.as_str(), row.as_slice()) {
                    ("timeline", [kind, when, _, text, info, visibility, ..]) => {
                        if !matches!(
                            kind.as_str(),
                            "Suivi" | "Description initiale" | "Tâche" | "Solution"
                        ) {
                            continue;
                        }
                        if !matches!(visibility.as_str(), "Publique" | "")
                            || info.split(|c: char| !c.is_alphabetic()).any(|word| {
                                matches!(
                                    word.to_lowercase().as_str(),
                                    "privé"
                                        | "privée"
                                        | "prive"
                                        | "privee"
                                        | "private"
                                        | "internal"
                                        | "interne"
                                        | "confidentiel"
                                        | "confidentielle"
                                        | "confidential"
                                )
                            })
                        {
                            self.hidden += 1;
                            continue;
                        }
                        if visibility.is_empty() {
                            self.limited = true
                        }
                        (kind.as_str(), when.as_str(), text.as_str())
                    }
                    ("timeline", [kind, when, _, text])
                        if matches!(kind.as_str(), "Solution" | "Description initiale") =>
                    {
                        self.limited = true;
                        (kind.as_str(), when.as_str(), text.as_str())
                    }
                    ("timeline", _) => {
                        self.limited = true;
                        continue;
                    }
                    ("fields", [name, value]) => {
                        match name
                            .trim()
                            .trim_end_matches(':')
                            .trim()
                            .to_lowercase()
                            .as_str()
                        {
                            "date d’ouverture" | "date d'ouverture" | "date de création"
                            | "opening date"
                                if self.opened.is_empty() =>
                            {
                                self.opened = value.clone();
                                continue;
                            }
                            "description" | "description initiale" | "contenu" => {
                                ("Description", self.opened.as_str(), value.as_str())
                            }
                            _ => continue,
                        }
                    }
                    _ => continue,
                };
                if text.trim().is_empty() {
                    self.limited = true;
                    continue;
                }
                self.body.push(Passage {
                    kind: kind.into(),
                    date: when.into(),
                    text: text.into(),
                    #[cfg(windows)]
                    provenance: if s.kind == "timeline" {
                        crate::hash(format!("{:?}", (&row[2], &row[4..])))
                    } else {
                        String::new()
                    },
                    section: i + 1,
                    line: j + 1,
                });
            }
        }
        for p in &mut self.body {
            if p.kind == "Description" && p.date.is_empty() {
                p.date.clone_from(&self.opened)
            }
        }
        self.limited |= limited || !timeline;
    }
    pub fn bytes(&self) -> usize {
        self.title.len()
            + self.opened.len()
            + self.status.len()
            + 128
            + self
                .body
                .iter()
                .map(|p| {
                    let bytes = p.text.len() + p.date.len() + p.kind.len() + 96;
                    #[cfg(windows)]
                    let bytes = bytes + p.provenance.len() + std::mem::size_of::<String>();
                    bytes
                })
                .sum::<usize>()
    }
}

pub struct Query {
    words: Search,
    from: Option<NaiveDate>,
    to: Option<NaiveDate>,
    followups: bool,
    stats: bool,
    found: usize,
    passages: usize,
    undated: usize,
    scanned: usize,
    limited: usize,
    hidden: usize,
    states: BTreeMap<String, usize>,
    days: BTreeMap<NaiveDate, usize>,
    output: String,
    overflow: bool,
}
impl Query {
    pub fn parse(line: &str, followups: bool, stats: bool) -> Result<Self> {
        let mut fields = line.trim().split(';').map(str::trim);
        let symptom = fields.next().unwrap_or_default();
        if symptom.len() > 500 || symptom.contains(['\r', '\n', '\0']) {
            return Err(HELP);
        }
        let bound = |s: Option<&str>| {
            s.filter(|s| !s.is_empty())
                .map(|s| date(s).ok_or(HELP))
                .transpose()
        };
        let from = bound(fields.next())?;
        let to = bound(fields.next())?;
        if fields.next().is_some() || from.zip(to).is_some_and(|(a, b)| a > b) {
            return Err(HELP);
        }
        Ok(Self {
            words: Search::new(symptom),
            from,
            to,
            followups,
            stats,
            found: 0,
            passages: 0,
            undated: 0,
            scanned: 0,
            limited: 0,
            hidden: 0,
            states: BTreeMap::new(),
            days: BTreeMap::new(),
            output: String::new(),
            overflow: false,
        })
    }
    fn append(&mut self, text: &str) {
        if self.overflow {
            return;
        }
        if self.output.len() + text.len() > 512 * 1024 {
            self.overflow = true;
            return;
        }
        self.output.push_str(text)
    }
    #[cfg(windows)]
    pub(crate) fn candidate(&mut self, bits: &[u64; 32], hidden: usize, limited: bool) -> bool {
        if self.words.candidate(bits) {
            return true;
        }
        self.scanned += 1;
        self.hidden += hidden;
        self.limited += usize::from(limited);
        false
    }
    #[cfg(windows)]
    pub(crate) fn citation<'a>(&self, e: &'a Entry) -> Option<(&'a str, &'a str, &'a str)> {
        let ok = |s: &str, d: &str| {
            self.words.matches([s])
                && ((self.from.is_none() && self.to.is_none())
                    || date(d).is_some_and(|v| {
                        self.from.is_none_or(|x| v >= x) && self.to.is_none_or(|x| v <= x)
                    }))
        };
        if let Some(p) = e.body.iter().find(|p| ok(&p.text, &p.date)) {
            Some((&p.kind, &p.date, &p.text))
        } else if ok(&e.title, &e.opened) {
            Some(("Titre", &e.opened, &e.title))
        } else {
            None
        }
    }
    pub fn visit(&mut self, e: &Entry) {
        self.scanned += 1;
        self.limited += usize::from(e.limited);
        self.hidden += e.hidden;
        let title = Passage {
            kind: "Titre".into(),
            date: e.opened.clone(),
            text: e.title.clone(),
            #[cfg(windows)]
            provenance: String::new(),
            section: 0,
            line: 0,
        };
        let mut matched = false;
        for p in std::iter::once(&title).chain(e.body.iter()) {
            if self.followups && p.kind != "Suivi" || !self.words.matches([p.text.as_str()]) {
                continue;
            }
            let day = if self.stats || self.from.is_some() || self.to.is_some() {
                date(&p.date)
            } else {
                None
            };
            if self.from.is_some() || self.to.is_some() {
                let Some(d) = day else {
                    self.undated += 1;
                    continue;
                };
                if self.from.is_some_and(|from| d < from) || self.to.is_some_and(|to| d > to) {
                    continue;
                }
            }
            if !matched {
                self.found += 1;
                *self
                    .states
                    .entry(if e.status.trim().is_empty() {
                        "Sans statut".into()
                    } else {
                        e.status.clone()
                    })
                    .or_default() += 1;
                if !self.stats {
                    self.append(&format!("\r\n#{} • {} • {}\r\n", e.id, e.title, e.status))
                }
                matched = true;
            }
            self.passages += 1;
            if let Some(d) = day {
                *self.days.entry(d).or_default() += 1;
            }
            if !self.stats && !self.overflow {
                let stamp = if p.date.is_empty() {
                    "sans date"
                } else {
                    &p.date
                };
                if p.line == 0 {
                    self.append(&format!("Titre • {stamp}\r\n"))
                } else {
                    self.append(&format!(
                        "{} • {stamp} • section {} ligne {}\r\n{}\r\n",
                        p.kind, p.section, p.line, p.text
                    ))
                }
            }
        }
    }
    pub fn report(mut self) -> String {
        if self.stats {
            self.append("\r\nTickets distincts par statut\r\n");
            for (name, n) in std::mem::take(&mut self.states) {
                self.append(&format!("{name} • {n}\r\n"))
            }
            self.append("\r\nPassages datés par jour\r\n");
            for (day, n) in std::mem::take(&mut self.days) {
                self.append(&format!("{day} • {n}\r\n"))
            }
        }
        if self.overflow {
            self.output.push_str("\r\nAffichage limité. Les totaux incluent toutes les correspondances. Précisez le filtre.")
        }
        format!("{} ticket(s) sur {} • {} passage(s)\r\n{} fiche(s) à vérifier • {} élément(s) écarté(s) pour confidentialité • {} date(s) absente(s) ou illisible(s) exclue(s) du filtre\r\n{}",self.found,self.scanned,self.passages,self.limited,self.hidden,self.undated,self.output).replace('\0',"�")
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[cfg(windows)]
    #[test]
    fn only_a_single_explicit_public_solution_is_eligible_for_inference() {
        let duplicate = || Section {
            name: "Traitement".into(),
            kind: "timeline".into(),
            headers: [
                "Type",
                "Date",
                "Auteur",
                "Contenu",
                "Informations",
                "Visibilité",
            ]
            .map(String::from)
            .to_vec(),
            rows: vec![
                ["Solution", "2026-03-19", "A", "Exemple", "", "Publique"]
                    .map(String::from)
                    .to_vec(),
            ],
        };
        let read = |s: &Section, limited| {
            let mut entry = Entry::new(1, "Essai", "", "Clos").unwrap();
            entry.read_sections(std::slice::from_ref(s), limited);
            entry
        };
        assert_eq!(read(&duplicate(), false).single_solution(), Some("Exemple"));
        assert_eq!(read(&duplicate(), true).single_solution(), None);
        for (i, bad) in [
            (0, "Suivi"),
            (3, &"é".repeat(501)[..]),
            (4, "interne"),
            (5, "Privée"),
            (5, ""),
        ] {
            let mut altered = duplicate();
            altered.rows[0][i] = bad.into();
            assert!(read(&altered, false).single_solution().is_none())
        }
        let mut both = duplicate();
        both.rows.push(both.rows[0].clone());
        assert!(read(&both, false).single_solution().is_none());
        both.rows[1][0] = "Suivi".into();
        both.rows[1][5] = "Privée".into();
        assert!(read(&both, false).single_solution().is_none());
    }
    fn example() -> Entry {
        let mut entry = Entry::new(42, "Poste du hall", "2026-03-01", "Résolu").unwrap();
        let section = Section {
            name: "Traitement".into(),
            kind: "timeline".into(),
            headers: [
                "Type",
                "Date",
                "Auteur",
                "Contenu",
                "Informations",
                "Visibilité",
            ]
            .map(String::from)
            .to_vec(),
            rows: [
                [
                    "Suivi",
                    "12/04/2026 09:00",
                    "Auteur",
                    "Écran bleu au démarrage",
                    "",
                    "Publique",
                ],
                [
                    "Suivi",
                    "2026-04-12T23:59:37-04:00",
                    "A",
                    "écran bleu après reprise",
                    "",
                    "Publique",
                ],
                [
                    "Suivi",
                    "13/04/2026",
                    "A",
                    "Écran bleu le lendemain",
                    "",
                    "Publique",
                ],
                ["Suivi", "hier", "A", "écran bleu non daté", "", "Publique"],
                [
                    "Suivi",
                    "12/04/2026",
                    "A",
                    "Écran confidentiel",
                    "",
                    "Privée",
                ],
                [
                    "Suivi",
                    "12/04/2026",
                    "A",
                    "Interne",
                    "Privé : note interne",
                    "Publique",
                ],
                ["Suivi", "12/04/2026", "A", "À exclure", "", "Ambiguë"],
                [
                    "Tâche",
                    "12/04/2026",
                    "A",
                    "Autre événement",
                    "",
                    "Publique",
                ],
            ]
            .into_iter()
            .map(|row| row.map(String::from).to_vec())
            .collect(),
        };
        entry.read_sections(&[section], false);
        entry
    }
    #[test]
    fn symptom_is_in_followups_and_inclusive_local_day_is_preserved() {
        let entry = example();
        let mut q = Query::parse("ecran bleu;2026-04-12;12/04/2026", true, false).unwrap();
        q.visit(&entry);
        let result = q.report();
        assert!(result.contains("1 ticket(s) sur 1 • 2 passage(s)"));
        for term in [
            "Poste du hall",
            "démarrage",
            "reprise",
            "ligne 2",
            "1 date(s)",
            "3 élément(s)",
        ] {
            assert!(result.contains(term), "{result}")
        }
        for term in [
            "lendemain",
            "non daté",
            "confidentiel",
            "Interne",
            "À exclure",
            "Autre événement",
        ] {
            assert!(!result.contains(term))
        }
    }
    #[test]
    fn aggregate_counts_distinct_tickets_and_preserves_undated_without_filter() {
        let entry = example();
        let mut q = Query::parse("bleu", false, true).unwrap();
        q.visit(&entry);
        let report = q.report();
        for value in [
            "4 passage(s)",
            "Résolu • 1",
            "2026-04-12 • 2",
            "2026-04-13 • 1",
        ] {
            assert!(report.contains(value), "{report}")
        }
        assert!(!report.contains("Poste du hall"));
    }
    #[test]
    fn title_date_does_not_leak_into_undated_conversation() {
        let e = example();
        let mut q = Query::parse("hall;2026-03-01;2026-03-01", false, false).unwrap();
        q.visit(&e);
        assert!(q.report().contains("1 passage(s)"));
        let mut q = Query::parse("bleu;;2026-03-01", false, false).unwrap();
        q.visit(&e);
        assert!(q.report().contains("0 passage(s)"));
        for invalid in ["x;2025-02-29", ";13/04/2026;12/04/2026", "a;;;b"] {
            assert!(Query::parse(invalid, false, false).is_err())
        }
    }
    #[test]
    fn an_extra_visibility_column_cannot_relabel_private_messages() {
        let mut e = Entry::new(1, "Titre", "", "").unwrap();
        let s = Section {
            name: "Traitement".into(),
            kind: "timeline".into(),
            headers: [
                "Type",
                "Date",
                "Auteur",
                "Contenu",
                "Informations",
                "Visibilité",
                "Visibilité",
            ]
            .map(String::from)
            .to_vec(),
            rows: vec![
                [
                    "Suivi",
                    "2027-01-01",
                    "A",
                    "Masqué",
                    "",
                    "Publique",
                    "Privée",
                ]
                .map(String::from)
                .to_vec(),
            ],
        };
        e.read_sections(&[s], false);
        assert!(e.body.is_empty() && e.limited);
    }
    #[test]
    fn description_finds_opening_date_even_when_later_in_form() {
        let mut e = Entry::new(90, "Poste", "", "").unwrap();
        e.read_sections(
            &[Section {
                name: "Fiche".into(),
                kind: "fields".into(),
                headers: vec![],
                rows: vec![
                    vec!["Description".into(), "Wifi lent".into()],
                    vec!["Date d’ouverture".into(), "2026-12-26".into()],
                ],
            }],
            false,
        );
        assert!(e.limited && e.bytes() > 0);
        let mut q = Query::parse("wifi;2026-12-26", false, false).unwrap();
        q.visit(&e);
        assert!(q.report().contains("Wifi lent"));
    }
}
