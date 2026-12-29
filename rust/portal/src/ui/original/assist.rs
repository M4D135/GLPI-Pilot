//! Only the local WebView can request one of the fixed Windows commands.
use super::*;
use glpi_pilot::desktop::{Command, State};
use windows_sys::Win32::{
    System::SystemInformation::{GlobalMemoryStatusEx, MEMORYSTATUSEX, OSVERSIONINFOW},
    UI::Shell::ShellExecuteW,
};

#[link(name = "ntdll")]
unsafe extern "system" {
    fn RtlGetVersion(version: *mut OSVERSIONINFOW) -> i32;
}

fn gib(n: u64) -> String {
    format!("{:.1}", n as f64 / 1073741824.0)
        .trim_end_matches(".0")
        .replace('.', ",")
}

fn diagnostic() -> Value {
    let mut version = OSVERSIONINFOW {
        dwOSVersionInfoSize: size_of::<OSVERSIONINFOW>() as u32,
        ..Default::default()
    };
    let mut ram = MEMORYSTATUSEX {
        dwLength: size_of::<MEMORYSTATUSEX>() as u32,
        ..Default::default()
    };
    // Both buffers are initialized with the ABI size and live throughout the call.
    if unsafe { RtlGetVersion(&mut version) != 0 || GlobalMemoryStatusEx(&mut ram) == 0 }
        || ram.ullTotalPhys == 0
    {
        return json!({"executed":false,"message":"Windows n’a pas pu lire les informations de ce poste."});
    }
    json!({"executed":true,"message":format!("Version système de Windows {}.{}.{} · Mémoire disponible {} Gio sur {} Gio.",version.dwMajorVersion,version.dwMinorVersion,version.dwBuildNumber,gib(ram.ullAvailPhys),gib(ram.ullTotalPhys))})
}

fn prompt(command: Command) -> String {
    if command.destination().is_none() {
        "Lire la version de Windows et la mémoire physique disponible sur ce poste ?\n\nSeules ces informations s’afficheront dans l’assistant. Aucun réglage ne sera modifié.".into()
    } else {
        format!(
            "Ouvrir la page « {} » des paramètres Windows sur ce poste ?\n\nVous gardez la main sur les réglages. L’assistant ne les modifiera pas.",
            command.label()
        )
    }
}

impl Host {
    fn desktop_state(&self, win: &Window, web: &Original) -> Option<State<'static>> {
        let profile = policy::profile();
        if self.profile != profile {
            return None;
        }
        let mut id = 0;
        let local_console = unsafe {
            GetSystemMetrics(SM_REMOTESESSION) == 0
                && ProcessIdToSessionId(std::process::id(), &mut id) != 0
                && id != 0
                && id != u32::MAX
                && WTSGetActiveConsoleSessionId() == id
        };
        Some(State {
            session: permissions::Session {
                profile,
                source: permissions::Source::Unknown,
                portal: None,
                locked: policy::blocked(),
                test_mode: self.check || self.demo.is_some(),
                historical: false,
                unsaved_site_changes: false,
            },
            ceiling: policy::ceiling(),
            revision: self.revision as i64,
            session_version: policy::generation(),
            disposed: self.close.ready() || self.change,
            simulation_root: self.demo.is_some(),
            test_environment: std::env::var_os("GLPI_PILOT_TEST_MODE").is_some_and(|s| s == "1"),
            source_kind: None,
            current_operation: None,
            local_console,
            window_ready: self.ready
                && unsafe { IsWindowVisible(win.hwnd) != 0 && IsIconic(win.hwnd) == 0 },
            foreground: unsafe { GetForegroundWindow() == win.hwnd },
            webview_source: web.local_source()?,
        })
    }
    pub(super) fn desktop_available(&self, win: &Window, web: &Original) -> bool {
        self.desktop_state(win, web).is_some_and(|s| s.can_assist())
    }
    pub(super) fn assist(
        &self,
        win: &Window,
        web: &Original,
        id: &str,
        args: &Value,
    ) -> Local<Value> {
        let approved = self
            .desktop
            .authorize(
                args,
                &bridge::Cancellation::default(),
                || self.desktop_state(win, web),
                |cmd| web.confirming(id, || win.confirm(&prompt(cmd))),
            )
            .map_err(|why| why.message())?;
        let Some(uri) = approved.destination() else {
            return Ok(diagnostic());
        };
        // A closed list of static ms-settings URIs, no user text or arguments.
        let result = unsafe {
            ShellExecuteW(
                win.hwnd,
                w!("open"),
                wide(uri).as_ptr(),
                null(),
                null(),
                SW_SHOWNORMAL,
            )
        };
        if result as isize <= 32 {
            return Ok(
                json!({"executed":false,"message":"Windows n’a pas pu ouvrir ces paramètres."}),
            );
        }
        Ok(
            json!({"executed":true,"message":format!("Ouverture de « {} » demandée à Windows.",approved.label())}),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn read_only_windows_diagnostic() {
        assert_eq!(gib(1 << 30), "1");
        assert_eq!(gib(3 << 29), "1,5");
        let r = diagnostic();
        assert_eq!(r["executed"], true);
        let msg = r["message"].as_str().unwrap();
        assert!(msg.starts_with("Version système de Windows ") && msg.ends_with(" Gio."));
    }
    #[test]
    fn prompt_names_only_the_trusted_destination() {
        let display = Command::from_args(&json!({"task":"display"})).unwrap();
        assert!(prompt(display).contains("« Affichage »"));
        assert!(!prompt(display).contains("ms-settings"));
    }
}
