//! File copies and suggestions stay in the native window, outside WebView2.
use super::*;
use crate::{
    files::{Owner, STALE, Session, public},
    team::{self, Result as Local},
};
use std::{
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread::JoinHandle,
};

pub(super) const CHOICES: &[&str] = &[
    "Choisir un fichier du poste",
    "Charger le texte collé",
    "Conseiller les masquages",
    "Vérifier et préparer l’aperçu",
    "Enregistrer l’aperçu",
    "Ouvrir le dossier de la copie",
    "Rédiger un texte avec Relais",
    "Effacer la sélection et arrêter",
    "Recherche publique • Learn et Wikipédia…",
    "Recherche publique • ouvrir Bing…",
    "Recherche publique • ouvrir une source…",
];
const FORMAT: &str = "Modifiez le format (csv, tsv, md, txt, xlsx, docx), les numéros des colonnes à vider et le nettoyage du texte libre. Exemples : csv;1,3;oui ou txt;;non. Appliquez pour relire.";
const EMPTY: &str = "Choisissez d’abord un fichier ou chargez du texte.";
const START: &str = "CSV, TSV, Markdown, TXT, LOG, DOCX ou XLSX • 16 Mio au maximum. Le fichier original reste intact. Le contenu en mémoire est oublié après 20 minutes ou en quittant ce volet.";
enum Reply {
    Loaded(Box<Session>),
    Proposal(Local<String>),
    Draft(String),
    Web(public::Results),
}
struct Job {
    stop: Arc<AtomicBool>,
    handle: Option<JoinHandle<Local<Reply>>>,
}
impl Drop for Job {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Release)
    }
}
#[derive(Default)]
pub(super) struct Files {
    owner: Option<Owner>,
    job: Option<Job>,
    session: Option<Session>,
    results: Option<public::Results>,
    plan: String,
    preview: Option<(String, String)>,
}
impl Files {
    pub(super) fn pending(&self) -> bool {
        self.job.is_some()
    }
    pub(super) fn active(&self) -> bool {
        self.owner.is_some()
    }
    fn session(&self) -> Local<&Session> {
        self.session.as_ref().ok_or(EMPTY)
    }
    fn launch(
        &mut self,
        job: impl FnOnce(Arc<AtomicBool>) -> Local<Reply> + Send + 'static,
    ) -> Local<()> {
        let stop = Arc::new(AtomicBool::new(false));
        let flag = stop.clone();
        let handle = std::thread::Builder::new()
            .spawn(move || job(flag))
            .map_err(|_| team::IO)?;
        self.job = Some(Job {
            stop,
            handle: Some(handle),
        });
        Ok(())
    }
    fn invalidate(&mut self) {
        self.preview = None;
        if let Some(session) = &mut self.session {
            session.invalidate()
        }
    }
    fn install(&mut self, win: &Window, s: Session) -> Local<()> {
        self.plan = s.suggest("")?.0;
        win.set(ENTRY, "");
        win.set(OUTPUT,&format!("{}\r\n\r\nChoisissez « Vérifier et préparer l’aperçu » pour contrôler les options proposées.",s.overview()?));
        self.session = Some(s);
        win.status("Copie en mémoire. Aucun original modifié.");
        Ok(())
    }
}
pub(super) fn file_dialog(win: &Window, extension: Option<&str>) -> Local<PathBuf> {
    let filter = extension.map_or_else(
        || "Textes, tableaux et Word\0*.txt;*.md;*.csv;*.tsv;*.log;*.docx;*.xlsx\0".to_owned(),
        |v| format!("Copie {v}\0*.{v}\0"),
    );
    let suggested = extension.map_or_else(String::new, |ext| format!("GLPI-Pilot-export.{ext}"));
    dialog(win, extension, &suggested, &filter)
}
pub(super) enum Selection {
    Report,
    LoadList,
    ExportList,
    Corpus,
    Differences,
    LoadSources,
    ExportSources,
    Material,
}
impl Selection {
    fn properties(&self) -> (Option<&'static str>, &'static str, &'static str) {
        match self {
            Self::Report => (
                Some("json"),
                "epreuve-assistant.json",
                "Rapport JSON\0*.json\0",
            ),
            Self::LoadList => (None, "", "Listes locales\0*.csv;*.tsv;*.txt;*.xlsx\0"),
            Self::Differences => (
                Some("json"),
                "ecarts-glpi.json",
                "Diagnostic privé JSON\0*.json\0",
            ),
            Self::Corpus => (
                Some("jsonl"),
                "GLPI-Pilot-corpus.jsonl",
                "Bibliothèque JSONL\0*.jsonl\0",
            ),
            Self::ExportList => (
                Some("csv"),
                "tickets.csv",
                "Liste CSV ou Excel\0*.csv;*.xlsx\0",
            ),
            Self::LoadSources => (None, "", "Sources JSON\0*.json\0"),
            Self::ExportSources => (Some("json"), "sources-glpi.json", "Sources JSON\0*.json\0"),
            Self::Material => (Some("html"), "materiel.html", "Fiches HTML\0*.html\0"),
        }
    }
    pub(super) fn path(&self, win: &Window, input: &str, check: bool) -> Local<String> {
        if !input.is_empty() {
            return Ok(input.to_owned());
        }
        if check {
            return Err("Choix annulé.");
        }
        let (ext, suggested, filter) = self.properties();
        dialog(win, ext, suggested, filter)?
            .into_os_string()
            .into_string()
            .map_err(|_| team::IO)
    }
}
pub(super) fn dialog(
    win: &Window,
    extension: Option<&str>,
    suggested: &str,
    filter: &str,
) -> Local<PathBuf> {
    let name = choose(win, extension, suggested, filter, false)?;
    let end = name.iter().position(|c| *c == 0).ok_or(team::IO)?;
    Ok(PathBuf::from(
        String::from_utf16(&name[..end]).map_err(|_| team::IO)?,
    ))
}
pub(super) fn documents(win: &Window, filter: &str) -> Local<String> {
    document_paths(&choose(win, None, "", filter, true)?)
}
fn document_paths(buffer: &[u16]) -> Local<String> {
    let mut parts = buffer
        .split(|c| *c == 0)
        .take_while(|v| !v.is_empty())
        .map(|v| String::from_utf16(v).map_err(|_| team::IO));
    let dir = parts.next().ok_or(team::IO)??;
    if dir.contains(['\n', '\r']) || !Path::new(&dir).is_absolute() {
        return Err(team::IO);
    }
    let mut paths = Vec::new();
    for file in parts {
        let file = file?;
        if file.contains(['\n', '\r', ':', '/', '\\']) || matches!(file.as_str(), "." | "..") {
            return Err(team::IO);
        }
        let path = Path::new(&dir).join(file);
        paths.push(path.to_str().ok_or(team::IO)?.to_owned());
    }
    Ok(if paths.is_empty() {
        dir
    } else {
        paths.join("\n")
    })
}
fn choose(
    win: &Window,
    extension: Option<&str>,
    suggested: &str,
    filter: &str,
    multi: bool,
) -> Local<Vec<u16>> {
    let mut name = wide(suggested);
    name.resize(32768, 0);
    let ext = wide(extension.unwrap_or_default());
    let filter = wide(filter);
    let initial = extension.and_then(|_| super::folders::initial());
    let mut dialog = OPENFILENAMEW {
        lpstrInitialDir: initial.as_ref().map_or(std::ptr::null(), |p| p.as_ptr()),
        lStructSize: size_of::<OPENFILENAMEW>() as u32,
        hwndOwner: win.hwnd,
        lpstrFile: name.as_mut_ptr(),
        nMaxFile: name.len() as u32,
        lpstrTitle: if multi {
            w!("Sélectionner des guides du poste")
        } else if extension.is_some() {
            w!("Enregistrer une nouvelle copie")
        } else {
            w!("Sélectionner un fichier du poste")
        },
        lpstrDefExt: ext.as_ptr(),
        lpstrFilter: filter.as_ptr(),
        Flags: OFN_PATHMUSTEXIST
            | OFN_NOCHANGEDIR
            | OFN_NODEREFERENCELINKS
            | OFN_DONTADDTORECENT
            | if multi {
                OFN_EXPLORER | OFN_ALLOWMULTISELECT
            } else {
                0
            }
            | if extension.is_some() {
                OFN_NOTESTFILECREATE
            } else {
                OFN_FILEMUSTEXIST
            },
        ..Default::default()
    };
    let ok = unsafe {
        if extension.is_some() {
            GetSaveFileNameW(&mut dialog)
        } else {
            GetOpenFileNameW(&mut dialog)
        }
    };
    if ok == 0 {
        if multi && unsafe { CommDlgExtendedError() } != 0 {
            return Err("Sélection impossible. Choisissez moins de fichiers à la fois.");
        }
        return Err("Choix annulé.");
    }
    Ok(name)
}
#[test]
fn guide_selection_keeps_only_children_of_the_chosen_folder() {
    let decode = |s: &str| document_paths(&wide(s));
    assert_eq!(decode("C:\\Guides\\A.txt\0").unwrap(), "C:\\Guides\\A.txt");
    assert_eq!(
        decode("C:\\Guides\0A.txt\0École.md\0").unwrap(),
        "C:\\Guides\\A.txt\nC:\\Guides\\École.md"
    );
    for name in ["..", "..\\a", "D:\\a", "f\nC:\\a", "f:a"] {
        assert!(decode(&format!("C:\\Guides\0{name}\0")).is_err());
    }
}
pub(super) fn open_folder(win: &Window, path: &Path) -> Local<()> {
    use windows_sys::Win32::UI::Shell::ShellExecuteW;
    let folder = wide(path.to_str().ok_or(team::IO)?);
    let result = unsafe {
        ShellExecuteW(
            win.hwnd,
            w!("open"),
            folder.as_ptr(),
            null(),
            null(),
            SW_SHOWNORMAL,
        )
    };
    if result as isize <= 32 {
        return Err("Le dossier ne peut pas être ouvert.");
    }
    Ok(())
}
fn current(win: &Window, browser: Option<&Browser>, demo: bool) -> Local<Owner> {
    if win.selected(PANEL) != FILES {
        return Err(STALE);
    }
    let site = browser
        .map(|b| b.site.clone())
        .or_else(|| Site::parse(&win.get(HOST)));
    let mut owner = Owner::new(
        site.as_ref().map_or("", |s| s.home()),
        policy::profile().active(),
        policy::blocked(),
        demo,
    )?;
    if let Some(b) = browser {
        owner.generation = Some(b.current().ok_or(STALE)?)
    }
    Ok(owner)
}
impl App {
    pub(super) fn verify_copy(&self) -> Local<()> {
        if !self.check || self.win.selected(PANEL) != FILES || policy::blocked() {
            return Err(STALE);
        }
        let owner = Owner::new(fixture::HOME, policy::profile().active(), false, false)?;
        let mut sample = Session::paste(owner.clone(), "Nom;Groupe\r\nFictif;Nord")?;
        let (plan, _) = sample.suggest("")?;
        self.win.set(ENTRY, &plan);
        let (code, report) = sample.preview(&owner, &self.win.get(ENTRY))?;
        self.win.set(OUTPUT, &report);
        if self.win.get(OUTPUT) != report
            || report.contains("Fictif")
            || !report.contains("Nord")
            || sample.format(&code)? != "xlsx"
        {
            return Err(STALE);
        }
        sample.invalidate();
        if sample.format(&code).is_ok() {
            return Err(STALE);
        }
        self.win.set(ENTRY, "");
        self.win.set(OUTPUT, "");
        Ok(())
    }
    pub(super) fn verify_copy_model(&self) -> Local<JoinHandle<Local<bool>>> {
        if !self.check_ai || !self.check || self.win.selected(PANEL) != FILES || policy::blocked() {
            return Err(STALE);
        }
        let owner = Owner::new(fixture::HOME, policy::profile().active(), false, false)?;
        let sample = Session::paste(owner, "Nom;Groupe\r\nFictif;Nord")?;
        let outline = sample.outline()?;
        if outline.contains("Fictif") || outline.contains("Nord") {
            return Err(STALE);
        }
        std::thread::Builder::new()
            .spawn(move || {
                let reply = crate::assistant::assist_copy(
                    "Propose un CSV sans la première colonne.",
                    Some(&outline),
                    || false,
                )?;
                let (options, used) = sample.suggest(&reply)?;
                if reply.trim().is_empty()
                    || !options.ends_with(";oui")
                    || !options
                        .split(';')
                        .nth(1)
                        .is_some_and(|v| v.split(',').any(|i| i == "1"))
                {
                    return Err(STALE);
                }
                Ok(used)
            })
            .map_err(|_| team::IO)
    }
    pub(super) fn files_command(&mut self, cmd: usize) -> Local<()> {
        let win = &self.win;
        let op = win.selected(OPTION);
        let files = &mut self.files;
        let browser = self.browser.as_ref();
        let demo = self.check;
        let owner = current(win, browser, demo)?;
        if cmd == SECOND || op == 7 && cmd == PRIMARY {
            *files = Default::default();
            win.set(ENTRY, "");
            win.set(
                OUTPUT,
                "Sélection et aperçu effacés. Les fichiers sur disque restent intacts.",
            );
            win.status("Traitement abandonné.");
            return Ok(());
        }
        if files.owner.as_ref().is_some_and(|o| o != &owner)
            || files
                .session
                .as_ref()
                .is_some_and(|s| s.check(&owner).is_err())
        {
            *files = Default::default();
            win.set(ENTRY, "");
            return Err(STALE);
        }
        files.owner = Some(owner.clone());
        if files.job.is_some() {
            return Err("Traitement en cours. Effacez pour l’interrompre.");
        }
        if op != 4 {
            files.invalidate()
        }
        if cmd != PRIMARY {
            if op != 4 {
                win.set(ENTRY, "")
            }
            let text=match op{
                0=>START.to_string(),
                1=>"Collez du texte dans le champ (Ctrl+V), puis appliquez. Le contenu remplace la sélection précédente.".into(),
                2=>format!("{}\r\n\r\nIndiquez le résultat souhaité. Relais reçoit les titres de colonnes, le nombre de lignes et votre consigne, sans les valeurs des lignes.",files.session()?.overview()?),
                3=>{win.set(ENTRY,&files.plan);format!("{}\r\n\r\n{FORMAT}",files.session()?.overview()?)},
                4=>files.preview.as_ref().ok_or("Préparez d’abord un aperçu.")?.1.clone(),
                5=>"Ouvrez le dossier local de la dernière copie enregistrée dans ce volet.".into(),
                6=>"Indiquez le document à rédiger. Seule votre consigne est envoyée au modèle local. Le brouillon remplace la sélection après confirmation.".into(),
                8|9=>"Écrivez seulement les termes publics, sans données internes ni identifiants. Vous relirez la recherche avant tout envoi. Le contenu des fichiers reste sur le poste.".into(),
                10=>format!("Saisissez le numéro de la source à ouvrir dans le navigateur.\r\n\r\n{}",files.results.as_ref().ok_or("Commencez par une recherche publique dans ce volet.")?.show(&owner)?),
                _=>"Abandonner la sélection, la proposition et l’aperçu sur ce poste.".into()
            };
            win.set(OUTPUT, &text);
            win.status(if op >= 8 {
                "Accès externe uniquement sur confirmation."
            } else {
                "Copies locales • aucune écriture dans GLPI."
            });
            return Ok(());
        }
        let input = win.get(ENTRY);
        let check = || {
            let now = current(win, browser, demo)?;
            if now != owner || win.selected(OPTION) != op || win.get(ENTRY) != input {
                return Err(STALE);
            }
            Ok(now)
        };
        if op < 8 {
            files.results = None
        }
        match op {
            8 | 9 => {
                files.results = None;
                let question = glpi_pilot::copies::public::Question::parse(&input)?;
                let action = if op == 8 {
                    "Envoyer ces termes à Microsoft Learn et Wikipédia pour consulter les extraits publics ?"
                } else {
                    "Ouvrir cette recherche Bing dans le navigateur par défaut, avec son historique et ses réglages ?"
                };
                if !win.confirm(&format!("{action}\n\n{input}\n\nVérifiez qu’aucun nom, secret, numéro de ticket ou renseignement interne n’apparaît ici.")){return Err("Recherche annulée.")}
                let current = check()?;
                if op == 9 {
                    public::open(win.hwnd, &question.browser())?;
                    win.set(ENTRY, "");
                    win.set(OUTPUT, "Recherche ouverte dans le navigateur.");
                    return Ok(());
                }
                files.launch(move |stop| {
                    public::Results::search(current, &question, &stop).map(Reply::Web)
                })?;
                win.set(ENTRY, "");
                win.set(
                    OUTPUT,
                    "Recherche publique en cours. Effacer abandonne la consultation.",
                );
                win.status("Les pages des résultats ne seront pas téléchargées.");
                return Ok(());
            }
            10 => {
                let hits = files
                    .results
                    .as_ref()
                    .ok_or("Commencez par une recherche publique dans ce volet.")?;
                let url = hits.link(&owner, &input)?;
                if !win.confirm(&format!(
                    "Ouvrir cette source publique dans le navigateur par défaut ?\n{url}"
                )) {
                    return Err("Ouverture annulée.");
                }
                let active = check()?;
                public::open(win.hwnd, hits.link(&active, &input)?)?;
                win.set(ENTRY, "");
                win.status("Source ouverte dans le navigateur.");
                return Ok(());
            }
            0 | 1 => {
                let path = if op == 0 {
                    Some(file_dialog(win, None)?)
                } else {
                    None
                };
                let active = check()?;
                files.launch(move |_| match path {
                    Some(p) => Session::load(active, &p).map(Box::new).map(Reply::Loaded),
                    None => Session::paste(active, &input)
                        .map(Box::new)
                        .map(Reply::Loaded),
                })?;
                win.set(ENTRY, "");
            }
            2 | 6 => {
                if input.trim().is_empty() || input.encode_utf16().count() > 2000 {
                    return Err("Saisissez une consigne de 2 000 caractères au maximum.");
                }
                let outline = if op == 2 {
                    Some(files.session()?.outline()?)
                } else {
                    None
                };
                if !win.confirm(if op==2{"Transmettre la consigne, les titres et le nombre de lignes au moteur local ? Le modèle ne peut ni enregistrer ni lever un masquage."}else{"Transmettre la consigne au moteur local et remplacer la sélection par le brouillon reçu ?"}){return Err("Génération annulée.")}
                check()?;
                if let Some(s) = &files.session {
                    s.check(&owner)?
                }
                self.power.request(self.check)?;
                files.launch(move |stop| {
                    let reply = crate::assistant::assist_copy(&input, outline.as_deref(), || {
                        stop.load(Ordering::Acquire)
                    });
                    if op == 2 {
                        Ok(Reply::Proposal(reply))
                    } else {
                        reply.map(Reply::Draft)
                    }
                })?;
            }
            3 => {
                let (code, report) = files
                    .session
                    .as_mut()
                    .ok_or(EMPTY)?
                    .preview(&owner, &input)?;
                files.plan = input;
                win.set(OUTPUT, &report);
                files.preview = Some((code, report));
                win.status("Aperçu en mémoire • aucun fichier écrit.");
                return Ok(());
            }
            4 => {
                let (token, report) = files.preview.as_ref().ok_or(STALE)?;
                if files.plan != input || win.get(OUTPUT) != *report {
                    files.invalidate();
                    return Err(STALE);
                }
                let s = files.session.as_mut().ok_or(EMPTY)?;
                let fmt = s.format(token)?;
                if !win.confirm(&format!("Créer une copie {fmt} avec les options relues ?\nLa détection n’est pas exhaustive. Les lignes au-delà de l’aperçu peuvent contenir des données privées.")){return Err("Enregistrement annulé.")}
                s.check(&check()?)?;
                let dest = file_dialog(win, Some(fmt))?;
                s.save(&dest, token, true, check)?;
                files.invalidate();
                files.plan.clear();
                win.set(ENTRY, "");
                win.set(OUTPUT,"Copie créée. Le contenu a été retiré de la sélection. Vous pouvez ouvrir son dossier pendant 20 minutes.");
                win.status("Nouvelle copie enregistrée.");
                return Ok(());
            }
            5 => {
                open_folder(win, files.session()?.folder(&check()?)?)?;
                win.status("Dossier ouvert.");
                return Ok(());
            }
            _ => return Err(STALE),
        }
        win.set(OUTPUT, "Traitement local en cours…");
        win.status("Effacer pour abandonner.");
        Ok(())
    }
    pub(super) fn files_tick(&mut self) -> Local<()> {
        if !self.files.active() {
            return Ok(());
        }
        let win = &self.win;
        let owner = current(win, self.browser.as_ref(), self.check)?;
        let files = &mut self.files;
        if files.owner.as_ref() != Some(&owner) {
            return Err(STALE);
        }
        if let Some(s) = &files.session {
            s.check(&owner)?
        }
        if files.preview.is_some() && win.get(ENTRY) != files.plan {
            files.invalidate();
            win.set(OUTPUT, "Options modifiées. Refaites l’aperçu.")
        }
        if !files
            .job
            .as_ref()
            .and_then(|j| j.handle.as_ref())
            .is_some_and(JoinHandle::is_finished)
        {
            return Ok(());
        }
        let handle = files
            .job
            .take()
            .and_then(|mut j| j.handle.take())
            .ok_or(STALE)?;
        match handle.join().map_err(|_| team::IO)?? {
            Reply::Web(results) => {
                if win.selected(OPTION) != 8 {
                    return Err(STALE);
                }
                let text = results.show(&owner)?;
                win.set(OUTPUT, &text);
                win.status("Pour consulter une page, choisissez Ouvrir une source.");
                files.results = Some(results);
            }
            Reply::Loaded(s) => files.install(win, *s)?,
            Reply::Proposal(reply) => {
                let (suggestion, model) = files
                    .session()?
                    .suggest(reply.as_deref().unwrap_or_default())?;
                files.plan = suggestion;
                win.set(ENTRY, "");
                win.set(OUTPUT,&format!("{}\r\n{}\r\nChoisissez « Vérifier et préparer l’aperçu ».",if model{"Détection locale complétée par Relais."}else{"Détection locale uniquement. Moteur indisponible ou proposition non conforme."},files.plan));
                win.status("Options proposées • aucun fichier écrit.");
            }
            Reply::Draft(body) => {
                let s = Session::paste(owner, &body)?;
                files.install(win, s)?;
                win.set(
                    OUTPUT,
                    &format!("Brouillon à relire avant enregistrement.\r\n\r\n{body}"),
                );
            }
        }
        Ok(())
    }
}
