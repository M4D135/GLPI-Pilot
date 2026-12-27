//! Native commands live outside the web page. Only the STA reads or changes
//! HWNDs and WebView2 objects. A posted command avoids reentrancy from COM.
use crate::{
    browser::{Browser, DENIED, Notice},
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
        System::LibraryLoader::GetModuleHandleW,
        UI::{
            Controls::{Dialogs::*, EM_SETCUEBANNER, EM_SETLIMITTEXT},
            HiDpi::*,
            Input::KeyboardAndMouse::*,
            WindowsAndMessaging::*,
        },
    },
    core::w,
};

const ACT: u32 = WM_APP + 10;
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
const HOME: usize = 13;
const LOGO: usize = 14;
const SUMMARY: usize = 15;
const TICK: usize = 16;
const LINKS: usize = 17;
const OPEN: usize = 18;
const WELCOME: usize = 19;
const HELP: &str = "Indiquez le répertoire HTTPS de GLPI, puis choisissez Connexion.";
const FAILED: &str =
    "La fenêtre n’a pas pu démarrer. Vérifiez le composant Microsoft Edge WebView2.";
const PROFILE: &str = "Profil utilisateur • La lecture de tickets requiert le profil technicien.";
const NAME: *const u16 = w!("GlpiPilotPortalRust64");
type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;

fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
unsafe extern "system" fn proc(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    unsafe {
        let command = match msg {
            WM_COMMAND
                if wp >> 16 == BN_CLICKED as usize
                    || (matches!(wp & 0xffff, LINKS | SUMMARY)
                        && wp >> 16 == CBN_SELCHANGE as usize)
                    || (wp & 0xffff == FILTER && wp >> 16 == EN_CHANGE as usize) =>
            {
                wp & 0xffff
            }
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
                    x: 850 * dpi / 96,
                    y: 510 * dpi / 96,
                };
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
            KillTimer(self.hwnd, 1);
            DestroyWindow(self.hwnd);
            DeleteObject(self.font);
            DeleteObject(self.bold);
        }
    }
}
impl Window {
    fn new(check: bool) -> Result<Self> {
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
            if RegisterClassW(&class) == 0 {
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
                w!("GLPI-Pilot   •   Tickets"),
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
            for (id, text) in [
                (LOGO, "GLPI-Pilot"),
                (HOST, "https://glpi.exemple.fr/glpi/"),
                (CONNECT, "Connexion"),
                (HOME, "Accueil"),
                (QUERY, "Titre à rechercher"),
                (LIST, "Voir les tickets"),
                (NUMBER, "N° de ticket"),
                (TICKET, "Ouvrir"),
                (READ, "Relire la page"),
                (SUMMARY, "Lecture du ticket"),
                (FILTER, "Filtrer les lignes affichées"),
                (
                    WELCOME,
                    "Consulter les tickets GLPI\r\n\r\nSaisissez l’adresse de votre installation puis ouvrez une session privée.\r\n\r\nVous pourrez chercher un titre ou un numéro, consulter les suivis et enregistrer les documents de la fiche.\r\n\r\nSeuls les éléments visibles sont repris dans le volet de lecture.",
                ),
                (OUTPUT, ""),
                (STATUS, HELP),
                (LINKS, ""),
                (OPEN, "Ouvrir"),
            ] {
                let (class, flags, ex) = match id {
                    LINKS | SUMMARY => (
                        w!("COMBOBOX"),
                        WS_TABSTOP | WS_VSCROLL | CBS_DROPDOWNLIST as u32,
                        0,
                    ),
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
            win.mode(0);
            win.layout(None)?;
            if SetTimer(hwnd, 1, 120, None) == 0 {
                return Err(FAILED.into());
            }
            ShowWindow(hwnd, if check { SW_SHOWNOACTIVATE } else { SW_SHOW });
            if !check {
                SetFocus(win.item(HOST));
            }
            Ok(win)
        }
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
    fn choose(&self, item: &crate::read::Reference) -> Option<std::path::PathBuf> {
        let mut name = wide(&item.suggested());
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
                for id in (1..=10).chain([HOME, LOGO, SUMMARY, LINKS, OPEN, WELCOME]) {
                    SendMessageW(
                        self.item(id),
                        WM_SETFONT,
                        if matches!(id, LOGO | SUMMARY) {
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
            place(SUMMARY, split + 14, 99, w - split - 30, 270);
            place(FILTER, split + 14, 140, w - split - 30, 29);
            place(OUTPUT, split + 14, 180, w - split - 30, h - 272);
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
                    return QUIT;
                }
                if msg.hwnd == self.hwnd {
                    match msg.message {
                        ACT => return msg.wParam,
                        WM_TIMER => return TICK,
                        _ => {}
                    }
                }
                if msg.message == WM_KEYDOWN && msg.wParam == VK_RETURN as usize {
                    for (field, cmd) in [(HOST, CONNECT), (QUERY, LIST), (NUMBER, TICKET)] {
                        if msg.hwnd == self.item(field) {
                            return cmd;
                        }
                    }
                }
                if IsDialogMessageW(self.hwnd, &msg) == 0 {
                    TranslateMessage(&msg);
                    DispatchMessageW(&msg);
                }
            }
        }
    }
}
struct App {
    transfer: Option<transfer::Transfer>,
    browser: Option<Browser>,
    win: Window,
    view: Option<View>,
    check: bool,
    started: Option<Instant>,
    next_policy: Instant,
}
impl App {
    fn reset(&mut self, status: &str) {
        self.transfer = None;
        self.win.links(None);
        self.view = None;
        self.started = None;
        self.win.set(OUTPUT, "");
        self.win.mode(0);
        self.win.status(status);
    }
    fn disconnect(&mut self) {
        self.reset(HELP);
        self.win.set(QUERY, "");
        self.win.set(FILTER, "");
        self.win.set(NUMBER, "");
        self.browser = None;
        self.win.connected(false);
    }
    fn paint(&self) {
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
        if cmd == RESIZE {
            return self.win.layout(self.browser.as_ref());
        }
        if cmd == CONNECT && self.browser.is_some() {
            self.disconnect();
            return Ok(());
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
        if self.browser.is_some() && self.next_policy <= Instant::now() {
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
            let result = t.poll(self.browser.as_ref().and_then(Browser::current));
            if result != Ok(false) {
                self.transfer = None;
                self.win.status(result.err().unwrap_or(transfer::SAVED));
                self.win.links(self.view.as_ref());
            }
        }
        match self.browser.as_ref().and_then(Browser::take) {
            Some(Notice::Related(url)) => {
                self.reset("Chargement…");
                if let Some(browser) = &self.browser {
                    browser.go(&url)?;
                }
            }
            None => (),
            Some(Notice::Clear(msg)) => self.reset(msg),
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
                self.view = Some(view);
                self.paint();
                self.win.status("Lecture terminée • Seule la page visible est incluse. Après un changement d’onglet, choisissez Relire la page.");
            }
        }
        Ok(())
    }
}

fn run_window(mut report: Option<&mut std::fs::File>) -> Result<()> {
    let check = report.is_some();
    let mut app = App {
        transfer: None,
        browser: None,
        win: Window::new(check)?,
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
        app.win.set(HOST, fixture::HOME);
        app.command(CONNECT)?;
        writeln!(file, "webview2 private ok")?;
    }
    let start = Instant::now();
    let mut step = 0;
    loop {
        match app.win.next() {
            QUIT => {
                if check {
                    return Err("Interruption".into());
                } else {
                    return Ok(());
                }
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
            if start.elapsed() > Duration::from_secs(50) {
                writeln!(file, "timeout stage {step}")?;
                return Err("Délai".into());
            }
            if verify(&mut app, file, &mut step)? {
                return Ok(());
            }
        }
    }
}
fn verify(app: &mut App, file: &mut std::fs::File, step: &mut i32) -> Result<bool> {
    let status = app.win.get(STATUS);
    let output = app.win.get(OUTPUT);
    let open = |app: &mut App, id: &str| {
        app.win.set(NUMBER, id);
        app.command(TICKET)
    };
    let follow = |app: &mut App, id: &str| -> Result<()> {
        let index = app
            .view
            .as_ref()
            .and_then(|v| v.links.iter().position(|link| link.identity == id))
            .ok_or("Lien absent")?;
        unsafe {
            SendMessageW(app.win.item(LINKS), CB_SETCURSEL, index, 0);
        }
        app.command(OPEN)
    };
    match *step {
        0 if status.starts_with("Connectez-vous") => {
            writeln!(file, "home ok")?;
            app.command(LIST)?;
        }
        1 if app.view.is_some() => {
            for term in ["#42", "Messagerie bloquée", "#75", "Installation du poste"] {
                if !output.contains(term) {
                    writeln!(file, "list missing {term}")?;
                    return Err(FAILED.into());
                }
            }
            app.win.set(FILTER, "messagerie bloquee");
            app.command(FILTER)?;
            let filtered = app.win.get(OUTPUT);
            if !filtered.contains("#42") || filtered.contains("#75") {
                return Err("Filtre".into());
            }
            writeln!(file, "list filter ok")?;
            open(app, "42")?;
        }
        2 if app.view.is_some() => {
            for term in [
                "#42",
                "Envoi impossible",
                "Oui",
                "Suivi",
                "Tâche",
                "Solution refusée",
                "30/12/2026",
                "Capture.pdf",
                "Poste lié",
            ] {
                if !output.contains(term) {
                    writeln!(file, "missing {term}")?;
                    return Err(FAILED.into());
                }
            }
            if output.contains("NE_PAS_LIRE") {
                return Err("Exclusion".into());
            }
            writeln!(
                file,
                "fields timeline deadlines documents relations exclusions ok"
            )?;
            app.win.mode(1);
            app.command(SUMMARY)?;
            let summary = app.win.get(OUTPUT);
            if !summary.contains("Suivi · entrées lues")
                || !summary.contains("Tâche · entrées lues")
            {
                return Err("Synthèse".into());
            }
            app.win.mode(4);
            app.command(SUMMARY)?;
            let tasks = app.win.get(OUTPUT);
            if !tasks.contains("Tester le client") || tasks.contains("Relancer Outlook") {
                return Err("Tâches".into());
            }
            app.win.mode(0);
            app.win.set(FILTER, "diagnostic");
            app.command(FILTER)?;
            let hit = app.win.get(OUTPUT);
            if !hit.contains("Contenu : Diagnostic initial") || hit.contains("Relancer Outlook") {
                return Err("Recherche".into());
            }
            app.win.set(FILTER, "");
            app.command(FILTER)?;
            writeln!(file, "summary tasks search ok")?;
            follow(app, "8")?;
        }
        3 if app.transfer.is_none() => {
            let name = "ticket-42-document-8.pdf";
            if status != transfer::SAVED || std::fs::read(name)? != b"%PDF-1.6\nfixture\n%%EOF" {
                writeln!(file, "document failed: {status}")?;
                return Err(FAILED.into());
            }
            std::fs::remove_file(name)?;
            writeln!(file, "download ok")?;
            follow(app, "10")?;
        }
        4..=6 if app.transfer.is_none() => {
            if !status.starts_with("Transfert refusé")
                || std::path::Path::new(&format!("ticket-42-document-{}.pdf", *step + 6)).exists()
            {
                return Err(FAILED.into());
            }
            writeln!(
                file,
                "{} refused ok",
                ["html", "oversize", "redirect"][*step as usize - 4]
            )?;
            follow(app, &(*step + 7).to_string())?;
        }
        7 if app.transfer.is_none() => {
            let name = "ticket-42-document-13.pdf";
            if status != transfer::SAVED || std::fs::read(name)? != vec![b'Z'; 580_123] {
                return Err(FAILED.into());
            }
            std::fs::remove_file(name)?;
            writeln!(file, "multi block download ok")?;
            follow(app, "75")?;
        }
        8 if output.contains("Poste ouvert") => {
            writeln!(file, "relation open ok")?;
            open(app, "43")?;
        }
        9 if status.starts_with("La fiche ne correspond") && output.is_empty() => {
            writeln!(file, "identity rejected ok")?;
            open(app, "44")?;
        }
        10 if status == DENIED && output.is_empty() => {
            writeln!(file, "403 rejected ok")?;
            open(app, "45")?;
        }
        11 if status.starts_with("Terminez la connexion") && output.is_empty() => {
            writeln!(file, "authentication required ok")?;
            app.command(CONNECT)?;
            if app.browser.is_some() || app.view.is_some() {
                return Err(FAILED.into());
            }
            writeln!(file, "disconnect ok")?;
            return Ok(true);
        }
        _ => {
            if matches!(*step, 1 | 2)
                && app.started.is_none()
                && status != "Chargement…"
                && !status.starts_with("Chargement du portail")
                && !status.starts_with("La page a changé")
                && !status.starts_with("Lecture des éléments")
            {
                writeln!(file, "stage {}: {status}", step)?;
                return Err(FAILED.into());
            }
            return Ok(false);
        }
    }
    *step += 1;
    Ok(false)
}

pub fn run() -> Result<()> {
    let mut report = match std::env::args_os().skip(1).collect::<Vec<_>>().as_slice() {
        [] => None,
        [flag] if flag == "--check" => Some(std::fs::File::create_new("portal-check.txt")?),
        _ => return Err("Argument inconnu".into()),
    };
    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        CoInitializeEx(None, COINIT_APARTMENTTHREADED).ok()?;
    }
    let result = run_window(report.as_mut());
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
                w!("GLPI-Pilot"),
                MB_ICONERROR,
            );
        }
    }
    result
}
