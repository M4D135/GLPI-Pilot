//! Offline, manual evaluation with an isolated sheet assistant. Questions are
//! inert input until a technical operator advances a run explicitly.
use super::*;
use crate::analytics::Result as Local;
use crate::library::{
    Library,
    paper::{Paper, totals},
};
use serde_json::{Value, json};
use std::collections::BTreeSet;
pub const GENERATED: &[&str] = &[
    "Banc • historique des solutions",
    "Banc • examen sur les tickets résolus",
];
const PRIVATE: &str = "Banc privé sur les solutions publiques locales. Aucune connexion externe.";
fn active() -> Role {
    if policy::blocked() {
        Role::User
    } else {
        policy::profile().active()
    }
}
fn setting(input: &str) -> Local<(usize, usize)> {
    const HELP: &str = "Nombre de questions de 1 à 60 et numéro de 1 à 9999. Exemple • 20;1";
    if input.trim().is_empty() {
        return Ok((20, 1));
    }
    let (a, b) = input.split_once(';').unwrap_or((input, "1"));
    let n = a.trim().parse::<usize>().map_err(|_| HELP)?;
    let index = b.trim().parse::<usize>().map_err(|_| HELP)?;
    if (1..=60).contains(&n) && (1..=9999).contains(&index) {
        Ok((n, index))
    } else {
        Err(HELP)
    }
}
const TYPE: &str = "glpi-aipilot-banc-questions/1";
const BAD: &str = "Fichier de questions non pris en charge ou valeur invalide.";
const LOST: &str = "Essai absent ou périmètre modifié. Rechargez les questions.";
const RUNNING: &str = "Terminez le passage avant de changer de jeu.";
const FIRST: &str = "Démarrez un passage après avoir chargé les questions.";
const LOCAL: &str = "Fiches locales uniquement. Aucun accès GLPI. Les attentes métier et les citations restent à vérifier.";
pub const ACTIONS: &[&str] = &[
    "Banc • questions de démarrage",
    "Banc • ouvrir un JSON",
    "Banc • enregistrer le modèle",
    "Banc • démarrer sur fiches",
    "Banc • question suivante",
    "Banc • terminer et résumer",
    "Banc • exporter le bilan",
];
fn help(op: usize) -> &'static str {
    match op {
        24 => "Charger les quinze questions de démarrage dans cette session. Aucun envoi.",
        25 => {
            "Chemin complet du fichier JSON sur disque local, 1 Mio maximum. Les questions restent en mémoire."
        }
        26 => "Chemin complet d’un nouveau fichier .json pour le modèle du banc.",
        27 => {
            "Laissez vide pour le jeu complet ou saisissez le numéro d’une question autonome à partir de 1. Jeux générés sur les tickets publics, autres jeux sur les fiches locales."
        }
        28 => {
            "Traiter uniquement la question suivante. Une question nécessitant GLPI sera ignorée et signalée."
        }
        29 => "Clore la série même incomplète. Les réponses et textes privés sont exclus du bilan.",
        30 => {
            "Chemin complet d’un nouveau fichier .json pour le bilan par étape, sans texte privé."
        }
        35 => {
            "Créer jusqu’à 200 questions à partir des titres de tickets résolus, en répartissant les catégories. Aucun envoi."
        }
        36 => {
            "Questions ; numéro d’examen. Par défaut 20;1. Les copies identifiées et les tickets du même numéro ou postérieurs sont exclus de la recherche."
        }
        _ => BAD,
    }
}
pub(super) fn template() -> String {
    format!(
        "{}\r\n",
        include_str!("../starter.json")
            .replace("\r\n", "\n")
            .trim_end_matches('\n')
    )
}
fn word(v: &Value, max: usize) -> Local<&str> {
    v.as_str()
        .map(str::trim)
        .filter(|s| crate::analytics::text(s, max))
        .ok_or(BAD)
}
fn values(v: &Value, max: usize) -> Local<Vec<&str>> {
    let list = match v.as_array() {
        Some(a) => a.as_slice(),
        None => std::slice::from_ref(v),
    };
    if !(1..=20).contains(&list.len()) {
        return Err(BAD);
    }
    list.iter()
        .map(|x| {
            if x.as_str().is_none_or(|s| s.encode_utf16().count() > max) {
                return Err(BAD);
            }
            word(x, max)
        })
        .collect()
}
fn expectation(v: &Value) -> Local<()> {
    for (k, x) in v.as_object().ok_or(BAD)? {
        match k.as_str() {
            "outil" => {
                if values(x, 16)?.iter().any(|t| {
                    !matches!(
                        *t,
                        "search"
                            | "read"
                            | "next"
                            | "solutions"
                            | "modules"
                            | "objects"
                            | "workspace"
                            | "finish"
                            | "clarify"
                    )
                }) {
                    return Err(BAD);
                }
            }
            "filtres" => {
                for (name, value) in x.as_object().ok_or(BAD)? {
                    if !matches!(
                        name.as_str(),
                        "text"
                            | "ticketId"
                            | "statusCode"
                            | "statusGroup"
                            | "dateFrom"
                            | "dateTo"
                            | "priority"
                            | "technician"
                            | "group"
                            | "entity"
                            | "category"
                            | "module"
                            | "withSolutions"
                            | "readTop"
                    ) || !(value.is_boolean()
                        || value.as_i64().is_some_and(|n| i32::try_from(n).is_ok())
                        || value
                            .as_str()
                            .is_some_and(|s| (1..=300).contains(&s.encode_utf16().count())))
                    {
                        return Err(BAD);
                    }
                }
            }
            "tousLesMots" | "unDesMots" | "motsInterdits" => {
                values(x, 120)?;
            }
            "ticketsCites" => {
                values(x, 20)?;
            }
            "sourcesMin" if x.as_u64().is_some_and(|n| n <= 200) => (),
            "dureeMaxSecondes" if x.as_f64().is_some_and(|n| n > 0. && n <= 3600.) => (),
            "citationsExactes"
                if x.is_boolean() && (x == false || v.get("ticketsCites").is_some()) => {}
            "solutionVerifiee" | "abstention" | "reponseModele" if x.is_boolean() => (),
            _ => return Err(BAD),
        }
    }
    Ok(())
}
struct Question {
    query: String,
    linked: bool,
    online: bool,
}
pub(super) fn validate_set(raw: &[u8]) -> Local<()> {
    parse(raw).map(|_| ())
}
fn parse(bytes: &[u8]) -> Local<Vec<Question>> {
    let data: Value = crate::analytics::parse(bytes, 1024 * 1024).map_err(|_| BAD)?;
    let raw = data["questions"].as_array().ok_or(BAD)?;
    if data["format"] != TYPE || !(1..=200).contains(&raw.len()) {
        return Err(BAD);
    }
    let mut ids = BTreeSet::new();
    let mut rows = Vec::new();
    for q in raw {
        if q.as_object().ok_or(BAD)?.keys().any(|s| {
            !matches!(
                s.as_str(),
                "id" | "question"
                    | "categorie"
                    | "confidentiel"
                    | "enchaine"
                    | "attendu"
                    | "lectureGlpi"
            )
        }) {
            return Err(BAD);
        }
        let id = word(&q["id"], 64)?;
        if !ids.insert(id)
            || id.bytes().enumerate().any(|(i, c)| {
                !(c.is_ascii_lowercase() || c.is_ascii_digit() || i > 0 && matches!(c, b'-' | b'_'))
            })
        {
            return Err(BAD);
        }
        let query = word(&q["question"], 2000)?.into();
        if let Some(v) = q.get("attendu") {
            expectation(v)?
        }
        if let Some(v) = q.get("categorie") {
            word(v, 40)?;
        }
        let flag = |name: &str| {
            q.get(name)
                .map(|v| v.as_bool().ok_or(BAD))
                .unwrap_or(Ok(false))
        };
        flag("confidentiel")?;
        let linked = flag("enchaine")?;
        if linked && rows.is_empty() {
            return Err(BAD);
        }
        let access = q
            .get("lectureGlpi")
            .map(|v| word(v, 16))
            .transpose()?
            .unwrap_or("facultative");
        if !matches!(access, "requise" | "facultative" | "interdite") {
            return Err(BAD);
        }
        rows.push(Question {
            query,
            linked,
            online: access == "requise",
        })
    }
    Ok(rows)
}
#[derive(Default)]
pub(super) struct Bench {
    site: String,
    role: Option<Role>,
    questions: Vec<Question>,
    paper: Option<Paper>,
    marks: Vec<Value>,
    order: Vec<usize>,
    results: Vec<&'static str>,
    running: bool,
    finished: bool,
    assistant: Assistant,
}
impl Bench {
    pub(super) fn cursor(&self) -> (usize, usize, Option<&'static str>) {
        (
            self.results.len(),
            self.order.len(),
            self.results.last().copied(),
        )
    }
    pub(super) fn current_index(&self) -> Option<usize> {
        self.order.get(self.results.len()).copied()
    }
    fn note(&self) -> &'static str {
        if self.paper.is_some() { PRIVATE } else { LOCAL }
    }
    pub(super) fn paper(&self) -> Option<&Paper> {
        self.paper.as_ref()
    }
    pub(super) fn last_mark(&self) -> Option<&Value> {
        self.marks.last()
    }
    pub(super) fn generate(&mut self, site: &str, role: Role, paper: Paper) -> Local<String> {
        crate::workspace::require(role, false)?;
        if self.running {
            return Err(RUNNING);
        }
        let questions = paper
            .items
            .iter()
            .map(|item| Question {
                query: item.question.clone(),
                linked: false,
                online: false,
            })
            .collect::<Vec<_>>();
        let count = questions.len();
        if count == 0 {
            return Err(BAD);
        }
        let title = paper
            .setting
            .map_or_else(|| "Historique".to_owned(), |(_, n)| format!("Examen {n}"));
        *self = Self {
            site: site.into(),
            role: Some(role),
            paper: Some(paper),
            questions,
            ..Default::default()
        };
        Ok(format!(
            "{title} • {count} questions en mémoire. Choisissez Démarrer.\r\n{PRIVATE}"
        ))
    }
    fn score(&self) -> String {
        match self.paper.as_ref() {
            Some(p) if p.setting.is_some() => {
                let t = totals(&self.marks);
                let note = t["note"]
                    .as_u64()
                    .map_or_else(|| "indisponible".to_string(), |n| format!("{n}/100"));
                format!(
                    "Examen • {} question(s) comptée(s) • note {note}",
                    t["comptees"]
                )
            }
            Some(_) => format!(
                "Historique • {} citations attendues sur {} étapes.",
                self.marks
                    .iter()
                    .filter(|v| v["citationAttendue"] == true)
                    .count(),
                self.marks.len()
            ),
            None => LOCAL.into(),
        }
    }
    pub(super) fn next_paper(&mut self, db: &Library, current: impl Fn() -> Role) -> Local<String> {
        let active = current();
        if !self.running || self.role != Some(active) {
            return Err(FIRST);
        }
        let n = self.results.len();
        let Some(&i) = self.order.get(n) else {
            return Ok("Série traitée. Choisissez Terminer et résumer.".into());
        };
        let (answer, mark) = self.paper.as_ref().ok_or(FIRST)?.step(i, db, || {
            if current() == active {
                active
            } else {
                Role::User
            }
        })?;
        if self.role != Some(current()) {
            return Err(LOST);
        }
        self.marks.push(mark);
        self.results.push("traitee");
        Ok(format!(
            "Question {} sur {} • position {}\r\n{PRIVATE}\r\n\r\n{answer}",
            n + 1,
            self.order.len(),
            i + 1
        ))
    }
    pub(super) fn load(&mut self, site: &str, role: Role, bytes: &[u8]) -> Local<String> {
        crate::workspace::require(role, false)?;
        if self.running {
            return Err(RUNNING);
        }
        let questions = parse(bytes)?;
        let n = questions.len();
        *self = Self {
            site: site.into(),
            role: Some(role),
            questions,
            ..Default::default()
        };
        Ok(format!("{n} questions chargées en mémoire.\r\n{LOCAL}"))
    }
    pub(super) fn check(&self, site: &str, role: Role) -> Local<()> {
        crate::workspace::require(role, false)?;
        if self.site != site || self.role != Some(role) {
            return Err(LOST);
        }
        Ok(())
    }
    pub(super) fn start(&mut self, selection: &str) -> Local<String> {
        if self.running {
            return Err(RUNNING);
        }
        let indices = if selection.is_empty() {
            (0..self.questions.len()).collect()
        } else {
            let i = selection
                .parse::<usize>()
                .ok()
                .and_then(|n| n.checked_sub(1))
                .ok_or(BAD)?;
            if self.questions.get(i).is_none_or(|q| q.linked) {
                return Err("Choisissez une question autonome.");
            }
            vec![i]
        };
        if indices.is_empty() {
            return Err(FIRST);
        }
        self.order = indices;
        self.results.clear();
        self.marks.clear();
        self.assistant = Assistant::default();
        self.running = true;
        self.finished = false;
        Ok(format!(
            "Passage ouvert • {} questions. Choisissez Question suivante.\r\n{}",
            self.order.len(),
            self.note()
        ))
    }
    pub(super) fn next(&mut self, role: Role) -> Local<String> {
        if self.paper.is_some() || !self.running || self.role != Some(role) {
            return Err(FIRST);
        }
        let n = self.results.len();
        let Some(&i) = self.order.get(n) else {
            return Ok("Série traitée. Choisissez Terminer et résumer.".into());
        };
        let q = &self.questions[i];
        if !q.linked {
            self.assistant = Assistant::default()
        }
        let (kind, answer) = if q.online {
            (
                "direct_requis",
                "Ignorée. Cette question exige un accès à GLPI.".into(),
            )
        } else if q.linked && self.results.last() != Some(&"traitee") {
            (
                "suite_ignoree",
                "Ignorée. La question précédente n’a pas été traitée.".into(),
            )
        } else if q.query.chars().count() > 600 {
            ("longueur", "Ignorée. Plus de 600 caractères.".into())
        } else {
            match self.assistant.ask(&q.query, false, false, role, None) {
                Ok(()) if self.assistant.sensitive() => {
                    ("privee", "Échange sensible masqué.".into())
                }
                Ok(()) => ("traitee", self.assistant.show()),
                Err(_) => (
                    "echec",
                    "Impossible de traiter cette question sur les fiches locales.".into(),
                ),
            }
        };
        self.results.push(kind);
        Ok(format!(
            "Question {} sur {} • position {}\r\n{LOCAL}\r\n\r\n{answer}",
            n + 1,
            self.order.len(),
            i + 1
        ))
    }
    pub(super) fn finish(&mut self) -> Local<String> {
        if !self.running {
            return Err(FIRST);
        }
        self.running = false;
        self.finished = true;
        self.assistant = Assistant::default();
        Ok(format!(
            "Passage terminé. {} questions traitées sur {} prévues, {} étapes parcourues.\r\n{}",
            self.results.iter().filter(|v| **v == "traitee").count(),
            self.order.len(),
            self.results.len(),
            self.score()
        ))
    }
    pub(super) fn export(&self) -> Local<Vec<u8>> {
        if !self.finished {
            return Err("Terminez d’abord le passage.");
        }
        let mut report = json!({"format":"glpi-pilot-banc-local/1","textesInclus":false,"prevues":self.order.len(),"etapes":self.results});
        if let Some(p) = &self.paper {
            if let Some((_, n)) = p.setting {
                report["examen"] = json!(n);
                report["totaux"] = totals(&self.marks);
            } else {
                report["historique"] = json!(true);
            }
            report["evaluations"] = json!(&self.marks);
        }
        crate::analytics::bytes(&report, 65536)
    }
}
impl App {
    pub(super) fn bench_command(
        &mut self,
        cmd: usize,
        op: usize,
        role: Role,
        input: &str,
    ) -> Local<()> {
        use crate::{analytics::STALE, team, workspace};
        workspace::require(role, false)?;
        let win = &self.win;
        if cmd != PRIMARY {
            win.set(ENTRY, "");
            win.set(OUTPUT, help(op));
            win.set(
                PRIMARY,
                if matches!(op, 26 | 30) {
                    "Exporter…"
                } else {
                    "Appliquer"
                },
            );
            win.status("Banc privé en mémoire. Aucune connexion externe.");
            return Ok(());
        }
        let site = self.site().ok_or(LOST)?;
        if self.check && site.home() != fixture::HOME || policy::blocked() {
            return Err(STALE);
        }
        let text = input.trim();
        if (27..=30).contains(&op) {
            self.bench.check(site.home(), role)?
        }
        let db = || Library::open(&work::local(self.check)?, site.home(), role);
        if op == 28 {
            self.power.request(self.check)?;
        }
        let result = match op {
            35 | 36 => {
                if self.bench.running {
                    return Err(RUNNING);
                }
                let options = if op == 35 {
                    if !text.is_empty() {
                        return Err(BAD);
                    }
                    None
                } else {
                    Some(setting(text)?)
                };
                let paper =
                    db()?.paper(options, || if active() == role { role } else { Role::User })?;
                if active() != role {
                    return Err(STALE);
                }
                self.bench.generate(site.home(), role, paper)?
            }
            24 => self.bench.load(site.home(), role, template().as_bytes())?,
            25 => {
                if self.check {
                    return Err("Ouverture annulée.");
                }
                let p = metrics::file_path(text, "json")?;
                let bytes = team::read(p, 1024 * 1024)?;
                self.bench.load(site.home(), role, &bytes)?
            }
            26 | 30 => {
                let file = metrics::file_path(text, "json")?;
                let bytes = if op == 26 {
                    template().into_bytes()
                } else {
                    self.bench.export()?
                };
                if self.check
                    || !win.confirm(&format!(
                        "Créer un nouveau fichier JSON sur ce poste ?\n{text}"
                    ))
                {
                    return Err("Export annulé.");
                }
                if policy::blocked()
                    || policy::profile().active() != role
                    || win.selected(PANEL) != ASSIST
                    || win.selected(OPTION) != op
                    || win.get(ENTRY) != input
                    || self.site().is_none_or(|s| s.home() != site.home())
                {
                    return Err(STALE);
                }
                team::write(file, &bytes, false)?;
                "Fichier enregistré sur ce poste.".into()
            }
            27 => {
                if let Some(p) = &self.bench.paper {
                    p.check(&db()?)?;
                }
                self.bench.start(text)?
            }
            28 if self.bench.paper.is_some() => self.bench.next_paper(&db()?, active)?,
            28 => self.bench.next(role)?,
            29 => self.bench.finish()?,
            _ => return Err(BAD),
        };
        if active() != role {
            return Err(STALE);
        }
        win.set(OUTPUT, &result);
        win.status(self.bench.note());
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn paper_lifecycle_requires_review_and_excludes_private_data() {
        assert_eq!(setting(""), Ok((20, 1)));
        for bad in ["12;1;2", "0", "61;2", "4;10000", "-1;3"] {
            assert!(setting(bad).is_err())
        }
        let mut b = Bench::default();
        let dir = std::env::temp_dir().join(format!("glpi-banc-{}", crate::team::guid().unwrap()));
        let site = "https://fixture.example/glpi";
        let tech = || Role::Tech;
        let mut db = Library::open(&dir, site, tech()).unwrap();
        for n in [12, 104, 105] {
            crate::library::paper::tests::insert(&mut db, n, 5)
        }
        for config in [None, Some((4, 1))] {
            let paper = db.paper(config, tech).unwrap();
            b.generate(site, tech(), paper).unwrap();
            assert!(b.check(site, Role::User).is_err());
            assert!(b.check("autre", Role::Tech).is_err());
            b.start("").unwrap();
            assert!(b.next_paper(&db, || Role::User).is_err());
            assert!(b.next(tech()).is_err());
            assert!(b.export().is_err());
            assert!(
                b.generate(site, tech(), db.paper(config, tech).unwrap())
                    .is_err()
            );
            for _ in 0..3 {
                b.next_paper(&db, tech).unwrap();
            }
            b.finish().unwrap();
            let raw = String::from_utf8(b.export().unwrap()).unwrap();
            assert!(
                !raw.contains("Atlas")
                    && !raw.contains("Intervention")
                    && !raw.contains("fixture")
                    && !raw.contains("105")
            );
            let export: Value = serde_json::from_str(&raw).unwrap();
            assert_eq!(export["evaluations"].as_array().unwrap().len(), 3);
            if config.is_some() {
                assert_eq!(export["totaux"]["note"], 100)
            } else {
                assert!(
                    export["evaluations"]
                        .as_array()
                        .unwrap()
                        .iter()
                        .any(|r| r["citationAttendue"] == true)
                );
            }
        }
        drop(db);
        std::fs::remove_dir_all(dir).unwrap()
    }
    #[test]
    fn reference_631_template_bytes_and_bank_acceptance() {
        let j: Value = serde_json::from_str(include_str!("../../../parity/bank.json")).unwrap();
        let data = template();
        assert_eq!(crate::document::hash(&data), j["sha"]);
        assert_eq!(parse(data.as_bytes()).unwrap().len(), j["total"]);
        for case in j["choices"].as_array().unwrap() {
            assert_eq!(
                parse(case["file"].as_str().unwrap().as_bytes()).is_ok(),
                case["ok"],
                "{case}"
            )
        }
        let replay: Value =
            serde_json::from_str(include_str!("../../../parity/trial.json")).unwrap();
        assert_eq!(
            parse(&serde_json::to_vec(&replay[2]["replay"]).unwrap())
                .unwrap()
                .len(),
            4
        )
    }
    #[test]
    fn offline_bank_controls_scope_role_chains_and_private_export() {
        let mut b = Bench::default();
        let j = json!({"format":TYPE,"questions":[
            {"id":"a","question":"Donnée fictive","lectureGlpi":"requise"},
            {"id":"b","question":"Suite","enchaine":true},
            {"id":"c","question":"Mon clavier est en QWERTY."}
        ]});
        let file = serde_json::to_vec(&j).unwrap();
        assert!(b.load("site", Role::User, &file).is_err());
        b.load("site", Role::Tech, &file).unwrap();
        assert!(b.check("other", Role::Tech).is_err());
        assert!(b.check("site", Role::Admin).is_err());
        assert!(b.start("2").is_err());
        b.start("").unwrap();
        assert!(b.load("site", Role::Tech, &file).is_err());
        assert!(b.next(Role::User).is_err());
        assert!(b.export().is_err());
        for _ in 0..3 {
            b.next(Role::Tech).unwrap();
        }
        assert_eq!(b.results, ["direct_requis", "suite_ignoree", "traitee"]);
        assert!(!b.assistant.busy());
        b.finish().unwrap();
        let out = String::from_utf8(b.export().unwrap()).unwrap();
        assert!(!out.contains("QWERTY") && !out.contains("fictive"));
        assert!(b.next(Role::Tech).is_err());
    }
}
