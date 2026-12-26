use super::{process, wide};
#[cfg(feature = "checks")]
#[path = "capture.rs"]
mod capture;
use glpi_pilot::models::local::{Answer, CANCELLED, LIMIT};
use std::{
    fs::File,
    path::PathBuf,
    ptr::{null, null_mut},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    thread::{self, JoinHandle},
    time::Instant,
};
use windows_sys::{
    Win32::{
        Foundation::*,
        Graphics::Gdi::*,
        System::LibraryLoader::GetModuleHandleW,
        UI::{
            Controls::{EM_SETLIMITTEXT, EM_SETSEL},
            HiDpi::*,
            Input::KeyboardAndMouse::*,
            WindowsAndMessaging::*,
        },
    },
    core::w,
};

const TITLE: i32 = 10;
const NOTE: i32 = 11;
const LABEL: i32 = 12;
const INPUT: i32 = 13;
const SEND: i32 = 14;
const STOP: i32 = 15;
const STATE: i32 = 16;
const OUTPUT: i32 = 17;
const SOURCE: i32 = 18;
const VIEW: i32 = 19;
const ACTION: u32 = WM_APP + 1;
const CLOSE: u32 = WM_APP + 2;
const QUESTION: &str = "Mon clavier est en QWERTY, comment revenir en AZERTY ?";
const CLASS: *const u16 = w!("GlpiPilotRelaisRust");
const ERROR: &str = "La fenêtre Relais ne peut pas démarrer.";

struct Test {
    cancel: bool,
    file: File,
    #[cfg(feature = "checks")]
    image: PathBuf,
}
struct Config {
    root: PathBuf,
    model: Option<String>,
    test: Option<Test>,
}

impl Config {
    fn parse() -> Result<Self, &'static str> {
        let mut args = std::env::args_os().skip(1);
        let root = match args.next() {
            Some(path) => PathBuf::from(path),
            None => std::env::current_exe()
                .map_err(|_| ERROR)?
                .with_file_name("wad")
                .join("relais"),
        };
        let root = std::path::absolute(root).map_err(|_| ERROR)?;
        if !matches!(root.components().next(), Some(std::path::Component::Prefix(p)) if matches!(p.kind(),std::path::Prefix::Disk(_)))
        {
            return Err("Indiquez un dossier Relais sur un disque local.");
        }
        let model = args
            .next()
            .map(|s| s.into_string().map_err(|_| ERROR))
            .transpose()?;
        let test = match (args.next(), args.next(), args.next()) {
            (None, None, None) => None,
            (Some(mode), Some(path), None) if mode == "--self-test" || mode == "--test-cancel" => {
                Some(Test {
                    cancel: mode == "--test-cancel",
                    #[cfg(feature = "checks")]
                    image: PathBuf::from(&path).with_extension("png"),
                    file: File::create_new(path)
                        .map_err(|_| "Le rapport doit être un fichier neuf.")?,
                })
            }
            _ => {
                return Err(
                    "Usage : pilot-native.exe [DOSSIER_RELAIS [MODÈLE [--self-test RAPPORT]]]",
                );
            }
        };
        Ok(Self { root, model, test })
    }
}

struct Job {
    cancel: Arc<AtomicBool>,
    started: Arc<AtomicBool>,
    worker: JoinHandle<Result<Answer, &'static str>>,
    begin: Instant,
}

impl Job {
    fn launch(config: &Config, text: String) -> Self {
        let root = config.root.clone();
        let model = config.model.clone();
        let cancel = Arc::new(AtomicBool::new(false));
        let started = Arc::new(AtomicBool::new(false));
        let (stop, ready) = (cancel.clone(), started.clone());
        let worker =
            thread::spawn(move || process::ask(&root, model.as_deref(), &text, &stop, &ready));
        Self {
            cancel,
            started,
            worker,
            begin: Instant::now(),
        }
    }
    fn stop(&self) {
        self.cancel.store(true, Ordering::Release);
    }
}

// The window procedure only forwards actions. The event loop owns the job;
// callbacks never borrow Rust state, even on a synchronous nested message.
unsafe extern "system" fn procedure(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    // SAFETY: hwnd and message arguments are supplied by Windows for this class.
    unsafe {
        match msg {
            WM_CLOSE => {
                PostMessageW(hwnd, CLOSE, 0, 0);
                0
            }
            WM_COMMAND if (wp >> 16) == BN_CLICKED as usize => {
                let id = (wp & 0xffff) as i32;
                let id = match id {
                    IDOK => SEND,
                    IDCANCEL => STOP,
                    _ => id,
                };
                if matches!(id, SEND | STOP | VIEW) {
                    PostMessageW(hwnd, ACTION, id as usize, 0);
                }
                0
            }
            WM_SIZE => {
                layout(hwnd);
                0
            }
            WM_CTLCOLORSTATIC => {
                let bg = GetSysColor(COLOR_WINDOW);
                let mut fg = GetSysColor(COLOR_WINDOWTEXT);
                if bg == 0xffffff && fg == 0 {
                    fg = match GetDlgCtrlID(lp as HWND) {
                        TITLE | STATE => 0x695b07,
                        NOTE | SOURCE => 0x665344,
                        _ => 0x393126,
                    };
                }
                SetTextColor(wp as HDC, fg);
                SetBkColor(wp as HDC, bg);
                GetSysColorBrush(COLOR_WINDOW) as LRESULT
            }
            _ => DefWindowProcW(hwnd, msg, wp, lp),
        }
    }
}

fn px(n: i32) -> i32 {
    // SAFETY: the process uses system DPI awareness.
    unsafe { (n * GetDpiForSystem() as i32 + 48) / 96 }
}

fn layout(hwnd: HWND) {
    // SAFETY: all controls are children owned by this UI thread. During
    // initial WM_SIZE a child may not yet exist.
    unsafe {
        let mut client = RECT::default();
        GetClientRect(hwnd, &mut client);
        let (width, height) = (client.right, client.bottom);
        let margin = px(26);
        let span = width - 2 * margin;
        for (id, x, y, w, h) in [
            (TITLE, margin, px(18), span, px(39)),
            (NOTE, margin, px(61), span, px(28)),
            (LABEL, margin, px(94), span, px(24)),
            (INPUT, margin, px(124), span, px(64)),
            (SEND, margin, px(201), px(154), px(38)),
            (STOP, margin + px(166), px(201), px(112), px(38)),
            (VIEW, width - margin - px(180), px(201), px(180), px(38)),
            (STATE, margin, px(263), span, px(30)),
            (OUTPUT, margin, px(295), span, height - px(360)),
            (SOURCE, margin, height - px(49), span, px(36)),
        ] {
            let item = GetDlgItem(hwnd, id);
            if !item.is_null() {
                MoveWindow(item, x, y, w.max(1), h.max(1), 1);
            }
        }
    }
}

struct Window {
    hwnd: HWND,
    fonts: [HFONT; 3],
}

impl Drop for Window {
    fn drop(&mut self) {
        // SAFETY: controls must release the fonts before DeleteObject.
        unsafe {
            DestroyWindow(self.hwnd);
            for f in self.fonts {
                if !f.is_null() {
                    DeleteObject(f);
                }
            }
        }
    }
}
impl Window {
    fn open(test: bool) -> Result<Self, &'static str> {
        // SAFETY: class, font and control strings are terminated and live
        // through the calls. This thread owns the HWND and all GDI objects.
        unsafe {
            SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_SYSTEM_AWARE);
            let instance = GetModuleHandleW(null());
            let class = WNDCLASSW {
                lpfnWndProc: Some(procedure),
                hInstance: instance,
                hCursor: LoadCursorW(null_mut(), IDC_ARROW),
                hbrBackground: GetSysColorBrush(COLOR_WINDOW),
                lpszClassName: CLASS,
                ..Default::default()
            };
            if RegisterClassW(&class) == 0 {
                return Err(ERROR);
            }
            let hwnd = CreateWindowExW(
                0,
                CLASS,
                w!("Relais  ·  GLPI-Pilot"),
                WS_OVERLAPPEDWINDOW & !WS_THICKFRAME,
                CW_USEDEFAULT,
                CW_USEDEFAULT,
                px(810),
                px(620),
                null_mut(),
                null_mut(),
                instance,
                null(),
            );
            if hwnd.is_null() {
                return Err(ERROR);
            }
            let fonts = [(17, 400), (17, 600), (29, 600)].map(|(height, weight)| {
                CreateFontW(
                    -px(height),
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
                    0,
                    0,
                    w!("Segoe UI"),
                )
            });
            let window = Self { hwnd, fonts };
            for (id, class, text, style, font) in [
                (
                    TITLE,
                    w!("STATIC"),
                    "Relais   ·   Assistant GLPI-Pilot",
                    0,
                    2,
                ),
                (
                    NOTE,
                    w!("STATIC"),
                    "IA locale  ·  Fiches d’aide intégrées  ·  Aucun accès aux tickets",
                    0,
                    0,
                ),
                (LABEL, w!("STATIC"), "Votre question", 0, 1),
                (
                    INPUT,
                    w!("EDIT"),
                    "",
                    WS_TABSTOP | WS_VSCROLL | (ES_MULTILINE | ES_AUTOVSCROLL) as u32,
                    0,
                ),
                (
                    SEND,
                    w!("BUTTON"),
                    "Demander",
                    WS_TABSTOP | BS_DEFPUSHBUTTON as u32,
                    1,
                ),
                (STOP, w!("BUTTON"), "Annuler", WS_TABSTOP | WS_DISABLED, 0),
                (
                    VIEW,
                    w!("BUTTON"),
                    "Lire la fiche",
                    WS_TABSTOP | WS_DISABLED,
                    0,
                ),
                (STATE, w!("STATIC"), "Réponse", 0, 1),
                (
                    OUTPUT,
                    w!("EDIT"),
                    "",
                    WS_TABSTOP | WS_VSCROLL | (ES_MULTILINE | ES_READONLY | ES_AUTOVSCROLL) as u32,
                    0,
                ),
                (
                    SOURCE,
                    w!("STATIC"),
                    "Vérifiez les étapes proposées avant de les appliquer.",
                    0,
                    0,
                ),
            ] {
                let ex = if matches!(id, INPUT | OUTPUT) {
                    WS_EX_CLIENTEDGE
                } else {
                    0
                };
                let item = CreateWindowExW(
                    ex,
                    class,
                    wide(text).as_ptr(),
                    WS_CHILD | WS_VISIBLE | style,
                    0,
                    0,
                    0,
                    0,
                    hwnd,
                    id as HMENU,
                    instance,
                    null(),
                );
                if item.is_null() {
                    return Err(ERROR);
                }
                SendMessageW(item, WM_SETFONT, fonts[font] as usize, 0);
            }
            SendMessageW(window.child(INPUT), EM_SETLIMITTEXT, LIMIT, 0);
            layout(hwnd);
            ShowWindow(hwnd, SW_SHOW);
            SetFocus(window.child(INPUT));
            if test {
                window.set(INPUT, QUESTION);
                EnableWindow(window.child(INPUT), 0);
                window.click(SEND);
            }
            Ok(window)
        }
    }
    fn child(&self, id: i32) -> HWND {
        // SAFETY: the parent lives as long as self.
        unsafe { GetDlgItem(self.hwnd, id) }
    }
    fn click(&self, id: i32) {
        // SAFETY: BM_CLICK does not transfer pointers.
        unsafe {
            SendMessageW(self.child(id), BM_CLICK, 0, 0);
        }
    }
    fn set(&self, id: i32, text: &str) {
        // SAFETY: synchronous copy of a terminated string.
        unsafe {
            SetWindowTextW(self.child(id), wide(text).as_ptr());
        }
    }
    fn text(&self, id: i32) -> String {
        // SAFETY: length includes room for a terminator. The control is on this thread.
        unsafe {
            let item = self.child(id);
            let mut buf = vec![0; GetWindowTextLengthW(item) as usize + 1];
            let n = GetWindowTextW(item, buf.as_mut_ptr(), buf.len() as i32);
            String::from_utf16_lossy(&buf[..n as usize])
        }
    }
    fn busy(&self, value: bool) {
        // SAFETY: controls belong to this window. Keep focus on an enabled control.
        unsafe {
            EnableWindow(self.child(SEND), (!value) as i32);
            EnableWindow(self.child(STOP), value as i32);
            EnableWindow(self.child(INPUT), (!value) as i32);
            SetFocus(self.child(if value { STOP } else { INPUT }));
            if !value {
                SendMessageW(self.child(INPUT), EM_SETSEL, 0, -1);
            }
        }
    }
    fn display(&self, result: &Result<Answer, &'static str>, elapsed: f64) {
        self.busy(false);
        match result {
            Ok(answer) => {
                self.set(
                    STATE,
                    &format!("Réponse   ·   {}   ·   {:.1} s", answer.model, elapsed),
                );
                self.set(
                    OUTPUT,
                    &answer.text.replace("\r\n", "\n").replace('\n', "\r\n"),
                );
                self.set(SOURCE, &format!("Fiche consultée   ·   {}", answer.source));
            }
            Err(error) => {
                self.set(STATE, "Réponse");
                self.set(OUTPUT, error);
            }
        }
    }
    fn report(
        &self,
        test: &mut Test,
        result: Result<Answer, &'static str>,
        elapsed: f64,
    ) -> Result<(), &'static str> {
        let shown = self.text(OUTPUT);
        let passed = if test.cancel {
            result.as_ref().err() == Some(&CANCELLED) && shown == CANCELLED
        } else {
            result.as_ref().is_ok_and(|a| {
                a.text.replace("\r\n", "\n") == shown.replace("\r\n", "\n")
                    && a.source.contains("QWERTY")
                    && self.text(INPUT) == QUESTION
                    && self.text(SOURCE).contains(&a.source)
                    && shown.to_lowercase().contains("espace")
                    && shown.to_lowercase().contains("windows")
                    && !shown.contains("[end of text]")
                    && a.timings.generated_tokens > 0
            })
        };
        let report = serde_json::json!({"success":passed,"cancelTest":test.cancel,"elapsedSeconds":elapsed,
            "question":QUESTION,"displayed":shown,"state":self.text(STATE),"source":self.text(SOURCE),
            "answer":result.ok()});
        serde_json::to_writer_pretty(&mut test.file, &report).map_err(|_| ERROR)?;
        #[cfg(feature = "checks")]
        if passed && !test.cancel {
            capture::save(
                self.hwnd,
                &File::create_new(&test.image).map_err(|_| ERROR)?,
            )?;
        }
        if passed {
            Ok(())
        } else {
            Err("Contrôle de la fenêtre en échec.")
        }
    }
    fn events(&self, mut config: Config) -> Result<(), &'static str> {
        let mut job: Option<Job> = None;
        let mut alternate = None;
        let mut original = false;
        let mut closing = false;
        let mut msg = MSG::default();
        // SAFETY: all dispatches stay on the creating thread, with valid MSG
        // storage. No pointer to a job is passed to the window procedure.
        unsafe {
            loop {
                if GetMessageW(&mut msg, null_mut(), 0, 0) <= 0 {
                    if let Some(task) = job.take() {
                        task.stop();
                        let _ = task.worker.join();
                    }
                    return Err(ERROR);
                }
                match msg.message {
                    CLOSE => {
                        if let Some(task) = &job {
                            closing = true;
                            task.stop();
                            self.set(STATE, "Fermeture…");
                        } else {
                            return Ok(());
                        }
                    }
                    ACTION if msg.wParam == SEND as usize && job.is_none() => {
                        let text = self.text(INPUT);
                        if config.test.is_some() && text != QUESTION {
                            return Err(ERROR);
                        }
                        if text.trim().is_empty() {
                            self.set(STATE, "Saisissez votre question.");
                            continue;
                        }
                        if SetTimer(self.hwnd, 1, 80, None) == 0 {
                            return Err(ERROR);
                        }
                        alternate = None;
                        original = false;
                        self.set(VIEW, "Lire la fiche");
                        EnableWindow(self.child(VIEW), 0);
                        self.busy(true);
                        self.set(OUTPUT, "");
                        self.set(SOURCE, "");
                        self.set(STATE, "Vérification du moteur et du modèle…");
                        job = Some(Job::launch(&config, text));
                    }
                    ACTION if msg.wParam == VIEW as usize && job.is_none() => {
                        if let Some((heading, body)) = alternate.take() {
                            alternate = Some((self.text(STATE), self.text(OUTPUT)));
                            self.set(STATE, &heading);
                            self.set(OUTPUT, &body);
                            original = !original;
                            self.set(
                                VIEW,
                                if original {
                                    "Revoir la réponse"
                                } else {
                                    "Lire la fiche"
                                },
                            );
                        }
                    }
                    ACTION if msg.wParam == STOP as usize => {
                        if let Some(task) = &job {
                            task.stop();
                            self.set(STATE, "Annulation…");
                        }
                    }
                    WM_TIMER if msg.hwnd == self.hwnd && msg.wParam == 1 => {
                        let Some(task) = &job else { continue };
                        if task.worker.is_finished() {
                            KillTimer(self.hwnd, 1);
                            let task = job.take().ok_or(ERROR)?;
                            let result = task.worker.join().unwrap_or(Err("Moteur interrompu."));
                            if closing {
                                return Ok(());
                            }
                            let elapsed = task.begin.elapsed().as_secs_f64();
                            self.display(&result, elapsed);
                            if let Ok(answer) = &result {
                                alternate = Some((
                                    "Fiche d’aide originale".to_owned(),
                                    answer.original.replace("\r\n", "\n").replace('\n', "\r\n"),
                                ));
                                EnableWindow(self.child(VIEW), 1);
                            }
                            if let Some(test) = &mut config.test {
                                SendMessageW(self.child(INPUT), EM_SETSEL, 0, 0);
                                SetFocus(self.child(SEND));
                                UpdateWindow(self.hwnd);
                                return self.report(test, result, elapsed);
                            }
                        } else if task.started.load(Ordering::Acquire)
                            && !task.cancel.load(Ordering::Acquire)
                        {
                            self.set(STATE, "Rédaction de la réponse sur ce PC…");
                            if config.test.as_ref().is_some_and(|t| t.cancel) {
                                self.click(STOP);
                            }
                        }
                    }
                    WM_KEYDOWN
                        if msg.wParam == VK_RETURN as usize && msg.hwnd == self.child(INPUT) =>
                    {
                        self.click(SEND)
                    }
                    WM_KEYDOWN if msg.wParam == VK_ESCAPE as usize => self.click(STOP),
                    _ => {
                        if IsDialogMessageW(self.hwnd, &msg) == 0 {
                            TranslateMessage(&msg);
                            DispatchMessageW(&msg);
                        }
                    }
                }
            }
        }
    }
}

pub fn run() -> Result<(), &'static str> {
    let config = Config::parse().inspect_err(|error| {
        // SAFETY: synchronous error message using only fixed strings.
        unsafe {
            MessageBoxW(
                null_mut(),
                wide(error).as_ptr(),
                w!("GLPI-Pilot"),
                MB_ICONERROR,
            );
        }
    })?;
    Window::open(config.test.is_some())?.events(config)
}
