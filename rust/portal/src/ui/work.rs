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
    "Calendrier reçu",
];
pub(super) const MAPS: &[&str] = &[
    "Afficher les lieux",
    "Rechercher un lieu",
    "Préparer une tournée",
    "Voir la tournée enregistrée",
    "Sélectionner par identifiants",
    "Tickets de la page par lieu",
    "Lieux à proximité",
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
fn local(check: bool) -> team::Result<PathBuf> {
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
            .map_err(|_| team::IO)?;
        Ok(Self {
            stopped,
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
            || self.site().is_none_or(|s| s.home() != job.site)
            || require(role(), job.panel == ADMIN).is_err()
        {
            return;
        }
        self.win.set(SECOND, "Actualiser");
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
        require(role(), admin)?;
        let site = self
            .site()
            .ok_or("Indiquez la racine HTTPS de GLPI. La connexion est facultative.")?;
        if self.check && site.home() != fixture::HOME {
            return Err("Site hors simulation.");
        }
        if let Some(job) = &self.sync_job {
            if mode == job.panel {
                win.set(SECOND, "Arrêter");
            }
            if cmd == SECOND && mode == job.panel {
                job.stopped.store(true, Ordering::Release);
                return Err("Arrêt demandé. Les écritures déjà reçues sont conservées.");
            }
            return Err(
                "Échange d’équipe en cours. Cliquez sur Arrêter dans le volet de départ pour demander l’arrêt.",
            );
        }
        let mut store = Store::open(&local(self.check)?, site.home(), role())?;
        let i = win.selected(OPTION);
        let run = cmd == PRIMARY;
        let input = win.get(ENTRY);
        let text = input.trim();
        let mut message = "Lecture locale.";
        let mut refresh = false;
        let result = match mode {
            TEAM if i == 15 => store.appointments(),
            TEAM => {
                let help = match i {
                    1 => "Chemin absolu du dossier d’équipe autorisé.",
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
                        2 | 10 => {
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
                                            store.folder().display()
                                        ),
                                    )?;
                                }
                            }
                            self.sync_job = Some(Job::start(
                                site.home(),
                                mode,
                                store,
                                Request::Exchange(i == 10),
                            )?);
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
            MAP => {
                let mut hint=match i{
                    1=>"Saisissez le nom ou l’identifiant d’un lieu.",
                    5=>"Indiquez le nom de la colonne de lieu. Le calcul utilise uniquement les tickets de la page courante.",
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
                let ordered = i == 3 || run && i == 2;
                let rows = if run && i == 5 {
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
                    let (result, report) =
                        store
                            .atlas()
                            .group_page(&table.columns, &table.rows, text)?;
                    hint = report;
                    result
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
                if ordered {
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
                if rows.is_empty() {
                    lines.push("Aucun lieu dans cette sélection.".into())
                }
                cartography::update(win.item(CANVAS), rows, ordered);
                lines.join("\r\n\r\n")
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
#[cfg(test)]
mod tests {
    use super::*;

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
