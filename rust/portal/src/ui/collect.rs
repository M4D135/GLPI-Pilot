//! Single-STA collection. Each navigation is followed by a fresh check of the
//! requested address, the Windows role and the DOM's ticket identity.
mod capture;
pub(super) mod live;
mod planning;
use super::*;
use crate::workspace::operations::{self, State};
use crate::{
    conversations::Query,
    harvest::{Run, Step},
    read::Scan,
};
use crate::{harvest::selection, signals};
use glpi_pilot::ticket::treatment::Section;
pub(super) use planning::Watch;
pub(super) const REPORTS: &[&str] = &[
    "Rapport de réunion • prévisualiser",
    "Rapport de réunion • exporter en HTML",
    "Rapport de réunion • exporter en CSV",
];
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
    "Métier • bilan et météo",
    "Métier • sélection enregistrée",
    "Métier • mémoriser la sélection",
    "Métier • réglages et indicateurs",
    "Métier • choisir les indicateurs",
    "Métier • réinitialiser la vue",
    "Métier • copier vers mes tableaux",
    "Métier • régler les seuils",
    "Métier • retirer les seuils",
    "Métier • copier les numéros",
    "Métier • tester une sélection",
    "Navigateur • afficher GLPI",
    "Navigateur • masquer GLPI",
    "Navigateur • page active",
    "Navigateur • inspecter la liste",
    "Navigateur • choisir le tableau",
    "Navigateur • relire uniquement ce tableau",
    "Planification • lancer la recette…",
    "Planification • surveiller ce relevé…",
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
    capture: Option<capture::Capture>,
    log: Option<operations::Log>,
    recipe: Option<crate::workspace::automation::Policy>,
    material: crate::workspace::field::Editor,
    enrichment: Option<crate::workspace::enrichment::Batch>,
    relay: live::Relay,
    run: Run,
    limits: Option<crate::workspace::sources::Limits>,
    pages: usize,
    selection: Option<selection::Plan>,
    tours: crate::harvest::tours::Desk,
    sequence: u64,
    history: crate::history::History,
    captured: u64,
    day: String,
    sample: Option<signals::Sample>,
    board: signals::storage::Tracker,
    signal_id: u64,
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
    pub(super) fn dirty(&self) -> bool {
        self.tours.dirty() || self.material.dirty()
    }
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
            log: None,
            recipe: None,
            material: Default::default(),
            enrichment: None,
            relay: Default::default(),
            capture: None,
            run: Run::default(),
            limits: None,
            pages: 0,
            selection: None,
            tours: Default::default(),
            sequence: 1,
            history: crate::history::History::default(),
            captured: 0,
            day: String::new(),
            sample: None,
            board: signals::storage::Tracker::default(),
            signal_id: 0,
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
                ..
            } => {
                if let Some(prior) = &self.scope {
                    if *prior != scope {
                        return Err("L’entité ou le profil GLPI a changé pendant la collecte.");
                    }
                } else {
                    self.scope = Some(scope)
                }
                match self.run.step() {
                    Step::Index(start) => {
                        let table = view.table.ok_or(INTERRUPT)?;
                        if let Some(cap) = self.limits {
                            self.pages = if start == 0 { 1 } else { self.pages + 1 };
                            cap.check(self.pages, start as usize + table.rows.len(), total, more)?;
                        }
                        if self.schema.as_ref().is_some_and(|s| *s != table.columns) {
                            return Err("Les colonnes ont changé. Relancez une nouvelle série.");
                        }
                        self.run.page(&table.columns, &table.rows, total, more)?;
                        if let Some(grid) = &mut self.capture {
                            grid.page(start as usize, table.rows, total, more)?;
                        }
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
                        if let Some(batch) = &mut self.enrichment {
                            batch.observe(id, &self.fields, limited || self.limited)?;
                        }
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
        let address = self.address(&b.site);
        if let Some((phase, scan)) = self.next_scan(b, &address)? {
            self.accept(phase, scan)?;
        }
        Ok(())
    }
    fn next_scan(
        &mut self,
        b: &Browser,
        address: &str,
    ) -> std::result::Result<Option<(&'static str, Scan)>, &'static str> {
        self.scan_in_view(b, address, None)
    }
    fn scan_in_view(
        &mut self,
        b: &Browser,
        address: &str,
        workplace: Option<&serde_json::Value>,
    ) -> std::result::Result<Option<(&'static str, Scan)>, &'static str> {
        let role = policy::profile().active();
        if role == Role::User || role != self.role {
            return Err(PROFILE);
        }
        let now = Instant::now();
        if now > self.deadline {
            return Err(operations::TIMEOUT);
        }
        match b.take() {
            Some(Notice::Clear(
                "Chargement…" | "Chargement du portail…" | crate::browser::CHANGED,
            )) if matches!(self.phase, Action::Loading) => return Ok(None),
            Some(Notice::Clear(reason)) => return Err(reason),
            Some(Notice::Loaded(_)) if matches!(self.phase, Action::Loading) && b.at(address) => {
                self.phase = Action::Read("landing");
                self.due = now + Duration::from_millis(400);
                self.revision = b.current();
            }
            Some(Notice::Scanned(scan)) if b.at(address) => {
                let Action::Reading(phase) = self.phase else {
                    return Err(INTERRUPT);
                };
                self.revision = b.current();
                return Ok(Some((phase, *scan)));
            }
            Some(_) => return Err(INTERRUPT),
            None if now >= self.due => match self.phase {
                Action::Navigate => {
                    if self.revision.is_none() || self.revision != b.current() {
                        return Err(INTERRUPT);
                    }
                    b.go(address).map_err(|_| INTERRUPT)?;
                    self.phase = Action::Loading
                }
                Action::Read(phase) => {
                    if !b.at(address) || self.revision != b.current() {
                        return Err(INTERRUPT);
                    }
                    let requested = match (workplace.is_some(), phase) {
                        (false, p) => p,
                        (true, "landing") => "private-landing",
                        (true, "open") => "private-open",
                        (true, "wait") => "private-wait",
                        _ => return Err(INTERRUPT),
                    };
                    b.read_panel(requested, workplace).map_err(|_| INTERRUPT)?;
                    self.phase = Action::Reading(phase)
                }
                _ => (),
            },
            None => (),
        }
        Ok(None)
    }
}

impl App {
    pub(super) fn cancel_read(&mut self) {
        let journal = self.collection.as_mut().and_then(|s| s.log.take());
        self.disconnect();
        self.win
            .status(match journal.map(|j| j.finish(State::Cancelled, None)) {
                Some(Ok(())) => "Collecte arrêtée. Session fermée.",
                _ => operations::UNSAVED,
            });
    }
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
            let logged = s.log.take().is_some_and(|j| {
                j.finish(
                    if message == PROFILE {
                        State::Denied
                    } else {
                        State::error(message)
                    },
                    None,
                )
                .is_ok()
            });
            self.disconnect();
            self.win
                .status(if logged { message } else { operations::UNSAVED });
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
            if s.signal_id == 0 {
                s.signal_id = s.captured;
            }
            self.win.set(SECOND, "Effacer");
            self.win
                .status("Liste contrôlée. Choisissez une recherche ou les statistiques.");
            let log = s.log.take();
            let count = s.run.entries().len();
            let mut state =
                if s.confirmed() && count > 0 && !s.run.entries().iter().any(|e| e.limited) {
                    State::Collected
                } else {
                    State::Review
                };
            if let Err(message) = self.finish_read() {
                self.watch = None;
                self.win.set(OUTPUT, message);
                self.win.status(message);
                state = State::Review;
            }
            if log.is_none_or(|j| j.finish(state, Some(count)).is_err()) {
                self.watch = None;
                self.win.status(operations::UNSAVED);
            }
        }
    }
    pub(super) fn agenda_source(
        &self,
        home: &str,
    ) -> std::result::Result<(&Run, u64, u64), &'static str> {
        let b = self.browser.as_ref().ok_or(INTERRUPT)?;
        let s = self.collection.as_ref().ok_or(INTERRUPT)?;
        let revision = s.revision.ok_or(INTERRUPT)?;
        if policy::blocked()
            || s.role == Role::User
            || s.role != policy::profile().active()
            || !s.confirmed()
            || s.run.step() != Step::Done
            || b.site.home() != home
            || b.current() != Some(revision)
            || self.sync_job.is_some()
            || self.transfer.is_some()
            || self.started.is_some()
        {
            return Err(INTERRUPT);
        }
        Ok((&s.run, revision, s.sequence))
    }
    pub(super) fn identity_source(
        &self,
        home: &str,
    ) -> crate::team::Result<(&Run, u64, u64, String)> {
        let (run, revision, sequence) = self.agenda_source(home)?;
        let s = self.collection.as_ref().ok_or(INTERRUPT)?;
        let key = crate::analytics::scope(home, s.role, s.scope.as_deref().ok_or(INTERRUPT)?)?;
        Ok((run, revision, sequence, key))
    }
    pub(super) fn dispatch_command(&self, cmd: usize) -> std::result::Result<(), &'static str> {
        use crate::{
            analytics::{STALE, scope},
            harvest::dispatch,
            team,
            workspace::Store,
        };
        let win = &self.win;
        let op = if cmd == SECOND {
            0
        } else {
            win.selected(OPTION)
        };
        if !matches!(cmd, PRIMARY | SECOND) {
            win.set(OUTPUT, dispatch::help(op));
            win.set(
                PRIMARY,
                match op {
                    7 | 14 => "Exporter…",
                    1 | 3 | 9 | 10 | 11 | 13 => "Enregistrer…",
                    _ => "Afficher",
                },
            );
            win.status("Répartition locale. Commencez par un relevé avec les techniciens.");
            return Ok(());
        }
        let b = self.browser.as_ref().ok_or(INTERRUPT)?;
        let home = b.site.home();
        let (run, revision, sequence) = self.agenda_source(home)?;
        let session = self.collection.as_ref().ok_or(INTERRUPT)?;
        let role = session.role;
        let key = scope(home, role, session.scope.as_deref().ok_or(STALE)?)?;
        let open = || {
            let (_, page, seq) = self.agenda_source(home)?;
            if revision != page || sequence != seq || self.check && home != fixture::HOME {
                return Err(STALE);
            }
            Store::open(&work::local(self.check)?, home, role)
        };
        let before = open()?.dispatch(role, &key)?;
        let input = win.get(ENTRY);
        let mut next = before.clone();
        let dispatch::Outcome {
            report,
            form,
            export,
        } = if op >= 15 {
            let personal = if matches!(op, 16 | 17) {
                crate::desk::day_items(home, self.check)?
            } else {
                Default::default()
            };
            let now = std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .map_err(|_| STALE)?
                .as_secs() as i64;
            if matches!(op, 15..=17) {
                let roster = open()?.identity_roster(role)?;
                next.with_agenda(roster.personal().ok()).daily(
                    run,
                    op,
                    input.trim(),
                    &session.day,
                    &personal,
                    now,
                )?
            } else {
                next.daily(run, op, input.trim(), &session.day, &personal, now)?
            }
        } else {
            next.command(run, op, input.trim())?
        };
        let changed = before != next;
        let exporting = export.is_some();
        if changed || exporting {
            let action = if let Some((file, _)) = &export {
                metrics::file_path(file, "csv")?;
                format!("Exporter en clair vers un nouveau fichier ?\n{file}")
            } else {
                "Enregistrer ces changements sur ce poste ?".into()
            };
            let prompt = format!("{action}\n{}\n{}", dispatch::CHOICES[op], report);
            if self.check
                || prompt.len() > 4600
                || prompt
                    .chars()
                    .any(|c| matches!(c,'\0'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
                || !win.confirm(&prompt)
            {
                return Err("Opération annulée. Aucune modification.");
            }
        }
        let store = open()?;
        if store.dispatch(role, &key)? != before
            || win.get(ENTRY) != input
            || win.selected(PANEL) != DISPATCH
            || cmd == PRIMARY && win.selected(OPTION) != op
        {
            return Err(STALE);
        }
        if let Some((file, bytes)) = export {
            team::write(metrics::file_path(&file, "csv")?, &bytes, false)?
        } else if changed {
            store.save_dispatch(role, &before, next)?
        }
        if let Some(value) = form {
            win.set(ENTRY, &value)
        }
        win.set(OUTPUT, &report);
        win.status(if exporting {
            "CSV enregistré sur ce poste."
        } else if changed {
            "Enregistré localement. Actualisez l’état pour la nouvelle révision."
        } else {
            "Répartition locale. Aucune écriture GLPI."
        });
        Ok(())
    }
    pub(super) fn tour_command(&mut self, cmd: usize) -> std::result::Result<(), &'static str> {
        use crate::{
            analytics::{STALE, scope},
            harvest::tours,
            team,
            workspace::Store,
        };
        let win = &self.win;
        let op = if cmd == SECOND {
            0
        } else {
            win.selected(OPTION)
        };
        if !matches!(cmd, PRIMARY | SECOND) {
            win.set(OUTPUT, tours::help(op));
            win.set(
                PRIMARY,
                match op {
                    0..=2 | 8 | 12..=14 | 16 | 18 | 23 | 24 | 30 => "Afficher",
                    19 => "Enregistrer…",
                    25 | 29 | 33 | 34 => "Exporter…",
                    _ => "Appliquer",
                },
            );
            win.status("Tournées locales. Commencez par Collecte et conversations.");
            return Ok(());
        }
        let b = self
            .browser
            .as_ref()
            .ok_or("Connectez-vous et terminez un relevé de tickets.")?;
        let session = self
            .collection
            .as_mut()
            .ok_or("Lancez une collecte des titres ou des conversations.")?;
        if self.check && b.site.home() != fixture::HOME
            || !session.confirmed()
            || session.run.step() != Step::Done
            || session.role == Role::User
            || self.sync_job.is_some()
            || self.transfer.is_some()
            || self.started.is_some()
        {
            return Err(INTERRUPT);
        }
        let role = session.role;
        let revision = session.revision.ok_or(STALE)?;
        let key = scope(b.site.home(), role, session.scope.as_deref().ok_or(STALE)?)?;
        let open = || {
            if policy::blocked()
                || policy::profile().active() != role
                || b.current() != Some(revision)
            {
                return Err(STALE);
            }
            Store::open(&work::local(self.check)?, b.site.home(), role)
        };
        let mut store = open()?;
        if op == 36 {
            let atlas = store.atlas().clone();
            let report = session.tours.check_agenda(
                &session.run,
                &atlas,
                store.cache()?,
                win.get(ENTRY).trim(),
            )?;
            if policy::blocked()
                || policy::profile().active() != role
                || b.current() != Some(revision)
            {
                return Err(STALE);
            }
            win.set(OUTPUT, &report);
            win.status("Agenda local contrôlé. Aucune réservation.");
            return Ok(());
        }
        let before = store.tours(role, &key)?;
        if op == 37 {
            let input = win.get(ENTRY);
            let change = before.contribution(
                &key,
                b.site.home(),
                &session.run,
                store.atlas(),
                input.trim(),
            )?;
            let report = change.item.tour_summary()?;
            let destination = store.destination();
            let identity = store.cache()?.identity.clone();
            let atlas = store.atlas().clone();
            drop(store);
            let prompt = format!(
                "Préparer cette contribution pour {destination} ?\nLes numéros, empreintes, étapes et affectations seront partagés.\n{}\n{}",
                change.item.body,
                report.lines().take(6).collect::<Vec<_>>().join("\n")
            );
            if self.check
                || prompt.len() > 4600
                || prompt
                    .chars()
                    .any(|c| matches!(c,'\0'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
                || !win.confirm(&prompt)
            {
                return Err("Partage annulé.");
            }
            let mut store = open()?;
            if store.tours(role, &key)? != before
                || store.atlas() != &atlas
                || store.destination() != destination
                || store.cache()?.identity != identity
                || win.selected(PANEL) != TOURS
                || win.selected(OPTION) != op
                || win.get(ENTRY) != input
            {
                return Err(STALE);
            }
            store.cache()?.stage(change)?;
            store.save(role, false)?;
            win.set(OUTPUT, &report);
            win.status("Tournée en attente. Choisissez Publier et recevoir dans Équipe.");
            return Ok(());
        }
        let atlas = store.atlas().clone();
        drop(store);
        let mut next = before.clone();
        let mut desk = session.tours.clone();
        let input = win.get(ENTRY);
        let tours::Outcome {
            report,
            export,
            confirm,
        } = desk.command(
            &session.run,
            &atlas,
            &mut next,
            op,
            input.trim(),
            &metrics::day(),
        )?;
        let changed = next != before;
        let exporting = export.is_some();
        let ext = match op {
            33 => "ics",
            34 => "html",
            _ => "csv",
        };
        if changed {
            next.validate(&key)?;
            desk.advance(before.revision)?
        }
        if changed || exporting || confirm && !(self.check && op == 32) {
            let action = if let Some((file, _)) = &export {
                metrics::file_path(file, ext)?;
                format!("Exporter en clair vers un nouveau fichier ?\n{file}")
            } else if changed {
                "Confirmer la modification enregistrée sur ce poste ?".into()
            } else {
                "Confirmer la modification du brouillon local ?".into()
            };
            let prompt = format!(
                "{action}\n{}\n{}",
                tours::CHOICES[op],
                report.lines().take(10).collect::<Vec<_>>().join("\n")
            );
            if self.check
                || prompt.len() > 4600
                || prompt
                    .chars()
                    .any(|c| matches!(c,'\0'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
                || !win.confirm(&prompt)
            {
                return Err("Opération annulée. Aucune modification.");
            }
        }
        let store = open()?;
        if store.atlas() != &atlas
            || store.tours(role, &key)? != before
            || win.get(ENTRY) != input
            || win.selected(PANEL) != TOURS
        {
            return Err(STALE);
        }
        if let Some((file, bytes)) = export {
            team::write(metrics::file_path(&file, ext)?, &bytes, false)?;
        } else if changed {
            store.save_tours(role, &before, next)?
        }
        session.tours = desk;
        win.set(OUTPUT, &report);
        win.status(if exporting {
            "Fichier enregistré sur ce poste."
        } else if session.tours.dirty() {
            "Brouillon modifié. Enregistrez avant de quitter le relevé."
        } else {
            "Planning local. Aucune réservation ni écriture GLPI."
        });
        Ok(())
    }
    fn field_command(&mut self, op: usize) -> crate::team::Result<()> {
        use crate::workspace::{Store, field};
        let browser = self.browser.as_ref().ok_or(INTERRUPT)?;
        let home = browser.site.home();
        let (_, revision, _) = self.agenda_source(home)?;
        let s = self.collection.as_mut().ok_or(INTERRUPT)?;
        let role = s.role;
        let key = crate::analytics::scope(home, role, s.scope.as_deref().ok_or(INTERRUPT)?)?;
        let win = &self.win;
        let raw = win.get(ENTRY);
        let input = raw.trim();
        let guard = || {
            !policy::blocked()
                && policy::profile().active() == role
                && browser.current() == Some(revision)
                && win.selected(PANEL) == COLLECT
                && win.selected(OPTION) == op
                && win.get(ENTRY) == raw
        };
        let open = || {
            if !guard() {
                return Err(field::STALE);
            }
            Store::open(&work::local(self.check)?, home, role)
        };
        let before = open()?.field(role, &key)?;
        if op == 107 {
            let report = s.material.sheet(&before)?;
            let choice = files::Selection::Material.path(win, input, self.check)?;
            if !guard() {
                return Err(field::STALE);
            }
            let input = choice.as_str();
            let path = metrics::file_path(input, "html")?;
            if self.check||!win.confirm(&format!("Créer les fiches HTML privées sur ce poste ? Le document contient des titres et notes d’intervention en clair.\n{input}")){return Err("Export annulé.")}
            let store = open()?;
            if store.field(role, &key)? != before {
                return Err(field::STALE);
            }
            crate::team::write_checked(path, report.html.as_bytes(), false, || {
                if guard() && s.material.sheet(&before).is_ok() {
                    Ok(())
                } else {
                    Err(field::STALE)
                }
            })?;
            win.set(OUTPUT, "Fiches exportées. Aucune impression lancée.");
            win.set(ENTRY, "");
            return Ok(());
        }
        if op == 101
            && s.material.dirty()
            && !self.check
            && !win.confirm("Fermer le brouillon de matériel sans enregistrer ?")
        {
            return Err("Brouillon conservé.");
        }
        if !guard() {
            return Err(field::STALE);
        }
        let action = s
            .material
            .command(&browser.site, &s.run, &before, op, input)?;
        if let Some(next) = action.change {
            let prompt = action.prompt.ok_or(field::STALE)?;
            if !self.check && !win.confirm(&prompt) {
                return Err("Enregistrement annulé.");
            }
            open()?.save_field(role, &before, &next, guard)?;
            s.material.saved(op);
        }
        if !guard() {
            return Err(field::STALE);
        }
        if let Some(form) = action.form {
            if form.encode_utf16().count() > 262144 {
                return Err("Catalogue trop volumineux pour la zone de modification.");
            }
            win.set(ENTRY, &form);
        } else {
            win.set(ENTRY, "")
        }
        win.set(OUTPUT, &action.text);
        win.status(if s.material.dirty() {
            "Brouillon matériel ouvert • enregistrer avant de quitter."
        } else {
            "Préparation locale • aucun changement dans GLPI ou le stock."
        });
        Ok(())
    }
    fn queue_command(&mut self, op: usize) -> crate::team::Result<()> {
        use crate::workspace::{Store, enrichment as q};
        let b = self.browser.as_ref().ok_or(INTERRUPT)?;
        let home = b.site.home();
        let (run, revision, _, scope) = self.identity_source(home)?;
        let role = policy::profile().active();
        let check = || {
            if !policy::blocked()
                && policy::profile().active() == role
                && b.current() == Some(revision)
            {
                Ok(())
            } else {
                Err(INTERRUPT)
            }
        };
        let base = work::local(self.check)?;
        let open = || Store::open(&base, home, role);
        let before = open()?.enrichment(role, &scope)?;
        let text = self.win.get(ENTRY);
        let value = text.trim();
        let report = match op {
            120 | 122 => {
                let next = if op == 120 {
                    before.prepare(value, run)?
                } else {
                    before.edit(value)?
                };
                let msg = if op == 120 {
                    "Remplacer la file et ses résultats par cette sélection chiffrée sur le poste ?"
                } else if value.ends_with(";réinitialiser") {
                    "Confirmez la réinitialisation des résultats de la file."
                } else {
                    "Enregistrer ces changements dans la file de lecture ?"
                };
                if !self.check
                    && !self.win.confirm(&format!(
                        "{msg}\n{}\n{}",
                        home,
                        next.report(0)?.lines().next().unwrap_or_default()
                    ))
                {
                    return Err("Modification annulée.");
                }
                check()?;
                open()?
                    .save_enrichment(role, &before, next, check)?
                    .report(0)?
            }
            121 => before.report(if value.is_empty() {
                0
            } else {
                value.parse().map_err(|_| q::hint(121))?
            })?,
            123 => {
                let batch = before.start(value, run)?;
                let plan = run.targeted(&batch.ids)?;
                let prompt = run.confirm_plan(Some(&plan))?;
                if !self.check&&!self.win.confirm(&format!("{prompt}\nLes résultats seront enregistrés sur le poste après relecture de la liste.")){return Err("Lecture annulée.")}
                check()?;
                if open()?.enrichment(role, &scope)? != before {
                    return Err(INTERRUPT);
                }
                let log = operations::Log::open(&base, home, role)?.start()?;
                let s = self.collection.as_mut().ok_or(INTERRUPT)?;
                if let Err(message) = s.run.start_plan(Some(&plan)) {
                    log.finish(State::Invalid, None)?;
                    return Err(message);
                }
                s.enrichment = Some(batch);
                s.log = Some(log);
                s.phase = Action::Navigate;
                s.due = Instant::now();
                s.deadline = s.due + Duration::from_secs(30);
                self.win.set(SECOND, "Arrêter");
                self.win.set(OUTPUT, "Lecture de la file…");
                return Ok(());
            }
            124 => {
                let id = before.member(value)?;
                if !run.entries().iter().any(|e| e.id == id) {
                    return Err(INTERRUPT);
                }
                if self.check||!self.win.confirm(&format!("Conserver la référence #{id} de {home} dans les dossiers privés, sans remplacer une copie existante ?")){return Err("Conservation annulée.")}
                check()?;
                let store = open()?;
                if store.enrichment(role, &scope)? != before {
                    return Err(INTERRUPT);
                }
                desk::library(home, self.check, Some((id, Edit::Remember)), |_| {
                    format!("Ticket #{id} • référence conservée dans les dossiers privés.")
                })?
            }
            _ => return Err(INTERRUPT),
        };
        check()?;
        self.win.set(OUTPUT, &report);
        self.win
            .status("File locale de cette collecte. Aucune écriture GLPI.");
        Ok(())
    }
    fn object_command(&self, op: usize) -> crate::team::Result<()> {
        use crate::workspace::{Store, objects as obj};
        let b = self.browser.as_ref().ok_or(INTERRUPT)?;
        let revision = b.current().ok_or(INTERRUPT)?;
        let role = policy::profile().active();
        crate::workspace::require(role, false)?;
        if self.check && b.site.home() != fixture::HOME {
            return Err(INTERRUPT);
        }
        let scope = obj::context(b)?;
        let check = || {
            if b.current() != Some(revision)
                || policy::profile().active() != role
                || policy::blocked()
                || obj::context(b)? != scope
            {
                return Err(INTERRUPT);
            }
            Ok(())
        };
        let text = self.win.get(ENTRY);
        let input = text.trim();
        let (key, arg) = input.split_once(';').unwrap_or((input, ""));
        if op == 114 {
            let modules = obj::catalog(b)?;
            check()?;
            if modules.is_empty() {
                return Err("Aucun module reconnu dans le menu actif.");
            }
            self.win.set(
                OUTPUT,
                &modules
                    .iter()
                    .map(|(key, label)| format!("{key} • {label}"))
                    .collect::<Vec<_>>()
                    .join("\r\n"),
            );
            self.win.status("Modules de la page actuelle.");
            return Ok(());
        }
        if op == 115 {
            let target = obj::target(&b.site, key, arg)?;
            if self.collection.as_ref().is_some_and(Session::dirty) {
                return Err("Terminez d’abord le brouillon de la collecte.");
            }
            check()?;
            b.go(&target).map_err(|_| INTERRUPT)?;
            self.win.status("Ouverture de l’objet…");
            return Ok(());
        }
        let store = Store::open(&work::local(self.check)?, b.site.home(), role)?;
        let mut book = store.objects(role, &scope)?;
        let result = match op {
            116 => {
                if !matches!(arg, "" | "recommencer") {
                    return Err(obj::hint(op));
                }
                let page = obj::read(b, key)?;
                let restart = arg == "recommencer";
                let message = format!(
                    "{} • {key}\nConserver les colonnes affichées pour ce compte Windows ?{}",
                    b.site.home(),
                    if restart {
                        " L’archive précédente de ce module sera remplacée."
                    } else {
                        ""
                    }
                );
                if (!self.check && !self.win.confirm(&message)) || (self.check && restart) {
                    return Err("Archivage annulé.");
                }
                check()?;
                if page != obj::read(b, key)? {
                    return Err(INTERRUPT);
                }
                book.record(key, page, restart)?;
                check()?;
                store.save_objects(role, &book, &scope, check)?;
                book.status()
            }
            117 => book.status(),
            118 => book.search(input)?,
            119 => {
                let path = metrics::file_path(arg, "jsonl")?;
                let (bytes, n) = book.export(b.site.home(), key)?;
                if self.check
                    || !self.win.confirm(&format!(
                        "Exporter {n} objets de {} en clair dans un nouveau fichier ?\n{}",
                        b.site.home(),
                        path.display()
                    ))
                {
                    return Err("Export annulé.");
                }
                crate::team::write_checked(path, &bytes, false, check)?;
                format!("{n} objets exportés.")
            }
            _ => return Err(INTERRUPT),
        };
        check()?;
        self.win.set(OUTPUT, &result);
        self.win
            .status("Objets GLPI • archive locale de ce périmètre.");
        Ok(())
    }
    pub(super) fn collect_command(&mut self, cmd: usize) -> std::result::Result<(), &'static str> {
        let op = self.win.selected(OPTION);
        if (cmd == SECOND || cmd == PRIMARY && matches!(op, 0 | 56 | 93))
            && self.collection.as_ref().is_some_and(Session::dirty)
            && !self.win.confirm(
                "Abandonner le brouillon de tournée ou de préparation en quittant ce relevé ?",
            )
        {
            return Err("Brouillon conservé.");
        }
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
                93 => {
                    "Lire les titres et les conversations puis appliquer la recette enregistrée dans Sources GLPI. Seuls la qualité, les alertes et l’archivage en mémoire sont disponibles après extraction."
                }
                94 => {
                    "Terminez une collecte puis activez les horaires de Sources GLPI dans ce volet. Les départs attendent la fin des heures silencieuses et le retour au premier plan. Une autre commande suspend la surveillance."
                }
                95..=108 | 128..=130 => crate::workspace::field::help(op),
                109..=111 => signals::storage::hint(op),
                112 | 113 => crate::history::matching::hint(op),
                114..=119 => crate::workspace::objects::hint(op),
                120..=124 => crate::workspace::enrichment::hint(op),
                131..=138 => live::hint(op),
                125..=127 => metrics::help(op),
                87..=92 => navigation::hint(op),
                76.. => crate::analytics::business::help(op),
                64.. => crate::harvest::records::help(op),
                56.. => selection::help(op),
                12..=55 => metrics::help(op),
                _ => signals::HELP,
            };
            self.win.set(OUTPUT, &format!("{hint}\r\n\r\n{summary}"));
            self.win.set(
                PRIMARY,
                match op {
                    131 => "Vérifier",
                    132 => "Chercher",
                    133 => "Rédiger…",
                    134 => "Ouvrir…",
                    135 => "Reprendre…",
                    136 => "Oublier…",
                    137 => "Vérifier…",
                    138 => "Chercher",
                    125 => "Prévisualiser",
                    126 | 127 => "Exporter…",
                    120 => "Préparer…",
                    121 => "Afficher",
                    122 => "Modifier…",
                    123 => "Lire…",
                    124 => "Conserver…",
                    114 | 117 => "Afficher",
                    115 => "Ouvrir",
                    116 => "Archiver…",
                    118 => "Rechercher",
                    119 => "Exporter…",
                    95 | 102 | 104..=106 | 111..=113 | 128 => "Afficher",
                    129 | 130 => "Confirmer…",
                    109 => "Ouvrir…",
                    110 => "Fermer…",
                    100 | 103 => "Enregistrer…",
                    107 => "Exporter…",
                    93 => "Exécuter…",
                    94 => "Activer…",
                    0 | 56 => "Collecter…",
                    58 | 86 => "Prévisualiser",
                    76 | 77 | 79 => "Afficher",
                    85 => "Copier…",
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
        if (131..=138).contains(&op) {
            return self.live_question(op);
        }
        if (120..=124).contains(&op) {
            return self.queue_command(op);
        }
        if (114..=119).contains(&op) {
            return self.object_command(op);
        }
        if (95..=108).contains(&op) || (128..=130).contains(&op) {
            return self.field_command(op);
        }
        if (87..=92).contains(&op) {
            return self.navigation(op);
        }
        if matches!(op, 0 | 56 | 93 | 94) {
            return self.start_read(op, false);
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
                        let log = operations::Log::open(
                            &work::local(self.check)?,
                            b.site.home(),
                            session.role,
                        )?
                        .start()?;
                        if let Err(message) = session.run.start_plan(session.selection.as_ref()) {
                            log.finish(State::Invalid, None)?;
                            return Err(message);
                        }
                        session.log = Some(log);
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
                let role = session.role;
                let revision = session.revision;
                let valid = || {
                    !policy::blocked()
                        && role != Role::User
                        && role == policy::profile().active()
                        && revision.is_some()
                        && revision == b.current()
                        && self.win.selected(PANEL) == COLLECT
                        && self.win.selected(OPTION) == op
                };
                if matches!(op, 112 | 113) {
                    if !session.confirmed() || !valid() {
                        return Err(PROFILE);
                    }
                    let key = crate::analytics::scope(
                        b.site.home(),
                        role,
                        session.scope.as_deref().ok_or(INTERRUPT)?,
                    )?;
                    let raw = self.win.get(ENTRY);
                    let id = glpi_pilot::ticket::normalize_id(&raw)
                        .and_then(|s| s.parse::<u64>().ok())
                        .ok_or("Numéro de ticket invalide.")?;
                    let text = if op == 112 {
                        crate::history::matching::show(&session.run, id)?
                    } else {
                        session.history.recurrence(&key, id, session.sequence)?
                    };
                    if !valid() || raw != self.win.get(ENTRY) {
                        return Err(INTERRUPT);
                    }
                    self.win.set(OUTPUT, &text);
                    self.win
                        .status("Rapprochement local. Aucun changement dans GLPI.");
                    return Ok(());
                }
                if matches!(op, 109 | 110) {
                    if !session.confirmed() || !valid() {
                        return Err(PROFILE);
                    }
                    let opening = op == 109;
                    if opening == session.board.connected() {
                        return Err(if opening {
                            "Journal déjà ouvert."
                        } else {
                            "Aucun journal ouvert."
                        });
                    }
                    let question = if opening {
                        "Conserver les règles, les motifs et les numéros de tickets sur ce poste sous forme chiffrée, ou reprendre le journal existant ? Les changements de cette série seront enregistrés jusqu’à sa fermeture."
                    } else {
                        "Revenir à des alertes vides en mémoire ? Les alertes enregistrées restent sur le poste."
                    };
                    if !self.check && !self.win.confirm(question) {
                        return Err("Journal inchangé.");
                    }
                    if !valid() {
                        return Err(INTERRUPT);
                    }
                    if opening {
                        let key = crate::analytics::scope(
                            b.site.home(),
                            role,
                            session.scope.as_deref().ok_or(INTERRUPT)?,
                        )?;
                        let schema =
                            serde_json::to_string(&session.run.schema()).map_err(|_| INTERRUPT)?;
                        use sha2::Digest;
                        let key = format!("{key}-{:x}", sha2::Sha256::digest(schema));
                        session.board.open(
                            &work::local(self.check)?,
                            &key,
                            role,
                            session.signal_id,
                            valid,
                        )?;
                    } else {
                        session.board = Default::default();
                        self.win
                            .set(OUTPUT, "Journal fermé. Alertes en mémoire uniquement.");
                        self.win.status("Aucune suppression sur le poste.");
                        return Ok(());
                    }
                }
                if session.sample.is_none() {
                    session.sample =
                        Some(session.run.sample(session.signal_id, session.confirmed())?)
                }
                let sample = session.sample.as_ref().ok_or(INTERRUPT)?;
                if (12..109).contains(&op) || (125..=127).contains(&op) {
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
                let output = session.board.command(
                    session.role,
                    sample,
                    if op == 109 { 11 } else { op },
                    &self.win.get(ENTRY),
                    now,
                    valid,
                )?;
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
