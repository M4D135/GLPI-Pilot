//! Serial, one question per desktop tick. No GLPI submission or model launch.
use super::*;
use crate::{
    library::{Library, paper::Paper},
    team,
    workspace::{
        Store,
        assessment::{Book, CHANGED},
        require,
    },
};
pub const ACTIONS: &[&str] = &[
    "Épreuve • état",
    "Épreuve • démarrer…",
    "Épreuve • suspendre",
    "Épreuve • reprendre",
    "Épreuve • terminer…",
    "Épreuve • question et réponse",
    "Épreuve • corriger…",
    "Épreuve • rapport sans texte privé",
    "Épreuve • copier le rapport…",
    "Épreuve • enregistrer le rapport…",
    "Épreuve • effacer les deux séries…",
];
const SHOW: &str = "Affichez d’abord le rapport. Toute correction demande une nouvelle lecture.";
const PAUSE: &str = "Suspendez d’abord l’épreuve ou attendez la fin.";
const STOP: &str = "Aucune modification de l’épreuve.";
fn help(op: usize) -> &'static str {
    match op {
        38 => {
            "Saisir courte ou complete. Les deux dernières séries restent privées sur ce poste. Les fiches et les solutions publiques locales sont consultées sans connexion, ni apprentissage."
        }
        39 => {
            "Arrêter après la dernière réponse enregistrée. Quitter ce volet met aussi l’épreuve en pause."
        }
        40 => "Continuer à la première question sans réponse avec la même bibliothèque locale.",
        41 => {
            "Terminer même s’il reste des questions. Les réponses déjà obtenues restent accessibles."
        }
        42 => "Identifiant de question. Exemple • S01. Les détails sont privés.",
        43 => {
            "Révision, identifiant et verdict. Exemple • 5;S01;partiel. Utilisez reussi, partiel ou echec. Un dernier champ vide rétablit la note calculée."
        }
        44 => {
            "Les compteurs et les verdicts ne contiennent ni texte des questions, ni titre, ni numéro de ticket."
        }
        45 => "Seul le rapport déjà lu est copié après confirmation.",
        46 => {
            "Laissez vide pour choisir le fichier JSON ou indiquez un nouveau chemin local. Affichez le rapport avant d’enregistrer."
        }
        47 => {
            "Révision affichée. Effacer uniquement les épreuves privées du site. Les exports et le journal manuel restent intacts."
        }
        _ => {
            "Épreuve de l’assistant local. Le démarrage et la reprise exigent un profil technique. Le journal d’essais reste séparé."
        }
    }
}
struct Play {
    paper: Option<Paper>,
    role: Role,
    home: String,
    revision: u64,
    due: Instant,
}
#[derive(Default)]
pub(super) struct Desk {
    current: Option<Play>,
    shown: Option<(String, Role, u64, String)>,
}
fn active() -> Role {
    if policy::blocked() {
        Role::User
    } else {
        policy::profile().active()
    }
}
impl App {
    fn same_trial(&self, home: &str, role: Role) -> bool {
        active() == role
            && role != Role::User
            && self.win.selected(PANEL) == ASSIST
            && self.site().is_some_and(|s| s.home() == home)
            && (!self.check || home == fixture::HOME)
    }
    pub(super) fn assessment_step(&mut self, force: bool) -> team::Result<()> {
        let Some(job) = self.assessment.current.as_ref() else {
            return Ok(());
        };
        if !self.same_trial(&job.home, job.role)
            || self.sync_job.is_some()
            || self.assistant.busy()
            || self.ocr.is_some()
            || self.win.selected(OPTION) < 37
        {
            self.assessment.current = None;
            return Ok(());
        }
        if job.due > Instant::now() && !(force && self.check) {
            return Ok(());
        }
        let mut job = self.assessment.current.take().ok_or(CHANGED)?;
        let base = work::local(self.check)?;
        let store = Store::open(&base, &job.home, job.role)?;
        let mut book = store.assessments(job.role)?;
        if book.revision != job.revision {
            return Err(CHANGED);
        }
        let db = Library::open(&base, &job.home, job.role)?;
        let end = book.advance(job.paper.as_ref(), &db, active)?;
        store.save_assessments(job.role, &mut book, || self.same_trial(&job.home, job.role))?;
        self.assessment.shown = None;
        job.revision = book.revision;
        if !end {
            job.due = Instant::now() + Duration::from_millis(400);
            self.assessment.current = Some(job)
        }
        self.win.set(OUTPUT, &book.status(!end));
        self.win.status(if end {
            "Épreuve terminée. Affichez le rapport ou vérifiez une réponse."
        } else {
            "Épreuve locale en cours. Changez de volet pour suspendre."
        });
        Ok(())
    }
    pub(super) fn assessment_command(
        &mut self,
        cmd: usize,
        op: usize,
        role: Role,
        raw: &str,
    ) -> team::Result<()> {
        require(role, false)?;
        if cmd != PRIMARY {
            self.win.set(OUTPUT, help(op));
            self.win.set(ENTRY, "");
            self.win.set(
                PRIMARY,
                match op {
                    37 | 42 | 44 => "Afficher",
                    38 => "Démarrer…",
                    39 => "Suspendre",
                    40 => "Reprendre",
                    _ => "Confirmer…",
                },
            );
            return Ok(());
        }
        let site = self.site().ok_or("Choisissez une installation GLPI.")?;
        let home = site.home();
        let base = work::local(self.check)?;
        let valid = || {
            self.same_trial(home, role)
                && self.win.selected(OPTION) == op
                && self.win.get(ENTRY) == raw
        };
        let open = || {
            if !valid() {
                return Err(CHANGED);
            }
            Store::open(&base, home, role)
        };
        let mut book = open()?.assessments(role)?;
        let line = raw.trim();
        let running = self.assessment.current.is_some();
        let save = |book: &mut Book| open()?.save_assessments(role, book, valid);
        let mut play = None;
        let out = match op {
            37 => book.status(running),
            39 => book.status(false),
            41 | 47 => {
                if op == 47 && line.parse() != Ok(book.revision) {
                    return Err(CHANGED);
                }
                let message = if op == 47 {
                    "Effacer les deux dernières épreuves du site sur ce poste ?"
                } else {
                    "Clore cette épreuve même si des réponses manquent ?"
                };
                if !self.check && !self.win.confirm(&format!("{home}\n{message}")) {
                    return Err(STOP);
                }
                if op == 47 {
                    book.erase()
                } else {
                    book.finish()?
                }
                save(&mut book)?;
                book.status(false)
            }
            42 => book.item(line)?,
            _ if running => return Err(PAUSE),
            38 | 40 => {
                if self.sync_job.is_some() {
                    return Err(CHANGED);
                }
                if op==38&&!self.check&&!self.win.confirm(&format!("{home}\nDémarrer l’épreuve sur les données locales ? Seules les deux séries les plus récentes restent disponibles. Les réponses sont enregistrées sur ce poste.")){return Err(STOP)}
                if !valid() {
                    return Err(CHANGED);
                }
                let db = Library::open(&base, home, role)?;
                let paper = if op == 38 {
                    book.start(if line.is_empty() { "courte" } else { line }, &db, active)?
                } else {
                    book.resume(&db, active)?
                };
                save(&mut book)?;
                play = Some(Play {
                    paper,
                    home: home.to_owned(),
                    role,
                    revision: book.revision,
                    due: Instant::now(),
                });
                book.status(true)
            }
            43 => {
                let mut fields = line.split(';').map(str::trim);
                if fields.next().and_then(|v| v.parse().ok()) != Some(book.revision) {
                    return Err(CHANGED);
                }
                let id = fields.next().ok_or(help(op))?;
                let verdict = fields.next().ok_or(help(op))?;
                if fields.next().is_some() {
                    return Err(help(op));
                }
                book.correct(id, verdict)?;
                if !self.check
                    && !self.win.confirm(&format!(
                        "Enregistrer la correction de {id} ? Aucun apprentissage."
                    ))
                {
                    return Err(STOP);
                }
                save(&mut book)?;
                book.item(id)?
            }
            44 => book.report()?,
            45 | 46 => {
                let source = || {
                    let Some((key, audience, revision, shown)) = &self.assessment.shown else {
                        return Err(SHOW);
                    };
                    let fresh = open()?.assessments(role)?;
                    if key != home
                        || *audience != role
                        || *revision != fresh.revision
                        || fresh.report()? != *shown
                    {
                        return Err(SHOW);
                    }
                    Ok(shown.clone())
                };
                if op == 45 {
                    let msg = self.copy_checked(source, "le rapport de l’épreuve")?;
                    self.win.status(msg);
                    return Ok(());
                }
                let text = source()?;
                let choice = files::Selection::Report.path(&self.win, line, self.check)?;
                if !valid() {
                    return Err(CHANGED);
                }
                let line = choice.as_str();
                let path = metrics::file_path(line, "json")?;
                if self.check
                    || !self.win.confirm(&format!(
                        "Créer une copie du rapport local sans texte privé ?\n{line}"
                    ))
                {
                    return Err("Export annulé.");
                }
                let hold = open()?;
                let fresh = hold.assessments(role)?;
                if fresh.revision != book.revision || fresh.report()? != text {
                    return Err(SHOW);
                }
                team::write_checked(path, format!("{text}\r\n").as_bytes(), false, || {
                    if valid() { Ok(()) } else { Err(CHANGED) }
                })?;
                self.win.status("Rapport enregistré.");
                return Ok(());
            }
            _ => return Err(CHANGED),
        };
        if !valid() {
            return Err(CHANGED);
        }
        if !matches!(op, 37 | 42) {
            self.assessment.current = play
        }
        self.assessment.shown =
            (op == 44).then(|| (home.to_owned(), role, book.revision, out.clone()));
        self.win.set(ENTRY, "");
        self.win.set(OUTPUT, &out);
        self.win
            .status("Épreuve privée du site • aucune écriture GLPI.");
        Ok(())
    }
}
