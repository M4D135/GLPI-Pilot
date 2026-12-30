//! The manual tool stores only its form. The original interface uses a separate
//! opt-in journal (recording), never the assistant reply, attachments or clipboard.
use super::*;
pub(crate) mod recording;
use serde_json::{Value, json};
use std::fmt::Write as _;
const BAD: &str = "Vérifiez la saisie de l’essai, la révision et les numéros.";
const EXPIRED: &str = "Essai absent, arrêté ou expiré. Vérifiez le journal.";
const FIRST: &str = "Arrêtez l’essai avant de consulter ou partager un rapport.";
const LIMIT: usize = 4 * 1024 * 1024;
const BANK: &str = "glpi-aipilot-banc-questions/1";
const IDLE: &str = "Journal manuel. Aucun enregistrement automatique de la conversation.";
pub const ACTIONS: &[&str] = &[
    "Essais • état et révision",
    "Essais • démarrer",
    "Essais • ajouter une question",
    "Essais • évaluer ou corriger",
    "Essais • arrêter",
    "Essais • bilan privé",
    "Essais • exporter les compteurs",
    "Essais • exporter les questions privées",
    "Essais • supprimer un journal",
    "Essais • reprendre une question",
];
pub fn help(op: usize) -> &'static str {
    match op {
        14 => IDLE,
        15 => {
            "Révision ; nom. Essai manuel de 12 h ou 300 questions. Saisissez uniquement des exemples fictifs, sans secret."
        }
        16 => {
            "Révision ; question fictive. Aucune capture automatique. Pour charger cette question dans l’assistant, choisissez Reprendre une question."
        }
        17 => {
            "Révision ; numéro ; bonne, incomplete ou fausse ; ticket attendu facultatif ; commentaire facultatif. Un nouvel avis remplace l’ancien."
        }
        18 => "Révision du journal pour arrêter cet essai. Les questions restent consultables.",
        19 => {
            "Identifiant de l’essai terminé. Le bilan local contient les questions et avis privés."
        }
        20 => {
            "Identifiant ; chemin complet du nouveau fichier JSON. Seulement les compteurs et les verdicts, sans texte libre ni numéro de ticket."
        }
        21 => {
            "Identifiant ; chemin complet du nouveau fichier JSON privé. Les 200 premières questions et les tickets attendus sont en clair."
        }
        22 => "Révision ; identifiant de l’essai terminé. Les exports antérieurs restent intacts.",
        23 => {
            "Identifiant ; numéro de question. Charge le texte sans l’exécuter. Vérifiez-le puis choisissez le moteur local."
        }
        _ => BAD,
    }
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Rating {
    verdict: String,
    ticket: String,
    comment: String,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Entry {
    question: String,
    rating: Option<Rating>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    elapsed_ms: Option<u64>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    known: Option<bool>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    shown: Vec<String>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Trial {
    id: String,
    name: String,
    start: u64,
    end: Option<u64>,
    entries: Vec<Entry>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Journal {
    site: String,
    revision: u64,
    trials: Vec<Trial>,
}
pub struct Outcome {
    pub report: String,
    pub form: Option<String>,
    pub file: Option<(String, Vec<u8>)>,
    pub confirm: Option<String>,
}
fn checked(s: &str, n: usize) -> Result<String> {
    if s.encode_utf16().count() > n
        || s.chars()
            .any(|c| c.is_control() && !matches!(c, '\n' | '\r' | '\t'))
    {
        return Err(BAD);
    }
    super::chat::clean(s, n)
}
fn index(n: &str) -> Result<usize> {
    n.parse::<usize>()
        .ok()
        .filter(|x| *x > 0)
        .map(|x| x - 1)
        .ok_or(BAD)
}
impl Rating {
    fn new(verdict: &str, ticket: &str, comment: &str) -> Result<Self> {
        if !matches!(verdict, "bonne" | "incomplete" | "fausse") || ticket.len() > 24 {
            return Err(BAD);
        }
        let ticket = ticket.trim_start_matches('#');
        if ticket.len() > 9 || !ticket.bytes().all(|c| c.is_ascii_digit()) {
            return Err(BAD);
        }
        Ok(Self {
            verdict: verdict.to_owned(),
            ticket: ticket.to_owned(),
            comment: checked(comment, 500)?,
        })
    }
}
impl Trial {
    fn check(&self) -> Result<()> {
        if !team::identifier(&self.id)
            || self.start == 0
            || self.end.is_some_and(|e| e < self.start)
            || self.entries.len() > 300
            || checked(&self.name, 80)? != self.name
            || self.name.contains('\n')
        {
            return Err(BAD);
        }
        for e in &self.entries {
            if e.shown.len() > 20
                || e.shown.iter().any(|id| {
                    id.is_empty() || id.len() > 9 || !id.bytes().all(|c| c.is_ascii_digit())
                })
            {
                return Err(BAD);
            }
            if e.question.is_empty()
                || e.question.chars().any(char::is_control)
                || checked(&e.question, 2000)? != e.question
            {
                return Err(BAD);
            }
            if let Some(r) = &e.rating
                && Rating::new(&r.verdict, &r.ticket, &r.comment)? != *r
            {
                return Err(BAD);
            }
        }
        Ok(())
    }
    fn totals(&self) -> Value {
        let count = |v: &str| {
            self.entries
                .iter()
                .filter(|e| e.rating.as_ref().is_some_and(|r| r.verdict == v))
                .count()
        };
        let (good, partial, wrong) = (count("bonne"), count("incomplete"), count("fausse"));
        json!({"questions":self.entries.len(),"jugees":good+partial+wrong,"bonnes":good,"incompletes":partial,"fausses":wrong,"textesInclus":false,"complet":self.end.is_some()})
    }
    fn public(&self) -> Value {
        // Whitelist only. No raw fields, trial names, IDs, paths or timestamps.
        let grades = self
            .entries
            .iter()
            .enumerate()
            .map(|(i, e)| json!({"n":i+1,"avis":e.rating.as_ref().map(|r|&r.verdict)}))
            .collect::<Vec<_>>();
        json!({"format":"glpi-pilot-compteurs/1","textesInclus":false,"totaux":self.totals(),"questions":grades})
    }
    fn questions(&self) -> Result<Value> {
        if self.entries.is_empty() {
            return Err("Aucune question à reprendre.");
        }
        let mut rows = Vec::new();
        for (i, e) in self.entries.iter().take(200).enumerate() {
            let mut item = json!({"id":format!("j{:03}",i+1),"question":e.question,"categorie":"journal","confidentiel":true});
            if let Some(r) = &e.rating {
                if !r.ticket.is_empty() {
                    if e.known != Some(false) || r.verdict == "bonne" {
                        item["attendu"] = json!({"ticketsCites":[r.ticket]});
                    }
                } else if r.verdict == "bonne" && !e.shown.is_empty() {
                    item["attendu"] = json!({"ticketsCites":e.shown});
                }
            }
            rows.push(item)
        }
        Ok(json!({"format":BANK,"questions":rows}))
    }
    fn review(&self) -> String {
        let t = self.totals();
        let mut text = format!(
            "{} • {} questions • {} jugées • {} bonnes • {} incomplètes • {} fausses\n",
            self.name, t["questions"], t["jugees"], t["bonnes"], t["incompletes"], t["fausses"]
        );
        for (i, e) in self.entries.iter().enumerate() {
            writeln!(text, "{} • {}", i + 1, e.question).unwrap();
            if let Some(r) = &e.rating {
                writeln!(
                    text,
                    "  {} • attendu {} • {}",
                    r.verdict, r.ticket, r.comment
                )
                .unwrap()
            }
        }
        text
    }
}
impl Journal {
    fn check(&self, site: &str) -> Result<()> {
        let mut seen = std::collections::HashSet::new();
        if self.site != site || self.trials.len() > 50 {
            return Err(BAD);
        }
        for (i, t) in self.trials.iter().enumerate() {
            if !seen.insert(&t.id) || t.end.is_none() && i + 1 != self.trials.len() {
                return Err(BAD);
            }
            t.check()?
        }
        crate::analytics::bytes(self, LIMIT)?;
        Ok(())
    }
    fn running(&mut self, now: u64) -> Result<&mut Trial> {
        self.trials
            .last_mut()
            .filter(|t| t.end.is_none() && now >= t.start && now - t.start < 43200)
            .ok_or(EXPIRED)
    }
    fn status(&self, now: u64) -> String {
        let mut s = format!(
            "{IDLE}\nRévision {} • {} essais\n",
            self.revision,
            self.trials.len()
        );
        for t in self.trials.iter().rev() {
            let state = if t.end.is_some() {
                "terminé"
            } else if now < t.start || now - t.start >= 43200 {
                "expiré, à arrêter"
            } else {
                "en cours"
            };
            writeln!(
                s,
                "{} • {} • {state} • {} questions",
                t.id,
                t.name,
                t.entries.len()
            )
            .unwrap();
        }
        s
    }
    pub fn command(&mut self, op: usize, input: &str, now: u64) -> Result<Outcome> {
        if input.len() > 32768 {
            return Err(BAD);
        }
        let mut next = self.clone();
        let mut result = next.change(op, input, now)?;
        if *self != next {
            next.revision = next.revision.checked_add(1).ok_or(BAD)?;
            next.check(&self.site)?;
            *self = next
        }
        if matches!(op, 15..=18 | 22) {
            result.report = self.status(now)
        }
        Ok(result)
    }
    fn change(&mut self, op: usize, input: &str, now: u64) -> Result<Outcome> {
        let mut out = Outcome {
            report: String::new(),
            form: None,
            file: None,
            confirm: None,
        };
        let raw = input.trim();
        let change = matches!(op, 15..=18 | 22);
        let rest = if change {
            let (n, value) = raw.split_once(';').unwrap_or((raw, ""));
            if n.trim().parse() != Ok(self.revision) {
                return Err("Révision modifiée. Rechargez l’état du journal.");
            }
            value.trim()
        } else {
            raw
        };
        match op {
            14 => out.report = self.status(now),
            15 => {
                if self.trials.last().is_some_and(|t| t.end.is_none()) {
                    return Err("Arrêtez d’abord l’essai ouvert.");
                }
                let name = checked(rest, 80)?;
                self.trials.push(Trial {
                    id: team::guid()?,
                    name: name.clone(),
                    start: now,
                    end: None,
                    entries: Vec::new(),
                });
                out.confirm = Some(format!(
                    "Ouvrir l’essai manuel « {name} » ? Aucun enregistrement automatique."
                ))
            }
            16 => {
                let t = self.running(now)?;
                let q = checked(rest, 2000)?;
                if q.is_empty() || q.chars().any(char::is_control) {
                    return Err(BAD);
                }
                out.confirm = Some(format!(
                    "Ajouter la question privée {} dans « {} » ?\n{q}",
                    t.entries.len() + 1,
                    t.name
                ));
                t.entries.push(Entry {
                    question: q,
                    rating: None,
                    elapsed_ms: None,
                    known: None,
                    shown: Vec::new(),
                });
                if t.entries.len() == 300 {
                    t.end = Some(now)
                }
            }
            17 => {
                let fields = rest.splitn(4, ';').map(str::trim).collect::<Vec<_>>();
                let [n, verdict, tail @ ..] = fields.as_slice() else {
                    return Err(BAD);
                };
                let i = index(n)?;
                let rating = Rating::new(
                    verdict,
                    tail.first().unwrap_or(&""),
                    tail.get(1).unwrap_or(&""),
                )?;
                let row = self.running(now)?.entries.get_mut(i).ok_or(BAD)?;
                out.confirm = Some(format!(
                    "Enregistrer l’avis {} pour la question {n} ?\n{}\nTicket attendu • {}\n{}",
                    rating.verdict, row.question, rating.ticket, rating.comment
                ));
                row.rating = Some(rating);
            }
            18 if rest.is_empty() => {
                let t = self
                    .trials
                    .last_mut()
                    .filter(|t| t.end.is_none())
                    .ok_or(EXPIRED)?;
                t.end = Some(now.max(t.start));
                out.confirm = Some(format!(
                    "Arrêter l’essai « {} » de {} questions ?",
                    t.name,
                    t.entries.len()
                ));
            }
            19..=23 => {
                let (id, argument) = rest
                    .split_once(';')
                    .map(|(a, b)| (a.trim(), b.trim()))
                    .unwrap_or((rest, ""));
                let i = self.trials.iter().position(|t| t.id == id).ok_or(EXPIRED)?;
                let t = &self.trials[i];
                if op != 23 && self.trials.iter().any(|t| t.end.is_none()) {
                    return Err(FIRST);
                }
                match op {
                    19 if argument.is_empty() => out.report = t.review(),
                    20 | 21 if !argument.is_empty() => {
                        let private = op == 21;
                        let value = if private { t.questions()? } else { t.public() };
                        let suffix = if private {
                            "les questions et les tickets attendus en clair (200 maximum)"
                        } else {
                            "le bilan sans texte privé"
                        };
                        out.confirm = Some(format!("Exporter {suffix} ?\n{argument}"));
                        out.file = Some((
                            argument.to_string(),
                            crate::analytics::bytes(&value, LIMIT)?,
                        ))
                    }
                    22 if argument.is_empty() => {
                        out.confirm = Some(format!(
                            "Supprimer le journal « {} » et ses {} questions privées du poste ?\n{id}",
                            t.name,
                            t.entries.len()
                        ));
                        self.trials.remove(i);
                    }
                    23 => {
                        let row = t.entries.get(index(argument)?).ok_or(BAD)?;
                        if row.question.chars().count() > 600 {
                            return Err(
                                "Question trop longue pour le moteur local. Consultez le bilan.",
                            );
                        }
                        out.form = Some(row.question.clone());
                        out.report="Question chargée. Vérifiez le texte et sélectionnez un moteur. Aucune exécution automatique.".into()
                    }
                    _ => return Err(BAD),
                }
            }
            _ => return Err(BAD),
        }
        Ok(out)
    }
}
impl Store {
    pub fn journal(&self, role: Role) -> Result<Journal> {
        require(role, false)?;
        let p = self.root.join("relais-essais.v1");
        let j = if p.try_exists().map_err(|_| IO)? {
            decode(&p)?
        } else {
            Journal {
                site: self.data.site.clone(),
                revision: 0,
                trials: vec![],
            }
        };
        j.check(&self.data.site)?;
        Ok(j)
    }
    pub fn save_journal(&self, role: Role, before: &Journal, next: &Journal) -> Result<()> {
        if self.journal(role)? != *before || before.revision.checked_add(1) != Some(next.revision) {
            return Err(crate::analytics::STALE);
        }
        next.check(&self.data.site)?;
        team::write(&self.root.join("relais-essais.v1"), &sealed(next)?, true)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn empty() -> Journal {
        Journal {
            site: "fixture".into(),
            revision: 0,
            trials: vec![],
        }
    }
    #[test]
    fn reference_631_last_verdict_totals_and_private_replay() {
        let j: Value = serde_json::from_str(include_str!("../../../parity/trial.json")).unwrap();
        let mut book = empty();
        book.command(15, "0;Nom privé", 100).unwrap();
        for (i, q) in [
            " VPN lent ",
            "Mot de passe oublié",
            "Impression impossible",
            "Écran noir",
        ]
        .iter()
        .enumerate()
        {
            book.command(16, &format!("{};{q}", i + 1), 101).unwrap();
        }
        let compare = |b: &Journal, i: usize| {
            let trial = &b.trials[0];
            assert_eq!(trial.totals(), j[i]["report"]);
            assert_eq!(trial.questions().unwrap(), j[i]["replay"])
        };
        compare(&book, 0);
        book.command(17, "5;1;fausse;#42;essai privé", 102).unwrap();
        book.command(17, "6;2;bonne", 102).unwrap();
        book.command(17, "7;3;incomplete;75", 103).unwrap();
        compare(&book, 1);
        book.command(17, "8;1;bonne;88;texte privé", 104).unwrap();
        book.command(18, "9", 105).unwrap();
        compare(&book, 2);
        let id = book.trials[0].id.clone();
        let safe = book
            .command(20, &format!("{id};test.json"), 106)
            .unwrap()
            .file
            .unwrap()
            .1;
        let s = String::from_utf8(safe).unwrap();
        for hidden in ["privé", "VPN", "88", "75", "42", "passe", &id] {
            assert!(!s.contains(hidden))
        }
        let selected = book.command(23, &format!("{id};1"), 106).unwrap();
        assert_eq!(selected.form.unwrap(), "VPN lent");
        assert_eq!(book.revision, 10);
    }
    #[test]
    fn stale_expired_unknown_and_invalid_changes_fail_atomically() {
        let mut b = empty();
        b.command(15, "0;Test", 10).unwrap();
        b.command(16, "1;Essai", 10).unwrap();
        let old = b.clone();
        for (op, data, t) in [
            (15, "2;Bis", 12),
            (16, "1;Question", 12),
            (16, "2;Question", 43210),
            (17, "2;0;bonne", 12),
            (17, "2;1;bon", 12),
            (17, "2;1;bonne;1234567890", 12),
            (17, "2;1;bonne;123x", 12),
            (17, "2;1;bonne", 9),
            (22, "2;absent", 12),
        ] {
            assert!(b.command(op, data, t).is_err());
            assert_eq!(b, old);
        }
        let id = b.trials[0].id.clone();
        assert!(b.command(19, &id, 12).is_err());
        b.command(18, "2", 43210).unwrap();
        assert!(b.command(16, "3;Question", 43211).is_err());
        b.command(22, &format!("3;{id}"), 43212).unwrap();
        assert!(b.trials.is_empty());
    }
    #[test]
    fn encrypted_trials_survive_reopen_and_refuse_site_swap_and_stale_review() {
        let base = std::env::temp_dir().join(format!("glpi-trial-{}", team::guid().unwrap()));
        let store = Store::open(&base, "fixture", Role::Tech).unwrap();
        let before = store.journal(Role::Tech).unwrap();
        let mut next = before.clone();
        next.command(15, "0;PRIVE_TEST", 33).unwrap();
        assert!(store.save_journal(Role::User, &before, &next).is_err());
        store.save_journal(Role::Tech, &before, &next).unwrap();
        assert!(store.save_journal(Role::Tech, &before, &next).is_err());
        let file = store.root.join("relais-essais.v1");
        assert!(!String::from_utf8_lossy(&fs::read(&file).unwrap()).contains("PRIVE_TEST"));
        drop(store);
        let store = Store::open(&base, "fixture", Role::Tech).unwrap();
        assert_eq!(store.journal(Role::Tech).unwrap(), next);
        assert!(store.journal(Role::User).is_err());
        let other = Store::open(&base, "other", Role::Tech).unwrap();
        fs::copy(file, other.root.join("relais-essais.v1")).unwrap();
        assert!(other.journal(Role::Tech).is_err());
        drop((store, other));
        fs::remove_dir_all(base).unwrap()
    }
    #[test]
    fn automatic_stop_and_replay_limit_are_separate() {
        let mut b = empty();
        b.command(15, "0;Test", 1).unwrap();
        b.trials[0].entries = vec![
            Entry {
                question: "Exemple".into(),
                rating: None,
                elapsed_ms: None,
                known: None,
                shown: Vec::new(),
            };
            299
        ];
        b.command(16, "1;Dernière", 2).unwrap();
        assert_eq!(b.trials[0].end, Some(2));
        assert_eq!(
            b.trials[0].questions().unwrap()["questions"]
                .as_array()
                .unwrap()
                .len(),
            200
        );
        assert!(b.command(16, "2;Trop", 3).is_err())
    }
}
