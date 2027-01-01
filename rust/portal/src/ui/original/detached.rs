//! One owned, read-only projection of an already visible section.
//! No WebView, external navigation, persistent state or command receiver.
use super::*;
const CLASS: *const u16 = w!("GlpiPilotReadOnlyProjection");
const CLOSED: &str = "La vue en lecture seule n’est plus disponible.";
const TEXT: usize = 71;

unsafe extern "system" fn procedure(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    // SAFETY: all handles below are supplied by Windows to this window's UI thread.
    unsafe {
        match msg {
            WM_CLOSE => {
                ShowWindow(hwnd, SW_HIDE);
                0
            }
            WM_SIZE => {
                let child = GetDlgItem(hwnd, TEXT as i32);
                if !child.is_null() {
                    let mut r = RECT::default();
                    if GetClientRect(hwnd, &mut r) != 0 {
                        MoveWindow(
                            child,
                            12,
                            12,
                            (r.right - 24).max(1),
                            (r.bottom - 24).max(1),
                            1,
                        );
                    }
                }
                0
            }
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
                0
            }
            WM_SYSCOMMAND if wp & 0xfff0 == screens::PLACE => {
                let _ = Window::place_frame(hwnd, [280, 180]);
                0
            }
            _ => DefWindowProcW(hwnd, msg, wp, lp),
        }
    }
}

pub(super) struct Preview {
    handle: HWND,
    revision: u64,
    epoch: i64,
    context: String,
    pub(super) tab: String,
}
impl Drop for Preview {
    fn drop(&mut self) {
        // The window belongs to this UI thread. WM_CLOSE only hides it.
        unsafe {
            DestroyWindow(self.handle);
        }
    }
}
pub(super) fn context(settings: &Value) -> String {
    crate::hash(
        json!([
            settings["portalUrl"],
            settings["activeSourceId"],
            settings["dashboard"]["personalTechnician"]
        ])
        .to_string(),
    )
}
impl Preview {
    pub(super) fn live(&self, revision: u64, settings: &Value) -> bool {
        self.epoch == policy::generation()
            && self.revision == revision
            && self.context == context(settings)
            && unsafe { IsWindowVisible(self.handle) != 0 }
    }
    pub(super) fn open(
        win: &Window,
        revision: u64,
        settings: &Value,
        title: &str,
        tab: &str,
        lines: &[String],
    ) -> Local<Self> {
        static REGISTERED: std::sync::OnceLock<bool> = std::sync::OnceLock::new();
        if policy::blocked() || lines.is_empty() {
            return Err(CLOSED);
        }
        let caption = wide(&format!("GLPI Pilot · {title} · Lecture seule"));
        let text = wide(&format!(
            "{title}    •    Relevé {revision}\r\nAperçu en lecture seule au moment du détachement.\r\n\r\n{}",
            lines.join("\r\n\r\n")
        ));
        // SAFETY: static class name, synchronous creation, owned handles, and
        // NUL-terminated text copied by the native EDIT control on creation.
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
                return Err(CLOSED);
            }
            let handle = CreateWindowExW(
                0,
                CLASS,
                caption.as_ptr(),
                WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
                CW_USEDEFAULT,
                CW_USEDEFAULT,
                620,
                540,
                win.hwnd,
                null_mut(),
                module,
                null(),
            );
            if handle.is_null() {
                return Err(CLOSED);
            }
            let window = Self {
                handle,
                revision,
                epoch: policy::generation(),
                context: context(settings),
                tab: tab.to_owned(),
            };
            let child = CreateWindowExW(
                0,
                w!("EDIT"),
                text.as_ptr(),
                WS_VISIBLE
                    | WS_CHILD
                    | WS_VSCROLL
                    | WS_TABSTOP
                    | (ES_READONLY | ES_MULTILINE | ES_AUTOVSCROLL) as u32,
                0,
                0,
                1,
                1,
                handle,
                TEXT as HMENU,
                module,
                null(),
            );
            let menu = GetSystemMenu(handle, 0);
            if child.is_null()
                || menu.is_null()
                || AppendMenuW(menu, MF_STRING, screens::PLACE, w!("Placer cette fenêtre…")) == 0
            {
                return Err(CLOSED);
            }
            SendMessageW(
                child,
                WM_SETFONT,
                GetStockObject(DEFAULT_GUI_FONT) as usize,
                1,
            );
            SendMessageW(handle, WM_SIZE, 0, 0);
            if policy::blocked() || window.epoch != policy::generation() {
                return Err(CLOSED);
            }
            ShowWindow(handle, SW_SHOWNOACTIVATE);
            Ok(window)
        }
    }
}
