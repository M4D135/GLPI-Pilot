//! One owned Win32 frame per live tab, all sharing the same session and bridge.
use super::*;
use crate::browser::popup::{Child, Offer};

const CLASS: *const u16 = w!("GlpiPilotInteractiveTab");
pub(super) const MINIMUM: [i32; 2] = [300, 190];
unsafe extern "system" fn procedure(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    // No borrows across nested messages or COM callbacks. The next tick reads
    // the client rectangle and finishes a system close in the original page.
    unsafe {
        match msg {
            WM_SYSCOMMAND if wp & 0xfff0 == screens::CHOOSE => {
                let _ = Window::pick_frame(hwnd);
                0
            }
            WM_DISPLAYCHANGE => {
                let _ = Window::recover_frame(hwnd);
                0
            }
            WM_CLOSE => {
                ShowWindow(hwnd, SW_HIDE);
                0
            }
            WM_DPICHANGED if lp != 0 => {
                let r = *(lp as *const RECT);
                SetWindowPos(
                    hwnd,
                    null_mut(),
                    r.left,
                    r.top,
                    r.right - r.left,
                    r.bottom - r.top,
                    SWP_NOZORDER | SWP_NOACTIVATE,
                );
                0
            }
            WM_SYSCOMMAND if wp & 0xfff0 == screens::PLACE => {
                let _ = Window::place_frame(hwnd, MINIMUM);
                0
            }
            _ => DefWindowProcW(hwnd, msg, wp, lp),
        }
    }
}

struct Frame(HWND);
impl Drop for Frame {
    fn drop(&mut self) {
        unsafe {
            DestroyWindow(self.0);
        }
    }
}
impl Frame {
    fn new(win: &Window, title: &str) -> Option<Self> {
        static REGISTERED: std::sync::OnceLock<bool> = std::sync::OnceLock::new();
        let caption = wide(&format!("GLPI Pilot · {title}"));
        // The caption is static application text. The frame has an owner,
        // a system menu and no application command handler.
        unsafe {
            let module = GetModuleHandleW(null());
            if !*REGISTERED.get_or_init(|| {
                RegisterClassW(&WNDCLASSW {
                    lpfnWndProc: Some(procedure),
                    hInstance: module,
                    lpszClassName: CLASS,
                    hCursor: LoadCursorW(null_mut(), IDC_ARROW),
                    hbrBackground: (COLOR_WINDOW + 1) as HBRUSH,
                    ..Default::default()
                }) != 0
            }) {
                return None;
            }
            let mut cursor = POINT::default();
            GetCursorPos(&mut cursor);
            let mut monitor = MONITORINFO {
                cbSize: std::mem::size_of::<MONITORINFO>() as u32,
                ..Default::default()
            };
            if GetMonitorInfoW(
                MonitorFromPoint(cursor, MONITOR_DEFAULTTONEAREST),
                &mut monitor,
            ) == 0
            {
                return None;
            }
            let r = monitor.rcWork;
            let dpi = GetDpiForWindow(win.hwnd).clamp(96, 384) as i32;
            let w = (r.right - r.left).min(1250 * dpi / 96);
            let h = (r.bottom - r.top).min(800 * dpi / 96);
            if w <= 0 || h <= 0 {
                return None;
            }
            let hwnd = CreateWindowExW(
                0,
                CLASS,
                caption.as_ptr(),
                WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
                (cursor.x - 120).clamp(r.left, r.right - w),
                (cursor.y - 28).clamp(r.top, r.bottom - h),
                w,
                h,
                win.hwnd,
                null_mut(),
                module,
                null(),
            );
            if hwnd.is_null() {
                return None;
            }
            let frame = Self(hwnd);
            let menu = GetSystemMenu(hwnd, 0);
            if menu.is_null()
                || AppendMenuW(
                    menu,
                    MF_STRING,
                    screens::CHOOSE,
                    w!("Déplacer vers un écran…"),
                ) == 0
                || AppendMenuW(menu, MF_STRING, screens::PLACE, w!("Placer cette fenêtre…")) == 0
            {
                return None;
            }
            Some(frame)
        }
    }
}

pub(super) struct Floating {
    pub(super) child: Child,
    frame: Frame,
    last: Option<RECT>,
    displays: i32,
    restoring: Option<screens::layout::Position>,
    minimized: bool,
    refit: Option<(Instant, bool)>,
    revision: u64,
    context: String,
    generation: i64,
    closing: Option<Instant>,
}
impl Floating {
    fn new(
        win: &Window,
        title: &str,
        request: Offer,
        revision: u64,
        settings: &Value,
    ) -> Option<Self> {
        let frame = Frame::new(win, title)?;
        Some(Self {
            child: request.start(Parent(frame.0)).ok()?,
            frame,
            last: None,
            displays: unsafe { GetSystemMetrics(SM_CMONITORS) },
            restoring: None,
            minimized: false,
            refit: None,
            revision,
            context: detached::context(settings),
            generation: policy::generation(),
            closing: None,
        })
    }
    pub(super) fn handle(&self) -> Option<HWND> {
        self.last
            .filter(|_| self.closing.is_none())
            .map(|_| self.frame.0)
    }
    pub(super) fn valid(&self, revision: u64, settings: &Value) -> bool {
        self.generation == policy::generation()
            && self.revision == revision
            && self.context == detached::context(settings)
    }
    /// One request per gesture. Local activation cannot prove that the user
    /// sees this window on the current input desktop.
    pub(super) fn focus(&self) {
        let Some(hwnd) = self.handle() else { return };
        unsafe {
            if !self.child.alive() || IsWindowVisible(hwnd) == 0 {
                return;
            }
            if IsIconic(hwnd) != 0 {
                ShowWindow(hwnd, SW_RESTORE);
            }
            if GetForegroundWindow() != hwnd {
                SetForegroundWindow(hwnd);
            }
            if GetActiveWindow() != hwnd {
                SetActiveWindow(hwnd);
            }
            if self.foreground() && GetFocus() != hwnd && IsChild(hwnd, GetFocus()) == 0 {
                SetFocus(hwnd);
            }
        }
    }
    pub(super) fn foreground(&self) -> bool {
        self.handle().is_some_and(|hwnd| unsafe {
            self.child.alive()
                && IsWindowVisible(hwnd) != 0
                && IsIconic(hwnd) == 0
                && GetActiveWindow() == hwnd
                && GetForegroundWindow() == hwnd
        })
    }
    fn refresh(&mut self, web: &Original, id: &str) -> Result<bool> {
        let hwnd = self.frame.0;
        if let Some(t) = self.closing {
            return Ok(self.child.alive() && t.elapsed() < Duration::from_secs(2));
        }
        if !self.child.alive() {
            return Ok(false);
        }
        unsafe {
            if self.last.is_some() && IsWindowVisible(hwnd) == 0 {
                self.closing = Some(Instant::now());
                web.recall_tab(id);
                return Ok(true);
            }
            // On unplug Windows may minimize the other frames on the removed
            // monitor, then deliver a second move for the new DPI. Remember
            // whether the operator already had this tab minimized beforehand.
            let displays = GetSystemMetrics(SM_CMONITORS);
            if displays > 0 && displays != self.displays {
                self.refit = (displays < self.displays && self.last.is_some())
                    .then(|| (Instant::now(), !self.minimized));
                self.displays = displays;
            }
            if let Some((since, was_open)) = self.refit
                && since.elapsed() >= Duration::from_millis(650)
            {
                self.refit = None;
                if was_open
                    && IsIconic(hwnd) != 0
                    && IsIconic(GetWindow(hwnd, GW_OWNER)) == 0
                    && !policy::blocked()
                {
                    ShowWindow(hwnd, SW_SHOWNOACTIVATE);
                }
                let _ = Window::recover_frame(hwnd);
            }
            self.minimized = IsIconic(hwnd) != 0;
            if self.minimized {
                return Ok(true);
            }
            let mut r = RECT::default();
            if GetClientRect(hwnd, &mut r) == 0 {
                return Ok(false);
            }
            let bounds = Bounds {
                left: 0,
                top: 0,
                right: r.right,
                bottom: r.bottom,
            };
            if !self.child.ready(Parent(hwnd), bounds)? {
                return Ok(true);
            }
            if self.last.is_none() {
                if let Some(position) = self.restoring.take() {
                    ShowWindow(hwnd, SW_SHOWNOACTIVATE);
                    let _ = position.apply(hwnd);
                } else {
                    ShowWindow(hwnd, SW_SHOWNORMAL);
                }
            }
            GetWindowRect(hwnd, &mut r);
            let focus = GetFocus() == hwnd;
            if focus
                || self.last.is_none_or(|old| {
                    (old.left, old.top, old.bottom, old.right) != (r.left, r.top, r.bottom, r.right)
                })
            {
                self.child.fit(bounds, focus)?;
                self.last = Some(r);
            }
        }
        Ok(true)
    }
}

impl Host {
    pub(super) fn window_tick(&mut self, win: &Window, web: &Original) {
        let mut active = self.tabs.interactive(self.revision).filter(|_| {
            !self.change
                && !self.journal.active()
                && !policy::blocked()
                && self.profile.active() != Role::User
                && policy::profile() == self.profile
                && web.local_source().is_some()
        });

        if active.is_none()
            || self
                .floating
                .values()
                .any(|f| !f.valid(self.revision, &self.settings.value))
        {
            self.resume.clear();
            web.popups.suspend();
            active = None;
        }
        if let Some((id, title)) = active {
            web.popups.allow(format!("GLPI_{id}_{}", self.revision));
            if let Some(request) = web.popups.pending()
                && !self.floating.contains_key(id)
            {
                if let Some(mut f) =
                    Floating::new(win, title, request, self.revision, &self.settings.value)
                {
                    f.restoring = self.resume.position(id);
                    self.floating.insert(id, f);
                } else {
                    web.recall_tab(id)
                }
            }
        } else {
            drop(web.popups.pending());
        }
        self.floating.retain(|id, f| {
            if active.is_some()
                && self.tabs.retains_window(self.revision, id)
                && f.refresh(web, id).unwrap_or(false)
            {
                true
            } else {
                web.recall_tab(id);
                false
            }
        });
    }
}
