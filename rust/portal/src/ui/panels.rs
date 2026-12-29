//! Native controls for the workspace, explicit actions and local assistant.
use super::*;
impl App {
    pub(super) fn advice(&self) {
        let busy = self.assistant.busy() || self.ocr.is_some();
        self.win.set(
            PRIMARY,
            if busy {
                "Arrêter"
            } else if self.win.selected(OPTION) == 2 {
                "Lire une capture…"
            } else if self.win.selected(OPTION) == 3 {
                "Préparer"
            } else {
                "Demander"
            },
        );
        self.win.set(OUTPUT, &self.assistant.show());
        unsafe {
            EnableWindow(self.win.item(OPTION), (!busy).into());
            EnableWindow(self.win.item(ENTRY), (!busy).into());
        }
    }
    pub(super) fn site(&self) -> Option<Site> {
        self.browser
            .as_ref()
            .map(|b| b.site.clone())
            .or_else(|| Site::parse(&self.win.get(HOST)))
    }
    pub(super) fn live(&self) -> std::result::Result<&Browser, &'static str> {
        let b = self
            .browser
            .as_ref()
            .ok_or("Connectez-vous et ouvrez un ticket.")?;
        if self.view.is_none() || self.generation.is_none() || self.generation != b.current() {
            return Err("Relisez la fiche avant de poursuivre.");
        }
        Ok(b)
    }
    fn trial_command(
        &self,
        cmd: usize,
        op: usize,
        role: Role,
        input: &str,
    ) -> std::result::Result<(), &'static str> {
        use crate::{
            analytics::STALE,
            team,
            workspace::{Store, trial},
        };
        let win = &self.win;
        if cmd != PRIMARY {
            win.set(ENTRY, "");
            win.set(OUTPUT, trial::help(op));
            win.set(
                PRIMARY,
                match op {
                    14 | 19 => "Afficher",
                    20 | 21 => "Exporter…",
                    23 => "Charger",
                    _ => "Confirmer…",
                },
            );
            win.status("Essais privés du site. Aucune capture automatique.");
            return Ok(());
        }
        let site = self.site().ok_or("Choisissez le site de cet essai.")?;
        let open = || {
            if policy::blocked()
                || policy::profile().active() != role
                || win.selected(PANEL) != ASSIST
                || win.selected(OPTION) != op
                || win.get(ENTRY) != input
                || self.site().is_none_or(|s| s.home() != site.home())
                || self.check && site.home() != fixture::HOME
            {
                return Err(STALE);
            }
            Store::open(&work::local(self.check)?, site.home(), role)
        };
        let before = open()?.journal(role)?;
        let mut next = before.clone();
        let now = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .map_err(|_| STALE)?
            .as_secs();
        let result = next.command(op, input, now)?;
        if let Some((path, _)) = &result.file {
            metrics::file_path(path, "json")?;
        }
        if let Some(message) = &result.confirm {
            let prompt = format!("{}\n{message}", site.home());
            if self.check
                || prompt.len() > 12000
                || prompt
                    .chars()
                    .any(|c| matches!(c,'\0'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
                || !win.confirm(&prompt)
            {
                return Err("Essai inchangé. Aucun fichier créé.");
            }
        }
        let store = open()?;
        if store.journal(role)? != before {
            return Err(STALE);
        }
        if next != before {
            store.save_journal(role, &before, &next)?;
            win.set(ENTRY, "")
        }
        if let Some((path, bytes)) = result.file {
            team::write(metrics::file_path(&path, "json")?, &bytes, false)?
        }
        if let Some(value) = result.form {
            win.set(ENTRY, &value)
        }
        win.set(OUTPUT, &result.report.replace('\n', "\r\n"));
        win.status(if matches!(op, 20 | 21) {
            "Fichier créé sur ce poste."
        } else {
            "Journal local. Aucune demande envoyée."
        });
        Ok(())
    }
    fn model_command(
        &self,
        cmd: usize,
        op: usize,
        role: Role,
        raw: &str,
    ) -> crate::team::Result<()> {
        use crate::workspace::{model as m, require};
        require(role, false)?;
        let win = &self.win;
        let guard = || {
            !policy::blocked()
                && policy::profile().active() == role
                && win.selected(PANEL) == ASSIST
                && win.selected(OPTION) == op
                && win.get(ENTRY) == raw
        };
        if !guard() {
            return Err(PROFILE);
        }
        if op == 55 {
            win.set(PRIMARY, "Ouvrir…");
            win.set(OUTPUT,"Consulter la licence sur le site officiel NVIDIA dans le navigateur par défaut. Aucun téléchargement du moteur.");
            if cmd != PRIMARY {
                return Ok(());
            }
            if self.check {
                return Err(PROFILE);
            }
            return original::acceleration::notices(win, guard);
        }
        win.set(PRIMARY, if op >= 50 { "Appliquer…" } else { "Afficher" });
        if cmd != PRIMARY {
            win.set(OUTPUT, m::help(op));
            win.status("Moteur Relais • aucun téléchargement.");
            return Ok(());
        }
        let base = work::local(self.check)?;
        let id = raw.trim();
        let output = if op == 49 {
            m::size(id)?
        } else {
            let inventory = || m::inventory(&base, crate::assistant::pack().ok().as_deref());
            let inv = inventory()?;
            if op >= 50 {
                if self.check {
                    return Err("Choix du moteur désactivé pendant la simulation.");
                }
                if self.power.preparing()
                    || self.guide_pending()
                    || self.files.pending()
                    || self.assistant.busy()
                    || self.sync_job.is_some()
                {
                    return Err("Terminez d’abord la génération ou la synchronisation.");
                }
                let target = match op {
                    50 => Some(id),
                    51 if id.is_empty() => None,
                    _ => return Err("Videz la saisie avant de rétablir le choix du pack."),
                };
                let current = m::Choice::load(&base)?;
                let (next, prompt) = current.prepare(role, target, &inv)?;
                if !guard() || !win.confirm(&prompt) {
                    return Err("Sélection inchangée.");
                }
                let valid = || {
                    guard()
                        && inventory().is_ok_and(|new| {
                            new.installed == inv.installed && new.selected_id == inv.selected_id
                        })
                };
                current.apply(&base, role, &next, valid)?;
            }
            m::status(&base, &inv)?
        };
        if !guard() {
            return Err(PROFILE);
        }
        win.set(OUTPUT, &output);
        win.status(if op >= 50 {
            "Préférence du compte enregistrée. Aucun téléchargement."
        } else {
            "Inventaire local. Aucune modification."
        });
        Ok(())
    }
    fn operations_command(&self, cmd: usize, op: usize, role: Role) -> crate::team::Result<()> {
        use crate::workspace::operations::Log;
        let win = &self.win;
        let site = self
            .site()
            .ok_or("Choisissez une adresse GLPI pour consulter le journal.")?;
        let valid = || {
            !policy::blocked()
                && policy::profile().active() == role
                && self
                    .site()
                    .as_ref()
                    .is_some_and(|s| s.home() == site.home())
                && (!self.check || site.home() == fixture::HOME)
        };
        if !valid() {
            return Err(PROFILE);
        }
        let mark = op == 19;
        win.set(PRIMARY, if mark { "Marquer lu" } else { "Afficher" });
        if cmd != PRIMARY {
            win.set(ENTRY, "")
        }
        let value = win.get(ENTRY);
        let input = value.trim();
        let mut log = Log::open(&work::local(self.check)?, site.home(), role)?;
        if !valid() {
            return Err(PROFILE);
        }
        let page = if mark || input.is_empty() {
            1
        } else {
            input.parse().map_err(|_| "Numéro de page attendu.")?
        };
        let saved = cmd == PRIMARY && mark;
        if saved {
            log.acknowledge(input)?;
            win.set(ENTRY, "")
        }
        let output = log.report(page)?;
        if !valid() {
            return Err(PROFILE);
        }
        let hint = if mark {
            "Copiez l’identifiant d’une ligne dans la saisie pour la marquer comme lue."
        } else {
            "Saisissez un numéro de page ou laissez vide pour les dernières collectes."
        };
        win.set(
            OUTPUT,
            &format!("{}\r\n{hint}\r\n\r\n{output}", site.home()),
        );
        win.status(if saved {
            "Opération marquée comme lue."
        } else {
            "Journal de ce poste • aucun accès réseau."
        });
        Ok(())
    }
    fn sources_command(&self, cmd: usize) -> crate::team::Result<()> {
        use crate::workspace::{require, sources};
        let win = &self.win;
        let op = win.selected(OPTION);
        let role = policy::profile().active();
        require(role, false)?;
        if policy::blocked() {
            return Err(PROFILE);
        }
        if self.check {
            return Err("Sources privées désactivées pendant la simulation.");
        }
        if self.sync_job.is_some() {
            return Err("Terminez l’échange en cours.");
        }
        let base = work::local(false)?;
        let catalog = sources::load(&base, role)?;
        if policy::blocked() || policy::profile().active() != role {
            return Err(PROFILE);
        }
        if (7..=9).contains(&op) && (op != 8 || cmd != PRIMARY) {
            use crate::workspace::automation;
            let sample = automation::Policy::exercise();
            let p = if op == 9 {
                &sample
            } else {
                &catalog.automation
            };
            let summary = p.summary(automation::now())?;
            if cmd == PRIMARY {
                let form = if op == 9 {
                    catalog.form(p)?
                } else {
                    catalog.automation_form()?
                };
                if !win.get(ENTRY).is_empty()
                    && win.get(ENTRY) != form
                    && !win.confirm("Remplacer la saisie par les réglages ?")
                {
                    return Err("Saisie conservée.");
                }
                if policy::blocked() || policy::profile().active() != role {
                    return Err(PROFILE);
                }
                win.set(ENTRY, &form);
            } else if cmd == SECOND {
                win.set(ENTRY, "")
            }
            win.set(
                OUTPUT,
                &format!(
                    "{}\r\n\r\n{summary}\r\n\r\n{}",
                    sources::help(op),
                    serde_json::to_string_pretty(p)
                        .map_err(|_| PROFILE)?
                        .replace('\n', "\r\n")
                ),
            );
            win.status("Planification de ce poste • aucun lancement.");
            return Ok(());
        }
        if op == 0 || cmd != PRIMARY {
            if cmd == PANEL || cmd == SECOND {
                win.set(ENTRY, "")
            }
            win.set(
                OUTPUT,
                &format!("{}\r\n\r\n{}", sources::help(op), catalog.list()),
            );
            win.status("Sources locales • aucune connexion automatique.");
            return Ok(());
        }
        let input = win.get(ENTRY);
        let host = win.get(HOST);
        if op == 3 && self.browser.is_some() {
            return Err("Déconnectez-vous avant de choisir une autre adresse.");
        }
        let current = self.site().map(|s| s.home().to_owned()).unwrap_or_default();
        let change = catalog.edit(op, input.trim(), &current)?;
        if !win.confirm(&change.prompt) {
            return Err("Modification des sources annulée.");
        }
        let guard = || {
            !policy::blocked()
                && policy::profile().active() == role
                && win.selected(PANEL) == SOURCES
                && win.selected(OPTION) == op
                && win.get(ENTRY) == input
                && win.get(HOST) == host
                && (op != 3 || self.browser.is_none())
        };
        sources::save(&base, role, &catalog, &change, guard)?;
        if !guard() {
            return Err(PROFILE);
        }
        if let Some(home) = &change.host {
            win.set(HOST, home);
            win.set(QUERY, "");
            win.set(NUMBER, "");
            win.set(FILTER, "");
        }
        win.set(ENTRY, "");
        win.set(OUTPUT, &change.report());
        win.status("Sources enregistrées. Aucune connexion ouverte par cette action.");
        Ok(())
    }
    pub(super) fn tools(&mut self, cmd: usize) -> Result<()> {
        let mode = self.win.selected(PANEL);
        if mode != SOURCES || !(10..=17).contains(&self.win.selected(OPTION)) {
            self.configuration = None
        }
        if mode != LIBRARY || cmd != PRIMARY || self.win.selected(OPTION) != 6 {
            self.publication = None;
        }
        let win = &self.win;
        if cmd == PANEL {
            self.study = Default::default();
            if mode != LISTS && self.lists.active() {
                self.lists = Default::default();
                win.set(ENTRY, "");
                win.set(OUTPUT, "")
            }
            if mode != FILES && self.files.active() {
                self.files = Default::default();
                win.set(ENTRY, "");
                win.set(OUTPUT, "")
            }
            if mode != GUIDES && self.guides.active() {
                self.guides = Default::default();
                win.set(ENTRY, "");
                win.set(OUTPUT, "")
            }
            crate::cartography::update(win.item(CANVAS), vec![], false);
            self.plan = None;
            self.ocr = None;
            if self.transfer.is_some() || self.started.is_some() {
                unsafe {
                    SendMessageW(win.item(PANEL), CB_SETCURSEL, READER, 0);
                }
                win.status("Attendez la fin de la lecture ou du transfert.");
                return Ok(());
            }
            win.panel(mode);
            unsafe {
                EnableWindow(win.item(OPTION), 1);
                EnableWindow(win.item(ENTRY), 1);
            }
            match mode {
                ACTIONS => win.choices(
                    OPTION,
                    &[
                        actions::KINDS.map(|k| k.operation()).as_slice(),
                        &["Créer un ticket", "Préparer une action avec Relais"],
                    ]
                    .concat(),
                ),
                ASSIST => win.choices(
                    OPTION,
                    &[
                        &[
                            "Fiches • autre piste à chaque clic",
                            "Génération locale • Relais",
                            "Reconnaître le texte d’une capture",
                            crate::guidance::WRITTEN,
                            "Vocabulaire • liste locale",
                            "Vocabulaire • retenir un mot",
                            "Vocabulaire • oublier un mot",
                            "Fiches • utiliser le vocabulaire local",
                            "OpenCode • état du composant",
                            "Vocabulaire • corriger une définition",
                            "Vocabulaire • aperçu avant oubli",
                            "Vocabulaire • exporter en texte",
                            "Relais • charger les deux chats",
                            "Relais • enregistrer les deux chats",
                        ][..],
                        crate::workspace::trial::ACTIONS,
                        bench::ACTIONS,
                        proposals::ACTIONS,
                        bench::GENERATED,
                        assessment::ACTIONS,
                        crate::workspace::model::ACTIONS,
                        power::ACTIONS,
                        &["Licence et notices NVIDIA CUDA"],
                    ]
                    .concat(),
                ),
                PROFILE_VIEW => win.choices(
                    OPTION,
                    &policy::cap()
                        .choices()
                        .iter()
                        .copied()
                        .map(policy::label)
                        .collect::<Vec<_>>(),
                ),
                CASES => win.choices(
                    OPTION,
                    &[CASE_TASKS.as_slice(), desk::workplace::ITEMS].concat(),
                ),
                LIBRARY => win.choices(OPTION, work::TICKETS),
                COLLECT => win.choices(
                    OPTION,
                    &[
                        collect::CHOICES,
                        crate::workspace::field::ACTIONS,
                        crate::signals::storage::ACTIONS,
                        crate::history::matching::ACTIONS,
                        crate::workspace::objects::ITEMS,
                        crate::workspace::enrichment::ITEMS,
                        collect::REPORTS,
                        crate::workspace::field::CONFLICTS,
                        collect::live::OPS,
                    ]
                    .concat(),
                ),
                GUIDES => win.choices(OPTION, guides::CHOICES),
                FILES => win.choices(OPTION, files::CHOICES),
                LISTS => win.choices(OPTION, lists::CHOICES),
                STUDY => win.choices(OPTION, study::CHOICES),
                SOURCES => win.choices(OPTION, crate::workspace::sources::ACTIONS),
                DISPATCH => win.choices(OPTION, crate::harvest::dispatch::CHOICES),
                TOURS => win.choices(OPTION, crate::harvest::tours::CHOICES),
                TEAM => win.choices(OPTION, work::SHARING),
                MAP => win.choices(OPTION, work::MAPS),
                ADMIN => win.choices(OPTION, work::ADMIN_TASKS),
                _ => (),
            }
            self.win.layout(self.browser.as_ref())?;
        }
        let win = &self.win;
        if mode == READER {
            self.paint();
            self.win.status(if self.browser.is_none() {
                HELP
            } else {
                "Lecture de la page courante."
            });
            return Ok(());
        }
        let option = win.selected(OPTION);
        let text = win.get(ENTRY);
        let role = policy::profile().active();
        if self.chat_edit.is_some()
            && (mode != ASSIST || role == Role::User || cmd == SECOND || !matches!(option, 12 | 13))
        {
            self.chat_edit = None;
            win.set(ENTRY, "");
            win.set(OUTPUT, "");
            if mode == ASSIST && cmd == PRIMARY {
                return Ok(());
            }
        }
        if mode != ASSIST || !(37..=47).contains(&option) || role == Role::User || cmd == SECOND {
            self.assessment = Default::default();
        }
        if mode == ACTIONS && matches!(cmd, OPTION | PANEL) {
            let creation = option == actions::KINDS.len();
            unsafe {
                SendMessageW(
                    win.item(ENTRY),
                    EM_SETLIMITTEXT,
                    if creation { 32768 } else { 8000 },
                    0,
                );
            }
            win.set(
                PRIMARY,
                if !creation
                    || self
                        .browser
                        .as_ref()
                        .and_then(Browser::create_binding)
                        .is_some()
                {
                    "Aperçu…"
                } else {
                    "Ouvrir le formulaire"
                },
            );
            win.set(
                SECOND,
                if creation {
                    "Journal…"
                } else {
                    "Relire les choix"
                },
            );
        }
        if mode == COLLECT && matches!(cmd, OPTION | PANEL) {
            let limit = if matches!(option, 102 | 103) {
                262144
            } else {
                8000
            };
            unsafe {
                SendMessageW(win.item(ENTRY), EM_SETLIMITTEXT, limit, 0);
            }
        }
        if mode == ASSIST && matches!(cmd, OPTION | PANEL) {
            let limit = if role != Role::User && matches!(option, 12 | 13) {
                131072
            } else {
                8000
            };
            unsafe {
                SendMessageW(win.item(ENTRY), EM_SETLIMITTEXT, limit, 0);
            }
        }
        if mode == ASSIST && (52..=54).contains(&option) && cmd != SECOND {
            self.power_command(cmd, option);
            return Ok(());
        }
        if mode == ASSIST && option >= 4 && cmd != SECOND {
            if role == Role::User || self.assistant.busy() || self.ocr.is_some() {
                if role == Role::User {
                    win.set(ENTRY, "");
                }
                win.set(OUTPUT, "");
                win.status("Cette commande nécessite un profil technique disponible.");
                return Ok(());
            }
            if option >= 48 {
                if let Err(message) = self.model_command(cmd, option, role, &text) {
                    win.set(OUTPUT, message);
                    win.status(message)
                }
                return Ok(());
            }
            if option >= 37 {
                if let Err(e) = self.assessment_command(cmd, option, role, &text) {
                    self.win.set(OUTPUT, e);
                    self.win.status(e)
                }
                return Ok(());
            }
            if (31..=34).contains(&option) {
                if let Err(message) = self.proposals(cmd, option, role, &text) {
                    self.win.set(OUTPUT, message);
                    self.win.status(message)
                }
                return Ok(());
            }
            if option >= 24 {
                if let Err(message) = self.bench_command(cmd, option, role, &text) {
                    self.win.set(OUTPUT, message);
                    self.win.status(message)
                }
                return Ok(());
            }
            if option >= 14 {
                if let Err(message) = self.trial_command(cmd, option, role, &text) {
                    win.set(OUTPUT, message);
                    win.status(message)
                }
                return Ok(());
            }
            if cmd != PRIMARY {
                if option != 13 || !text.trim_start().starts_with('{') {
                    win.set(ENTRY, "");
                }
                win.set(
                    OUTPUT,
                    if option==12||option==13{
                        "Gardez la révision. Le champ mainContext (4 000 caractères) est partagé avec le demandeur. Dans technical et user, modifiez name (80), context et rules (3 000 chacun). Gardez les éléments internes dans technical. Aucune donnée personnelle ou secrète."
                    }else if option==11{
                        "Nouveau fichier texte en clair. Chemin absolu .txt sur un disque local."
                    }else if option==10{"Afficher les définitions qui seraient concernées par un oubli global, sans les effacer."}
                    else if option==9{"Mot existant et nouvelle définition séparés par un point-virgule."}
                    else if option == 8 {
                        "Vérifier le reçu et la préférence d’activation sans lancer OpenCode."
                    } else {
                        crate::vocabulary::HELP
                    },
                );
                win.set(
                    PRIMARY,
                    match option {
                        4 | 10 | 12 => "Afficher",
                        9 | 11 | 13 => "Aperçu…",
                        5 | 6 => "Aperçu…",
                        7 => "Rechercher",
                        _ => "Vérifier",
                    },
                );
                return Ok(());
            }
            if option == 8 {
                let report = crate::harness::inventory(role, self.check)?;
                win.set(OUTPUT, &report);
                win.status("Diagnostic en lecture seule.");
                return Ok(());
            }
            let site = self
                .site()
                .ok_or("Indiquez le site GLPI pour le vocabulaire local.")?;
            if self.check && site.home() != fixture::HOME {
                return Err("Site hors simulation.".into());
            }
            let store =
                crate::workspace::Store::open(&work::local(self.check)?, site.home(), role)?;
            let verify = || -> std::result::Result<(), &'static str> {
                if self.check
                    || policy::blocked()
                    || policy::profile().active() != role
                    || win.selected(PANEL) != ASSIST
                    || win.selected(OPTION) != option
                    || win.get(ENTRY) != text
                    || self.site().is_none_or(|s| s.home() != site.home())
                {
                    return Err("Session modifiée ou simulation. Aucun enregistrement.");
                }
                Ok(())
            };
            if matches!(option, 12 | 13) {
                let before = store.chat(role)?;
                if option == 12 {
                    win.set(OUTPUT, &before.summary());
                    let form = before.form();
                    self.chat_edit = Some((site.home().to_owned(), role, form.clone()));
                    win.set(ENTRY, &form);
                    win.status("Conservez la révision. Modifiez les deux profils et le contexte commun, puis choisissez Enregistrer les deux chats.");
                } else {
                    if !self.chat_edit.as_ref().is_some_and(|(home, active, form)| {
                        home == site.home() && *active == role && *form == before.form()
                    }) {
                        self.chat_edit = None;
                        win.set(ENTRY, "");
                        win.set(OUTPUT, "");
                        return Err(
                            "Site, profil ou révision modifiés. Rechargez les deux chats.".into(),
                        );
                    }
                    let proposal = before.edit(&text)?;
                    win.set(OUTPUT, &proposal.summary());
                    if self.check||!win.confirm(&format!("Enregistrer les deux chats du site {} et effacer le dialogue courant ?\nLe contexte commun et le profil demandeur seront visibles par le demandeur. Vérifiez le contenu dans la fenêtre avant de confirmer.",site.home())){
                        win.status("Profil inchangé.");
                        return Ok(());
                    }
                    verify()?;
                    store.save_chat(role, &before, &proposal)?;
                    self.chat_edit = None;
                    self.assistant = Assistant::default();
                    self.plan = None;
                    self.publication = None;
                    win.set(ENTRY, "");
                    win.set(OUTPUT, &proposal.summary());
                    win.status("Les deux profils ont été enregistrés sur le poste.");
                }
                return Ok(());
            }
            let mut words = store.vocabulary(role)?;
            if option == 10 {
                win.set(OUTPUT, &words.clear_preview());
                win.status("Aperçu uniquement. Aucune suppression.");
                return Ok(());
            }
            if option == 11 {
                let path = metrics::file_path(text.trim(), "txt")?;
                let data = words.export()?;
                if self.check||!win.confirm(&format!("Exporter les définitions de ce site en clair vers un nouveau fichier ?\n{}\n{}",site.home(),path.display())){
                    win.status("Export annulé.");
                    return Ok(())
                }
                verify()?;
                crate::team::write(path, &data, false)?;
                win.set(ENTRY, "");
                win.status("Export local créé.");
                return Ok(());
            }

            if option == 7 {
                self.power.request(self.check)?;
                let answer = self.assistant.ask(&text, false, false, role, Some(&words));
                if self.assistant.sensitive() {
                    win.set(ENTRY, "");
                }
                self.advice();
                win.status(
                    answer
                        .err()
                        .unwrap_or("Recherche dans les fiches locales. Aucun envoi."),
                );
                return Ok(());
            }
            if matches!(option, 5 | 6 | 9) {
                let preview = if option == 9 {
                    words.correct(&text)?
                } else {
                    words.edit(&text, option == 6)?
                };
                if self.check || !win.confirm(&format!("{}\n\n{preview}", site.home())) {
                    win.status("Vocabulaire inchangé.");
                    return Ok(());
                }
                verify()?;
                store.keep_vocabulary(role, &words)?;
                win.set(ENTRY, "");
            }
            win.set(OUTPUT, &words.list());
            win.status("Vocabulaire local de ce site. Aucun partage.");
            return Ok(());
        }
        if mode == ASSIST {
            let mut status = "Question locale uniquement. L’assistant ne peut pas agir sur GLPI.";
            match cmd {
                SECOND => {
                    self.ocr = None;
                    self.assistant = Assistant::default();
                    win.set(ENTRY, "");
                }
                PRIMARY if self.assistant.busy() || self.ocr.is_some() => {
                    self.ocr = None;
                    self.assistant.cancel();
                    status = "Demande annulée.";
                }
                PRIMARY if option == 2 => {
                    let path = if self.check && self.check_ai {
                        std::env::current_dir()?.join("test-ocr.png")
                    } else if self.check {
                        return Ok(());
                    } else if let Some(p) = win.picture() {
                        p
                    } else {
                        return Ok(());
                    };
                    if !self.check
                        && !text.is_empty()
                        && !win.confirm("Remplacer la question par le texte de la capture ?")
                    {
                        return Ok(());
                    }
                    self.ocr =
                        Some(std::thread::Builder::new().spawn(move || crate::ocr::read(&path))?);
                    status = "Lecture locale de la capture…";
                }
                PRIMARY => {
                    let location = if option == 1 {
                        if let Some(site) = self.site() {
                            if self.check && site.home() != fixture::HOME {
                                return Err("Site hors simulation.".into());
                            }
                            Some((work::local(self.check)?, site.home().to_owned()))
                        } else {
                            None
                        }
                    } else {
                        None
                    };
                    self.power.request(self.check)?;
                    let result = self.assistant.ask_with_site(
                        &text,
                        option == 1,
                        option == 3,
                        role,
                        None,
                        location,
                    );
                    if self.assistant.sensitive() {
                        win.set(ENTRY, "");
                    }
                    status = result.err().unwrap_or(if self.assistant.busy() {
                        "Vérification du moteur et du modèle…"
                    } else if option == 3 {
                        "Brouillon local. Aucun envoi."
                    } else {
                        "Réponse locale. Aucune action sur GLPI."
                    });
                }
                _ => (),
            }
            self.advice();
            win.status(status);
            return Ok(());
        }
        if mode == PROFILE_VIEW {
            if cmd == PRIMARY {
                if !policy::select(option) {
                    win.status("Profil non autorisé.");
                    return Ok(());
                }
                self.disconnect();
                unsafe {
                    SendMessageW(self.win.item(PANEL), CB_SETCURSEL, PROFILE_VIEW, 0);
                }
                self.tools(PANEL)?;
                self.win
                    .status("Profil appliqué pour cette fenêtre. Session GLPI fermée.");
                return Ok(());
            }
            let details = if !policy::blocked()
                && let Some(site) = self.site()
                && (!self.check || site.home() == fixture::HOME)
            {
                crate::workspace::chat::active(&work::local(self.check)?, site.home(), role)
                    .map(|p| p.summary())
                    .unwrap_or_else(str::to_owned)
            } else {
                "Sélectionnez un site pour afficher le contexte actif.".to_owned()
            };
            win.set(OUTPUT,&format!("Profil actif • {}\r\nPlafond du client • {}\r\n\r\n{details}\r\n\r\nChanger de profil ferme la connexion et efface les brouillons. Le réglage est limité à cette fenêtre.\r\n\r\n{}",policy::label(role),policy::label(policy::cap()),crate::assistant::inventory()));
            return Ok(());
        }
        if role == Role::User {
            self.disconnect();
            self.win.status(PROFILE);
            return Ok(());
        }
        if mode == STUDY {
            if let Err(e) = self.study_command(cmd, option, role) {
                if role == Role::User || policy::blocked() || self.check {
                    self.study = Default::default();
                    self.win.set(ENTRY, "");
                }
                self.win.set(OUTPUT, e);
                self.win.status(e)
            }
            return Ok(());
        }
        if mode == LISTS {
            if let Err(e) = self.lists_command(cmd, option, role) {
                if policy::blocked() || policy::profile().active() != role {
                    self.lists = Default::default();
                    self.win.set(ENTRY, "")
                }
                self.win.set(OUTPUT, e);
                self.win.status(e)
            }
            return Ok(());
        }
        if mode == SOURCES {
            if cmd == OPTION {
                self.win.set(PRIMARY, "Appliquer…")
            }
            let result = if matches!(option, 18 | 19) {
                self.operations_command(cmd, option, role)
            } else if option >= 10 {
                self.configure_sources(cmd, option, role)
            } else {
                self.sources_command(cmd)
            };
            if let Err(e) = result {
                if policy::blocked() || policy::profile().active() == Role::User || self.check {
                    self.win.set(ENTRY, "");
                }
                self.win.set(OUTPUT, e);
                self.win.status(e)
            }
            return Ok(());
        }
        if mode == FILES {
            if let Err(e) = self.files_command(cmd) {
                self.win.set(OUTPUT, e);
                self.win.status(e)
            }
            return Ok(());
        }
        if mode == GUIDES {
            if let Err(e) = self.guides_command(cmd) {
                self.win.set(OUTPUT, e);
                self.win.status(e)
            }
            return Ok(());
        }
        if mode == DISPATCH {
            if let Err(e) = self.dispatch_command(cmd) {
                self.win.set(OUTPUT, e);
                self.win.status(e)
            }
            return Ok(());
        }
        if mode == TOURS {
            if let Err(e) = self.tour_command(cmd) {
                self.win.set(OUTPUT, e);
                self.win.status(e)
            }
            return Ok(());
        }
        if mode == COLLECT {
            if let Err(reason) = self.collect_command(cmd) {
                self.win.set(OUTPUT, reason);
                self.win.status(reason);
            }
            return Ok(());
        }
        if matches!(mode, TEAM | MAP | ADMIN | LIBRARY) {
            if let Err(e) = self.work(mode, cmd) {
                let win = &self.win;
                if mode == MAP {
                    crate::cartography::update(win.item(CANVAS), vec![], false);
                }
                win.set(OUTPUT, e);
                win.status(e);
            }
            return Ok(());
        }
        if mode == ANALYSIS {
            let report = (|| -> std::result::Result<&'static str, &'static str> {
                if self.generation.is_none()
                    || self.generation != self.browser.as_ref().and_then(Browser::current)
                {
                    return Err("Ouvrez une liste avant de demander une analyse.");
                }
                let table = self
                    .view
                    .as_ref()
                    .and_then(|v| v.table.as_ref())
                    .ok_or("Ouvrez une liste avant de demander une analyse.")?;
                let revision = self.generation.ok_or("Lecture expirée.")?;
                match cmd {
                    PRIMARY => {
                        self.plan = None;
                        let plan = table.prepare(&text, revision)?;
                        win.set(OUTPUT,&format!("{}\r\n\r\n{} tickets sur la page courante\r\nColonnes • {}\r\n\r\nCalcul sur ce poste uniquement.",table.draft(&plan,revision)?,table.rows.len(),table.columns.join(", ")));
                        self.plan = Some(plan);
                    }
                    SECOND => {
                        let plan = self
                            .plan
                            .take()
                            .filter(|p| p.question == text)
                            .ok_or("Question modifiée ou absente. Cliquez sur Préparer.")?;
                        win.set(OUTPUT, &table.run(&plan, revision)?);
                    }
                    _ => win.set(OUTPUT, crate::analysis::HELP),
                }
                Ok("Analyse de la page uniquement. Aucun accès réseau.")
            })();
            match report {
                Ok(s) => win.status(s),
                Err(s) => {
                    win.status(s);
                    win.set(OUTPUT, s);
                }
            }
            return Ok(());
        }
        let result = (|| -> std::result::Result<&'static str, &'static str> {
            match mode {
                ACTIONS if option == actions::KINDS.len() => {
                    use crate::creation::{self, Draft};
                    if cmd == OPTION {
                        win.set(ENTRY, "");
                        win.set(OUTPUT, "")
                    }
                    if role == Role::User {
                        return Err(PROFILE);
                    }
                    let b = self
                        .browser
                        .as_ref()
                        .ok_or("Connectez-vous au portail GLPI.")?;
                    if b.create_binding().is_none() {
                        let help = "Ouvrez d’abord le formulaire vierge. La navigation effacera la saisie.";
                        win.set(OUTPUT, help);
                        if cmd == PRIMARY && (text.is_empty() || (!self.check && win.confirm(help)))
                        {
                            b.go(&b.site.create())
                                .map_err(|_| "Ouverture du formulaire refusée.")?;
                            return Ok("Chargement…");
                        }
                        return Ok(help);
                    }
                    match cmd {
                        SECOND => {
                            win.set(
                                OUTPUT,
                                &creation::journal(b, self.check, |s| {
                                    !self.check && win.confirm(s)
                                })?,
                            );
                            return Ok("Journal local des créations.");
                        }
                        PRIMARY => {
                            let proposal = Draft::prepare(b, &text, self.check)?;
                            let yes = !self.check && win.confirm(&proposal.message);
                            if yes && win.get(ENTRY) != text {
                                return Err("Saisie modifiée. Recommencez.");
                            }
                            let result = proposal.send(b, self.check, yes);
                            match result {
                                Ok(message) => {
                                    win.set(OUTPUT, &message);
                                    if yes {
                                        win.set(ENTRY, "");
                                        return Ok("Création vérifiée.");
                                    }
                                    return Ok(creation::CANCEL);
                                }
                                Err(e) => {
                                    win.set(OUTPUT, e);
                                    return Err(e);
                                }
                            }
                        }
                        _ => win.set(OUTPUT, creation::HELP),
                    }
                    return Ok("Titre sur la première ligne, puis description.");
                }
                ACTIONS => {
                    let b = self.live()?;
                    let relay = option == actions::KINDS.len() + 1;
                    if cmd == PRIMARY {
                        let proposal = if relay {
                            actions::command::prepare(b, &text, self.check)?
                        } else {
                            let kind = *actions::KINDS.get(option).ok_or("Action invalide.")?;
                            actions::Proposal::prepare(b, kind, &text, self.check)?
                        };
                        let yes = !self.check && win.confirm(&proposal.message);
                        if yes {
                            win.set(ENTRY, "");
                            win.status("Envoi unique et relecture…");
                        }
                        let result = proposal.send(b, self.check, yes);
                        if yes {
                            win.set(OUTPUT, result.as_ref().unwrap_or_else(|e| e));
                        }
                        return result;
                    }
                    if cmd == OPTION {
                        win.set(ENTRY, "")
                    }
                    if relay {
                        win.set(OUTPUT, actions::command::help());
                        return Ok("Vérifiez la fiche puis choisissez Aperçu.");
                    }
                    let kind = *actions::KINDS.get(option).ok_or("Action invalide.")?;
                    win.set(OUTPUT, &actions::options(b, kind)?);
                    return Ok("Vérifiez les valeurs puis choisissez Aperçu.");
                }
                LOG => {
                    let b = self.live()?;
                    let confirm = |s: &str| !self.check && win.confirm(s);
                    win.set(
                        OUTPUT,
                        &actions::history(b, self.check, (cmd == SECOND).then_some(confirm))?,
                    );
                    return Ok(
                        "Après une incertitude, vérifiez le résultat dans GLPI avant de débloquer.",
                    );
                }
                BOARD => {
                    self.live()?;
                    let view = self
                        .view
                        .as_ref()
                        .filter(|v| v.sections.is_empty())
                        .ok_or("Ouvrez une liste de tickets pour obtenir la répartition.")?;
                    win.set(OUTPUT, &desk::dashboard(view));
                    return Ok("Calcul sur la page courante uniquement.");
                }
                CASES | DAY | AGENDA | QUEUE => {
                    let site = self
                        .site()
                        .ok_or("Indiquez l’adresse GLPI pour retrouver les copies de ce site.")?;
                    if self.check && site.home() != fixture::HOME {
                        return Err("Site inattendu.");
                    }
                    let task = if mode == CASES && cmd == PRIMARY {
                        option
                    } else {
                        0
                    };
                    if matches!(mode, AGENDA | QUEUE) {
                        let display = desk::library(site.home(), self.check, None, |rows| {
                            desk::agenda(rows, mode == QUEUE)
                        })?;
                        win.set(OUTPUT, &display);
                        return Ok(
                            "Copies locales • modifiez les rappels et la file dans Dossiers locaux.",
                        );
                    }
                    if mode == CASES && option >= 30 && matches!(cmd, OPTION | PRIMARY) {
                        use desk::workplace::{Screen, hint};
                        if cmd == OPTION {
                            win.set(OUTPUT, hint(option));
                            return Ok("Espace privé de ce site.");
                        }
                        let source = if option == 35 {
                            Some(self.agenda_source(site.home())?)
                        } else {
                            None
                        };
                        let number = win.get(NUMBER);
                        let screen = Screen {
                            site: site.home(),
                            role,
                            check: self.check,
                            number: &number,
                            run: source.map(|(r, _, _)| r),
                        };
                        let guard = || {
                            self.site()
                                .as_ref()
                                .is_some_and(|s| s.home() == site.home())
                                && source.is_none_or(|(_, rev, seq)| {
                                    self.agenda_source(site.home())
                                        .is_ok_and(|(_, r, s)| r == rev && s == seq)
                                })
                        };
                        if option == 36
                            && !text.trim().is_empty()
                            && !self.check
                            && !win.confirm("Remplacer la saisie par vos préférences ?")
                        {
                            return Ok("Saisie conservée.");
                        }
                        let (report, entry) = screen.command(
                            option,
                            &text,
                            |prompt| self.check || win.confirm(prompt),
                            guard,
                        )?;
                        if let Some(value) = entry {
                            win.set(ENTRY, &value)
                        }
                        win.set(OUTPUT, &report);
                        return Ok("Dossiers locaux uniquement.");
                    }
                    if mode == CASES && option >= 22 && matches!(cmd, OPTION | PRIMARY) {
                        use crate::workspace::{
                            Store,
                            reading::{self, Reading},
                        };
                        if cmd == OPTION {
                            win.set(OUTPUT, reading::help(option));
                            return Ok("Lecture locale de la fiche ouverte.");
                        }
                        if policy::blocked() || role == Role::User {
                            return Err(PROFILE);
                        }
                        let b = self
                            .live()?
                            .binding()
                            .ok_or("Relisez une fiche de ticket.")?;
                        if b.installation != site.home() || b.role != role {
                            return Err(PROFILE);
                        }
                        let read = Reading::new(
                            self.view.as_ref().ok_or(PROFILE)?,
                            site.home(),
                            b.ticket,
                            b.revision,
                        )?;
                        let raw = text.trim();
                        let result = if option >= 28 {
                            let db = Store::open(&work::local(self.check)?, site.home(), role)?;
                            if option == 28 {
                                read.show(23, raw)?;
                                if self.check||!win.confirm("Enregistrer les filtres et la page sur ce poste sous votre compte Windows ?"){return Err("Enregistrement annulé.")}
                                if policy::blocked()
                                    || policy::profile().active() != role
                                    || win.selected(PANEL) != CASES
                                    || win.selected(OPTION) != option
                                    || win.get(ENTRY) != text
                                    || self.live()?.binding().is_none_or(|now| now != b)
                                {
                                    return Err("La fiche a changé.");
                                }

                                db.save_position(role, &read, raw)?
                            } else {
                                db.resume_position(role, &read)?
                            }
                        } else {
                            read.show(option, raw)?
                        };
                        if policy::blocked()
                            || policy::profile().active() != role
                            || self.live()?.binding().is_none_or(|now| now != b)
                        {
                            return Err(PROFILE);
                        }
                        win.set(OUTPUT, &result);
                        return Ok("Fiche ouverte • traitement local sans envoi.");
                    }
                    if mode == CASES && cmd == OPTION && option >= 16 {
                        win.set(OUTPUT,match option{
                            16=>"Voir les modèles personnels de ce site.",
                            17=>"Première ligne • nom du modèle. Ensuite une tâche par ligne. Maximum 40 tâches de 500 caractères.",
                            18=>"Indiquez le nom exact du modèle à retirer. Les tâches ajoutées aux dossiers seront conservées.",
                            19=>"Numéro du dossier en haut et nom du modèle dans la saisie. Les tâches s’ajouteront à la liste.",
                            _=>"Numéro du dossier en haut et numéro de tâche dans la saisie, à partir de 1. Consultez la passation pour lire la liste."
                        });
                        return Ok("Tâches privées de ce poste.");
                    }
                    if task >= 16 {
                        let number = win.get(NUMBER);
                        let id = if task >= 19 {
                            Some(connector::read_id(number.trim()).map_err(
                                |_| "Indiquez le numéro du dossier en haut de la fenêtre.",
                            )?)
                        } else {
                            None
                        };
                        let message = desk::templates::command(
                            site.home(),
                            self.check,
                            task,
                            &text,
                            id,
                            |msg| {
                                !self.check
                                    && win.confirm(msg)
                                    && win.selected(PANEL) == CASES
                                    && win.selected(OPTION) == task
                                    && win.get(NUMBER) == number
                                    && win.get(ENTRY) == text
                                    && self.site().is_some_and(|s| s.home() == site.home())
                            },
                        )?;
                        win.set(OUTPUT, &message);
                        return Ok("Liste privée du poste. Aucune écriture GLPI.");
                    }
                    if matches!(task, 14 | 15) {
                        let number = win.get(NUMBER);
                        let id = connector::read_id(number.trim())
                            .map_err(|_| "Indiquez le numéro du dossier en haut de la fenêtre.")?;
                        if task == 14 {
                            let source = || {
                                if win.selected(PANEL) != CASES
                                    || win.selected(OPTION) != task
                                    || win.get(NUMBER) != number
                                    || self.site().is_none_or(|s| s.home() != site.home())
                                {
                                    return Err("Dossier modifié. Copie annulée.");
                                }
                                desk::personal_text(&site, self.check, id, true)
                            };
                            return self.copy_checked(
                                source,
                                &format!("le brouillon privé du dossier #{id}"),
                            );
                        }
                        win.set(OUTPUT, &desk::personal_text(&site, self.check, id, false)?);
                        return Ok(
                            "Passation privée. Dans le texte, Ctrl+Maj+C pour copier après confirmation.",
                        );
                    }
                    if task == 12 || task == 13 {
                        let b = self
                            .live()?
                            .binding()
                            .ok_or("Relisez le ticket à comparer ou à transmettre.")?;
                        let view = self.view.as_ref().ok_or("Fiche absente.")?;
                        if task == 12 {
                            win.set(
                                OUTPUT,
                                &desk::library(site.home(), self.check, None, |rows| {
                                    desk::compare(rows, b.ticket, view)
                                })?,
                            );
                        } else {
                            win.set(OUTPUT,&format!("Relève à vérifier • usage interne\r\n{}\r\n\r\n{}\r\n\r\nDerniers éléments visibles\r\n{}",site.ticket(b.ticket),view.render("",1),view.render("",2)));
                        }
                        return Ok("Lecture locale. Aucun envoi ni changement du dossier.");
                    }
                    let mut focus = None;
                    let change = match task {
                        0 => None,
                        1 => {
                            let b = self
                                .live()?
                                .binding()
                                .ok_or("Ouvrez une fiche et relisez-la.")?;
                            let view = self.view.as_ref().ok_or("Fiche absente.")?;
                            if !self.check&&!win.confirm(&format!("Conserver ou actualiser la copie locale du ticket #{} de {} ?\nLe contenu visible sera chiffré pour votre compte Windows et restera accessible après déconnexion. Les pièces jointes sont exclues.",b.ticket,site.home())){return Ok("Annulé.")}
                            if self.live()?.binding().as_ref() != Some(&b) {
                                return Err("La fiche a changé.");
                            }
                            Some((b.ticket, Edit::Save(view)))
                        }
                        _ => {
                            let id = connector::read_id(win.get(NUMBER).trim()).map_err(
                                |_| "Indiquez le numéro du dossier en haut de la fenêtre.",
                            )?;
                            let edit = match task {
                                2 => {
                                    focus = Some(id);
                                    None
                                }
                                3 => {
                                    focus = Some(id);
                                    Some(Edit::Note(&text))
                                }
                                4 => Some(Edit::Pin),
                                5 => Some(Edit::Remind),
                                6 => Some(Edit::ClearReminder),
                                8 => Some(Edit::Schedule(crate::schedule::parse(&text)?)),
                                9 => Some(Edit::Queue),
                                10 => Some(Edit::First),
                                11 => {
                                    let clean = desk::draft_text(&text)?;
                                    let question = if clean.is_empty() {
                                        format!("Effacer le brouillon privé du dossier #{id} ?")
                                    } else {
                                        format!(
                                            "Remplacer le brouillon privé du dossier #{id} par le texte saisi ?"
                                        )
                                    };
                                    if !self.check && !win.confirm(&question) {
                                        return Ok("Annulé.");
                                    }
                                    if policy::blocked()
                                        || policy::profile().active() != role
                                        || win.selected(PANEL) != CASES
                                        || win.selected(OPTION) != task
                                        || win.get(ENTRY) != text
                                        || connector::read_id(win.get(NUMBER).trim()).ok()
                                            != Some(id)
                                        || self.site().is_none_or(|s| s.home() != site.home())
                                    {
                                        return Err("Dossier ou profil modifié.");
                                    }
                                    focus = Some(id);
                                    Some(Edit::Draft(&text))
                                }
                                7 => {
                                    if self.check||!win.confirm(&format!("Supprimer le dossier #{id} de {}, sa copie, ses notes, ses tâches, son brouillon et son rappel locaux ? Le ticket GLPI restera intact.",site.home())){return Ok("Opération annulée.")}
                                    if policy::blocked()
                                        || policy::profile().active() != role
                                        || win.selected(PANEL) != CASES
                                        || win.selected(OPTION) != task
                                        || connector::read_id(win.get(NUMBER).trim()).ok()
                                            != Some(id)
                                        || self.site().is_none_or(|s| s.home() != site.home())
                                    {
                                        return Err("Dossier ou profil modifié.");
                                    }
                                    Some(Edit::Remove)
                                }
                                _ => return Ok("Opération annulée."),
                            };
                            edit.map(|op| (id, op))
                        }
                    };
                    let report = desk::library(site.home(), self.check, change, |rows| {
                        desk::display(rows, mode == DAY, focus)
                    })?;
                    win.set(OUTPUT, &report);
                    if cmd == PRIMARY && matches!(task, 3 | 8 | 11) {
                        win.set(ENTRY, "")
                    }
                    return Ok(if task == 0 {
                        "Dossiers de ce site • indiquez le numéro en haut, puis choisissez l’opération."
                    } else {
                        "Copie locale uniquement. Aucune modification envoyée à GLPI."
                    });
                }
                _ => (),
            }
            Ok("")
        })();
        match result {
            Ok(s) => win.status(s),
            Err(s) => {
                win.status(s);
                if cmd != PRIMARY || mode == CASES && option >= 22 {
                    win.set(OUTPUT, s)
                }
            }
        }
        // Never allow a later action to reuse stale values (including sibling
        // selects), nor navigate through a POST in the history. Issue only a GET.
        if matches!(result, Ok(actions::VERIFIED) | Err(actions::UNCERTAIN))
            && cmd == PRIMARY
            && mode == ACTIONS
            && win.get(ENTRY).is_empty()
            && let Some(b) = self.browser.as_ref()
            && let Some(binding) = b.binding()
        {
            b.go(&b.site.ticket(binding.ticket))?;
            self.outcome = Some((
                binding.ticket,
                if result.is_ok() {
                    "Modification vérifiée dans GLPI. Fiche actualisée."
                } else {
                    actions::UNCERTAIN
                },
            ));
            self.generation = None;
        }
        Ok(())
    }
}
