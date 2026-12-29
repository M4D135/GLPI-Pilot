//! Native commands. Sharing never reads the browser, private cases, drafts,
//! assistant history or the device's Windows account name.
use super::*;
use crate::{
    atlas, cartography,
    team::{self, Item},
    workspace::{Store, require},
};
use std::path::{Path, PathBuf};
pub(super) const SHARING: &[&str] = &[
    "État et conflits",
    "Associer un registre existant",
    "Recevoir les changements",
    "Nouvelle note publique",
    "Commentaire de ticket",
    "Affectation de ticket",
    "Fiche de connaissances",
    "Modifier une contribution",
    "Marquer terminée",
    "Retirer une contribution",
    "Publier et recevoir",
    "Conflit • conserver l’équipe",
    "Conflit • proposer ma version",
    "Détacher ce registre",
    "Annuler une contribution en attente",
    "Calendrier partagé",
    "Intervention • créer",
    "Intervention • modifier",
    "Intervention • annuler",
    "PostgreSQL • associer l’équipe",
    "PostgreSQL • initialiser l’équipe (admin)",
    "Calendrier • dates et durées",
    "Occurrence • déplacer",
    "Occurrence • annuler",
    "Occurrence • rétablir",
    "Agenda • bilan de la période",
    "Agenda • planning de la période",
    "Agenda • interventions d’un ticket",
    "Agenda • rappels en cours",
    "Agenda • exporter en iCalendar",
    "Agenda • fiche imprimable HTML",
    "Agenda • proposer des créneaux",
    "Agenda • préparer un retrait",
    "Agenda • retirer ma proposition",
    "Agenda • exporter un conflit",
    "Agenda • rechercher un ticket",
    "Agenda • lier un ticket",
    "Agenda • ressources locales",
    "Agenda • enregistrer une ressource",
    "Agenda • mon identité locale",
    "Agenda • mes rappels",
    "Identité • voir mon choix",
    "Identité • rechercher une personne",
    "Identité • choisir dans la liste",
    "Identité • créer ou retrouver",
    "Identité • effacer mon choix",
    "Exporter les contributions JSONL",
    "Exporter les deux versions en conflit",
    "Comparer les deux versions en conflit",
];
pub(super) const MAPS: &[&str] = &[
    "Afficher les lieux",
    "Rechercher un lieu",
    "Préparer une tournée",
    "Voir la tournée enregistrée",
    "Sélectionner par identifiants",
    "Tickets de la page par lieu",
    "Lieux à proximité",
    "Relire les localisations de la page",
    "Voir la localisation d’une ligne",
    "Aperçu des adresses et des coordonnées",
    "Copier les numéros des tickets de la page",
    "Lire les réglages des fournisseurs",
    "Enregistrer les fournisseurs de cette carte",
    "Calculer les trajets routiers",
    "Consulter la météo pour une date",
];
pub(super) const ADMIN_TASKS: &[&str] = &[
    "Diagnostic local",
    "Initialiser un dossier partagé",
    "Créer ou modifier un lieu",
    "Importer les sites GLPI (CSV)",
    "Exporter les repères (JSON)",
    "Sauvegarder la carte",
    "Restaurer la carte",
    "Réinitialiser la carte",
    "Dossiers • diagnostic",
    "Dossiers • sauvegarder",
    "Dossiers • restaurer",
    "Dossiers • réinitialiser",
    "Importer les repères (JSON)",
    "Mise à jour • règle de signature",
    "Référentiel • état du brouillon",
    "Référentiel • rechercher et lister",
    "Référentiel • détail",
    "Référentiel • créer ou modifier",
    "Référentiel • retirer",
    "Référentiel • comparer un CSV",
    "Référentiel • parcourir la comparaison",
    "Référentiel • fusionner le CSV",
    "Référentiel • tester un titre",
    "Référentiel • simuler les changements",
    "Référentiel • parcourir la simulation",
    "Référentiel • appliquer après simulation",
    "Référentiel • abandonner le brouillon",
    "Référentiel • exporter le brouillon",
    "Référentiel • ajouter une règle de ville",
    "Référentiel • configurer la détection",
    "Diffusion • choisir le dossier par manifeste",
    "Diffusion • enregistrer ou détacher le dossier",
    "Diffusion • rechercher une version",
    "Diffusion • préparer les sites en local",
    "Diffusion • comparer le correctif des sites",
    "Diffusion • parcourir les modifications",
    "Diffusion • appliquer le correctif des sites",
    "Sauvegardes • lister",
    "Sauvegardes • créer…",
    "Sauvegardes • comparer",
    "Sauvegardes • reprendre les contributions…",
    "Sauvegardes • rétablir les profils de chat…",
];
fn role() -> Role {
    policy::profile().active()
}
fn approved(win: &Window, check: bool, message: &str) -> team::Result<()> {
    if check
        || message.len() > 2400
        || message.lines().count() > 25
        || message
            .chars()
            .any(|c| matches!(c,'\0'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
    {
        return Err("Aperçu trop long ou indisponible. Réduisez la contribution.");
    }
    if !win.confirm(message) {
        return Err("Opération annulée.");
    }
    require(role(), false)
}
pub(super) fn local(check: bool) -> team::Result<PathBuf> {
    if check {
        Ok(std::env::current_dir()
            .map_err(|_| team::IO)?
            .join("test-workspace"))
    } else {
        Ok(
            PathBuf::from(std::env::var_os("LOCALAPPDATA").ok_or(team::IO)?)
                .join("GLPI-Pilot")
                .join("espaces"),
        )
    }
}

use std::{
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread,
};
enum Request {
    Attach(PathBuf, bool),
    Exchange(bool),
}
pub(super) struct Job {
    search: Option<(usize, String)>,
    active: Role,
    indexing: bool,
    stopped: Arc<AtomicBool>,
    worker: Option<thread::JoinHandle<team::Result<String>>>,
    site: String,
    panel: usize,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.stopped.store(true, Ordering::Release)
    }
}
impl Job {
    fn start(site: &str, panel: usize, mut store: Store, action: Request) -> team::Result<Self> {
        Self::launch(site, panel, move |effective| {
            let result = match action {
                Request::Attach(path, create) => {
                    if create {
                        team::directory(&path)?;
                        if std::fs::read_dir(&path)
                            .map_err(|_| team::IO)?
                            .next()
                            .is_some()
                        {
                            return Err("Choisissez un dossier vide.");
                        }
                    }
                    store.attach(&path, create, effective)?;
                    "Registre associé.".to_owned()
                }
                Request::Exchange(push) => store.sync(push, effective)?,
            };
            store.save(effective(), panel == ADMIN)?;

            Ok(result)
        })
    }
    fn launch(
        site: &str,
        panel: usize,
        run: impl FnOnce(&dyn Fn() -> Role) -> team::Result<String> + Send + 'static,
    ) -> team::Result<Self> {
        let active = role();
        require(active, panel == ADMIN)?;
        let stopped = Arc::new(AtomicBool::new(false));
        let cancel = Arc::clone(&stopped);
        // The worker has no HWND and cannot inherit the UI's thread-local
        // profile. Freeze the chosen role and re-check its Windows ceiling.
        let worker = thread::Builder::new()
            .name("glpi-team".into())
            .spawn(move || {
                let effective = || {
                    if cancel.load(Ordering::Acquire) || !policy::cap().choices().contains(&active)
                    {
                        Role::User
                    } else {
                        active
                    }
                };
                run(&effective)
            })
            .map_err(|_| team::IO)?;
        Ok(Self {
            stopped,
            search: None,
            active,
            indexing: false,
            worker: Some(worker),
            site: site.to_owned(),
            panel,
        })
    }
}
impl App {
    pub(super) fn poll_sync(&mut self) {
        if !self
            .sync_job
            .as_ref()
            .and_then(|job| job.worker.as_ref())
            .is_some_and(|job| job.is_finished())
        {
            return;
        }
        let Some(mut job) = self.sync_job.take() else {
            return;
        };
        let Some(worker) = job.worker.take() else {
            return;
        };
        let result = worker.join().unwrap_or(Err(team::IO));
        if self.win.selected(PANEL) != job.panel
            || self
                .site()
                .is_none_or(|s| s.home().trim_end_matches('/') != job.site.trim_end_matches('/'))
            || role() != job.active
            || require(role(), job.panel == ADMIN).is_err()
        {
            return;
        }
        self.win.set(SECOND, "Actualiser");
        if let Some((option, filter)) = job.search.take() {
            if job.stopped.load(Ordering::Acquire)
                || self.win.selected(OPTION) != option
                || self.win.get(ENTRY) != filter
            {
                self.win.status(if job.indexing{"Index interrompu ou filtre modifié. Consultez l’état pour reprendre au dernier lot validé."}else{"Recherche arrêtée ou filtre modifié."});
                return;
            }
            match result {
                Ok(report) => {
                    self.win.set(OUTPUT, &report);
                    self.win.status(if job.panel == MAP {
                        "Résultat du fournisseur pour la tournée locale."
                    } else if option == 26 {
                        "Réponse locale terminée. Vérifiez la solution d’origine."
                    } else {
                        "Recherche dans les dernières révisions enregistrées sur ce poste."
                    })
                }
                Err(e) => {
                    self.win.set(OUTPUT, e);
                    self.win.status(e)
                }
            }
            return;
        }
        let status = if job.stopped.load(Ordering::Acquire) {
            "Arrêt demandé. Vérifiez le registre et les contributions déjà reçues."
        } else {
            match &result {
                Ok(text) => text.as_str(),
                Err(e) => *e,
            }
        };
        if let Err(e) = self.work(job.panel, SECOND) {
            self.win.set(OUTPUT, e)
        }
        self.win.status(status);
    }
}
impl App {
    pub(super) fn work(&mut self, mode: usize, cmd: usize) -> team::Result<()> {
        let win = &self.win;
        let admin = mode == ADMIN;
        if role() != Role::Admin {
            self.terrain = None;
        }
        require(role(), admin)?;
        let site = self
            .site()
            .ok_or("Indiquez la racine HTTPS de GLPI. La connexion est facultative.")?;
        if self.check && site.home() != fixture::HOME {
            return Err("Site hors simulation.");
        }
        if let Some(job) = &self.sync_job {
            if mode == job.panel {
                win.set(SECOND, if job.indexing { "Pause" } else { "Arrêter" });
            }
            if cmd == SECOND && mode == job.panel {
                job.stopped.store(true, Ordering::Release);
                return Err(if job.indexing {
                    "Pause demandée. Les lots terminés sont conservés."
                } else {
                    "Arrêt demandé. Les écritures déjà reçues sont conservées."
                });
            }
            return Err(
                "Synchronisation en cours. Cliquez sur Arrêter dans le volet de départ pour demander l’arrêt.",
            );
        }
        if mode == LIBRARY {
            return self.tickets(site.home().trim_end_matches('/'), cmd);
        }
        let mut store = Store::open(&local(self.check)?, site.home(), role())?;
        let i = win.selected(OPTION);
        let run = cmd == PRIMARY;
        let input = win.get(ENTRY);
        let text = input.trim();
        let mut message = "Lecture locale.";
        let mut refresh = false;
        let result = match mode {
            TEAM if (46..=48).contains(&i) => {
                let help = match i {
                    46 => {
                        "Chemin complet du nouveau fichier .jsonl sur un disque local. Contributions visibles, y compris les modifications en attente."
                    }
                    47 => {
                        "Identifiant du conflit puis chemin complet d’un nouveau fichier .json sur la ligne suivante. L’heure de réception et le motif ne figurent pas dans le cache."
                    }
                    _ => {
                        "Identifiant de la contribution en conflit. Compare la version commune et votre proposition."
                    }
                };
                if !run {
                    help.to_owned()
                } else {
                    let active = role();
                    let mut lines = text.lines();
                    let cache = store.cache()?;
                    let bytes = if i == 46 {
                        cache.team_export()?
                    } else {
                        cache.pair(lines.next().ok_or(help)?.trim(), i == 47)?
                    };
                    if i == 48 {
                        if lines.next().is_some() {
                            return Err(help);
                        }
                        String::from_utf8(bytes).map_err(|_| team::INVALID)?
                    } else {
                        let file = lines.next().ok_or(help)?.trim();
                        let path =
                            metrics::file_path(file, if i == 46 { "jsonl" } else { "json" })?;
                        if lines.next().is_some() {
                            return Err(help);
                        }
                        approved(
                            win,
                            self.check,
                            &format!(
                                "Créer un fichier en clair avec les contributions partagées ?\n{}\n{file}\n{} octets",
                                site.home(),
                                bytes.len()
                            ),
                        )?;
                        team::write_checked(path, &bytes, false, || {
                            if policy::blocked()
                                || role() != active
                                || win.selected(PANEL) != TEAM
                                || win.selected(OPTION) != i
                                || win.get(ENTRY) != input
                                || self.site().is_none_or(|s| s.home() != site.home())
                            {
                                return Err("Contexte modifié. Recommencez.");
                            }
                            require(role(), false)
                        })?;
                        message = "Fichier créé.";
                        file.to_owned()
                    }
                }
            }
            TEAM if (41..=45).contains(&i) => {
                if !run {
                    crate::workspace::Roster::help(i).to_owned()
                } else {
                    let active = role();
                    let mut roster = store.identity_roster(active)?;
                    // Current identity and clear never enumerate ticket data.
                    let source = if (42..=44).contains(&i) && self.collection.is_some() {
                        Some(self.identity_source(site.home())?)
                    } else {
                        None
                    };
                    let people = if let Some((run, _, _, ref key)) = source {
                        let book = store.dispatch(active, key)?;
                        let tours = store.tours(active, key)?;
                        roster.catalog(
                            Some(run),
                            book.preferred_people().chain(tours.scheduled_people()),
                        )?
                    } else if matches!(i, 41 | 45) {
                        crate::workspace::People::default()
                    } else {
                        roster.catalog(None, std::iter::empty())?
                    };
                    let report = roster.identity(i, text, &people)?;
                    if i <= 42 {
                        report
                    } else {
                        if self.check {
                            return Err("Opération annulée en simulation.");
                        }
                        approved(win, self.check, &format!("{}\n{report}", site.home()))?;
                        if policy::blocked()
                            || role() != active
                            || win.selected(PANEL) != TEAM
                            || win.selected(OPTION) != i
                            || win.get(ENTRY) != input
                            || self.site().is_none_or(|s| s.home() != site.home())
                        {
                            return Err("Contexte modifié. Recommencez.");
                        }
                        if let Some((_, page, seq, key)) = source {
                            let (_, current, turn, scope) = self.identity_source(site.home())?;
                            if page != current || seq != turn || scope != key {
                                return Err("Relevé modifié. Actualisez la liste.");
                            }
                        }
                        store.save_identity(active, &roster)?;
                        message = "Identité locale enregistrée.";
                        win.set(ENTRY, "");
                        roster.identity(41, "", &people)?
                    }
                }
            }
            TEAM if (37..=40).contains(&i) => {
                if !run {
                    crate::workspace::Roster::help(i).to_owned()
                } else {
                    let active = role();
                    let mut roster = store.roster(active)?;
                    if i == 40 {
                        if text.contains('\n') || text.split(';').count() != 3 {
                            return Err(crate::workspace::Roster::help(i));
                        }
                        let key = roster.personal()?;
                        let r = store.cache()?.agenda(
                            28,
                            &format!("{text};{key}"),
                            std::time::SystemTime::now().into(),
                        )?;
                        format!("Rappels pour {key}\r\n{}", r.text)
                    } else {
                        if i == 37 {
                            if !text.is_empty() {
                                win.set(ENTRY, &roster.form(text)?);
                            }
                        } else {
                            let preview = roster.update(i, text)?;
                            approved(win, self.check, &preview)?;
                            if policy::blocked()
                                || role() != active
                                || win.selected(PANEL) != TEAM
                                || win.selected(OPTION) != i
                                || win.get(ENTRY) != input
                                || self.site().is_none_or(|s| s.home() != site.home())
                            {
                                return Err("Contexte modifié. Recommencez.");
                            }
                            store.save_roster(active, &roster)?;
                            message = "Préférences locales enregistrées.";
                        }
                        roster.summary()
                    }
                }
            }
            TEAM if i == 35 || i == 36 => {
                if !run {
                    if i==35{"Relevé vérifié • recherche facultative par numéro, titre ou lieu, puis ;décalage (50 lignes par page). La dernière colonne contient la clé du ticket."}
                    else{"Relevé vérifié • identifiant de l’intervention;révision;numéro du ticket. Intervention simple sans récurrence. Le titre et l’adresse seront proposés au partage."}.to_string()
                } else {
                    let active = role();
                    let (run, revision, sequence) = self.agenda_source(site.home())?;
                    if i == 35 {
                        run.calendar_catalog(&site, text)?
                    } else {
                        let preview = store.cache()?.link_ticket(&site, run, text)?;
                        approved(win, self.check, &preview)?;
                        let (_, now, current) = self.agenda_source(site.home())?;
                        if (now, current) != (revision, sequence)
                            || role() != active
                            || win.selected(PANEL) != TEAM
                            || win.selected(OPTION) != i
                            || win.get(ENTRY) != input
                            || self.site().is_none_or(|s| s.home() != site.home())
                        {
                            return Err("Contexte modifié. Recommencez.");
                        }
                        store.save(active, false)?;
                        "Lien préparé. Pour le partager, utilisez Publier et recevoir.".into()
                    }
                }
            }
            TEAM if (25..=34).contains(&i) => {
                if !run {
                    team::Cache::agenda_help(i)
                } else {
                    let active = role();
                    let confirm = |message: &str| -> team::Result<()> {
                        approved(win, self.check, message)?;
                        if policy::blocked()
                            || role() != active
                            || win.selected(PANEL) != TEAM
                            || win.selected(OPTION) != i
                            || win.get(ENTRY) != input
                            || self.site().is_none_or(|s| s.home() != site.home())
                        {
                            return Err("Contexte modifié. Recommencez.");
                        }
                        Ok(())
                    };
                    if i == 32 {
                        store.cache()?.meeting(32, text)?;
                        let id = text.split_once(';').ok_or(team::INVALID)?.0;
                        let (_, title) = store.cache()?.withdrawal(id)?;
                        confirm(&format!(
                            "Préparer le retrait de toute l’intervention, série comprise ?\n{title}\n{text}\nLa publication sera séparée."
                        ))?;
                        store.save(active, false)?;
                        format!(
                            "Retrait en attente • {id}. Avant publication, utilisez « Retirer ma proposition » pour annuler."
                        )
                    } else if i == 33 {
                        let (token, title) = store.cache()?.withdrawal(text)?;
                        confirm(&format!(
                            "Abandonner la modification locale non publiée ?\n{title}\n{text}"
                        ))?;
                        store.cache()?.discard(text, &token)?;
                        store.save(active, false)?;
                        "Proposition retirée localement.".into()
                    } else {
                        let mut lines = text.lines();
                        let roster = if i == 31 {
                            store.roster(active)?
                        } else {
                            Default::default()
                        };
                        let report = store.cache()?.agenda_with_roster(
                            i,
                            lines.next().unwrap_or_default(),
                            std::time::SystemTime::now().into(),
                            &roster,
                        )?;
                        if let Some((ext, bytes)) = report.export {
                            let file = lines
                                .next()
                                .ok_or("Deuxième ligne attendue • fichier à créer.")?
                                .trim();
                            let path = metrics::file_path(file, ext)?;
                            if lines.next().is_some() {
                                return Err(team::INVALID);
                            }
                            confirm(&format!(
                                "Créer un fichier en clair avec les données partagées ?\n{file}\n{}",
                                report.text
                            ))?;
                            team::write(path, &bytes, false)?;
                            message = "Fichier créé.";
                        } else if lines.next().is_some() {
                            return Err(team::INVALID);
                        }
                        report.text
                    }
                }
            }
            TEAM if i == 15 => store.appointments(),
            TEAM if i == 21 => {
                if run {
                    let c = store.cache()?;
                    let item = c
                        .pending
                        .get(text)
                        .map(|p| &p.item)
                        .or_else(|| c.items.get(text))
                        .ok_or("Intervention absente.")?;
                    item.dates()?
                } else {
                    format!(
                        "Indiquez l’identifiant d’une intervention. La proposition locale est prioritaire.\r\n{}",
                        store.appointments()
                    )
                }
            }
            TEAM if (16..=18).contains(&i) || (22..=24).contains(&i) => {
                let help = match i {
                    16 => {
                        "Titre en première ligne, horaire en deuxième ligne, puis notes publiques."
                    }
                    17 => {
                        "Indiquez l’identifiant seul puis cliquez sur Appliquer pour charger le formulaire. Modifiez le titre, l’horaire ou les notes puis appliquez."
                    }
                    22 => {
                        "Identifiant;révision puis, sur la deuxième ligne, début initial;nouveau début;nouvelle fin;décalage début;décalage fin. Les décalages sont facultatifs."
                    }
                    23 | 24 => {
                        "Identifiant;révision puis, sur la deuxième ligne, début initial de la date, par exemple 2027-01-15T09:00."
                    }
                    _ => "Saisissez identifiant;révision pour préparer l’annulation.",
                };
                if run {
                    if self.check {
                        return Err("Édition désactivée pendant la simulation.");
                    }
                    if i == 17 && team::identifier(text) {
                        let item = store
                            .cache()?
                            .items
                            .get(text)
                            .ok_or("Intervention absente.")?;
                        win.set(ENTRY, &item.meeting_form()?);
                        win.status(
                            "Formulaire chargé. Conservez la ligne identifiant et révision.",
                        );
                        return Ok(());
                    }
                    store.cache()?.meeting(i, text)?;
                    store.save(role(), false)?;
                    refresh = true;
                    message =
                        "Proposition de calendrier enregistrée. Utilisez Publier et recevoir.";
                }
                format!(
                    "{help}\r\nHoraire • début;fin;fuseau;participants;décalage début;décalage fin;état\r\nSérie facultative • ajouter ;fréquence;intervalle;nombre;jours;fin. Exemple • ;weekly;1;6;1,3;\r\nExemple • 2027-01-15T09:00;2027-01-15T10:00;Europe/Paris;tech\r\nJournée entière • 2027-01-15;2027-01-16;Europe/Paris (fin exclue). Pour une heure répétée, précisez le décalage UTC en minutes. États • planned, confirmed, inProgress, done, cancelled.\r\n\r\n{}",
                    store.appointments()
                )
            }
            TEAM => {
                let help = match i {
                    1 => "Chemin absolu du dossier d’équipe autorisé.",
                    19 | 20 => {
                        "Hôte ; port ; base ; utilisateur. Saisissez le mot de passe seulement dans la fenêtre Windows. Cette connexion est distincte de celle des tickets."
                    }
                    3 | 6 => "Titre en première ligne puis texte public.",
                    4 | 5 => {
                        "Numéro du ticket en première ligne, puis titre, puis commentaire ou nom du responsable."
                    }
                    7 => {
                        "Identifiant de contribution en première ligne, puis nouveau texte public."
                    }
                    8 | 9 | 11 | 12 | 14 => "Indiquez l’identifiant de la contribution.",
                    10 => {
                        "Vérifiez les contributions publiques en attente. Aucun dossier personnel ne sera transmis."
                    }
                    _ => "Saisissez uniquement des éléments destinés à toute l’équipe.",
                };
                if run {
                    if self.check && i != 0 {
                        return Err("Partage désactivé pendant la simulation.");
                    }
                    match i {
                        0 => (),
                        1 => {
                            approved(
                                win,
                                self.check,
                                &format!(
                                    "Associer {} au dossier suivant et lire ses contributions ?\n{text}",
                                    site.home()
                                ),
                            )?;
                            self.sync_job = Some(Job::start(
                                site.home(),
                                mode,
                                store,
                                Request::Attach(PathBuf::from(text), false),
                            )?);
                            win.set(SECOND, "Arrêter");
                            win.status("Lecture du dossier en cours.");
                            return Ok(());
                        }
                        2 | 10 | 19 | 20 => {
                            if i == 10 {
                                let summary = store.changes();
                                if summary.is_empty() {
                                    return Err("Aucune contribution en attente.");
                                }
                                for (n, entry) in summary.iter().enumerate() {
                                    approved(
                                        win,
                                        self.check,
                                        &format!(
                                            "Publication en clair pour l’équipe de {} • {}/{}\n{}\nLe lot ne partira qu’après le dernier accord.\n\n{entry}",
                                            site.home(),
                                            n + 1,
                                            summary.len(),
                                            store.destination()
                                        ),
                                    )?;
                                }
                            }
                            let endpoint = if i >= 19 {
                                Some(Endpoint::parse(text)?)
                            } else {
                                store.server()
                            };
                            if let Some(ep) = endpoint {
                                require(role(), i == 20)?;
                                if i >= 19 && store.cache().is_ok() {
                                    return Err(
                                        "Détachez le registre actuel avant de changer de serveur.",
                                    );
                                }
                                if i != 10 {
                                    approved(
                                        win,
                                        false,
                                        &format!("{}\n{}\n{}", SHARING[i], site.home(), ep.label()),
                                    )?
                                }
                                let secret = ep.prompt(win.hwnd)?;
                                require(role(), i == 20)?;
                                self.sync_job =
                                    Some(Job::launch(site.home(), mode, move |role| {
                                        store.exchange_server(ep, secret, i, role)
                                    })?);
                            } else {
                                self.sync_job = Some(Job::start(
                                    site.home(),
                                    mode,
                                    store,
                                    Request::Exchange(i == 10),
                                )?);
                            }
                            win.set(SECOND, "Arrêter");
                            win.status("Échange en cours.");
                            return Ok(());
                        }
                        3..=6 => {
                            let mut lines = text.lines();
                            let ticket = if matches!(i, 4 | 5) {
                                let num = connector::read_id(lines.next().unwrap_or("").trim())
                                    .map_err(|_| "Numéro de ticket invalide.")?;
                                format!("#{num}")
                            } else {
                                String::new()
                            };
                            let title = lines.next().unwrap_or("");
                            let rest = lines.collect::<Vec<_>>().join("\n");
                            if title.is_empty() || rest.is_empty() || text.len() > 1200 {
                                return Err(
                                    "Complétez la saisie publique et limitez-la à 1 200 octets.",
                                );
                            }
                            let kind = ["note", "comment", "assignment", "knowledge"][i - 3];
                            let (body, assignee) = if i == 5 {
                                ("", rest.as_str())
                            } else {
                                (rest.as_str(), "")
                            };
                            store.cache()?.stage(
                                Item::new(kind, title, body, &ticket, assignee)?.change()?,
                            )?;
                            message = "Contribution préparée sur ce poste. Choisissez Publier et recevoir pour l’envoyer.";
                        }
                        7..=9 => {
                            let mut lines = text.lines();
                            let id = lines.next().unwrap_or("").trim();
                            let cache = store.cache()?;
                            if cache.conflicts.contains_key(id) {
                                return Err("Résolvez d’abord le conflit.");
                            }
                            let mut item = cache
                                .items
                                .get(id)
                                .filter(|x| !x.deleted && x.writable())
                                .cloned()
                                .ok_or("Contribution introuvable.")?;
                            if i == 7 {
                                let value = lines.collect::<Vec<_>>().join("\n");
                                if value.trim().is_empty() {
                                    return Err("Nouveau texte requis.");
                                }
                                if item.kind == "assignment" {
                                    item.assignee = value
                                } else {
                                    item.body = value
                                }
                            } else if i == 8 {
                                item.status = "done".into()
                            } else {
                                item.deleted = true
                            }
                            cache.stage(item.change()?)?;
                            message = "Modification locale en attente de publication.";
                        }
                        11 | 12 => {
                            approved(
                                win,
                                self.check,
                                &format!("Résoudre le conflit {text} ?\n{}", SHARING[i]),
                            )?;
                            store.cache()?.resolve(text, i == 12)?;
                        }
                        13 => {
                            approved(
                                win,
                                self.check,
                                "Détacher le registre et retirer son cache de ce poste ? Le dossier partagé reste intact.",
                            )?;
                            store.detach(role())?;
                        }
                        14 => {
                            approved(
                                win,
                                self.check,
                                &format!(
                                    "Retirer la proposition locale {text} de la file ? Une écriture déjà reçue par l’équipe reste dans le registre."
                                ),
                            )?;
                            store
                                .cache()?
                                .pending
                                .remove(text)
                                .ok_or("Proposition introuvable.")?;
                        }
                        _ => return Err(team::INVALID),
                    }
                    if i != 0 {
                        store.save(role(), false)?;
                        refresh = true;
                    }
                }
                format!("{help}\r\n\r\n{}", store.overview())
            }
            MAP if (11..=14).contains(&i) => {
                use crate::workspace::providers::{Plan, Settings};
                let active = role();
                let old = store.providers(active)?;
                let valid = || {
                    !policy::blocked()
                        && role() == active
                        && win.selected(PANEL) == MAP
                        && win.selected(OPTION) == i
                        && win.get(ENTRY) == input
                        && self
                            .site()
                            .as_ref()
                            .is_some_and(|s| s.home() == site.home())
                };
                if !run {
                    match i{
                        11=>"Cliquez pour charger les adresses et le profil dans la zone de saisie. Les valeurs vides désactivent les fournisseurs.",
                        12=>"Modifiez le JSON lu avec la commande précédente. N’ajoutez aucun identifiant, secret, paramètre ni fragment. Enregistrer ne contacte aucun service.",
                        13=>"La tournée enregistrée part du premier lieu. Les trajets routiers ne sont demandés qu’après accord explicite.",
                        _=>"Indiquez le jour des visites au format AAAA-MM-JJ. Seules la date et les positions sont communiquées après confirmation."
                    }.to_owned()
                } else if i == 11 {
                    let data = old.show()?;
                    win.set(ENTRY, &data);
                    format!("Réglages propres à ce site • aucune requête réseau.\r\n{data}")
                } else if i == 12 {
                    let updated = Settings::parse(text)?;
                    let preview = format!(
                        "Enregistrer ces fournisseurs pour ce site ?\nAvant • {}\nAprès • {}",
                        old.show()?,
                        updated.show()?
                    );
                    if !self.check && !win.confirm(&preview) {
                        return Err("Enregistrement annulé.");
                    }
                    if !valid() {
                        return Err("Site ou profil modifié. Enregistrement annulé.");
                    }
                    store.save_providers(role(), &old, &updated)?;
                    "Réglages locaux enregistrés. Aucun envoi de coordonnées.".into()
                } else {
                    let plan = Plan::new(&old, store.atlas().stops(), (i == 14).then_some(text))?;
                    if self.check || !win.confirm(&plan.consent()) {
                        return Err("Autorisation annulée. Aucune coordonnée envoyée.");
                    }
                    if !valid() || store.providers(role())? != old {
                        return Err("Réglages ou profil modifiés. Reprenez la demande.");
                    }
                    let mut job = Job::launch(site.home(), MAP, move |effective| {
                        let _lock = store;
                        plan.execute(|| effective() == active)
                    })?;
                    job.search = Some((i, input.clone()));
                    self.sync_job = Some(job);
                    win.set(SECOND, "Arrêter");
                    "Demande en cours. Les informations reçues ne modifieront pas la tournée."
                        .into()
                }
            }
            MAP => {
                let mut hint=match i{
                    1=>"Saisissez le nom ou l’identifiant d’un lieu.",
                    5=>"Indiquez le nom de la colonne de lieu. Le calcul utilise uniquement les tickets de la page courante.",
                    7=>"Filtre;recherche;page. Filtres • review, all, matched, unmatched, ambiguous. Par défaut, les lignes à vérifier.",
                    8=>"Numéro de ligne de la liste de tickets ouverte, à partir de 1.",
                    9=>"Saisissez un identifiant, « sites », « sites;id1,id2 » ou « tournée ». Un repère de commune ne localise pas un site.",
                    10=>"Laissez vide pour toute la page. Pour un seul lieu, saisissez son identifiant et éventuellement le nom de la colonne, par exemple PAR;Lieu.",
                    6=>"Indiquez un identifiant et un rayon en km, séparés par un point-virgule.",
                    2|4=>"Saisissez les identifiants dans l’ordre, séparés par des virgules.",
                    _=>"Repères locaux du référentiel. Les coordonnées manquantes sont signalées."
                }.to_owned();
                if run && i == 2 {
                    store.edit().route(text)?;
                    let route = store.atlas().stops();
                    let km = atlas::distance(&route);
                    if !self.check {
                        approved(
                            win,
                            false,
                            &format!(
                                "Enregistrer cette tournée sur ce poste ?\n{} étapes • {km:.1} km à vol d’oiseau\n{text}",
                                route.len()
                            ),
                        )?;
                    }
                    store.save(role(), false)?;
                    message = "Tournée locale enregistrée.";
                }
                let mut ordered = i == 3 || run && i == 2;
                let rows = if run && i == 9 {
                    let (rows, report, route) = store.atlas().preview_map(text)?;
                    hint = report;
                    ordered = route;
                    rows
                } else if run && matches!(i, 5 | 7 | 8 | 10) {
                    if self.generation.is_none()
                        || self.generation != self.browser.as_ref().and_then(Browser::current)
                    {
                        return Err("Relisez la page des tickets.");
                    }
                    let table = self
                        .view
                        .as_ref()
                        .and_then(|v| v.table.as_ref())
                        .ok_or("Ouvrez une liste de tickets.")?;
                    if i == 10 {
                        let generation = self.generation.ok_or(team::INVALID)?;
                        let current = || {
                            if self.generation != Some(generation)
                                || self.browser.as_ref().and_then(Browser::current)
                                    != Some(generation)
                                || win.selected(PANEL) != MAP
                                || win.selected(OPTION) != i
                                || win.get(ENTRY) != input
                                || self.site().as_ref().is_none_or(|s| s.home() != site.home())
                            {
                                return Err("La page a changé. Relisez la liste de tickets.");
                            }
                            store.atlas().map_ids(
                                atlas::draft::Page {
                                    generation,
                                    columns: &table.columns,
                                    rows: &table.rows,
                                },
                                text,
                            )
                        };
                        let summary = current()?.summary();
                        message = self.copy_checked(|| Ok(current()?.text), &summary)?;
                        hint = summary;
                        Vec::new()
                    } else {
                        let (result, report) = if i == 5 {
                            store
                                .atlas()
                                .group_page(&table.columns, &table.rows, text)?
                        } else {
                            store.atlas().review(
                                atlas::draft::Page {
                                    generation: self.generation.ok_or(team::INVALID)?,
                                    columns: &table.columns,
                                    rows: &table.rows,
                                },
                                i == 8,
                                text,
                            )?
                        };
                        hint = report;
                        result
                    }
                } else if run && i == 6 {
                    store.atlas().nearby(text)?
                } else if ordered {
                    store.atlas().stops()
                } else if run && i == 4 {
                    let ids = text.split(',').map(str::trim).collect::<Vec<_>>();
                    let selected = store
                        .atlas()
                        .places
                        .iter()
                        .filter(|p| ids.contains(&p.id.as_str()))
                        .cloned()
                        .collect::<Vec<_>>();
                    if selected.len() != ids.len() {
                        return Err("Identifiant absent ou répété.");
                    }
                    selected
                } else {
                    store.atlas().select(if run && i == 1 { text } else { "" })
                };
                if ordered && i != 9 {
                    hint = format!(
                        "{} étapes • {:.1} km à vol d’oiseau",
                        rows.len(),
                        atlas::distance(&rows)
                    )
                }
                let mut lines = vec![hint];
                for (n, p) in rows.iter().enumerate() {
                    let state = if p.lat.is_some() {
                        ""
                    } else {
                        " • sans coordonnées"
                    };
                    lines.push(format!("{}. {}   [{}]{state}", n + 1, p.name, p.id));
                }
                if rows.is_empty() && !(run && i == 10) {
                    lines.push("Aucun lieu dans cette sélection.".into())
                }
                cartography::update(win.item(CANVAS), rows, ordered);
                lines.join("\r\n\r\n")
            }
            ADMIN if (37..=41).contains(&i) => {
                if !run {
                    crate::workspace::recovery::help(i).to_owned()
                } else if self.check {
                    return Err("Sauvegardes désactivées pendant la simulation.");
                } else {
                    let guard = || {
                        !policy::blocked()
                            && role() == Role::Admin
                            && win.selected(PANEL) == ADMIN
                            && win.selected(OPTION) == i
                            && win.get(ENTRY) == input
                            && self.site().is_some_and(|s| s.home() == site.home())
                    };
                    let result = store.recovery(
                        role(),
                        i,
                        text,
                        |msg| guard() && win.confirm(msg),
                        guard,
                    )?;
                    if !guard() {
                        return Err(PROFILE);
                    }
                    if matches!(i, 38 | 40 | 41) {
                        refresh = true;
                        message = "Opération locale terminée. Aucun envoi."
                    }
                    if i == 41 {
                        self.chat_edit = None
                    }
                    result
                }
            }
            ADMIN if i == 30 && run => {
                if self.check {
                    return Err("Diffusion désactivée pendant la simulation.");
                }
                let file = win.pick_input(true).ok_or("Choix annulé.")?;
                require(role(), true)?;
                if !matches!(
                    file.file_name().and_then(|s| s.to_str()),
                    Some("SHA256SUMS.txt" | "GLPI-Pilot-Sites.sha256")
                ) {
                    return Err(team::INVALID);
                }
                let path = file.parent().ok_or(team::INVALID)?;
                atlas::draft::patch::valid_source(path)?;
                win.set(ENTRY, path.to_str().ok_or(team::INVALID)?);
                format!(
                    "Dossier proposé • {}\r\nSélectionnez « enregistrer ou détacher le dossier » pour le conserver.",
                    path.display()
                )
            }
            ADMIN if (14..=36).contains(&i) => {
                if !run {
                    if i >= 30 {
                        let path = store.distribution(role())?;
                        format!(
                            "{}\r\nDossier enregistré • {}",
                            atlas::draft::help(i),
                            if path.as_os_str().is_empty() {
                                "aucun".into()
                            } else {
                                path.display().to_string()
                            }
                        )
                    } else {
                        atlas::draft::help(i).to_owned()
                    }
                } else {
                    if self.check {
                        return Err("Administration désactivée pendant la simulation.");
                    }
                    let page = match self.view.as_ref().and_then(|v| v.table.as_ref()) {
                        Some(table) if matches!(i, 23..=25) => {
                            let generation =
                                self.generation.ok_or("Relisez la page des tickets.")?;
                            if self.browser.as_ref().and_then(Browser::current) != Some(generation)
                            {
                                return Err("Relisez la page des tickets.");
                            }
                            Some(atlas::draft::Page {
                                generation,
                                columns: &table.columns,
                                rows: &table.rows,
                            })
                        }
                        _ => None,
                    };
                    let confirm = |msg: &str| {
                        approved(win, false, &format!("{}\n{msg}", site.home()))?;
                        let current = self
                            .browser
                            .as_ref()
                            .map(|b| b.site.clone())
                            .or_else(|| Site::parse(&win.get(HOST)));
                        if policy::blocked()
                            || current.as_ref().is_none_or(|s| s.home() != site.home())
                        {
                            return Err("Session modifiée. Reprenez l’opération.");
                        }
                        if i == 25
                            && self.generation != self.browser.as_ref().and_then(Browser::current)
                        {
                            return Err("La page a changé pendant la confirmation.");
                        }
                        Ok(())
                    };
                    let response = atlas::draft::Draft::run(
                        &mut self.terrain,
                        atlas::draft::Request {
                            action: i,
                            text,
                            page,
                            store: &mut store,
                            role,
                            confirm: &confirm,
                        },
                    )?;
                    refresh = true;
                    message = if i >= 30 {
                        "Diffusion • aucune installation du client."
                    } else {
                        "Référentiel local. Les modifications du brouillon restent en mémoire jusqu’à l’application."
                    };
                    response
                }
            }
            ADMIN if i == 13 => {
                let old = store.update_policy(role())?;
                if run && !text.is_empty() {
                    let new = crate::update::Policy::parse(text)?;
                    if old != new {
                        if !win.confirm(&format!("{}\n\nRègle actuelle\n{}\n\nRègle demandée\n{}\n\nEnregistrer pour ce site sur ce poste ?",site.home(),old.description(),new.description())){return Err("Modification annulée.")}
                        if policy::blocked()
                            || self.site().as_ref().is_none_or(|s| s.home() != site.home())
                        {
                            return Err("Session modifiée. Règle inchangée.");
                        }
                        store.set_update_policy(role(), &new)?;
                        refresh = true;
                        message = "Règle de signature enregistrée pour ce site.";
                    }
                }
                format!(
                    "{}\r\n\r\n{}",
                    crate::update::HELP,
                    store.update_policy(role())?.description()
                )
            }
            ADMIN if (8..=11).contains(&i) => {
                use crate::desk::{Maintenance, maintain};
                if self.check {
                    return Err("Administration désactivée pendant la simulation.");
                }
                let label = "Copies locales uniquement • Pour restaurer, saisissez le nom exact de l’archive de ce site.";
                let action = match (i, run) {
                    (9, true) => Maintenance::Save,
                    (10, true) => Maintenance::Restore(text),
                    (11, true) => Maintenance::Reset,
                    _ => Maintenance::Inspect,
                };
                let report =
                    maintain(site.home(), action, |preview| approved(win, false, preview))?;
                refresh = run;
                format!("{label}\r\n\r\n{report}")
            }
            ADMIN => {
                let help = match i {
                    1 => "Chemin absolu d’un dossier vide réservé à une équipe.",
                    2 => "Format • identifiant ; lieu ; latitude ; longitude",
                    3 => {
                        "Chemin absolu du CSV de référence. L’import remplace les lieux et efface la tournée après sauvegarde."
                    }
                    4 => {
                        "Chemin absolu d’un nouveau fichier .json. Seuls les lieux et leurs coordonnées seront exportés."
                    }
                    12 => {
                        "Chemin absolu du JSON exporté. Les lieux et la tournée seront remplacés après sauvegarde."
                    }
                    6 => "Indiquez le nom exact de la sauvegarde locale à restaurer.",
                    _ => "Sauvegardes chiffrées et limitées à la carte de ce site.",
                };
                if run && i != 0 {
                    if self.check {
                        return Err("Administration désactivée pendant la simulation.");
                    }
                    let revision = store.revision();

                    let path = Path::new(text);
                    if matches!(i,1|3|4|12)&&(!path.is_absolute()||path.components().any(|c|matches!(c,std::path::Component::Normal(x) if x.to_string_lossy().contains(':')))){return Err("Chemin absolu requis, sans flux secondaire.")}
                    match i {
                        3 | 12 => {
                            team::directory(path.parent().ok_or(team::IO)?)?;
                            if store.atlas().has_catalog() {
                                return Err(
                                    "Un référentiel est actif. Utilisez la comparaison CSV du brouillon pour le mettre à jour.",
                                );
                            }
                            let data = team::read(path, 4 * 1024 * 1024)?;
                            let mut preview = store.atlas().clone();
                            let n = if i == 12 {
                                preview.import_json(&data)?
                            } else {
                                preview.import(
                                    std::str::from_utf8(&data).map_err(|_| team::INVALID)?,
                                )?
                            };
                            let extra =
                                format!("{n} repères vont remplacer les références et la tournée.");
                            approved(
                                win,
                                false,
                                &format!("{}\n{}\n{extra}\n{text}", site.home(), ADMIN_TASKS[i]),
                            )?;
                            store.backup(role())?;
                            *store.edit() = preview;
                        }
                        4 if path.extension().and_then(|x| x.to_str()) != Some("json") => {
                            return Err("L’extension .json est requise.");
                        }
                        _ => (),
                    }
                    if !matches!(i, 3 | 12) {
                        approved(
                            win,
                            false,
                            &format!(
                                "{} • révision {revision}\n{}\n{text}",
                                site.home(),
                                ADMIN_TASKS[i]
                            ),
                        )?;
                    }
                    require(role(), true)?;
                    match i {
                        1 => {
                            self.sync_job = Some(Job::start(
                                site.home(),
                                mode,
                                store,
                                Request::Attach(path.to_owned(), true),
                            )?);
                            win.set(SECOND, "Arrêter");
                            win.status("Initialisation du registre.");
                            return Ok(());
                        }
                        2 => {
                            store.backup(role())?;
                            store.edit().enter(text)?;
                        }
                        3 | 12 => (),
                        4 => team::write(
                            path,
                            &serde_json::to_vec_pretty(&store.atlas().places)
                                .map_err(|_| team::INVALID)?,
                            false,
                        )?,
                        5 => {
                            store.backup(role())?;
                        }
                        6 => {
                            store.backup(role())?;
                            store.restore(role(), text)?;
                        }
                        7 => {
                            store.backup(role())?;
                            *store.edit() = Default::default();
                        }
                        _ => return Err(team::INVALID),
                    }
                    if !matches!(i, 4 | 5) {
                        store.save(role(), true)?
                    }
                    refresh = true;
                    message = "Administration locale terminée.";
                }
                format!(
                    "{help}\r\n\r\n{} • révision {}\r\n{} lieux • {} étapes\r\n\r\nSauvegardes\r\n{}",
                    site.home(),
                    store.revision(),
                    store.atlas().places.len(),
                    store.atlas().tour.len(),
                    store.backups(role())?.join("\r\n")
                )
            }
            _ => return Err(team::INVALID),
        };
        require(role(), admin)?;
        if refresh {
            win.set(ENTRY, "")
        }
        win.set(OUTPUT, &result);
        win.status(message);
        Ok(())
    }
}
pub(super) const TICKETS: &[&str] = &[
    "État de la bibliothèque",
    "Associer une base existante",
    "Initialiser et associer • admin",
    "Recevoir toutes les révisions",
    "Préparer la fiche ouverte",
    "Voir la proposition",
    "Publier cette proposition",
    "Consulter une copie",
    "Historique et conflits",
    "Retirer de la file",
    "Associer le dossier d’équipe",
    "Rechercher titres et conversations",
    "Rechercher les suivis",
    "Statistiques de la bibliothèque",
    "Index • état et reprise",
    "Index • construire ou remplacer",
    "Index • reprendre",
    "Index • titres et conversations",
    "Index • suivis",
    "Index • ouvrir dans GLPI",
    "Bibliothèque • référence du ticket",
    "Bibliothèque • ouvrir dans GLPI",
    "Bibliothèque • inventaire reçu",
    "Index • délai entre les lots",
    "Bibliothèque • précédents résolus",
    "Bibliothèque • état de l’assistant local",
    "Bibliothèque • interroger une solution",
    "Solution • a fonctionné…",
    "Solution • sans effet…",
    "Solution • consulter mon avis",
    "Solution • oublier mon avis…",
    "Choisir un dossier local de bibliothèque…",
    "Choisir un dossier commun…",
    "Préférences • dossier des exports…",
    "Exporter la bibliothèque JSONL…",
    "Paquet interne • exporter…",
    "Paquet interne • relire avant import…",
    "Paquet interne • confirmer l’import…",
    "Paquet interne • annuler l’aperçu",
    "Index • préparer les titres avec BGE…",
    "Index • rechercher par le sens",
];
use crate::{central::Endpoint, document::Doc, library::Library};
struct Exchange {
    library: Library,
    endpoint: Endpoint,
    secret: zeroize::Zeroizing<String>,
    operation: usize,
    id: String,
}
impl Exchange {
    fn run(mut self, role: impl Fn() -> Role) -> team::Result<String> {
        require(role(), self.operation == 2)?;
        let mut client = self.endpoint.connect(self.secret)?;
        match self.operation {
            1 | 2 => self
                .library
                .bind(&mut client, self.endpoint, self.operation == 2, role),
            3 | 6 => self.library.sync(
                &mut client,
                (self.operation == 6).then_some(self.id.as_str()),
                role,
            ),
            _ => Err(team::INVALID),
        }
    }
}
impl App {
    pub(super) fn start_solution(
        &mut self,
        site: &str,
        source: crate::library::resolution::Evidence,
        question: String,
    ) -> team::Result<()> {
        let active = role();
        require(active, false)?;
        if self.sync_job.is_some()
            || self.win.selected(PANEL) != LIBRARY
            || self.win.selected(OPTION) != 26
            || self.site().is_none_or(|s| s.home() != site)
            || self.check && (!self.check_ai || site != fixture::HOME)
        {
            return Err(PROFILE);
        }
        self.power.request(self.check)?;
        let mut job = Job::launch(site, LIBRARY, move |role| {
            source.answer(&question, active, role)
        })?;
        job.search = Some((26, self.win.get(ENTRY)));
        self.win.set(SECOND, "Arrêter");
        self.win.set(OUTPUT, "Analyse de la solution sur ce poste…");
        self.sync_job = Some(job);
        Ok(())
    }
    fn tickets(&mut self, site: &str, cmd: usize) -> team::Result<()> {
        let win = &self.win;
        let i = win.selected(OPTION);
        let text = win.get(ENTRY);
        let input = text.trim();
        if (35..=38).contains(&i) {
            use crate::library::bootstrap::Review;
            let active = role();
            require(active, false)?;
            if self.check {
                return Err("Transfert interne désactivé dans la simulation.");
            }
            let epoch = policy::generation();
            let valid = || {
                !policy::blocked()
                    && policy::generation() == epoch
                    && role() == active
                    && win.selected(PANEL) == LIBRARY
                    && win.selected(OPTION) == i
                    && self
                        .site()
                        .as_ref()
                        .is_some_and(|s| s.home().trim_end_matches('/') == site)
            };
            if cmd != PRIMARY {
                win.set(OUTPUT,"Bibliothèque interne non chiffrée, réservée aux destinataires habilités. Relisez le paquet avant de confirmer l’import. La copie reste locale.");
                return Ok(());
            }
            let checked = move |effective: &dyn Fn() -> Role| {
                if effective() == active {
                    Ok(())
                } else {
                    Err("Transfert interrompu.")
                }
            };
            let filter = "Bibliothèque interne\0*.glpilibrary.zip\0";
            let review = self.ticket_review.clone();
            let base = local(false)?;
            let root = site.to_owned();
            match i {
                35 => {
                    let path = super::files::dialog(
                        win,
                        Some("zip"),
                        "bibliotheque.glpilibrary.zip",
                        filter,
                    )?;
                    approved(
                        win,
                        false,
                        &format!(
                            "Exporter en clair les tickets de {site}, y compris les suivis privés, vers {} ? Confirmez que les destinataires sont habilités.",
                            path.display()
                        ),
                    )?;
                    if !valid() {
                        return Err(PROFILE);
                    }
                    self.sync_job = Some(Job::launch(site, LIBRARY, move |effective| {
                        Library::open(&base, &root, active)?
                            .export_archive(&path, active, || checked(effective))
                    })?);
                }
                36 => {
                    *review.lock().map_err(|_| team::IO)? = None;
                    let path = super::files::dialog(win, None, "", filter)?;
                    if !valid() {
                        return Err(PROFILE);
                    }
                    self.sync_job = Some(Job::launch(site, LIBRARY, move |effective| {
                        let p = Review::read(path, &root, active, epoch, &|| checked(effective))?;
                        let summary = p.notice();
                        checked(effective)?;
                        *review.lock().map_err(|_| team::IO)? = Some(p);
                        Ok(format!(
                            "{summary}\r\nChoisissez « Confirmer l’import » dans les 15 minutes."
                        ))
                    })?);
                }
                37 => {
                    let p = review
                        .lock()
                        .map_err(|_| team::IO)?
                        .take()
                        .ok_or("Relisez d’abord le paquet.")?;
                    approved(
                        win,
                        false,
                        &format!(
                            "{}\nConfirmez votre habilitation et la fusion locale avec la bibliothèque de {site}.",
                            p.notice()
                        ),
                    )?;
                    if !valid() {
                        return Err(PROFILE);
                    }
                    self.sync_job = Some(Job::launch(site, LIBRARY, move |effective| {
                        let db = Library::open(&base, &root, active)?;
                        let v = p.apply(&db, active, epoch, &|| checked(effective))?;
                        Ok(format!(
                            "{} fiches lues, {} ajoutées, {} fusionnées, {} identiques, {} conflits conservés.",
                            v["read"], v["added"], v["merged"], v["identical"], v["conflicts"]
                        ))
                    })?);
                }
                _ => {
                    *review.lock().map_err(|_| team::IO)? = None;
                    win.set(OUTPUT, "Aperçu annulé. Aucune modification.");
                    return Ok(());
                }
            }
            win.set(SECOND, "Arrêter");
            win.status("Transfert interne en cours.");
            return Ok(());
        }
        if (31..=34).contains(&i) {
            let active = role();
            require(active, false)?;
            let valid = || {
                !policy::blocked()
                    && role() == active
                    && win.selected(PANEL) == LIBRARY
                    && win.selected(OPTION) == i
                    && win.get(ENTRY) == text
                    && self
                        .site()
                        .as_ref()
                        .is_some_and(|s| s.home().trim_end_matches('/') == site)
            };
            if cmd != PRIMARY {
                win.set(OUTPUT,match i{
                    31=>"Choisir un dossier local existant. Le chemin sera placé dans la saisie sans déplacer ni modifier la bibliothèque.",
                    32=>"Sélectionner un dossier commun. Copiez le chemin dans le volet Équipe pour l’associer explicitement. Aucune synchronisation automatique.",
                    33=>"Choisir le dossier local proposé dans les prochaines fenêtres d’export. Le réglage est associé à ce compte Windows.",
                    _=>"Exporter les révisions reçues pour ce site et leurs extraits. Les données GLPI seront en clair. Les copies personnelles et les versions concurrentes sont exclues.",
                });
                return Ok(());
            }
            if i < 34 {
                let selected = super::folders::pick(win, self.check, i)?;
                if !valid() {
                    return Err("Choix expiré.");
                }
                let label = selected.to_str().ok_or(team::IO)?;
                if i == 33 {
                    if self.check {
                        return Err("Choix annulé.");
                    }
                    super::folders::remember(&selected, active, valid)?;
                }
                win.set(ENTRY, label);
                win.set(
                    OUTPUT,
                    if i == 33 {
                        "Dossier des exports enregistré."
                    } else {
                        "Chemin sélectionné. Aucune donnée déplacée."
                    },
                );
                win.status("Choix terminé.");
                return Ok(());
            }
            let chosen = files::Selection::Corpus.path(win, input, self.check)?;
            if !valid() {
                return Err("Choix expiré.");
            }
            let path = metrics::file_path(&chosen, "jsonl")?.to_owned();
            if self.check {
                return Err("Export annulé.");
            }
            approved(
                win,
                false,
                &format!(
                    "Créer un nouveau fichier en clair contenant la bibliothèque et ses extraits ?\n{site}\n{chosen}"
                ),
            )?;
            if !valid() {
                return Err("Choix expiré.");
            }
            let db = Library::open(&local(false)?, site, active)?;
            self.sync_job = Some(Job::launch(site, LIBRARY, move |effective| {
                db.export_corpus(&path, active, effective)
            })?);
            win.set(SECOND, "Arrêter");
            win.status("Export JSONL en cours.");
            return Ok(());
        }
        let mut db = Library::open(&local(self.check)?, site, role())?;
        let help = match i {
            1 | 2 => {
                "Hôte ; port ; base ; utilisateur. Entrez le mot de passe uniquement dans l’invite Windows. Connexion TLS obligatoire."
            }
            10 => {
                "Utiliser le registre de l’onglet Équipe. Chaque bibliothèque locale est associée à un seul registre ou serveur."
            }
            3 => {
                "Réception de toutes les révisions de ce site, avec reprise à la dernière révision enregistrée."
            }
            4 => {
                "Ouvrez et relisez une fiche GLPI. Seules ses sections visibles seront préparées, sans les notes personnelles du poste."
            }
            6 => {
                "Numéro de la proposition. Cliquez une première fois pour voir le contenu, puis une seconde fois pour confirmer."
            }
            5 | 7..=9 => "Numéro du ticket à consulter ou à retirer de la file.",
            11..=13 => collect::FILTER_HELP,
            14..=23 => crate::library::index::help(i),
            24 => crate::library::resolution::HELP,
            39 => {
                "Préparer les titres et catégories du dernier index sur ce poste avec BGE-M3. Une interruption conserve les lots terminés."
            }
            40 => {
                "Saisissez un symptôme. BGE compare votre texte aux titres et catégories déjà préparés sur ce poste."
            }
            25 => "Installation active et modèles locaux détectés.",
            26 => crate::library::resolution::ASK_HELP,
            27..=30 => {
                "Ticket résolu ; question évaluée. La solution publique de la révision reçue doit être unique. Aucun texte enregistré dans les avis."
            }
            _ => {
                "La bibliothèque centrale est réservée à l’équipe autorisée. Les dossiers privés restent séparés."
            }
        };
        let report = if i >= 14 && (cmd != PRIMARY || i == 14) {
            format!("{help}\r\n\r\n{}", db.index_status(role())?)
        } else if cmd != PRIMARY || i == 0 {
            format!("{help}\r\n\r\n{}", db.overview()?)
        } else {
            let id = if matches!(i, 5..=9) {
                connector::read_id(input)
                    .map_err(|_| "Indiquez le numéro du ticket.")?
                    .to_string()
            } else {
                String::new()
            };
            match i {
                15..=18 | 22 | 24 | 39 | 40 => {
                    if i == 39 {
                        approved(
                            win,
                            self.check,
                            "Préparer un index chiffré des titres et catégories avec BGE sur ce poste ?",
                        )?;
                    }
                    if i == 40 && self.check {
                        return Err(PROFILE);
                    }
                    let active = role();
                    if i == 15 {
                        approved(
                            win,
                            self.check,
                            &format!(
                                "Reconstruire l’index local de {site} ?\n{input}\nLe point de reprise de ce profil sera remplacé. Les tickets reçus restent inchangés."
                            ),
                        )?;
                    }
                    if role() != active || policy::blocked() {
                        return Err(PROFILE);
                    }
                    let raw = input.to_owned();
                    let mut job = Job::launch(site, LIBRARY, move |role| {
                        if i == 24 {
                            db.resolution(&raw, role)
                        } else {
                            db.index_command(i, &raw, role)
                        }
                    })?;
                    job.indexing = matches!(i, 15 | 16 | 39);
                    job.search = Some((i, text));
                    win.set(SECOND, if job.indexing { "Pause" } else { "Arrêter" });
                    win.set(
                        OUTPUT,
                        if job.indexing {
                            "Indexation locale en cours. Les lots validés sont conservés."
                        } else {
                            "Recherche locale…"
                        },
                    );
                    self.sync_job = Some(job);
                    return Ok(());
                }
                19..=21 => {
                    let id = db.reference(input, i == 19, role)?;
                    let root = self.site().ok_or(PROFILE)?;
                    let target = root.ticket(id);
                    if i == 20 {
                        let doc = db.latest(&id.to_string())?;
                        format!(
                            "#{} • {} • R{}\r\n{}",
                            id, doc.seed.title, doc.central_revision, target
                        )
                    } else {
                        let browser = self
                            .browser
                            .as_ref()
                            .ok_or("Connectez-vous d’abord à cette installation.")?;
                        if self.check || policy::blocked() || browser.site.home() != root.home() {
                            return Err(PROFILE);
                        }
                        require(role(), false)?;
                        browser
                            .go(&target)
                            .map_err(|_| "Ouverture du ticket impossible.")?;
                        format!("Ouverture du ticket #{id} dans GLPI.")
                    }
                }
                23 => db.configure_index(input, role)?,
                27..=30 => {
                    let active = role();
                    let (number, q) = input.split_once(';').ok_or(help)?;
                    let ticket = connector::read_id(number.trim()).map_err(|_| help)?;
                    let source = db.evidence(ticket, active)?;
                    let store = Store::open(&local(self.check)?, site, active)?;
                    let before = store.ratings(active)?;
                    let previous = before.status(&source, q.trim())?;
                    if i == 29 {
                        format!("Ticket #{ticket} • R{}\r\n{previous}", source.revision)
                    } else {
                        let mut next = before.clone();
                        let value = match i {
                            27 => Some(true),
                            28 => Some(false),
                            _ => None,
                        };
                        if next.rate(&source, q.trim(), value)? {
                            let action = match value {
                                Some(true) => "Marquer comme utile",
                                Some(false) => "Marquer comme sans effet",
                                None => "Retirer l’avis",
                            };
                            let prompt = format!(
                                "{action} sur ce poste ?\n{previous}\n{site}\n#{ticket} • R{} • {}\n{}\nQuestion • {}",
                                source.revision,
                                source.title,
                                source.solution,
                                q.trim()
                            );
                            approved(win, self.check, &prompt)?;
                            if policy::blocked()
                                || role() != active
                                || win.selected(PANEL) != LIBRARY
                                || win.selected(OPTION) != i
                                || win.get(ENTRY) != text
                                || self.site().is_none_or(|s| s.home() != site)
                                || db.evidence(ticket, active)? != source
                            {
                                return Err(PROFILE);
                            }
                            store.save_ratings(active, &before, &next)?;
                            next.status(&source, q.trim())?
                        } else {
                            format!("Avis inchangé. {previous}")
                        }
                    }
                }
                26 => {
                    let active = role();
                    let (number, q) = input.split_once(';').ok_or(help)?;
                    let q = q.trim();
                    if q.is_empty() || q.encode_utf16().count() > 600 {
                        return Err(help);
                    }
                    let mut dialogue = crate::guidance::Dialogue::default();
                    if let Some(reply) = dialogue.first(q, active, false) {
                        win.set(ENTRY, "");
                        win.set(OUTPUT, &reply);
                        win.status("Réponse locale immédiate. Aucun appel au modèle.");
                        return Ok(());
                    }
                    let source =
                        db.evidence(connector::read_id(number).map_err(|_| help)?, active)?;
                    if self.assistant.busy() || self.ocr.is_some() {
                        return Err("Une question est déjà en cours.");
                    }
                    let opinion = Store::open(&local(self.check)?, site, active)?
                        .ratings(active)?
                        .status(&source, q)
                        .unwrap_or_default();
                    approved(
                        win,
                        self.check,
                        &format!("{}\n{opinion}", source.preview(q)),
                    )?;
                    if role() != active || policy::blocked() || win.get(ENTRY) != text {
                        return Err(PROFILE);
                    }
                    return self.start_solution(site, source, q.to_owned());
                }
                25 => format!("{site}\r\n{}", crate::assistant::inventory()),
                11..=13 => {
                    let query = crate::conversations::Query::parse(input, i == 12, i == 13)?;
                    let mut job = Job::launch(site, LIBRARY, move |role| db.search(query, role))?;
                    job.search = Some((i, text));
                    self.sync_job = Some(job);
                    win.set(OUTPUT, "Lecture des copies locales…");
                    win.set(SECOND, "Arrêter");
                    win.status("Recherche en cours.");
                    return Ok(());
                }
                10 => {
                    let site_home = self.site().ok_or("Choisissez une installation.")?;
                    let mut store = Store::open(&local(self.check)?, site_home.home(), role())?;
                    let identity = store.cache()?.identity.clone();
                    if store.server().is_some() {
                        return Err(
                            "L’équipe utilise PostgreSQL. Associez la base des tickets ou sélectionnez un dossier d’équipe.",
                        );
                    }
                    let folder = store.folder().to_owned();
                    approved(
                        win,
                        self.check,
                        &format!(
                            "Associer la bibliothèque de {site} au dossier {} ?\nLes tickets publiés seront lisibles en clair par les personnes autorisées sur ce dossier.",
                            folder.display()
                        ),
                    )?;
                    self.sync_job = Some(Job::launch(site, LIBRARY, move |role| {
                        db.bind_folder(folder, &identity, role)
                    })?);
                    win.set(SECOND, "Arrêter");
                    win.status("Association de la bibliothèque en cours.");
                    return Ok(());
                }
                1 | 2 | 3 | 6 => {
                    require(role(), i == 2)?;
                    if self.check {
                        return Err("Réseau PostgreSQL désactivé pendant la simulation.");
                    }
                    let endpoint = if i <= 2 {
                        Some(Endpoint::parse(input)?)
                    } else if db.folder() {
                        None
                    } else {
                        Some(db.endpoint()?)
                    };
                    let target = if let Some(e) = &endpoint {
                        e.label()
                    } else {
                        db.destination()?
                    };
                    let mut msg = format!("{}\n{}\n{}", TICKETS[i], site, target);
                    if i == 2 {
                        msg.push_str("\nCréer les tables v1 de la bibliothèque dans le schéma public de cette base ? Aucun compte ne sera créé.")
                    }
                    if i == 6 {
                        let p = db.pending(&id)?;
                        let preview = db.preview(&id)?;
                        let fingerprint =
                            crate::document::hash(format!("{}\n{}\n{}", p.id, preview, p.raw));
                        if win.get(OUTPUT) != preview
                            || !self.publication.take().is_some_and(|(x, t)| {
                                x == fingerprint && t.elapsed() < Duration::from_secs(120)
                            })
                        {
                            self.publication = Some((fingerprint, Instant::now()));
                            win.set(OUTPUT, &preview);
                            if win.get(OUTPUT) != preview {
                                self.publication = None;
                                return Err("Aperçu incomplet. La publication est bloquée.");
                            }
                            win.status("Relisez toute la proposition. Cliquez à nouveau sur Appliquer pour confirmer dans les deux minutes.");
                            return Ok(());
                        }
                        msg.push_str(&format!("\nPublier la proposition vérifiée du ticket #{id} pour les lecteurs autorisés de cette base ?"));
                    }
                    approved(win, false, &msg)?;
                    let Some(endpoint) = endpoint else {
                        let site_home = self.site().ok_or("Choisissez une installation.")?;
                        let mut store = Store::open(&local(self.check)?, site_home.home(), role())?;
                        let identity = store.cache()?.identity.clone();
                        if !db.matches_folder(store.folder(), &identity) {
                            return Err("Le registre d’équipe a changé. Synchronisation bloquée.");
                        }
                        self.sync_job = Some(Job::launch(site, LIBRARY, move |role| {
                            db.sync_folder((i == 6).then_some(id.as_str()), role)
                        })?);
                        win.set(SECOND, "Arrêter");
                        win.set(ENTRY, "");
                        win.status("Échange du journal de tickets en cours.");
                        return Ok(());
                    };
                    let secret = endpoint.prompt(win.hwnd)?;
                    require(role(), i == 2)?;
                    let exchange = Exchange {
                        library: db,
                        endpoint,
                        secret,
                        operation: i,
                        id,
                    };
                    self.sync_job =
                        Some(Job::launch(site, LIBRARY, move |role| exchange.run(role))?);
                    win.set(SECOND, "Arrêter");
                    win.set(ENTRY, "");
                    win.status("Échange PostgreSQL en cours.");
                    return Ok(());
                }
                4 => {
                    let b = self
                        .live()?
                        .binding()
                        .ok_or("Ouvrez une fiche et relisez-la.")?;
                    let doc =
                        Doc::capture(site, b.ticket, self.view.as_ref().ok_or("Fiche absente.")?)?;
                    approved(
                        win,
                        self.check,
                        &format!(
                            "Préparer sur ce poste une copie partielle du ticket #{} de {site} ? La publication exige une seconde étape.",
                            b.ticket
                        ),
                    )?;
                    if self
                        .live()?
                        .binding()
                        .is_none_or(|now| now.ticket != b.ticket)
                    {
                        return Err("Fiche modifiée. Relisez-la.");
                    }
                    db.stage(&doc, role)?
                }
                5 => db.preview(&id)?,
                7 | 8 => db.show(&id, i == 8)?,
                9 => {
                    approved(
                        win,
                        self.check,
                        &format!(
                            "Supprimer la proposition locale #{id} ? Les révisions déjà reçues restent enregistrées."
                        ),
                    )?;
                    db.discard(&id, role)?;
                    db.overview()?
                }
                _ => return Err(team::INVALID),
            }
        };
        require(role(), false)?;
        win.set(OUTPUT, &report);
        win.status("Bibliothèque de tickets • lecture locale.");
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn local_settings_respect_windows_roles_and_site() {
        let base = std::env::temp_dir().join(format!("glpi-local-{}", team::guid().unwrap()));
        let site = "https://synthetic.invalid/";
        let p = crate::update::Policy::parse(&format!("oui;{}", "a".repeat(64))).unwrap();
        {
            let store = Store::open(&base, site, Role::Admin).unwrap();
            assert!(store.set_update_policy(Role::Tech, &p).is_err());
            store.set_update_policy(Role::Admin, &p).unwrap();
            let mut words = store.vocabulary(Role::Tech).unwrap();
            words.edit("RPV;réseau privé virtuel", false).unwrap();
            assert!(store.keep_vocabulary(Role::User, &words).is_err());
            store.keep_vocabulary(Role::Tech, &words).unwrap();
        }
        {
            let store = Store::open(&base, site, Role::Admin).unwrap();
            assert_eq!(store.update_policy(Role::Admin).unwrap(), p);
            let words = store.vocabulary(Role::Tech).unwrap();
            assert!(words.expand("RPV").contains("virtuel"));
            let other = Store::open(&base, "https://other.invalid/", Role::Tech).unwrap();
            assert!(other.keep_vocabulary(Role::Tech, &words).is_err());
            assert_eq!(other.vocabulary(Role::Tech).unwrap().expand("RPV"), "RPV");
        }
        std::fs::remove_dir_all(base).unwrap()
    }
    #[test]
    fn worker_applies_with_windows_ceiling_without_touching_user_data() {
        let dir = std::env::temp_dir().join(format!("glpi-async-{}", team::guid().unwrap()));
        let share = dir.join("team");
        let site = "https://synthetic.invalid/";
        team::make_local(&share).unwrap();
        let base = dir.join("local");
        let mut a = Store::open(&base, site, Role::Tech).unwrap();
        a.attach(&share, true, || Role::Admin).unwrap();
        let change = Item::new("note", "Synthèse", "Données de test", "", "")
            .unwrap()
            .change()
            .unwrap();
        a.cache().unwrap().stage(change).unwrap();
        a.save(Role::Tech, false).unwrap();
        if role() == Role::User {
            assert!(Job::start(site, TEAM, a, Request::Exchange(true)).is_err())
        } else {
            let mut job = Job::start(site, TEAM, a, Request::Exchange(true)).unwrap();
            let result = job.worker.take().unwrap().join().unwrap().unwrap();
            assert!(result.contains("1 reçu"));
            let b = Store::open(&base, site, Role::Tech).unwrap();
            assert!(b.changes().is_empty());
            assert!(b.overview().contains("Données de test"))
        }
        std::fs::remove_dir_all(dir).unwrap()
    }
}
