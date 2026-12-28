//! Single-STA collection. Each navigation is followed by a fresh check of the
//! requested address, the Windows role and the DOM's ticket identity.
use super::*;
use crate::{
    conversations::Query,
    harvest::{Run, Step},
    read::Scan,
};
use crate::{harvest::selection, signals};
use glpi_pilot::ticket::treatment::Section;
pub(super) const CHOICES: &[&str] = &[
    "Collecter titres et conversations",
    "Chercher un symptôme",
    "Chercher dans les suivis",
    "Statistiques par statut et date",
    "Indicateurs de la collecte",
    "Alertes • régler ou retirer une règle",
    "Alertes • évaluer ce relevé",
    "Alertes • prendre en compte",
    "Alertes • reporter",
    "Alertes • résoudre",
    "Alertes • consulter les tickets",
    "Alertes • règles et incidents",
    "Effectifs • sites et inventaire",
    "Effectifs • saisir ou modifier",
    "Effectifs • retirer",
    "Effectifs • prévisualiser et importer",
    "Effectifs • exporter",
    "Effectifs • tickets pour 100",
    "Requêtes • bibliothèque",
    "Requêtes • définition et résultats",
    "Requêtes • champs disponibles",
    "Requêtes • enregistrer",
    "Requêtes • supprimer",
    "Requêtes • exporter le pack",
    "Requêtes • prévisualiser et importer",
    "Requêtes • exporter les résultats",
    "Requêtes • ajouter au tableau",
    "Tableaux • catalogue",
    "Tableaux • afficher",
    "Tableaux • créer",
    "Tableaux • activer ou renommer",
    "Tableaux • annuler",
    "Tableaux • rétablir",
    "Tableaux • importer et remplacer",
    "Tableaux • importer et ajouter",
    "Tableaux • exporter",
    "Présentation • composition",
    "Présentation • importer ou retirer",
    "Présentation • ajouter une diapositive",
    "Tableaux • retirer un indicateur",
    "Tableaux • ajouter une cohorte",
    "Requêtes • aperçu",
    "Historique • conserver le relevé",
    "Historique • liste de session",
    "Historique • ouvrir en lecture",
    "Historique • épingler ou libérer",
    "Historique • comparer",
    "Historique • changements",
    "Historique • tickets absents",
    "Historique • retrouver un ticket",
    "Historique • tendances des statuts",
    "Historique • mouvements",
    "Historique • lignes d’une cohorte",
    "Historique • exporter en CSV",
    "Historique • transferts",
    "Historique • tickets du transfert",
    "Collecter les titres seuls",
    "Sélection • colonnes et valeurs",
    "Sélection • prévisualiser",
    "Sélection • liste des tickets",
    "Sélection • lire les conversations",
    "Collecte • bilan et solutions",
    "Collecte • journal de lecture",
    "Sélection • fiches restantes",
    "Relevé • parcourir et chercher",
    "Relevé • détail de cellule",
    "Relevé • colonnes affichées",
    "Relevé • qualité des données",
    "Relevé • gérer le panier",
    "Relevé • afficher le panier",
    "Relevé • enregistrer une vue",
    "Relevé • consulter les vues",
    "Relevé • supprimer une vue",
    "Relevé • vérifier les en-têtes",
    "Relevé • exporter en CSV",
    "Relevé • exporter le panier",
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
    selection: Option<selection::Plan>,
    sequence: u64,
    history: crate::history::History,
    captured: u64,
    day: String,
    sample: Option<signals::Sample>,
    board: signals::Board,
    schema: Option<Vec<String>>,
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
    fn confirmed(&self) -> bool {
        let Some(scope) = self.scope.as_ref() else {
            return false;
        };
        let has = |names: [&str; 2]| {
            let mut values = scope
                .iter()
                .filter(|[name, _]| names.contains(&name.as_str()))
                .map(|[_, s]| s);
            values.next().is_some_and(|first| {
                !first.is_empty()
                    && first.bytes().all(|c| c.is_ascii_digit())
                    && values.all(|next| next == first)
            })
        };
        has(["active_entity", "entities_id"]) && has(["newprofile", "profiles_id"])
    }
    fn new() -> Self {
        let now = Instant::now();
        Self {
            run: Run::default(),
            selection: None,
            sequence: 1,
            history: crate::history::History::default(),
            captured: 0,
            day: String::new(),
            sample: None,
            board: signals::Board::default(),
            schema: None,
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
                        if self.schema.as_ref().is_some_and(|s| *s != table.columns) {
                            return Err("Les colonnes ont changé. Relancez une nouvelle série.");
                        }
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
            s.day = metrics::day();
            s.captured = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map(|d| d.as_millis() as u64)
                .unwrap_or_default();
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
            let hint = match op {
                0 => INSTRUCTIONS,
                1..=3 => FILTER_HELP,
                5 => signals::RULE_HELP,
                7..=10 => signals::ACTION_HELP,
                64.. => crate::harvest::records::help(op),
                56.. => selection::help(op),
                12..=55 => metrics::help(op),
                _ => signals::HELP,
            };
            self.win.set(OUTPUT, &format!("{hint}\r\n\r\n{summary}"));
            self.win.set(
                PRIMARY,
                match op {
                    0 | 56 => "Collecter…",
                    58 => "Prévisualiser",
                    60 => "Lire…",
                    57 | 59 | 61..=65 | 67 | 69 | 71 => "Afficher",
                    1..=3 => "Rechercher",
                    4 | 10 | 11 | 12 | 17..=20 | 27 | 28 | 36 | 41 | 43 | 44 | 46..=52 => {
                        "Afficher"
                    }
                    6 => "Évaluer",
                    _ => "Appliquer",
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
        if op == 0 || op == 56 {
            if self.sync_job.is_some() || self.transfer.is_some() || self.started.is_some() {
                return Err("Attendez la fin de l’échange en cours.");
            }
            let instructions = if op == 56 {
                selection::help(56)
            } else {
                INSTRUCTIONS
            };
            if !self.check&&!self.win.confirm(&format!("{}\n\n{instructions}\n\nRelancer la lecture ? Les alertes et les relevés mémorisés restent disponibles si le profil, l’entité et les colonnes sont inchangés.",b.site.home())){return Err("Collecte annulée.")}
            let mut session = Session::new();
            if op == 56 {
                session.run.titles_only()
            }
            session.revision = Some(b.current().ok_or(INTERRUPT)?);
            if session.role == Role::User {
                return Err(PROFILE);
            }
            if let Some(old) = self.collection.take()
                && old.role == session.role
                && old.revision == session.revision
                && old.run.step() == Step::Done
                && old.confirmed()
            {
                session.board = old.board;
                session.history = old.history;
                session.scope = old.scope;
                session.schema = Some(old.run.schema());
                session.sequence = old.sequence.checked_add(1).ok_or(INTERRUPT)?;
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
                .as_mut()
                .ok_or("Lancez une collecte dans cette session.")?;
            if session.role != policy::profile().active() || session.revision != b.current() {
                self.collection = None;
                return Err(INTERRUPT);
            }
            if (56..=63).contains(&op) {
                if !session.confirmed() || session.role == Role::User || policy::blocked() {
                    return Err(PROFILE);
                }
                let text = self.win.get(ENTRY);
                let input = text.trim();
                let out = match op {
                    57 => session.run.catalog(input)?,
                    58 => {
                        // A failed preview must never leave the previous selection actionable.
                        session.selection = None;
                        let p = session.run.plan(input)?;
                        let out = session.run.preview(&p, 0, false);
                        session.selection = Some(p);
                        out
                    }
                    59 | 63 => {
                        let start = if input.is_empty() {
                            0
                        } else {
                            input.parse().map_err(|_| "Décalage entier attendu.")?
                        };
                        session.run.preview(
                            session
                                .selection
                                .as_ref()
                                .ok_or("Prévisualisez une sélection.")?,
                            start,
                            op == 63,
                        )
                    }
                    60 => {
                        if self.sync_job.is_some()
                            || self.transfer.is_some()
                            || self.started.is_some()
                        {
                            return Err("Attendez la fin de l’échange en cours.");
                        }
                        let prompt = session.run.confirm_plan(session.selection.as_ref())?;
                        if !self.check && !self.win.confirm(&prompt) {
                            return Err("Lecture annulée.");
                        }
                        if policy::blocked()
                            || session.role != policy::profile().active()
                            || b.current() != session.revision
                        {
                            return Err(INTERRUPT);
                        }
                        session.run.start_plan(session.selection.as_ref())?;
                        session.phase = Action::Navigate;
                        session.due = Instant::now();
                        session.deadline = session.due + Duration::from_secs(30);
                        self.win.set(SECOND, "Arrêter");
                        self.win.set(OUTPUT, "Lecture de la sélection…");
                        return Ok(());
                    }
                    61 => session.run.reception(),
                    62 => session.run.events(),
                    _ => return Err(INTERRUPT),
                };
                self.win.set(OUTPUT, &out);
                self.win
                    .status("Périmètre du relevé contrôlé. Aucune modification dans GLPI.");
                return Ok(());
            }
            if op >= 4 {
                if session.sample.is_none() {
                    session.sample =
                        Some(session.run.sample(session.sequence, session.confirmed())?)
                }
                let sample = session.sample.as_ref().ok_or(INTERRUPT)?;
                if op >= 12 {
                    if !session.confirmed() || session.role == Role::User {
                        return Err(PROFILE);
                    }
                    let context = metrics::Context {
                        win: &self.win,
                        browser: b,
                        check: self.check,
                        role: session.role,
                        scope: session.scope.as_deref().ok_or(INTERRUPT)?,
                        run: &session.run,
                        sample,
                        day: &session.day,
                    };
                    let input = self.win.get(ENTRY);
                    let out = if (42..=55).contains(&op) {
                        context.history(
                            &mut session.history,
                            session.sequence,
                            session.captured,
                            op,
                            &input,
                        )?
                    } else {
                        context.command(op, &input)?
                    };
                    self.win.set(OUTPUT, &out);
                    self.win.status(
                        "Statistiques personnelles de ce contexte. Aucune écriture dans GLPI.",
                    );
                    return Ok(());
                }
                let now = std::time::SystemTime::now()
                    .duration_since(std::time::UNIX_EPOCH)
                    .map_err(|_| INTERRUPT)?
                    .as_secs();
                let output =
                    session
                        .board
                        .command(session.role, sample, op, &self.win.get(ENTRY), now)?;
                self.win.set(OUTPUT, &output);
                self.win
                    .status("Alertes locales de la collecte entière. Aucune écriture dans GLPI.");
                return Ok(());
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
