//! Native commands live outside the web page. Only the STA reads or changes
//! HWNDs and WebView2 objects. A posted command avoids reentrancy from COM.
use crate::{
    actions,
    assistant::Assistant,
    browser::{Browser, DENIED, Notice},
    desk::{self, Edit},
    fixture, policy,
    read::View,
    site::{Page, Site},
    transfer,
};
use glpi_pilot::{connector, permissions::Role, ticket};
use std::{
    io::Write,
    ptr::{null, null_mut},
    time::{Duration, Instant},
};
use windows::Win32::{
    Foundation::{HWND as Parent, RECT as Bounds},
    System::Com::{COINIT_APARTMENTTHREADED, CoInitializeEx, CoUninitialize},
};
use windows_sys::{
    Win32::{
        Foundation::*,
        Graphics::Gdi::*,
        System::{LibraryLoader::GetModuleHandleW, RemoteDesktop::*},
        UI::{
            Controls::{Dialogs::*, EM_GETMODIFY, EM_SETCUEBANNER, EM_SETLIMITTEXT},
            HiDpi::*,
            Input::KeyboardAndMouse::*,
            WindowsAndMessaging::*,
        },
    },
    core::w,
};

const ACT: u32 = WM_APP + 10;
const REMINDER_CALLBACK: u32 = WM_APP + 0x640;
thread_local! {
    // No host borrow in the window procedure, even during a nested COM loop.
    static SHOWN_REMINDER: std::cell::Cell<Option<(HWND, u32)>> = const { std::cell::Cell::new(None) };
}
const HOST: usize = 1;
const CONNECT: usize = 2;
const QUERY: usize = 3;
const LIST: usize = 4;
const NUMBER: usize = 5;
const TICKET: usize = 6;
const READ: usize = 7;
const FILTER: usize = 8;
const OUTPUT: usize = 9;
const STATUS: usize = 10;
const RESIZE: usize = 11;
const QUIT: usize = 12;
const END_LOOP: usize = 26;
const HOME: usize = 13;
const LOGO: usize = 14;
const SUMMARY: usize = 15;
const TICK: usize = 16;
const LINKS: usize = 17;
const OPEN: usize = 18;
const WELCOME: usize = 19;
const PANEL: usize = 20;
const OPTION: usize = 21;
const ENTRY: usize = 22;
const PRIMARY: usize = 23;
const SECOND: usize = 24;
const COPY_OUTPUT: usize = 25;
const READER: usize = 0;
const ACTIONS: usize = 1;
const ASSIST: usize = 2;
const LOG: usize = 3;
const CASES: usize = 4;
const DAY: usize = 5;
const BOARD: usize = 6;
const PROFILE_VIEW: usize = 7;
const ANALYSIS: usize = 8;
const AGENDA: usize = 9;
const QUEUE: usize = 10;
const TEAM: usize = 11;
const MAP: usize = 12;
const ADMIN: usize = 13;
const CANVAS: usize = 25;
const LIBRARY: usize = 14;
const COLLECT: usize = 15;
const TOURS: usize = 16;
const DISPATCH: usize = 17;
const GUIDES: usize = 18;
const FILES: usize = 19;
const SOURCES: usize = 20;
const LISTS: usize = 21;
const STUDY: usize = 22;
const PANELS: [&str; 23] = [
    "Lecture",
    "Actions GLPI",
    "Assistant",
    "Journal",
    "Dossiers locaux",
    "Ma journée",
    "Tableau de bord",
    "Profils et moteur",
    "Assistant • analyse",
    "Agenda",
    "File de travail",
    "Équipe • synchronisation",
    "Carte et tournées",
    "Administration",
    "Tickets • PostgreSQL et dossier",
    "Collecte et conversations",
    "Tournées • planning",
    "Techniciens • répartition",
    "Relais • guides du poste",
    "Relais • copies de fichiers",
    "Sources GLPI",
    "Listes locales et simulations",
    "Relais • savoir du service",
];
const CASE_TASKS: [&str; 30] = [
    "Voir les copies",
    "Conserver la fiche ouverte",
    "Lire une copie par numéro",
    "Ajouter une note privée",
    "Épingler / détacher",
    "Rappeler dans une heure",
    "Acquitter le rappel",
    "Retirer la copie locale",
    "Planifier • AAAA-MM-JJ HH:MM",
    "Ajouter / retirer de la file",
    "Placer en tête de file",
    "Conserver un brouillon privé",
    "Comparer avec la fiche ouverte",
    "Préparer une relève",
    "Copier le brouillon privé…",
    "Passation de la copie locale",
    "Modèles de tâches • liste",
    "Modèles • enregistrer ou remplacer…",
    "Modèles • retirer par nom…",
    "Tâches • ajouter un modèle au dossier…",
    "Tâches • cocher ou décocher par numéro…",
    "Tâches • retirer par numéro…",
    "Lecture • rubriques et code",
    "Lecture • filtrer une rubrique",
    "Lecture • cellule complète",
    "Lecture • rechercher dans la fiche",
    "Lecture • documents ou relations",
    "Lecture • échéances et attentes",
    "Lecture • mémoriser ma position…",
    "Lecture • reprendre ma position",
];
const HELP: &str = "Indiquez le répertoire HTTPS de GLPI, puis choisissez Connexion.";
const FAILED: &str =
    "La fenêtre n’a pas pu démarrer. Vérifiez le composant Microsoft Edge WebView2.";
const PROFILE: &str = "Profil utilisateur • La lecture de tickets requiert le profil technicien.";
const NAME: *const u16 = w!("GlpiPilotPortalRust64");
type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;

pub(crate) fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
unsafe extern "system" fn proc(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    unsafe {
        let command = match msg {
            WM_COMMAND
                if wp >> 16 == BN_CLICKED as usize
                    || (matches!(wp & 0xffff, LINKS | SUMMARY | PANEL | OPTION)
                        && wp >> 16 == CBN_SELCHANGE as usize)
                    || (wp & 0xffff == FILTER && wp >> 16 == EN_CHANGE as usize) =>
            {
                wp & 0xffff
            }
            WM_WTSSESSION_CHANGE => {
                match wp as u32 {
                    WTS_SESSION_LOCK | WTS_REMOTE_DISCONNECT | WTS_CONSOLE_DISCONNECT => {
                        policy::session(true)
                    }
                    WTS_SESSION_UNLOCK | WTS_REMOTE_CONNECT | WTS_CONSOLE_CONNECT => {
                        policy::session(false)
                    }
                    _ => (),
                }
                return 0;
            }
            WM_SYSCOMMAND if wp & 0xfff0 == screens::PLACE => screens::PLACE,
            WM_SYSCOMMAND if wp & 0xfff0 == screens::CHOOSE => screens::CHOOSE,
            WM_SYSCOMMAND if wp & 0xfff0 == original::TOOLS => original::TOOLS,
            WM_SIZE => RESIZE,
            WM_CLOSE => QUIT,
            WM_DPICHANGED => {
                let r = &*(lp as *const RECT);
                SetWindowPos(
                    hwnd,
                    null_mut(),
                    r.left,
                    r.top,
                    r.right - r.left,
                    r.bottom - r.top,
                    SWP_NOZORDER | SWP_NOACTIVATE,
                );
                RESIZE
            }
            WM_GETMINMAXINFO => {
                let info = &mut *(lp as *mut MINMAXINFO);
                let dpi = GetDpiForWindow(hwnd).max(96) as i32;
                info.ptMinTrackSize = POINT {
                    x: 780 * dpi / 96,
                    y: 510 * dpi / 96,
                };
                return 0;
            }
            REMINDER_CALLBACK => {
                if lp as u32 == windows_sys::Win32::UI::Shell::NIN_BALLOONSHOW {
                    SHOWN_REMINDER.set(Some((hwnd, wp as u32)));
                }
                return 0;
            }
            WM_DESTROY => {
                PostQuitMessage(0);
                return 0;
            }
            _ => return DefWindowProcW(hwnd, msg, wp, lp),
        };
        PostMessageW(hwnd, ACT, command, 0);
        0
    }
}
struct Window {
    hwnd: HWND,
    font: HFONT,
    bold: HFONT,
    dpi: i32,
}
impl Drop for Window {
    fn drop(&mut self) {
        unsafe {
            WTSUnRegisterSessionNotification(self.hwnd);
            KillTimer(self.hwnd, 1);
            DestroyWindow(self.hwnd);
            DeleteObject(self.font);
            DeleteObject(self.bold);
        }
    }
}
impl Window {
    fn new(check: bool, original: bool) -> Result<Self> {
        unsafe {
            let module = GetModuleHandleW(null());
            let class = WNDCLASSW {
                lpfnWndProc: Some(proc),
                hInstance: module,
                lpszClassName: NAME,
                hCursor: LoadCursorW(null_mut(), IDC_ARROW),
                hbrBackground: (COLOR_WINDOW + 1) as HBRUSH,
                ..Default::default()
            };
            if RegisterClassW(&class) == 0 || !crate::cartography::register(module) {
                return Err(FAILED.into());
            }
            let dpi = GetDpiForSystem().max(96) as i32;
            let mut work = RECT::default();
            SystemParametersInfoW(SPI_GETWORKAREA, 0, (&mut work as *mut RECT).cast(), 0);
            let width = (1300 * dpi / 96).min(work.right - work.left - 20);
            let height = (830 * dpi / 96).min(work.bottom - work.top - 20);
            let hwnd = CreateWindowExW(
                0,
                NAME,
                if original {
                    w!("GLPI Pilot")
                } else {
                    w!("GLPI Pilot   •   Outils Rust")
                },
                WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
                work.left + 10,
                work.top + 10,
                width,
                height,
                null_mut(),
                null_mut(),
                module,
                null(),
            );
            if hwnd.is_null() {
                return Err(FAILED.into());
            }
            let mut win = Window {
                hwnd,
                font: null_mut(),
                bold: null_mut(),
                dpi: 0,
            };
            if original {
                win.screen_menu()?;
                if !check {
                    let menu = GetSystemMenu(hwnd, 0);
                    AppendMenuW(
                        menu,
                        MF_STRING,
                        original::TOOLS,
                        w!("Outils Rust complémentaires…"),
                    );
                }
                let zoom = !check && win.restore_screen().unwrap_or(false);
                if WTSRegisterSessionNotification(hwnd, NOTIFY_FOR_THIS_SESSION) == 0
                    || SetTimer(hwnd, 1, 65, None) == 0
                {
                    return Err(FAILED.into());
                }
                ShowWindow(
                    hwnd,
                    if check
                        && std::env::args_os()
                            .nth(1)
                            .is_none_or(|s| s != "--check-tabs")
                    {
                        SW_SHOWNOACTIVATE
                    } else if zoom {
                        SW_SHOWMAXIMIZED
                    } else {
                        SW_SHOW
                    },
                );
                return Ok(win);
            }
            for (id, text) in [
                (LOGO, "GLPI Pilot"),
                (HOST, "https://glpi.exemple.fr/glpi/"),
                (CONNECT, "Connexion"),
                (HOME, "Accueil"),
                (QUERY, "Titre à rechercher"),
                (LIST, "Voir les tickets"),
                (NUMBER, "N° de ticket"),
                (TICKET, "Ouvrir"),
                (READ, "Relire la page"),
                (CANVAS, ""),
                (PANEL, ""),
                (SUMMARY, "Lecture du ticket"),
                (OPTION, ""),
                (FILTER, "Filtrer les lignes affichées"),
                (
                    WELCOME,
                    "Consulter les tickets GLPI\r\n\r\nSaisissez l’adresse de votre installation puis ouvrez une session privée.\r\n\r\nVous pourrez chercher un titre ou un numéro, consulter les suivis et enregistrer les documents de la fiche.\r\n\r\nSeuls les éléments visibles sont repris dans le volet de lecture.",
                ),
                (OUTPUT, ""),
                (ENTRY, ""),
                (PRIMARY, ""),
                (SECOND, ""),
                (STATUS, HELP),
                (LINKS, ""),
                (OPEN, "Ouvrir"),
            ] {
                let (class, flags, ex) = match id {
                    LINKS | SUMMARY | PANEL | OPTION => (
                        w!("COMBOBOX"),
                        WS_TABSTOP | WS_VSCROLL | CBS_DROPDOWNLIST as u32,
                        0,
                    ),
                    ENTRY => (
                        w!("EDIT"),
                        WS_TABSTOP
                            | WS_VSCROLL
                            | (ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN) as u32,
                        WS_EX_CLIENTEDGE,
                    ),
                    CANVAS => (crate::cartography::CLASS, 0, WS_EX_CLIENTEDGE),
                    OUTPUT => (
                        w!("EDIT"),
                        WS_TABSTOP
                            | WS_VSCROLL
                            | (ES_READONLY | ES_MULTILINE | ES_AUTOVSCROLL) as u32,
                        WS_EX_CLIENTEDGE,
                    ),
                    HOST | QUERY | NUMBER | FILTER => (
                        w!("EDIT"),
                        WS_TABSTOP | ES_AUTOHSCROLL as u32,
                        WS_EX_CLIENTEDGE,
                    ),
                    WELCOME => (w!("STATIC"), 0x80, 0),
                    STATUS | LOGO => (w!("STATIC"), 0x0200 | 0x80, 0),
                    _ => (w!("BUTTON"), WS_TABSTOP | BS_PUSHBUTTON as u32, 0),
                };
                let input = matches!(id, HOST | QUERY | NUMBER | FILTER);
                let child = CreateWindowExW(
                    ex,
                    class,
                    wide(if input { "" } else { text }).as_ptr(),
                    WS_CHILD | WS_VISIBLE | flags,
                    0,
                    0,
                    1,
                    1,
                    hwnd,
                    id as HMENU,
                    module,
                    null(),
                );
                if child.is_null() {
                    return Err(FAILED.into());
                }
                if input {
                    SendMessageW(
                        child,
                        EM_SETLIMITTEXT,
                        match id {
                            HOST => 1024,
                            NUMBER => 64,
                            _ => 160,
                        },
                        0,
                    );
                    SendMessageW(child, EM_SETCUEBANNER, 1, wide(text).as_ptr() as isize);
                }
            }
            for name in crate::read::MODES {
                SendMessageW(
                    win.item(SUMMARY),
                    CB_ADDSTRING,
                    0,
                    wide(name).as_ptr() as isize,
                );
            }
            win.choices(PANEL, &PANELS);
            SendMessageW(win.item(ENTRY), EM_SETLIMITTEXT, 8000, 0);
            win.mode(0);
            win.panel(READER);
            win.screen_menu()?;
            let zoom = !check && win.restore_screen().unwrap_or(false);
            win.layout(None)?;
            if WTSRegisterSessionNotification(hwnd, NOTIFY_FOR_THIS_SESSION) == 0
                || SetTimer(hwnd, 1, 120, None) == 0
            {
                return Err(FAILED.into());
            }
            ShowWindow(
                hwnd,
                if check {
                    SW_SHOWNOACTIVATE
                } else if zoom {
                    SW_SHOWMAXIMIZED
                } else {
                    SW_SHOW
                },
            );
            if !check {
                SetFocus(win.item(HOST));
            }
            Ok(win)
        }
    }
    fn editing(&self) -> bool {
        let focus = unsafe { GetFocus() };
        [HOST, QUERY, NUMBER, FILTER, ENTRY]
            .into_iter()
            .any(|id| focus == self.item(id))
            || self.modified()
    }
    fn modified(&self) -> bool {
        unsafe { SendMessageW(self.item(ENTRY), EM_GETMODIFY, 0, 0) != 0 }
    }
    fn item(&self, id: usize) -> HWND {
        unsafe { GetDlgItem(self.hwnd, id as i32) }
    }
    fn set(&self, id: usize, s: &str) {
        unsafe {
            SetWindowTextW(self.item(id), wide(s).as_ptr());
        }
    }
    fn get(&self, id: usize) -> String {
        unsafe {
            let item = self.item(id);
            let mut buf = vec![0u16; GetWindowTextLengthW(item) as usize + 1];
            let n = GetWindowTextW(item, buf.as_mut_ptr(), buf.len() as i32);
            String::from_utf16_lossy(&buf[..n as usize])
        }
    }
    fn status(&self, s: &str) {
        self.set(STATUS, s)
    }
    fn selected(&self, id: usize) -> usize {
        unsafe { SendMessageW(self.item(id), CB_GETCURSEL, 0, 0).max(0) as usize }
    }
    fn choices(&self, id: usize, items: &[&str]) {
        unsafe {
            SendMessageW(self.item(id), CB_RESETCONTENT, 0, 0);
            for item in items {
                SendMessageW(self.item(id), CB_ADDSTRING, 0, wide(item).as_ptr() as isize);
            }
            SendMessageW(self.item(id), CB_SETCURSEL, 0, 0);
        }
    }
    fn panel(&self, mode: usize) {
        unsafe {
            SendMessageW(self.item(PANEL), CB_SETCURSEL, mode, 0);
            SendMessageW(
                self.item(ENTRY),
                EM_SETLIMITTEXT,
                match mode {
                    DISPATCH | GUIDES | SOURCES | LISTS | STUDY => 262144,
                    FILES => glpi_pilot::copies::LIMIT,
                    CASES => 24000,
                    _ => 8000,
                },
                0,
            );
            for id in [SUMMARY, FILTER, LINKS, OPEN, ENTRY, OPTION, PRIMARY, SECOND] {
                let visible = match id {
                    ENTRY => matches!(
                        mode,
                        ACTIONS
                            | ASSIST
                            | CASES
                            | ANALYSIS
                            | TEAM
                            | MAP
                            | ADMIN
                            | LIBRARY
                            | COLLECT
                            | TOURS
                            | DISPATCH
                            | GUIDES
                            | FILES
                            | SOURCES
                            | LISTS
                            | STUDY
                    ),
                    OPTION => matches!(
                        mode,
                        ACTIONS
                            | ASSIST
                            | CASES
                            | PROFILE_VIEW
                            | TEAM
                            | MAP
                            | ADMIN
                            | LIBRARY
                            | COLLECT
                            | TOURS
                            | DISPATCH
                            | GUIDES
                            | FILES
                            | SOURCES
                            | LISTS
                            | STUDY
                    ),
                    PRIMARY => mode != READER,
                    SECOND => matches!(
                        mode,
                        ACTIONS
                            | ASSIST
                            | CASES
                            | LOG
                            | ANALYSIS
                            | TEAM
                            | MAP
                            | ADMIN
                            | LIBRARY
                            | COLLECT
                            | TOURS
                            | DISPATCH
                            | GUIDES
                            | FILES
                            | SOURCES
                            | LISTS
                            | STUDY
                    ),
                    _ => mode == READER,
                };
                ShowWindow(self.item(id), if visible { SW_SHOWNA } else { SW_HIDE });
            }
        }
        let (primary, second) = match mode {
            ACTIONS => ("Aperçu…", "Relire les choix"),
            ASSIST => ("Demander", "Effacer"),
            ANALYSIS => ("Préparer", "Calculer"),
            TEAM | ADMIN | LIBRARY => ("Appliquer…", "Actualiser"),
            COLLECT => ("Collecter…", "Effacer"),
            GUIDES => ("Appliquer…", "Arrêter"),
            FILES => ("Appliquer…", "Effacer"),
            SOURCES => ("Appliquer…", "Actualiser"),
            STUDY => ("Appliquer…", "Suspendre"),
            LISTS => ("Appliquer…", "Fermer les vues"),
            TOURS | DISPATCH => ("Appliquer…", "État"),
            MAP => ("Afficher / valider", "Tous les lieux"),
            CASES => ("Appliquer", "Liste"),
            DAY | BOARD | AGENDA | QUEUE => ("Actualiser", ""),
            PROFILE_VIEW => ("Appliquer au client", ""),
            LOG => ("Relire le journal", "Vérification…"),
            _ => ("", ""),
        };
        self.set(PRIMARY, primary);
        self.set(SECOND, second);
        self.set(ENTRY, "");
        self.set(OUTPUT, "");
    }
    fn confirm(&self, message: &str) -> bool {
        unsafe {
            MessageBoxW(
                self.hwnd,
                wide(message).as_ptr(),
                w!("GLPI Pilot • Confirmation opérateur"),
                MB_ICONWARNING | MB_YESNO | MB_DEFBUTTON2,
            ) == IDYES
        }
    }
    fn mode(&self, index: usize) {
        unsafe {
            SendMessageW(self.item(SUMMARY), CB_SETCURSEL, index, 0);
        }
    }
    fn links(&self, view: Option<&View>) {
        unsafe {
            EnableWindow(
                self.item(SUMMARY),
                view.is_some_and(|v| !v.sections.is_empty()).into(),
            );
            let list = self.item(LINKS);
            SendMessageW(list, CB_RESETCONTENT, 0, 0);
            let links = view.map_or(&[][..], |v| v.links.as_slice());
            for item in links {
                SendMessageW(list, CB_ADDSTRING, 0, wide(&item.label).as_ptr() as isize);
            }
            if links.iter().any(|e| e.document) {
                SendMessageW(
                    list,
                    CB_ADDSTRING,
                    0,
                    wide("Archiver les documents de cette fiche…").as_ptr() as isize,
                );
            }
            if !links.is_empty() {
                SendMessageW(list, CB_SETCURSEL, 0, 0);
            }
            EnableWindow(list, (!links.is_empty()).into());
            EnableWindow(self.item(OPEN), (!links.is_empty()).into());
            self.set(
                OPEN,
                if links.first().is_some_and(|x| x.document) {
                    "Enregistrer"
                } else {
                    "Ouvrir"
                },
            );
        }
    }
    fn picture(&self) -> Option<std::path::PathBuf> {
        self.pick_input(false)
    }
    fn pick_input(&self, manifest: bool) -> Option<std::path::PathBuf> {
        let mut name = vec![0u16; 32768];
        let mut dialog = OPENFILENAMEW {
            lStructSize: size_of::<OPENFILENAMEW>() as u32,
            hwndOwner: self.hwnd,
            lpstrFile: name.as_mut_ptr(),
            nMaxFile: name.len() as u32,
            lpstrTitle: if manifest {
                w!("Choisir le manifeste du dossier de diffusion")
            } else {
                w!("Lire une capture avec la reconnaissance de texte Windows")
            },
            lpstrFilter: if manifest {
                w!("Manifestes\0SHA256SUMS.txt;GLPI-Pilot-Sites.sha256\0\0")
            } else {
                w!("Images\0*.png;*.jpg;*.jpeg;*.bmp\0\0")
            },
            Flags: OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_NODEREFERENCELINKS | OFN_FILEMUSTEXIST,
            ..Default::default()
        };
        if unsafe { GetOpenFileNameW(&mut dialog) } == 0 {
            return None;
        }
        let end = name.iter().position(|c| *c == 0)?;
        Some(std::path::PathBuf::from(
            String::from_utf16(&name[..end]).ok()?,
        ))
    }
    fn choose(&self, item: &crate::read::Reference) -> Option<std::path::PathBuf> {
        self.choose_suggested(item, &item.suggested())
    }
    fn choose_suggested(
        &self,
        item: &crate::read::Reference,
        suggested: &str,
    ) -> Option<std::path::PathBuf> {
        let mut name = wide(suggested);
        name.resize(4096, 0);
        let suffix = wide(item.extension().trim_start_matches('.'));
        let mut dialog = OPENFILENAMEW {
            lStructSize: size_of::<OPENFILENAMEW>() as u32,
            hwndOwner: self.hwnd,
            lpstrFile: name.as_mut_ptr(),
            nMaxFile: name.len() as u32,
            lpstrDefExt: suffix.as_ptr(),
            lpstrTitle: w!("Enregistrer une nouvelle copie du document GLPI"),
            Flags: OFN_PATHMUSTEXIST
                | OFN_NOCHANGEDIR
                | OFN_NODEREFERENCELINKS
                | OFN_NOTESTFILECREATE,
            ..Default::default()
        };
        if unsafe { GetSaveFileNameW(&mut dialog) } == 0 {
            return None;
        }
        let end = name.iter().position(|c| *c == 0)?;
        Some(std::path::PathBuf::from(
            String::from_utf16(&name[..end]).ok()?,
        ))
    }
    fn connected(&self, on: bool) {
        unsafe {
            ShowWindow(self.item(WELCOME), if on { SW_HIDE } else { SW_SHOWNA });
            EnableWindow(self.item(HOST), (!on).into());
            for id in [LIST, READ, TICKET, HOME, QUERY, NUMBER, FILTER] {
                EnableWindow(self.item(id), on.into());
            }
        }
        self.set(CONNECT, if on { "Déconnexion" } else { "Connexion" });
    }
    fn layout(&mut self, browser: Option<&Browser>) -> Result<()> {
        unsafe {
            let dpi = GetDpiForWindow(self.hwnd).max(96) as i32;
            let px = |n: i32| n * dpi / 96;
            if self.dpi != dpi {
                let font = |size, weight| {
                    CreateFontW(
                        -px(size),
                        0,
                        0,
                        0,
                        weight,
                        0,
                        0,
                        0,
                        DEFAULT_CHARSET as u32,
                        0,
                        0,
                        CLEARTYPE_QUALITY as u32,
                        0,
                        w!("Segoe UI"),
                    )
                };
                let regular = font(15, 400);
                let bold = font(18, 600);
                for id in (1..=10).chain([
                    HOME, LOGO, SUMMARY, LINKS, OPEN, WELCOME, PANEL, OPTION, ENTRY, PRIMARY,
                    SECOND,
                ]) {
                    SendMessageW(
                        self.item(id),
                        WM_SETFONT,
                        if matches!(id, LOGO | PANEL) {
                            bold
                        } else {
                            regular
                        } as usize,
                        1,
                    );
                }
                DeleteObject(self.font);
                DeleteObject(self.bold);
                self.font = regular;
                self.bold = bold;
                self.dpi = dpi;
            }
            let mut rect = RECT::default();
            GetClientRect(self.hwnd, &mut rect);
            if rect.right < 1 || rect.bottom < 1 {
                return Ok(());
            }
            let w = rect.right * 96 / dpi;
            let h = rect.bottom * 96 / dpi;
            let split = (w * 61 / 100).max(440);
            let place = |id, x, y, width: i32, height: i32| {
                MoveWindow(
                    self.item(id),
                    px(x),
                    px(y),
                    px(width.max(1)),
                    px(height.max(1)),
                    1,
                );
            };
            place(WELCOME, 46, 160, split - 83, h - 208);
            place(LOGO, 16, 10, 110, 32);
            place(HOST, 130, 12, w - 372, 29);
            place(CONNECT, w - 233, 10, 127, 33);
            place(HOME, w - 99, 10, 84, 33);
            place(QUERY, 16, 55, w - 570, 30);
            place(LIST, w - 546, 53, 144, 33);
            place(NUMBER, w - 391, 55, 132, 30);
            place(TICKET, w - 251, 53, 89, 33);
            place(READ, w - 153, 53, 138, 33);
            let pane = w - split - 30;
            let x = split + 14;
            let mode = self.selected(PANEL);
            ShowWindow(
                self.item(CANVAS),
                if mode == MAP { SW_SHOWNA } else { SW_HIDE },
            );
            ShowWindow(
                self.item(WELCOME),
                if mode != MAP && browser.is_none() {
                    SW_SHOWNA
                } else {
                    SW_HIDE
                },
            );
            place(CANVAS, 16, 102, split - 16, h - 150);
            if let Some(b) = browser {
                b.visible(mode != MAP)?;
            }
            let compose = matches!(
                mode,
                ACTIONS
                    | ASSIST
                    | CASES
                    | ANALYSIS
                    | TEAM
                    | MAP
                    | ADMIN
                    | LIBRARY
                    | COLLECT
                    | TOURS
                    | DISPATCH
                    | GUIDES
                    | FILES
                    | SOURCES
                    | LISTS
                    | STUDY
            );
            let start = match mode {
                READER => 216,
                ACTIONS | ASSIST | CASES | PROFILE_VIEW | TEAM | MAP | ADMIN | LIBRARY
                | COLLECT | TOURS | DISPATCH | GUIDES | FILES | SOURCES | LISTS | STUDY => 177,
                _ => 140,
            };
            let bottom = if compose { h - 183 } else { h - 93 };
            place(PANEL, x, 99, pane, 300);
            place(SUMMARY, x, 140, pane, 270);
            place(OPTION, x, 140, pane, 270);
            place(ENTRY, x, h - 175, pane, 81);
            let two = matches!(
                mode,
                ACTIONS
                    | ASSIST
                    | CASES
                    | LOG
                    | ANALYSIS
                    | TEAM
                    | MAP
                    | ADMIN
                    | LIBRARY
                    | COLLECT
                    | TOURS
                    | DISPATCH
                    | GUIDES
                    | FILES
                    | SOURCES
                    | LISTS
                    | STUDY
            );
            place(
                PRIMARY,
                x,
                h - 84,
                if two { pane / 2 - 4 } else { pane },
                33,
            );
            place(SECOND, x + pane / 2 + 4, h - 84, pane - pane / 2 - 4, 33);
            place(FILTER, split + 14, 177, w - split - 30, 29);
            place(OUTPUT, x, start, pane, bottom - start);
            place(LINKS, split + 14, h - 80, w - split - 151, 240);
            place(OPEN, w - 128, h - 84, 112, 33);
            place(STATUS, 16, h - 39, w - 32, 32);
            if let Some(b) = browser {
                b.bounds(Bounds {
                    left: px(16),
                    top: px(102),
                    right: px(split),
                    bottom: px((h - 48).max(104)),
                })?;
            }
        }
        Ok(())
    }
    fn next(&self) -> usize {
        unsafe {
            let mut msg = MSG::default();
            loop {
                if GetMessageW(&mut msg, null_mut(), 0, 0) <= 0 {
                    return END_LOOP;
                }
                if msg.hwnd == self.hwnd {
                    match msg.message {
                        ACT => return msg.wParam,
                        WM_TIMER => return TICK,
                        _ => {}
                    }
                }
                if msg.message == WM_KEYDOWN
                    && msg.hwnd == self.item(OUTPUT)
                    && msg.wParam == b'C' as usize
                    && GetKeyState(VK_CONTROL as i32) < 0
                    && GetKeyState(VK_SHIFT as i32) < 0
                {
                    return COPY_OUTPUT;
                }
                if msg.message == WM_KEYDOWN && msg.wParam == VK_RETURN as usize {
                    for (field, cmd) in [(HOST, CONNECT), (QUERY, LIST), (NUMBER, TICKET)] {
                        if msg.hwnd == self.item(field) {
                            return cmd;
                        }
                    }
                }
                if (msg.hwnd == self.item(ENTRY)
                    && msg.message == WM_KEYDOWN
                    && msg.wParam == VK_RETURN as usize)
                    || IsDialogMessageW(self.hwnd, &msg) == 0
                {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
        }
    }
}
struct App {
    study: study::Study,
    guides: guides::Guides,
    files: files::Files,
    lists: lists::Lists,
    chat_edit: Option<(String, Role, String)>,
    copy_check: Option<std::thread::JoinHandle<crate::team::Result<bool>>>,
    terrain: Option<crate::atlas::draft::Draft>,
    configuration: Option<configuration::Review>,
    watch: Option<collect::Watch>,
    collection: Option<collect::Session>,
    sync_job: Option<work::Job>,
    ticket_review: std::sync::Arc<std::sync::Mutex<Option<crate::library::bootstrap::Review>>>,
    publication: Option<(String, Instant)>,
    outcome: Option<(u64, &'static str)>,
    plan: Option<crate::analysis::Plan>,
    assistant: Assistant,
    power: power::Power,
    assessment: assessment::Desk,
    bench: bench::Bench,
    suggestions: proposals::Proposals,
    ocr: Option<std::thread::JoinHandle<crate::ocr::Output>>,
    generation: Option<u64>,
    check_ai: bool,
    transfer: Option<transfer::Transfer>,
    browser: Option<Browser>,
    win: Window,
    view: Option<View>,
    check: bool,
    started: Option<Instant>,
    next_policy: Instant,
}
impl App {
    fn allow_close(&self, confirm: impl FnOnce(&str) -> bool) -> bool {
        if self.sync_job.is_some()
            || self.guide_pending()
            || self.files.pending()
            || self.transfer.is_some()
        {
            self.win.status(
                "Un échange ou un enregistrement est en cours. Terminez-le avant de fermer.",
            );
            return false;
        }
        let busy = self.collecting()
            || self.assistant.busy()
            || self.ocr.is_some()
            || self.watch.is_some();
        let draft = self.win.modified()
            || self
                .collection
                .as_ref()
                .is_some_and(collect::Session::dirty)
            || self.chat_edit.is_some()
            || self.configuration.is_some()
            || self.terrain.is_some()
            || self.lists.active()
            || self.files.active()
            || self.guides.active();
        if !busy && !draft {
            return true;
        }
        if policy::blocked() {
            return false;
        }
        let message = if busy {
            "Quitter GLPI Pilot et interrompre les traitements de la fenêtre ? Les modifications non enregistrées seront perdues."
        } else {
            "Quitter GLPI Pilot et abandonner les modifications non enregistrées ?"
        };
        confirm(message) && !policy::blocked()
    }
    fn reset(&mut self, status: &str) {
        self.assessment = Default::default();
        self.configuration = None;
        self.watch = None;
        self.chat_edit = None;
        self.guides = Default::default();
        self.files = Default::default();
        self.lists = Default::default();
        self.study = Default::default();
        self.collection = None;
        self.transfer = None;
        self.generation = None;
        self.plan = None;
        self.ocr = None;
        crate::cartography::update(self.win.item(CANVAS), vec![], false);
        self.win.panel(READER);
        let _ = self.win.layout(self.browser.as_ref());
        self.win.links(None);
        self.view = None;
        self.started = None;
        self.win.set(OUTPUT, "");
        self.win.mode(0);
        self.win.status(status);
    }
    fn disconnect(&mut self) {
        self.terrain = None;
        self.sync_job = None;
        self.publication = None;
        self.outcome = None;
        self.ocr = None;
        self.assistant = Assistant::default();
        self.power.stop_warming();
        self.bench = bench::Bench::default();
        self.suggestions = proposals::Proposals::default();
        self.reset(HELP);
        self.win.set(QUERY, "");
        self.win.set(FILTER, "");
        self.win.set(NUMBER, "");
        self.browser = None;
        self.win.connected(false);
    }
    fn paint(&self) {
        if self.win.selected(PANEL) != READER {
            return;
        }
        if let Some(view) = &self.view {
            self.win.set(
                OUTPUT,
                &view.render(&self.win.get(FILTER), unsafe {
                    SendMessageW(self.win.item(SUMMARY), CB_GETCURSEL, 0, 0)
                } as usize),
            )
        }
    }
    fn command(&mut self, cmd: usize) -> Result<()> {
        if cmd == screens::PLACE {
            if let Err(message) = self.win.place_window() {
                self.win.status(message)
            }
            return Ok(());
        }
        if cmd == screens::CHOOSE {
            if let Err(message) = self.win.pick_screen() {
                self.win.status(message)
            }
            return Ok(());
        }
        if cmd == RESIZE {
            return self.win.layout(self.browser.as_ref());
        }
        if cmd == CONNECT && self.browser.is_some() {
            if self.collecting() {
                self.cancel_read()
            } else {
                self.disconnect()
            }
            return Ok(());
        }
        if self.collecting() {
            if cmd == SECOND {
                self.cancel_read();
            } else {
                unsafe {
                    SendMessageW(self.win.item(PANEL), CB_SETCURSEL, COLLECT, 0);
                }
                self.win
                    .status("Collecte en cours. Utilisez Arrêter pour fermer la session.");
            }
            return Ok(());
        }
        if self.watch.take().is_some() {
            self.win.set(PRIMARY, "Activer…");
            if cmd == PRIMARY
                && self.win.selected(PANEL) == COLLECT
                && self.win.selected(OPTION) == 94
            {
                self.win.set(
                    OUTPUT,
                    "Surveillance suspendue. Le relevé reste disponible.",
                );
                self.win.status("Aucun lancement prévu.");
                return Ok(());
            }
        }
        if cmd == COPY_OUTPUT {
            self.copy_output();
            return Ok(());
        }
        if matches!(cmd, PANEL | OPTION | PRIMARY | SECOND) {
            return self.tools(cmd);
        }
        if self.browser.is_none() && cmd != CONNECT {
            return Ok(());
        }
        if policy::profile().active() == Role::User {
            self.disconnect();
            self.win.status(PROFILE);
            return Ok(());
        }
        if cmd == LINKS || cmd == OPEN {
            if self.transfer.is_some() {
                if cmd == OPEN {
                    self.transfer = None;
                    self.win.status("Enregistrement annulé.");
                    self.win.links(self.view.as_ref());
                }
                return Ok(());
            }
            let index = unsafe { SendMessageW(self.win.item(LINKS), CB_GETCURSEL, 0, 0) } as usize;
            if let (Some(view), Some(browser)) = (&self.view, &self.browser)
                && index == view.links.len()
                && view.links.iter().any(|e| e.document)
            {
                if cmd == LINKS {
                    self.win.set(OPEN, "Archiver");
                    return Ok(());
                }
                let root = if self.check {
                    std::env::current_dir()?
                } else {
                    let path = match folders::pick(&self.win, false, 33) {
                        Ok(p) => p,
                        Err(e) => {
                            self.win.status(e);
                            return Ok(());
                        }
                    };
                    if !self.win.confirm(&format!("Enregistrer les pièces jointes de la fiche dans ce dossier ? Elles seront conservées en clair.\n{}",path.display())){return Ok(())}
                    path
                };
                match browser.archive(view, root) {
                    Ok(transfer::Step::More(t)) => {
                        self.transfer = Some(*t);
                        self.win.set(OPEN, "Annuler");
                        unsafe {
                            EnableWindow(self.win.item(LINKS), 0);
                        }
                        self.win.status("Archivage des pièces jointes…");
                    }
                    Ok(transfer::Step::Done(message)) => self.win.status(&message),
                    Err(_) => self
                        .win
                        .status("Vérifiez le dossier et la fiche avant de relancer l’archivage."),
                }
                return Ok(());
            }
            let Some(item) = self.view.as_ref().and_then(|v| v.links.get(index)) else {
                return Ok(());
            };
            if cmd == LINKS {
                self.win.set(
                    OPEN,
                    if item.document {
                        "Enregistrer"
                    } else {
                        "Ouvrir"
                    },
                );
                return Ok(());
            }
            let Some(browser) = &self.browser else {
                return Ok(());
            };
            if item.document {
                let target = if self.check {
                    std::env::current_dir()?.join(item.suggested())
                } else if let Some(path) = self.win.choose(item) {
                    path
                } else {
                    return Ok(());
                };
                match browser.save(item,target){
                    Ok(t)=>{
                        self.transfer=Some(t);
                        self.win.set(OPEN,"Annuler");
                        unsafe{EnableWindow(self.win.item(LINKS),0);}
                        self.win.status("Enregistrement du document…");
                    }
                    Err(_)=>self.win.status("Vérifiez la fiche et choisissez un nouveau nom, en conservant l’extension proposée."),
                }
            } else {
                browser.related(item)?;
                self.started = Some(Instant::now());
                self.win.status("Vérification du lien…");
            }
            return Ok(());
        }
        if matches!(cmd, FILTER | SUMMARY) {
            self.paint();
            return Ok(());
        }
        if cmd == CONNECT {
            let Some(site) = Site::parse(&self.win.get(HOST)) else {
                self.win.status("Adresse invalide. Saisissez la racine HTTPS de GLPI sans nom de fichier, paramètres ni identifiants.");
                return Ok(());
            };
            if self.check && site.home() != fixture::HOME {
                return Err(FAILED.into());
            }
            self.win.status("Ouverture de la session privée WebView2…");
            let browser = Browser::new(Parent(self.win.hwnd), site, self.check)?;
            self.win.set(HOST, browser.site.home());
            self.win.layout(Some(&browser))?;
            self.win.connected(true);
            self.browser = Some(browser);
        }
        if self.browser.is_none() {
            return Ok(());
        }
        self.reset("Chargement…");
        let Some(browser) = &self.browser else {
            return Ok(());
        };
        let site = &browser.site;
        match cmd {
            HOME | CONNECT => browser.go(site.home())?,
            LIST => browser.go(&site.list(&self.win.get(QUERY)))?,
            TICKET => {
                let Some(id) =
                    ticket::parse(&self.win.get(NUMBER)).and_then(|n| connector::read_id(&n).ok())
                else {
                    self.win
                        .status("Saisissez un seul numéro de ticket positif.");
                    return Ok(());
                };
                browser.go(&site.ticket(id))?;
            }
            READ => {
                if browser.read().is_err() {
                    self.win
                        .status("Ouvrez une liste ou une fiche et attendez la fin du chargement.")
                } else {
                    self.started = Some(Instant::now());
                    self.win.status("Lecture des éléments visibles…");
                }
            }
            _ => (),
        }
        Ok(())
    }
    fn tick(&mut self) -> Result<()> {
        self.poll_sync();
        if let Err(e) = self.study_tick() {
            self.study = Default::default();
            if self.win.selected(PANEL) == STUDY {
                self.win.set(OUTPUT, e);
                self.win.status(e)
            }
        }
        if let Err(e) = self.assessment_step(false) {
            self.assessment = Default::default();
            self.win.set(OUTPUT, e);
            self.win.status(e)
        }
        if let Err(e) = self.files_tick() {
            self.files = Default::default();
            if self.win.selected(PANEL) == FILES {
                self.win.set(OUTPUT, e);
                self.win.set(ENTRY, "");
                self.win.status(e)
            }
        }
        if let Err(e) = self.guides_tick() {
            self.guides = Default::default();
            self.win.set(OUTPUT, e);
            self.win.set(ENTRY, "");
            self.win.status(e);
        }
        if self.ocr.as_ref().is_some_and(|job| job.is_finished())
            && let Some(job) = self.ocr.take()
        {
            let result = job.join().unwrap_or(Err("Lecture interrompue."));
            if self.win.selected(PANEL) == ASSIST {
                if let Ok(ref text) = result {
                    self.win.set(ENTRY, text);
                }
                self.advice();
                self.win.status(
                    result.err().unwrap_or(
                        "Texte reconnu. Vérifiez-le puis choisissez Fiches ou Génération.",
                    ),
                );
            }
        }
        self.power_tick();
        if let Some(result) = self.assistant.poll() {
            if self.win.selected(PANEL) == ASSIST {
                self.advice();
                self.win.status(
                    result
                        .err()
                        .unwrap_or("Proposition générée localement. Vérifiez la fiche source."),
                );
            }
        } else if self.assistant.started() && self.win.selected(PANEL) == ASSIST {
            self.win.status("Génération locale en cours…")
        }
        if (self.browser.is_some()
            || matches!(
                self.win.selected(PANEL),
                CASES
                    | DAY
                    | AGENDA
                    | QUEUE
                    | BOARD
                    | LOG
                    | ANALYSIS
                    | ACTIONS
                    | MAP
                    | TEAM
                    | ADMIN
                    | GUIDES
                    | FILES
                    | SOURCES
                    | LISTS
                    | STUDY
                    | LIBRARY
            ))
            && self.next_policy <= Instant::now()
        {
            self.next_policy = Instant::now() + Duration::from_secs(2);
            if policy::profile().active() == Role::User {
                self.disconnect();
                self.win.status(PROFILE);
                return Ok(());
            }
        }
        if self
            .started
            .is_some_and(|t| t.elapsed() > Duration::from_secs(15))
        {
            self.disconnect();
            self.win
                .status("Délai de lecture dépassé. La session privée a été fermée.");
            return Ok(());
        }
        if let Some(t) = &mut self.transfer {
            match t.advance(self.browser.as_ref().and_then(Browser::current)) {
                Ok(None) => {}
                Ok(Some(transfer::Step::More(next))) => self.transfer = Some(*next),
                result => {
                    self.transfer = None;
                    match result {
                        Ok(Some(transfer::Step::Done(message))) => self.win.status(&message),
                        _ => self
                            .win
                            .status(result.err().unwrap_or("Transfert interrompu.")),
                    }
                    self.win.links(self.view.as_ref());
                }
            }
        }
        if self.collecting() {
            self.advance_collection();
            return Ok(());
        }
        self.live_tick();
        if let Err(reason) = self.plan_tick() {
            self.watch = None;
            self.win.set(OUTPUT, reason);
            self.win.set(PRIMARY, "Activer…");
            self.win.status(reason);
        }
        if self.collecting() {
            return Ok(());
        }
        match self.browser.as_ref().and_then(Browser::take) {
            Some(Notice::Scanned(_)) => self.disconnect(),
            Some(Notice::Related(url)) => {
                self.reset("Chargement…");
                if let Some(browser) = &self.browser {
                    browser.go(&url)?;
                }
            }
            None => (),
            Some(Notice::Clear(msg)) => self.reset(msg),
            Some(Notice::Loaded(Page::Portal))
                if self
                    .browser
                    .as_ref()
                    .and_then(Browser::create_binding)
                    .is_some() =>
            {
                self.reset("Formulaire de création.");
                self.win.panel(ACTIONS);
                self.tools(PANEL)?;
                unsafe {
                    SendMessageW(self.win.item(OPTION), CB_SETCURSEL, actions::KINDS.len(), 0);
                }
                self.tools(OPTION)?;
            }
            Some(Notice::Loaded(Page::Portal)) => self.reset(
                "Connectez-vous dans le portail, puis ouvrez les tickets ou une fiche par numéro.",
            ),
            Some(Notice::Loaded(_)) => {
                self.win.set(FILTER, "");
                self.command(READ)?;
            }
            Some(Notice::Report(view)) => {
                self.started = None;
                self.win.mode(0);
                self.win.links(Some(&view));
                self.generation = self.browser.as_ref().and_then(Browser::current);
                self.view = Some(view);
                self.paint();
                if let Some((id, message)) = self.outcome.take()
                    && self
                        .browser
                        .as_ref()
                        .and_then(Browser::binding)
                        .is_some_and(|b| b.ticket == id)
                {
                    self.win.status(message);
                } else {
                    self.win.status("Lecture terminée • Seule la page visible est incluse. Après un changement d’onglet, choisissez Relire la page.");
                }
            }
        }
        Ok(())
    }
}

mod assessment;
mod bench;
mod check;
mod clipboard;
mod collect;
mod configuration;
mod files;
pub(crate) mod folders;
mod guides;
mod lists;
mod metrics;
mod navigation;
mod study;
pub(crate) fn model_base() -> crate::team::Result<std::path::PathBuf> {
    work::local(
        std::env::args_os()
            .nth(1)
            .is_some_and(|s| s.to_string_lossy().starts_with("--check")),
    )
}
mod original;
pub(crate) use original::{bge, cuda};
mod panels;
mod power;
mod proposals;
mod screens;
mod work;
fn run_window(mut report: Option<&mut std::fs::File>) -> Result<()> {
    let check = report.is_some();
    let mut app = App {
        guides: Default::default(),
        files: Default::default(),
        lists: Default::default(),
        study: Default::default(),
        chat_edit: None,
        copy_check: None,
        terrain: None,
        configuration: None,
        watch: None,
        collection: None,
        sync_job: None,
        ticket_review: Default::default(),
        publication: None,
        outcome: None,
        plan: None,
        ocr: None,
        assistant: Assistant::default(),
        power: Default::default(),
        assessment: Default::default(),
        bench: bench::Bench::default(),
        suggestions: proposals::Proposals::default(),
        generation: None,
        check_ai: std::env::args_os()
            .nth(1)
            .is_some_and(|s| s == "--check-ai"),
        transfer: None,
        browser: None,
        win: Window::new(check, false)?,
        view: None,
        check,
        started: None,
        next_policy: Instant::now(),
    };
    app.win.links(None);
    app.win.connected(false);
    app.win.set(OUTPUT,"La session est temporaire.\r\n\r\nLes actions que vous effectuez dans le portail restent réelles.\r\n\r\nLes documents téléchargés à votre demande restent sur ce poste après la déconnexion.");
    if let Some(file) = &mut report {
        writeln!(file, "win32 ok")?;
        let count = app.win.screen_check()?;
        writeln!(
            file,
            "screen list stale refused own window reposition and placement reread ok • {count}"
        )?;
        app.win.set(HOST, fixture::HOME);
        app.command(CONNECT)?;
        writeln!(file, "webview2 private ok")?;
    }
    let start = Instant::now();
    let mut step = 0;
    loop {
        let event = app.win.next();
        if policy::needs_clear() {
            app.disconnect();
            app.win.status("Session interrompue. Reconnectez-vous.");
        }
        if !matches!(event, QUIT | END_LOOP) && policy::blocked() {
            continue;
        }
        match event {
            QUIT | END_LOOP => {
                if check {
                    return Err("Interruption".into());
                }
                if event == QUIT {
                    if !app.allow_close(|message| app.win.confirm(message)) {
                        continue;
                    }
                    if app.win.save_screen().is_err()
                        && !policy::blocked()
                        && !app
                            .win
                            .confirm("Position de la fenêtre non enregistrée. Fermer quand même ?")
                    {
                        continue;
                    }
                    if app.collecting() {
                        app.cancel_read()
                    }
                }
                return Ok(());
            }
            TICK => app.tick()?,
            cmd => {
                if let Err(e) = app.command(cmd) {
                    app.disconnect();
                    app.win.status(FAILED);
                    if check {
                        return Err(e);
                    }
                }
            }
        }
        if let Some(file) = &mut report {
            if start.elapsed() > Duration::from_secs(if app.check_ai { 230 } else { 50 }) {
                writeln!(file, "timeout stage {step}")?;
                return Err("Délai".into());
            }
            if check::verify(&mut app, file, &mut step)? {
                return Ok(());
            }
        }
    }
}

pub fn run() -> Result<()> {
    let mut report = match std::env::args_os().skip(1).collect::<Vec<_>>().as_slice() {
        [] => None,
        [flag] if flag == "--outils" => None,
        [flag]
            if flag == "--check-gui"
                || flag == "--check-tabs"
                || flag == "--check-gui-ai"
                || flag == "--check-live" =>
        {
            Some(std::fs::File::create_new("portal-check.txt")?)
        }
        [flag] if flag == "--check" || flag == "--check-ai" => {
            Some(std::fs::File::create_new("portal-check.txt")?)
        }
        _ => return Err("Argument inconnu".into()),
    };
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok()?;
    }
    let result = if std::env::args_os()
        .nth(1)
        .is_some_and(|f| f == "--check-live")
    {
        original::relais_live::connection::check_live(report.as_mut().expect("check report"))
    } else if std::env::args_os()
        .nth(1)
        .is_none_or(|f| f == "--check-gui" || f == "--check-tabs" || f == "--check-gui-ai")
    {
        original::run(report.as_mut())
    } else {
        run_window(report.as_mut())
    };
    if let (Err(e), Some(f)) = (&result, &mut report) {
        writeln!(f, "failure {e}")?;
    }
    unsafe {
        CoUninitialize();
    }
    if let Some(file) = &mut report {
        writeln!(file, "{}", if result.is_ok() { "PASS" } else { "FAIL" })?;
    } else if result.is_err() {
        unsafe {
            MessageBoxW(
                null_mut(),
                wide(FAILED).as_ptr(),
                w!("GLPI Pilot"),
                MB_ICONERROR,
            );
        }
    }
    result
}
