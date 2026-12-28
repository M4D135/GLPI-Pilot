//! Savoir is available to technical profiles only. No worker outside this window.
use super::*;
use crate::{
    library::{
        Library,
        study::{CHANGE, Verdict},
    },
    team,
    workspace::require,
};
use windows_sys::Win32::System::{
    Power::{GetSystemPowerStatus, SYSTEM_POWER_STATUS},
    SystemInformation::GetTickCount,
};
pub(super) const CHOICES: &[&str] = &[
    "Fiches et état de l’étude",
    "Étudier un sujet",
    "Reprendre",
    "Suspendre",
    "Autoriser la reprise au repos",
    "Désactiver la reprise au repos",
    "Relire une fiche",
    "Valider comme exacte",
    "Corriger et valider",
    "Marquer fausse",
    "Ne plus étudier ce sujet",
    "Réponse sur fiches validées",
    "Signaler un échec",
    "Annuler un échec",
    "Abandonner l’étude en attente",
];
pub(super) const DEMO: &str = "Les fiches de savoir sont désactivées pendant la simulation.";
const GUIDE: &str =
    "Précisez le numéro de fiche affiché dans la liste. Relisez ses sources avant de la valider.";
const CANCEL: &str = "Opération annulée.";
pub(super) const TECH: &str = "Cette commande nécessite un profil technique disponible.";
#[derive(Default)]
pub(super) struct Study {
    runner: Option<Run>,
    shown: Option<Shown>,
}
struct Run {
    site: String,
    role: Role,
    revision: u64,
    manual: bool,
    due: Instant,
}
struct Shown {
    site: String,
    role: Role,
    revision: u64,
    id: String,
    editor: String,
}
fn active() -> Role {
    if policy::blocked() {
        Role::User
    } else {
        policy::profile().active()
    }
}
struct Rest {
    allowed: bool,
    technical: bool,
    locked: bool,
    unloaded: bool,
    busy: bool,
    mains: Option<bool>,
    idle: Option<u32>,
}
impl Rest {
    fn waits(&self) -> &'static str {
        if !self.allowed {
            "off"
        } else if !self.technical {
            "account"
        } else if self.locked {
            "locked"
        } else if self.unloaded {
            "asleep"
        } else if self.mains != Some(true) {
            "battery"
        } else if self.idle.is_none_or(|s| s < 180) {
            "used"
        } else if self.busy {
            "busy"
        } else {
            ""
        }
    }
    fn workstation(app: &App) -> Self {
        let mut info = LASTINPUTINFO {
            cbSize: std::mem::size_of::<LASTINPUTINFO>() as u32,
            dwTime: 0,
        };
        let mut power = SYSTEM_POWER_STATUS::default();
        let idle = unsafe {
            (GetLastInputInfo(&mut info) != 0)
                .then(|| GetTickCount().wrapping_sub(info.dwTime) / 1000)
        };
        let mains = unsafe {
            (GetSystemPowerStatus(&mut power) != 0 && power.ACLineStatus < 2)
                .then_some(power.ACLineStatus == 1)
        };
        Self {
            allowed: true,
            technical: active() != Role::User,
            locked: policy::blocked(),
            unloaded: false,
            busy: app.study_busy(),
            mains,
            idle,
        }
    }
}
fn instructions(op: usize) -> &'static str {
    match op {
        0 => {
            "Savoir local • affichez les fiches et les études en attente pour ce site. Seules les fiches relues peuvent fournir une réponse."
        }
        1 => {
            "Sujet de 120 caractères maximum. L’étude cherche les mots dans les titres et descriptions. Deux tickets résolus avec un geste public sont nécessaires."
        }
        2 => "Reprendre la lecture de la bibliothèque privée au dernier lot enregistré.",
        3 => "Arrêter la lecture en cours en conservant la progression.",
        4 => {
            "Autoriser la reprise dans ce volet sur secteur, après trois minutes sans saisie. Seul un sujet déjà demandé peut reprendre."
        }
        5 => "La lecture lancée explicitement pourra continuer.",
        8 => {
            "Choisissez d’abord Relire une fiche. Conservez son numéro en première ligne puis corrigez les lignes Signe |, Cause |, Geste | et Contrôle |. Huit lignes maximum par partie."
        }
        11 => "Entrez les mots du sujet ou du symptôme. Trois réponses locales au maximum.",
        12 => {
            "Numéro de fiche et identifiant de conversation séparés par un point-virgule. Deux échecs distincts retirent la fiche."
        }
        13 => {
            "Numéro de fiche, identifiant de conversation et reçu séparés par des points-virgules."
        }
        14 => "Abandonner le sujet en attente, sans modifier les fiches déjà proposées.",
        _ => GUIDE,
    }
}
impl App {
    fn study_busy(&self) -> bool {
        self.collecting()
            || self.ocr.is_some()
            || self.assistant.busy()
            || self.sync_job.is_some()
            || self.started.is_some()
            || self.transfer.is_some()
    }
    fn study_same(&self, site: &str, role: Role) -> bool {
        !self.check
            && role != Role::User
            && active() == role
            && self.win.selected(PANEL) == STUDY
            && self.site().is_some_and(|s| s.home() == site)
    }
    pub(super) fn study_tick(&mut self) -> team::Result<()> {
        let Some(job) = self.study.runner.as_ref() else {
            return Ok(());
        };
        if Instant::now() < job.due {
            return Ok(());
        }
        let mut job = self.study.runner.take().ok_or(CHANGE)?;
        if !self.study_same(&job.site, job.role) {
            return Err(CHANGE);
        }
        if self.study_busy() || (!job.manual && !Rest::workstation(self).waits().is_empty()) {
            job.due = Instant::now() + Duration::from_secs(2);
            self.study.runner = Some(job);
            return Ok(());
        }
        let db = Library::open(&work::local(false)?, &job.site, job.role)?;
        let mut book = db.study(job.role)?;
        if book.revision != job.revision || (!job.manual && !book.allowed) {
            return Err(CHANGE);
        }
        let valid = || self.study_same(&job.site, job.role);
        book.advance(&db, valid)?;
        if !valid() {
            return Err(CHANGE);
        }
        db.write_study(&mut book, job.role, active)?;
        self.study.shown = None;
        if book.queued() {
            job.revision = book.revision;
            job.due = Instant::now() + Duration::from_millis(350);
            self.study.runner = Some(job)
        }
        if self.win.selected(OPTION) <= 5 {
            self.win.set(OUTPUT, &book.progress());
        }
        self.win.status(if book.queued() {
            "Étude locale en cours."
        } else {
            "Étude terminée. Affichez les fiches."
        });
        Ok(())
    }
    pub(super) fn study_command(&mut self, cmd: usize, op: usize, role: Role) -> team::Result<()> {
        if role == Role::User || active() != role {
            return Err(TECH);
        }
        if self.check {
            return Err(DEMO);
        }
        let site = self.site().ok_or("Choisissez une installation.")?;
        let home = site.home();
        require(role, false)?;
        if !self.study_same(home, role) {
            return Err(CHANGE);
        }
        if cmd == SECOND || cmd == PRIMARY && op == 3 {
            let stopped = self.study.runner.take().is_some();
            self.win.status(if stopped {
                "Étude suspendue. Progression conservée."
            } else {
                "Aucune étude en cours."
            });
            return Ok(());
        }
        if cmd != PRIMARY {
            let shown = self
                .study
                .shown
                .as_ref()
                .filter(|v| v.site == home && v.role == role);
            let fill = match op {
                8 => shown.map(|v| v.editor.as_str()),
                7 | 9 | 10 => shown.map(|v| v.id.as_str()),
                _ => None,
            };
            self.win.set(ENTRY, fill.unwrap_or(""));
            self.win.set(OUTPUT, instructions(op));
            self.win.set(
                PRIMARY,
                if matches!(op, 0 | 6 | 11) {
                    "Afficher"
                } else {
                    "Confirmer…"
                },
            );
            return Ok(());
        }
        if self.study_busy() {
            return Err(TECH);
        }
        let raw = self.win.get(ENTRY);
        let text = raw.trim();
        let valid = || {
            self.study_same(home, role)
                && self.win.selected(OPTION) == op
                && self.win.get(ENTRY) == raw
        };
        let db = Library::open(&work::local(false)?, home, role)?;
        let mut book = db.study(role)?;
        if book.refresh(&db)? {
            db.write_study(&mut book, role, active)?;
        }
        let mut run = self
            .study
            .runner
            .as_ref()
            .filter(|r| r.revision == book.revision && r.role == role && r.site == home)
            .map(|r| r.manual);
        let mut shown = None;
        let mut save = true;
        let mut confirm = String::new();
        let mut reply = String::new();
        match op {
            0 => {
                save = false;
                reply = book.list();
                if run.is_none() && book.queued() && book.allowed {
                    run = Some(false)
                }
            }
            1 => {
                book.start(&db, text)?;
                confirm = format!(
                    "Étudier « {text} » localement et conserver les propositions pour relecture ?"
                );
                run = Some(true)
            }
            2 => {
                if !book.queued() {
                    return Err("Aucune étude en attente.");
                }
                save = false;
                run = Some(true)
            }
            4 | 5 => {
                book.allowed = op == 4;
                confirm = instructions(op).into();
                if run != Some(true) {
                    run = (book.allowed && book.queued()).then_some(false)
                }
            }
            6 => {
                save = false;
                let r = book.row(text)?;
                reply = r.view();
                shown = Some(Shown {
                    site: home.into(),
                    role,
                    revision: book.revision,
                    id: text.into(),
                    editor: r.editor(),
                });
            }
            7..=10 => {
                let id = text.lines().next().ok_or(GUIDE)?.trim();
                if self.study.shown.as_ref().is_none_or(|s| {
                    s.id != id || s.site != home || s.role != role || s.revision != book.revision
                }) {
                    return Err(CHANGE);
                }
                let r = book.row(id)?;
                let verdict = match op {
                    7 => Verdict::Exact,
                    8 => {
                        Verdict::Corrected(r.card.corrected(text.split_once('\n').ok_or(GUIDE)?.1)?)
                    }
                    9 => Verdict::Wrong,
                    _ => Verdict::Never,
                };
                confirm = format!(
                    "{} ?\n{}",
                    CHOICES[op],
                    if let Verdict::Corrected(c) = &verdict {
                        c.lines(true)
                    } else {
                        r.view()
                    }
                );
                book.review(id, verdict, &db)?;
                reply = book.row(id)?.view();
            }
            11 => {
                save = false;
                reply = book.response(text, &db)?;
            }
            12 | 13 => {
                let parts = text.split(';').map(str::trim).collect::<Vec<_>>();
                if parts.len() != op - 10 {
                    return Err(instructions(op));
                }
                let receipt = book.feedback(parts[0], parts[1], parts.get(2).copied(), &db)?;
                if receipt.is_empty() {
                    save = false;
                    reply = "Cet échec a déjà été pris en compte.".into()
                } else {
                    confirm = format!("{} pour la fiche {} ?", CHOICES[op], parts[0]);
                    reply = if op == 12 {
                        format!("Échec enregistré. Reçu pour annulation • {receipt}")
                    } else {
                        receipt
                    };
                }
            }
            14 => {
                confirm = instructions(op).into();
                run = None;
                book.discard()
            }
            _ => return Err(CHANGE),
        }
        if !confirm.is_empty() && !self.win.confirm(&format!("{home}\n{confirm}")) {
            return Err(CANCEL);
        }
        if !valid() {
            return Err(CHANGE);
        }
        if save {
            db.write_study(&mut book, role, active)?
        }
        if reply.is_empty() {
            reply = book.progress()
        }
        self.study.shown = shown;
        self.study.runner = run.filter(|_| book.queued()).map(|manual| Run {
            site: home.into(),
            role,
            manual,
            revision: book.revision,
            due: Instant::now() + Duration::from_secs(1),
        });
        self.win.set(ENTRY, "");
        self.win.set(OUTPUT, &reply);
        self.win
            .status(match self.study.runner.as_ref().map(|r| r.manual) {
                Some(true) => "Étude demandée.",
                Some(false) => "Reprise au repos autorisée.",
                None => "Savoir local • aucun envoi.",
            });
        Ok(())
    }
}

#[test]
fn study_idle_windows_631() {
    let f: serde_json::Value =
        serde_json::from_str(include_str!("../../../parity/study.json")).unwrap();
    let mut got = Vec::new();
    for bits in 0..32 {
        for mains in [None, Some(false), Some(true)] {
            for idle in [None, Some(179), Some(180), Some(181)] {
                got.push(
                    Rest {
                        allowed: bits & 1 != 0,
                        technical: bits & 2 != 0,
                        locked: bits & 4 != 0,
                        unloaded: bits & 8 != 0,
                        busy: bits & 16 != 0,
                        mains,
                        idle,
                    }
                    .waits(),
                );
            }
        }
    }
    assert_eq!(got.len(), 384);
    assert_eq!(serde_json::json!(got), f["rest"]);
}
