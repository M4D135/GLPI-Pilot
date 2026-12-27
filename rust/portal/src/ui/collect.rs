//! Single-STA collection. Each navigation is followed by a fresh check of the
//! requested address, the Windows role and the DOM's ticket identity.
use super::*;
use crate::{
    conversations::Query,
    harvest::{Run, Step},
    read::Scan,
};
use glpi_pilot::ticket::treatment::Section;
pub(super) const CHOICES: &[&str] = &[
    "Collecter titres et conversations",
    "Chercher un symptôme",
    "Chercher dans les suivis",
    "Statistiques par statut et date",
];
const INSTRUCTIONS: &str = "La collecte parcourt la liste des tickets accessibles par numéro croissant, ouvre leurs fiches et vérifie de nouveau toute la liste. Les résultats restent en mémoire jusqu’au changement de page ou à la déconnexion.";
pub(super) const FILTER_HELP: &str = "Symptôme ; début ; fin (facultatifs). Exemple • écran bleu;2026-03-01;2026-03-31\r\nLe titre et la description utilisent la date d’ouverture. Les suivis utilisent leur propre date. Les dates absentes ne sont pas retenues quand une borne est précisée.";
const INTERRUPT: &str = "Collecte interrompue. Le site, la session ou la page a changé.";
enum Action {
    Navigate,
    Loading,
    Read(&'static str),
    Reading(&'static str),
}
pub(super) struct Session {
    run: Run,
    role: Role,
    phase: Action,
    due: Instant,
    deadline: Instant,
    scope: Option<Vec<[String; 2]>>,
    fields: Vec<Section>,
    limited: bool,
    revision: Option<u64>,
}
impl Session {
    fn new() -> Self {
        let now = Instant::now();
        Self {
            run: Run::default(),
            role: policy::profile().active(),
            phase: Action::Navigate,
            due: now,
            deadline: now + Duration::from_secs(30),
            scope: None,
            fields: vec![],
            limited: false,
            revision: None,
        }
    }
    fn address(&self, site: &Site) -> String {
        match self.run.step() {
            Step::Index(start) => format!(
                "{}front/ticket.php?{}",
                site.home(),
                connector::search_pairs(
                    connector::SearchMode::IndexNoDefault,
                    start,
                    &[connector::Criterion {
                        field: "12".into(),
                        operator: "equals".into(),
                        value: "all".into(),
                        link: "AND".into(),
                        group: 0
                    }]
                )
                .join("&")
            ),
            Step::Ticket(id) => site.ticket(id),
            Step::Done => String::new(),
        }
    }
    fn accept(&mut self, phase: &'static str, scan: Scan) -> std::result::Result<(), &'static str> {
        self.due = Instant::now() + Duration::from_millis(380);
        match scan {
            Scan::Busy => self.phase = Action::Read(phase),
            Scan::Opened if phase == "open" => self.phase = Action::Read("wait"),
            Scan::Opened => return Err(INTERRUPT),
            Scan::Page {
                view,
                total,
                more,
                limited,
                treatment,
                scope,
            } => {
                if let Some(prior) = &self.scope {
                    if *prior != scope {
                        return Err("L’entité ou le profil GLPI a changé pendant la collecte.");
                    }
                } else {
                    self.scope = Some(scope)
                }
                match self.run.step() {
                    Step::Index(_) => {
                        let table = view.table.ok_or(INTERRUPT)?;
                        self.run.page(&table.columns, &table.rows, total, more)?;
                    }
                    Step::Ticket(id) => {
                        if view.table.is_some() {
                            return Err(INTERRUPT);
                        }
                        if phase == "landing" && treatment {
                            self.fields = view.sections;
                            self.limited = limited;
                            self.phase = Action::Read("open");
                            return Ok(());
                        }
                        if phase == "wait" {
                            self.fields.extend(view.sections)
                        } else {
                            self.fields = view.sections
                        }
                        self.run.detail(id, &self.fields, limited || self.limited)?;
                        self.fields.clear();
                        self.limited = false;
                    }
                    Step::Done => return Err(INTERRUPT),
                }
                self.phase = Action::Navigate;
                self.deadline = Instant::now() + Duration::from_secs(30);
            }
        }
        Ok(())
    }
    fn advance(&mut self, b: &Browser) -> std::result::Result<(), &'static str> {
        let role = policy::profile().active();
        if role == Role::User || role != self.role {
            return Err(PROFILE);
        }
        let now = Instant::now();
        if now > self.deadline {
            return Err("Délai de collecte dépassé. La session a été fermée.");
        }
        let address = self.address(&b.site);
        match b.take() {
            Some(Notice::Clear(
                "Chargement…" | "Chargement du portail…" | crate::browser::CHANGED,
            )) if matches!(self.phase, Action::Loading) => return Ok(()),
            Some(Notice::Clear(reason)) => return Err(reason),
            Some(Notice::Loaded(_)) if matches!(self.phase, Action::Loading) && b.at(&address) => {
                self.phase = Action::Read("landing");
                self.due = now + Duration::from_millis(400);
                self.revision = b.current();
            }
            Some(Notice::Scanned(scan)) if b.at(&address) => {
                let Action::Reading(phase) = self.phase else {
                    return Err(INTERRUPT);
                };
                self.revision = b.current();
                self.accept(phase, *scan)?;
            }
            Some(_) => return Err(INTERRUPT),
            None if now >= self.due => match self.phase {
                Action::Navigate => {
                    if self.revision.is_none() || self.revision != b.current() {
                        return Err(INTERRUPT);
                    }
                    b.go(&address).map_err(|_| INTERRUPT)?;
                    self.phase = Action::Loading
                }
                Action::Read(phase) => {
                    if !b.at(&address) || self.revision != b.current() {
                        return Err(INTERRUPT);
                    }
                    b.read_page(phase).map_err(|_| INTERRUPT)?;
                    self.phase = Action::Reading(phase)
                }
                _ => (),
            },
            None => (),
        }
        Ok(())
    }
}

impl App {
    pub(super) fn collecting(&self) -> bool {
        self.collection
            .as_ref()
            .is_some_and(|s| s.run.step() != Step::Done)
    }
    pub(super) fn advance_collection(&mut self) {
        let (Some(s), Some(b)) = (&mut self.collection, &self.browser) else {
            self.disconnect();
            return;
        };
        if let Err(message) = s.advance(b) {
            self.disconnect();
            self.win.status(message);
            return;
        }
        let status = s.run.status();
        if self.win.get(OUTPUT) != status {
            self.win.set(OUTPUT, &status)
        }
        if s.run.step() == Step::Done {
            self.win.set(SECOND, "Effacer");
            self.win
                .status("Liste contrôlée. Choisissez une recherche ou les statistiques.");
        }
    }
    pub(super) fn collect_command(&mut self, cmd: usize) -> std::result::Result<(), &'static str> {
        let op = self.win.selected(OPTION);
        if cmd == SECOND {
            self.collection = None;
            self.win.set(ENTRY, "");
            self.win.set(OUTPUT, INSTRUCTIONS);
            self.win.status("Résultats effacés.");
            return Ok(());
        }
        if cmd != PRIMARY {
            let summary = self
                .collection
                .as_ref()
                .map(|s| s.run.status())
                .unwrap_or_default();
            let hint = if op == 0 { INSTRUCTIONS } else { FILTER_HELP };
            self.win.set(OUTPUT, &format!("{hint}\r\n\r\n{summary}"));
            self.win.set(
                PRIMARY,
                if op == 0 {
                    "Collecter…"
                } else {
                    "Rechercher"
                },
            );
            return Ok(());
        }
        let b = self
            .browser
            .as_ref()
            .ok_or("Connectez-vous d’abord à GLPI.")?;
        if self.check && b.site.home() != fixture::HOME {
            return Err(INTERRUPT);
        }
        if op == 0 {
            if self.sync_job.is_some() || self.transfer.is_some() || self.started.is_some() {
                return Err("Attendez la fin de l’échange en cours.");
            }
            if !self.check&&!self.win.confirm(&format!("{}\n\n{INSTRUCTIONS}\n\nRemplacer la collecte précédente et lancer la lecture ?",b.site.home())){return Err("Collecte annulée.")}
            let mut session = Session::new();
            session.revision = Some(b.current().ok_or(INTERRUPT)?);
            if session.role == Role::User {
                return Err(PROFILE);
            }
            self.collection = Some(session);
            self.publication = None;
            self.view = None;
            self.generation = None;
            self.plan = None;
            self.win.set(SECOND, "Arrêter");
            self.win.set(OUTPUT, "Préparation de la lecture…");
            self.win
                .status("Lecture en cours. Arrêter ferme la session privée.");
        } else {
            let session = self
                .collection
                .as_ref()
                .ok_or("Lancez une collecte dans cette session.")?;
            if session.role != policy::profile().active() || session.revision != b.current() {
                self.collection = None;
                return Err(INTERRUPT);
            }
            let output =
                session
                    .run
                    .search(Query::parse(&self.win.get(ENTRY), op == 2, op == 3)?)?;
            self.win.set(OUTPUT, &output);
            self.win
                .status("Recherche locale dans la collecte de cette session.");
        }
        Ok(())
    }
}
