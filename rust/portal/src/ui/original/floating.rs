//! The desktop owns one interactive editor. Moving it never starts a second
//! Host or loads a second copy of the active section.
use super::*;
use crate::browser::popup::{Child, Offer};

const CLASS: *const u16 = w!("GlpiPilotInteractiveTab");
pub(super) const MINIMUM: [i32; 2] = [300, 190];
unsafe extern "system" fn procedure(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    // No borrows across nested messages or COM callbacks. The next tick reads
    // the client rectangle and finishes a system close in the original page.
    unsafe {
        match msg {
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
    context: String,
    generation: i64,
    closing: Option<Instant>,
}
impl Floating {
    fn new(win: &Window, title: &str, request: Offer, settings: &Value) -> Option<Self> {
        let frame = Frame::new(win, title)?;
        Some(Self {
            child: request.start(Parent(frame.0)).ok()?,
            frame,
            last: None,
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
    fn refresh(&mut self, web: &Original) -> Result<bool> {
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
                web.recall_tab();
                return Ok(true);
            }
            if IsIconic(hwnd) != 0 {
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
                ShowWindow(hwnd, SW_SHOWNORMAL);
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
        let active = self.tabs.interactive(self.revision).filter(|_| {
            !self.change
                && !self.journal.active()
                && !policy::blocked()
                && self.profile.active() != Role::User
                && policy::profile() == self.profile
                && web.local_source().is_some()
        });
        if self.floating.as_ref().is_some_and(|f| {
            f.generation != policy::generation()
                || f.context != detached::context(&self.settings.value)
        }) {
            web.popups.suspend();
        }
        let title = if let Some((id, title)) = active {
            web.popups.allow(format!("GLPI_{id}_{}", self.revision));
            Some(title)
        } else {
            web.popups.allow(String::new());
            None
        };
        if let Some(request) = web.popups.pending()
            && let Some(title) = title
        {
            self.floating = Floating::new(win, title, request, &self.settings.value);
            if self.floating.is_none() {
                web.recall_tab()
            }
        }
        if let Some(f) = &mut self.floating
            && !f.refresh(web).unwrap_or(false)
        {
            web.recall_tab();
            self.floating = None;
        }
    }
}
