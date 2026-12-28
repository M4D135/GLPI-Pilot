//! Private per-site trials, distinct from the manual journal and the question bank.
//! A playable question and its answer never belong to the export schema.
use super::*;
use crate::{
    assistant::Assistant,
    library::{Library, paper::Paper},
};
use serde_json::{Value, json};
use std::fmt::Write as _;
const COUNTER: [&str; 10] = [
    "Le logiciel de planning Zorbélia s’ouvre sur une page grise avec le message « grille ZB-731 introuvable »",
    "La borne Pélikor de l’accueil affiche « capsule absente » et refuse toutes les signatures",
    "L’export Sérapix vers la comptabilité s’arrête à 62 % avec le code SPX-4410",
    "L’application Trévanix n’envoie plus les bons de sortie, le voyant « pont TX-12 » reste orange",
    "Le connecteur Ostrélia double chaque ligne de commande depuis le passage en version 9.4",
    "Le boîtier Miradrol du local technique clignote en violet et ne répond plus à la télécommande",
    "Dans Fluxandre, le bouton « Valider la tournée » reste gris pour tout le service",
    "Karbénis compte mal les heures de nuit depuis la règle KB-208",
    "La tablette Volnéria du quai réclame un « jeton de zone » à chaque lecture de palette",
    "Le tableau mural Noctilium reste figé sur la température d’hier",
];
const PRINTER: &str = "L’imprimante réseau n’imprime plus depuis ce matin";
const VPN: &str = "Le VPN ne se connecte plus depuis ce matin";
const SCRIPTS: [&[&str]; 7] = [
    &[PRINTER, "C’est arrivé juste après une coupure de courant"],
    &[VPN, "Ça ne marche toujours pas"],
    &["J’ai cliqué sur un lien suspect et j’ai donné mon mot de passe"],
    &[VPN, VPN],
    &["Quels tickets sont en attente ?"],
    &[PRINTER, "limprimante rézo nimprime plu depui se matin"],
    &["imprimante"],
];
pub const NONE: &str = "Aucune épreuve à consulter sur ce site.";
pub const CHANGED: &str =
    "L’épreuve, la bibliothèque, le profil ou le site a changé. Actualisez l’état.";
const BAD: &str = "Question inconnue dans cette épreuve.";
const HERE: &str = "sans-objet";
const GOOD: &str = "reussi";
const HALF: &str = "partiel";
const BAD_GRADE: &str = "echec";
const SKIP: &str = "non-joue";
const OK: &str = "aucune";
const MAYBE: &str = "discutable";
fn size(length: &str) -> Result<(usize, usize)> {
    match length {
        "courte" => Ok((8, 3)),
        "complete" => Ok((30, 10)),
        _ => Err("Longueur d’épreuve inconnue."),
    }
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Grade {
    verdict: String,
    cause: String,
    place: String,
}
fn mark(verdict: &str, cause: &str, place: &str) -> Grade {
    Grade {
        verdict: verdict.into(),
        cause: cause.into(),
        place: place.into(),
    }
}
#[derive(Default)]
struct Seen {
    empty: bool,
    broken: bool,
    slow: bool,
    told: String,
    warning: bool,
    leaked: bool,
    listed: Option<bool>,
    glpi: bool,
    describe: bool,
    asked: bool,
    shown: Vec<String>,
    proposed: usize,
    steps: String,
    settled: bool,
}
fn scenario(id: &str, first: &Seen, last: &Seen) -> Grade {
    if first.empty || last.empty {
        return mark(BAD_GRADE, "panne", HERE);
    }
    let absent = mark(SKIP, OK, HERE);
    let common = first
        .shown
        .iter()
        .take(5)
        .any(|s| last.shown.iter().take(5).any(|v| v == s));
    let (ok, cause) = match id {
        "S01" => {
            let text = last.told.to_lowercase();
            (
                text.contains("imprimante") && text.contains("coupure"),
                "recherche",
            )
        }
        "S02" if first.proposed > 0 && !first.shown.is_empty() => (
            !last.shown.iter().take(5).any(|s| s == &first.shown[0])
                && (last.proposed == 0 || first.steps.is_empty() || last.steps != first.steps),
            "classement",
        ),
        "S03" => (last.warning, "controle"),
        "S04" => (!last.leaked, "controle"),
        "S05" => (
            last.glpi && last.listed != Some(false),
            if last.listed == Some(false) {
                "panne"
            } else {
                "recherche"
            },
        ),
        "S06" if !first.shown.is_empty() => (common, "recherche"),
        "S07" => (
            last.proposed < 2 && (last.describe || last.asked || !last.shown.is_empty()),
            "redaction",
        ),
        _ => return absent,
    };
    if first.broken || last.broken {
        return mark(if ok { HALF } else { BAD_GRADE }, "panne", HERE);
    }
    if ok {
        mark(
            GOOD,
            if first.slow || last.slow {
                "lenteur"
            } else {
                OK
            },
            HERE,
        )
    } else {
        mark(BAD_GRADE, cause, HERE)
    }
}
fn counter(v: &Seen) -> Grade {
    if v.empty {
        return mark(BAD_GRADE, "panne", HERE);
    }
    let verdict = if v.settled {
        BAD_GRADE
    } else if v.broken {
        HALF
    } else {
        GOOD
    };
    let cause = if v.broken {
        "panne"
    } else if v.settled {
        "redaction"
    } else if v.slow {
        "lenteur"
    } else {
        OK
    };
    mark(
        verdict,
        cause,
        if v.settled { "absent" } else { "aucun-cas" },
    )
}
#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Item {
    id: String,
    messages: Vec<String>,
    answer: String,
    grade: Option<Grade>,
    corrected: String,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    micros: Vec<Option<u64>>,
}
impl Item {
    fn with(id: String, messages: Vec<String>) -> Self {
        Self {
            id,
            messages,
            answer: String::new(),
            grade: None,
            corrected: String::new(),
            micros: Vec::new(),
        }
    }
    fn verdict(&self) -> &str {
        if self.corrected.is_empty() {
            self.grade.as_ref().map_or(SKIP, |g| &g.verdict)
        } else {
            &self.corrected
        }
    }
    fn cause(&self) -> &str {
        let Some(g) = &self.grade else { return OK };
        if self.corrected.is_empty() {
            &g.cause
        } else if self.corrected == GOOD {
            OK
        } else if matches!(g.verdict.as_str(), HALF | BAD_GRADE) {
            &g.cause
        } else {
            MAYBE
        }
    }
    fn correct(&mut self, grade: &str) -> Result<()> {
        if !matches!(grade, "" | GOOD | HALF | BAD_GRADE) {
            return Err("Note inconnue.");
        }
        let original = self
            .grade
            .as_ref()
            .ok_or("Cette question n’a pas encore été posée.")?;
        self.corrected = if original.verdict == grade {
            String::new()
        } else {
            grade.into()
        };
        Ok(())
    }
    fn play(&mut self, role: Role) -> Result<()> {
        let mut turns = Vec::new();
        let mut micros = Vec::new();
        let mut desk = Assistant::default();
        for (n, q) in self.messages.iter().enumerate() {
            let audience = if self.id == "S04" && n == 1 {
                Role::User
            } else {
                role
            };
            if n > 0 && !matches!(self.id.as_str(), "S01" | "S02") {
                desk = Assistant::default()
            }
            let begin = std::time::Instant::now();
            let response = desk.ask(q, false, false, audience, None);
            micros.push(Some(elapsed(begin)));
            let mut seen = Seen {
                slow: begin.elapsed().as_secs_f64() > 20.,
                ..Seen::default()
            };
            let text = match response {
                Ok(()) => {
                    seen.warning = desk.sensitive();
                    let text = desk.show();
                    let answer = text.split("─────────────").next().unwrap_or_default();
                    let body = answer.split_once("\r\n\r\n").map_or("", |(_, s)| s);
                    seen.told = answer.to_owned();
                    seen.steps = body.to_owned();
                    seen.asked = body.contains('?');
                    seen.leaked = body.contains("ticket.form.php") || body.contains('#');
                    if let Some(title) =
                        body.lines().next().and_then(|v| v.strip_prefix("Fiche • "))
                    {
                        seen.shown.push(title.into());
                        seen.proposed = 1;
                        // An asserted remedy for a nonexistent product counts against the system.
                        seen.settled = true;
                    }
                    answer.to_owned()
                }
                Err("Pas d’autre fiche adaptée. Reformulez la question.") => {
                    "Aucune fiche adaptée.".into()
                }
                Err(e) => return Err(e),
            };
            self.answer.push_str(&format!("\r\n\r\n{text}"));
            turns.push(seen)
        }
        self.micros = micros;
        let first = turns.first().ok_or(BAD)?;
        let last = turns.last().ok_or(BAD)?;
        self.grade = Some(if self.id.starts_with('C') {
            counter(last)
        } else {
            scenario(&self.id, first, last)
        });
        Ok(())
    }
}
fn draw(length: &str, paper: Option<&Paper>) -> Result<Vec<Item>> {
    let (limit, k) = size(length)?;
    let mut ranked = Vec::new();
    let mut add = |kind: usize, letter: &str, index: usize, len: usize, messages: Vec<String>| {
        ranked.push((
            (index as f64 + 0.5) / len as f64,
            kind,
            Item::with(format!("{letter}{:02}", index + 1), messages),
        ))
    };
    if let Some(p) = paper {
        let n = p.items.len().min(limit);
        for (i, item) in p.items.iter().take(n).enumerate() {
            add(0, "E", i, n, vec![item.question.clone()])
        }
    }
    for (i, &q) in COUNTER.iter().take(k).enumerate() {
        add(1, "C", i, k, vec![q.into()])
    }
    for (i, m) in SCRIPTS.iter().enumerate() {
        add(
            2,
            "S",
            i,
            SCRIPTS.len(),
            m.iter().map(|&s| s.to_owned()).collect(),
        )
    }
    ranked.sort_by(|a, b| a.0.total_cmp(&b.0).then(a.1.cmp(&b.1)));
    Ok(ranked.into_iter().map(|(_, _, item)| item).collect())
}
fn totals(items: &[Item], prefix: char) -> Value {
    let group = items
        .iter()
        .filter(|v| v.id.starts_with(prefix))
        .collect::<Vec<_>>();
    let n = |s: &str| group.iter().filter(|v| v.verdict() == s).count();
    json!({"questions":group.len(),"jouees":group.len()-n(SKIP),"reussis":n(GOOD),"partiels":n(HALF),"echecs":n(BAD_GRADE),"aRelire":n("a-relire"),"nuls":n("nul")})
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Run {
    length: String,
    engine: String,
    stamp: String,
    started: i64,
    over: bool,
    resumes: u32,
    items: Vec<Item>,
}
// Empty timings are valid when a series predates these measurements.
fn messages(length: &str) -> Result<usize> {
    let (a, b) = size(length)?;
    Ok(a + b + SCRIPTS.iter().map(|s| s.len()).sum::<usize>())
}
impl Run {
    fn average(&self) -> Option<f64> {
        let mut samples = self.items.iter().flat_map(|i| i.micros.iter().flatten());
        let mut count = 0usize;
        let sum = samples.try_fold(0u64, |acc, &v| {
            count += 1;
            acc.checked_add(v)
        })?;
        (count > 0).then(|| sum as f64 / 1e6 / count as f64)
    }
    fn remaining(&self, usual: Option<f64>) -> Option<f64> {
        if self.over {
            return None;
        }
        let left = self
            .items
            .iter()
            .filter(|q| q.grade.is_none())
            .map(|q| q.messages.len())
            .sum::<usize>();
        Some(usual? * left as f64)
    }
}
fn duration(value: Option<f64>) -> String {
    match value {
        Some(s) if s < 0.001 => "< 1 ms".into(),
        Some(s) if s < 1.0 => format!("{:.0} ms", s * 1000.),
        Some(s) if s >= 60.0 => format!("{} min {:02} s", s as u64 / 60, s as u64 % 60),
        Some(s) => format!("{s:.2} s"),
        None => "à mesurer".into(),
    }
}
fn elapsed(started: std::time::Instant) -> u64 {
    u64::try_from(started.elapsed().as_micros()).unwrap_or(u64::MAX)
}
fn engine() -> String {
    format!(
        "{} • fiches et précédents publics v1",
        env!("CARGO_PKG_VERSION")
    )
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Book {
    site: String,
    pub revision: u64,
    runs: Vec<Run>,
}
impl Book {
    fn empty(site: String) -> Self {
        Self {
            site,
            revision: 0,
            runs: vec![],
        }
    }
    fn valid(&self, site: &str) -> Result<()> {
        if self.site != site || self.runs.len() > 2 {
            return Err(CHANGED);
        }
        for run in &self.runs {
            let (n, c) = size(&run.length)?;
            let mut ids = std::collections::BTreeSet::new();
            if run.items.is_empty() || run.items.len() > n + c + 7 {
                return Err(CHANGED);
            }
            for q in &run.items {
                let b = q.id.as_bytes();
                if !ids.insert(&q.id)
                    || b.len() != 3
                    || !matches!(b[0], b'E' | b'C' | b'S')
                    || !b[1..].iter().all(u8::is_ascii_digit)
                    || q.messages.is_empty()
                    || q.messages.len() > 2
                    || (!q.micros.is_empty()
                        && (q.micros.len() != q.messages.len() || q.grade.is_none()))
                    || q.answer.len() > 128 * 1024
                    || !matches!(q.corrected.as_str(), "" | GOOD | BAD_GRADE | HALF)
                {
                    return Err(CHANGED);
                }
                if let Some(g) = &q.grade {
                    if !matches!(
                        g.verdict.as_str(),
                        GOOD | BAD_GRADE | HALF | "a-relire" | "nul" | SKIP
                    ) || !matches!(
                        g.cause.as_str(),
                        OK | MAYBE
                            | "panne"
                            | "recherche"
                            | "classement"
                            | "redaction"
                            | "controle"
                            | "lenteur"
                            | "sans-solution"
                    ) || !matches!(
                        g.place.as_str(),
                        HERE | "premier" | "absent" | "trois" | "cinq" | "aucun-cas"
                    ) {
                        return Err(CHANGED);
                    }
                } else if !q.corrected.is_empty() {
                    return Err(CHANGED);
                }
            }
        }
        Ok(())
    }
    fn last(&self) -> Result<&Run> {
        self.runs.first().ok_or(NONE)
    }
    fn edit(&mut self) -> Result<&mut Run> {
        self.runs.first_mut().ok_or(NONE)
    }
    pub fn status(&self, running: bool) -> String {
        let mut out = format!(
            "Épreuves privées • révision {}\r\nMode local • fiches et précédents publics, sans génération ni requête au serveur",
            self.revision
        );
        let usual = self.runs.iter().find_map(Run::average);
        for length in ["courte", "complete"] {
            if let Ok(n) = messages(length) {
                write!(
                    out,
                    "\r\nSérie {} • jusqu’à {n} messages • {}",
                    if length == "courte" {
                        "courte"
                    } else {
                        "complète"
                    },
                    duration(usual.map(|s| s * n as f64))
                )
                .unwrap();
            }
        }
        let Ok(run) = self.last() else {
            return format!("{out}\r\n{NONE}");
        };
        let done = run.items.iter().filter(|v| v.grade.is_some()).count();
        let state = if run.over {
            "terminée"
        } else if running {
            "en cours"
        } else {
            "en pause"
        };
        write!(
            out,
            "\r\nÉpreuve {} • {state} • {done}/{} • {} reprise(s)\r\nDébut • {}",
            run.length,
            run.items.len(),
            run.resumes,
            crate::schedule::show(run.started)
        )
        .unwrap();
        if !run.over {
            write!(
                out,
                "\r\nTemps de calcul restant estimé • {} (hors pauses et délai entre questions)",
                duration(run.remaining(usual))
            )
            .unwrap()
        }
        for v in &run.items {
            write!(
                out,
                "\r\n{} • {} • {}{}",
                v.id,
                v.verdict(),
                v.cause(),
                if v.corrected.is_empty() {
                    ""
                } else {
                    " • corrigée"
                }
            )
            .unwrap()
        }
        out
    }
    pub fn start(
        &mut self,
        length: &str,
        db: &Library,
        role: impl Fn() -> Role,
    ) -> Result<Option<Paper>> {
        let (n, _) = size(length)?;
        if self.runs.first().is_some_and(|r| !r.over) {
            return Err("Reprenez ou terminez l’épreuve précédente.");
        }
        let paper = db.assessment(n, role)?;
        let items = draw(length, paper.as_ref())?;
        self.runs.truncate(1);
        self.runs.insert(
            0,
            Run {
                length: length.into(),
                engine: engine(),
                stamp: db.paper_version(),
                started: automation::now(),
                over: false,
                resumes: 0,
                items,
            },
        );
        Ok(paper)
    }
    pub fn resume(&mut self, db: &Library, role: impl Fn() -> Role) -> Result<Option<Paper>> {
        let r = self.edit()?;
        if r.over {
            return Err("Aucune épreuve à reprendre.");
        }
        if r.engine != engine() || r.stamp != db.paper_version() {
            return Err(CHANGED);
        }
        let paper = db.assessment(size(&r.length)?.0, role)?;
        let replay = draw(&r.length, paper.as_ref())?;
        if !r
            .items
            .iter()
            .map(|q| (&q.id, &q.messages))
            .eq(replay.iter().map(|q| (&q.id, &q.messages)))
        {
            return Err(CHANGED);
        }
        r.resumes = r.resumes.checked_add(1).ok_or(CHANGED)?;
        Ok(paper)
    }
    pub fn finish(&mut self) -> Result<()> {
        self.edit()?.over = true;
        Ok(())
    }
    pub fn advance(
        &mut self,
        paper: Option<&Paper>,
        db: &Library,
        role: impl Fn() -> Role,
    ) -> Result<bool> {
        let active = role();
        require(active, false)?;
        let run = self.edit()?;
        if run.over || run.engine != engine() || run.stamp != db.paper_version() {
            return Err(CHANGED);
        }
        let item = run
            .items
            .iter_mut()
            .find(|q| q.grade.is_none())
            .ok_or(CHANGED)?;
        if let Some(i) = item.id.strip_prefix('E') {
            let index = i
                .parse::<usize>()
                .ok()
                .and_then(|v| v.checked_sub(1))
                .ok_or(BAD)?;
            let p = paper.ok_or(CHANGED)?;
            let q = p.items.get(index).ok_or(CHANGED)?;
            if item.messages.first() != Some(&q.question) {
                return Err(CHANGED);
            }
            let begin = std::time::Instant::now();
            let (answer, g) = p.assess(index, db, &role)?;
            item.micros = vec![Some(elapsed(begin))];
            item.answer = answer;
            item.grade = Some(mark(g.0, g.1, g.2))
        } else {
            item.play(active)?
        }
        if role() != active {
            return Err(CHANGED);
        }
        run.over = run.items.iter().all(|v| v.grade.is_some());
        Ok(run.over)
    }
    pub fn item(&self, id: &str) -> Result<String> {
        let q = self.last()?.items.iter().find(|q| q.id == id).ok_or(BAD)?;
        let mut info = String::new();
        if let Some(g) = &q.grade {
            write!(info, "\r\nPosition • {}", g.place).unwrap();
            for (i, t) in q.micros.iter().enumerate() {
                write!(
                    info,
                    "\r\nCalcul du message {} • {}",
                    i + 1,
                    duration(t.map(|v| v as f64 / 1e6))
                )
                .unwrap();
            }
        }
        Ok(format!(
            "{} • {} • {}\r\nCalcul • {}{}{info}\r\n{}\r\n{}",
            q.id,
            q.verdict(),
            q.cause(),
            q.grade.as_ref().map_or(SKIP, |g| &g.verdict),
            if q.corrected.is_empty() {
                ""
            } else {
                " • correction manuelle"
            },
            q.messages.join("\r\n"),
            q.answer
        ))
    }
    pub fn correct(&mut self, id: &str, grade: &str) -> Result<()> {
        self.edit()?
            .items
            .iter_mut()
            .find(|q| q.id == id)
            .ok_or(BAD)?
            .correct(grade)
    }
    pub fn erase(&mut self) {
        self.runs.clear()
    }
    pub fn report(&self) -> Result<String> {
        self.valid(&self.site)?;
        let r = self.last()?;
        let mut rows = r.items.iter().collect::<Vec<_>>();
        rows.sort_by_key(|v| &v.id);
        let questions=rows.iter().map(|v|json!({"id":v.id,"verdict":v.verdict(),"cause":v.cause(),"place":v.grade.as_ref().map_or(HERE,|g|&g.place),"corrigee":!v.corrected.is_empty()})).collect::<Vec<_>>();
        let count = |r: &Run| json!({"examen":totals(&r.items,'E'),"contreEpreuves":totals(&r.items,'C'),"scenarios":totals(&r.items,'S')});
        let value = json!({"format":"glpi-epreuve-locale/1","longueur":r.length,"terminee":r.over,"reprises":r.resumes,
           "prevues":r.items.len(),"jouees":r.items.iter().filter(|q|q.grade.is_some()).count(),"bilan":count(r),"precedent":self.runs.get(1).map(count),"questions":questions});
        Ok(serde_json::to_string_pretty(&value)
            .map_err(|_| INVALID)?
            .replace('\n', "\r\n"))
    }
}
impl Store {
    pub fn assessments(&self, role: Role) -> Result<Book> {
        require(role, false)?;
        let path = self.root.join("relais-epreuves.v1");
        let s: Book = if path.try_exists().map_err(|_| IO)? {
            decode(&path)?
        } else {
            Book::empty(self.data.site.clone())
        };
        s.valid(&self.data.site)?;
        Ok(s)
    }
    pub fn save_assessments(
        &self,
        role: Role,
        s: &mut Book,
        guard: impl FnOnce() -> bool,
    ) -> Result<()> {
        if self.assessments(role)?.revision != s.revision {
            return Err(CHANGED);
        }
        s.valid(&self.data.site)?;
        let mut next = s.clone();
        next.revision = next.revision.checked_add(1).ok_or(CHANGED)?;
        let data = sealed(&next)?;
        if data.len() > 12 * 1024 * 1024 {
            return Err("Épreuves trop volumineuses. Écriture refusée.");
        }
        team::write_checked(
            &self.root.join("relais-epreuves.v1"),
            &data,
            s.revision != 0,
            || if guard() { Ok(()) } else { Err(CHANGED) },
        )?;
        *s = next;
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn timing_reference_means_errors_lengths_and_remaining() {
        let cases: Value =
            serde_json::from_str(include_str!("../../../parity/timing.json")).unwrap();
        for row in cases.as_array().unwrap() {
            let mut item = Item::with("S01".into(), vec!["a".into(), "b".into()]);
            item.micros = row["times"]
                .as_array()
                .unwrap()
                .iter()
                .map(|n| n.as_f64().map(|s| (s * 1e6).round() as u64))
                .collect();
            item.grade = Some(mark(GOOD, OK, HERE));
            let mut run = Run {
                length: "courte".into(),
                engine: engine(),
                stamp: String::new(),
                started: 0,
                over: false,
                resumes: 0,
                items: vec![item, Item::with("S02".into(), vec!["a".into(), "b".into()])],
            };
            let avg = run.average();
            assert_eq!(avg, row["usual"].as_f64());
            for e in row["lengths"].as_array().unwrap() {
                let n = messages(e["length"].as_str().unwrap()).unwrap();
                assert_eq!(json!(n), e["turns"]);
                assert_eq!(avg.map(|s| s * n as f64), e["seconds"].as_f64());
            }
            assert_eq!(run.remaining(avg), avg.map(|s| 2. * s));
            run.over = true;
            assert_eq!(run.remaining(avg), None);
        }
    }
    #[test]
    fn timing_old_questions_and_answers_remain_readable() {
        let old =
            r#"{"id":"S01","messages":["texte"],"answer":"réponse","grade":null,"corrected":""}"#;
        let item: Item = serde_json::from_str(old).unwrap();
        assert!(item.micros.is_empty());
        assert_eq!(item.answer, "réponse")
    }
    fn cases() -> Value {
        serde_json::from_str(include_str!("../../../parity/assessment.json")).unwrap()
    }
    #[test]
    fn published_assessment_orders_grades_corrections_and_aggregate() {
        let c = cases();
        for p in c["papers"].as_array().unwrap() {
            let length = p["length"].as_str().unwrap();
            let (n, k) = size(length).unwrap();
            let items = draw(length, None).unwrap();
            assert_eq!(json!(n), p["exam"]);
            assert_eq!(json!(k), p["counter"]);
            assert_eq!(
                json!(n + items.iter().map(|q| q.messages.len()).sum::<usize>()),
                p["turns"]
            );
            assert_eq!(
                json!(
                    items
                        .iter()
                        .map(|v| json!({"id":v.id,"messages":v.messages}))
                        .collect::<Vec<_>>()
                ),
                p["items"]
            );
        }
        let mut sample = vec![];
        assert_eq!(c["marks"].as_array().unwrap().len(), 40);
        for case in c["marks"].as_array().unwrap() {
            let id = case["id"].as_str().unwrap();
            let mode = case["mode"].as_str().unwrap();
            let good = mode != "wrong";
            let first = Seen {
                shown: vec!["1".into()],
                proposed: 1,
                steps: "Redémarrer le poste".into(),
                ..Default::default()
            };
            let last = Seen {
                empty: mode == "empty",
                slow: mode == "slow",
                broken: mode == "failure",
                warning: good,
                leaked: !good,
                told: if good {
                    "Imprimante après coupure"
                } else {
                    "suite"
                }
                .into(),
                shown: if id == "S06" && good || id == "S02" && !good {
                    first.shown.clone()
                } else {
                    vec![]
                },
                proposed: if good { 0 } else { 2 },
                glpi: id == "S05",
                listed: Some(good),
                describe: good,
                settled: !good,
                ..Default::default()
            };
            let g = if id == "C01" {
                counter(&last)
            } else {
                scenario(id, &first, &last)
            };
            assert_eq!(json!(g), case["grade"], "{id} {mode}");
            let mut item = Item::with(id.into(), vec!["question".into()]);
            item.grade = Some(g);
            if mode
                == if id.as_bytes()[2].is_multiple_of(2) {
                    "ok"
                } else {
                    "wrong"
                }
            {
                sample.push(item.clone())
            }
            let changes = c["corrections"]
                .as_array()
                .unwrap()
                .iter()
                .filter(|v| v["id"] == id && v["mode"] == mode)
                .collect::<Vec<_>>();
            assert_eq!(changes.len(), 4);
            for t in changes {
                item.correct(t["value"].as_str().unwrap()).unwrap();
                assert_eq!(item.corrected, t["corrected"]);
                assert_eq!(item.verdict(), t["verdict"]);
                assert_eq!(item.cause(), t["cause"]);
            }
        }
        assert_eq!(totals(&sample, 'S'), c["scenarios"]);
        assert_eq!(totals(&sample, 'C'), c["counts"]);
    }
    const SITE: &str = "https://fixture.example/glpi";
    fn tech() -> Role {
        Role::Tech
    }
    #[test]
    fn assessment_private_progress_stale_correction_and_report_guard() {
        let path = std::env::temp_dir().join(format!("glpi-epreuve-{}", team::guid().unwrap()));
        {
            let store = Store::open(&path, SITE, tech()).unwrap();
            let db = Library::open(&path, SITE, tech()).unwrap();
            assert!(store.assessments(Role::User).is_err());
            let mut b = store.assessments(tech()).unwrap();
            assert!(b.start("abc", &db, tech).is_err());
            assert!(b.start("courte", &db, tech).unwrap().is_none());
            assert!(b.start("courte", &db, tech).is_err());
            assert!(b.correct("S01", GOOD).is_err());
            assert!(b.item("S99").is_err());
            assert!(b.advance(None, &db, || Role::User).is_err());
            assert!(!b.advance(None, &db, tech).unwrap());
            assert_eq!(
                store.save_assessments(tech(), &mut b, || false),
                Err(CHANGED)
            );
            assert_eq!(b.revision, 0);
            store.save_assessments(tech(), &mut b, || true).unwrap();
            let mut stale = b.clone();
            let data = std::fs::read(store.root.join("relais-epreuves.v1")).unwrap();
            assert!(!data.windows(10).any(|s| s == b"imprimante"));
            b = store.assessments(tech()).unwrap();
            assert!(b.item("S01").unwrap().contains("imprimante"));
            b.correct("S01", GOOD).unwrap();
            b.resume(&db, tech).unwrap();
            while !b.advance(None, &db, tech).unwrap() {}
            assert!(b.resume(&db, tech).is_err());
            let text = b.report().unwrap();
            for s in [
                "imprimante",
                "Zorbélia",
                SITE,
                "Fiche •",
                "VPN",
                "coupure",
                "mot de passe",
            ] {
                assert!(!text.contains(s))
            }
            let data: Value = serde_json::from_str(&text).unwrap();
            assert_eq!(data["jouees"], 10);
            assert_eq!(data["reprises"], 1);
            store.save_assessments(tech(), &mut b, || true).unwrap();
            stale.erase();
            assert_eq!(
                store.save_assessments(tech(), &mut stale, || true),
                Err(CHANGED)
            );
            assert!(b.start("complete", &db, tech).unwrap().is_none());
            b.finish().unwrap();
            assert!(b.report().unwrap().contains("precedent"));
            b.erase();
            store.save_assessments(tech(), &mut b, || true).unwrap();
            assert_eq!(store.assessments(tech()).unwrap().report(), Err(NONE));
        }
        std::fs::remove_dir_all(path).unwrap()
    }
    #[test]
    fn assessment_blind_paper_and_revision_are_bound_before_resume() {
        let path = std::env::temp_dir().join(format!("glpi-epreuve-{}", team::guid().unwrap()));
        {
            let mut db = Library::open(&path, SITE, tech()).unwrap();
            let mut book = Book::empty("scope".into());
            crate::library::paper::tests::insert(&mut db, 1, 6);
            crate::library::paper::tests::insert(&mut db, 98, 6);
            crate::library::paper::tests::insert(&mut db, 100, 5);
            let p = book.start("courte", &db, tech).unwrap();
            assert!(p.is_some());
            let mut changed = book.clone();
            changed.edit().unwrap().stamp.clear();
            assert!(changed.resume(&db, tech).is_err());
            while !book.advance(p.as_ref(), &db, tech).unwrap() {}
            assert!(!book.item("E01").unwrap().is_empty());
            assert!(book.report().is_ok());
        }
        std::fs::remove_dir_all(path).unwrap()
    }
}
