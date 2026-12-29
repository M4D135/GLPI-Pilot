//! Read the same account and machine ceilings as AdministrationCapabilities.
//! A denied query is never evidence that a policy is absent.
use glpi_pilot::permissions::{Profile, Role};
use std::ptr::null_mut;
use windows_sys::{
    Win32::{
        Foundation::*,
        Security::{Authorization::ConvertSidToStringSidW, *},
        System::{
            Registry::*,
            Threading::{GetCurrentProcess, OpenProcessToken},
        },
        UI::Shell::IsUserAnAdmin,
    },
    core::w,
};

fn account() -> Option<Vec<u16>> {
    // TOKEN_USER and the SID must remain together and pointer-aligned.
    unsafe {
        let mut token = null_mut();
        if OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut token) == 0 {
            return None;
        }
        let mut data = [0usize; 128];
        let mut length = 0;
        let ok = GetTokenInformation(
            token,
            TokenUser,
            data.as_mut_ptr().cast(),
            size_of_val(&data) as u32,
            &mut length,
        );
        CloseHandle(token);
        if ok == 0 {
            return None;
        }
        let mut sid = null_mut();
        if ConvertSidToStringSidW((*(data.as_ptr().cast::<TOKEN_USER>())).User.Sid, &mut sid) == 0 {
            return None;
        }
        let length = (0..=255).find(|i| *sid.add(*i) == 0);
        let value = length.map(|n| std::slice::from_raw_parts(sid, n + 1).to_owned());
        LocalFree(sid.cast());
        value
    }
}
fn value(path: *const u16, key: *const u16) -> Result<Option<Role>, ()> {
    let mut buffer = [0u16; 64];
    let mut len = size_of_val(&buffer) as u32;
    let code = unsafe {
        RegGetValueW(
            HKEY_LOCAL_MACHINE,
            path,
            key,
            RRF_RT_REG_SZ | RRF_SUBKEY_WOW6464KEY,
            null_mut(),
            buffer.as_mut_ptr().cast(),
            &mut len,
        )
    };
    match code {
        ERROR_FILE_NOT_FOUND | ERROR_PATH_NOT_FOUND => Ok(None),
        ERROR_SUCCESS => {
            let Some(text) = buffer
                .get(..len as usize / 2)
                .and_then(|b| b.strip_suffix(&[0]))
            else {
                return Err(());
            };
            Ok(Some(
                Role::parse(&String::from_utf16_lossy(text)).unwrap_or_default(),
            ))
        }
        _ => Err(()),
    }
}
fn assignment() -> Option<(Role, Role, bool)> {
    let sid = account()?;
    let admin = unsafe { IsUserAnAdmin() != 0 };
    let assigned = match value(w!(r"SOFTWARE\GLPI-AIPilot\Profiles"), sid.as_ptr()).ok()? {
        Some(role) => Some(role),
        None => value(w!(r"SOFTWARE\GLPI-AIPilot"), w!("Profile")).ok()?,
    };
    Some(match assigned {
        Some(role) => (role, role, admin),
        None => (
            if admin { Role::Admin } else { Role::Tech },
            Role::Tech,
            admin,
        ),
    })
}
// Honour a lower audience selected in the desktop application. The Windows
// ceiling always wins. The isolated check never opens this operator's file.
fn preferred() -> Option<String> {
    use std::{fs, io::Read, os::windows::fs::MetadataExt};
    if std::env::args_os()
        .nth(1)
        .is_some_and(|s| s.to_string_lossy().starts_with("--check"))
    {
        return None;
    }
    let path = std::path::PathBuf::from(std::env::var_os("LOCALAPPDATA")?)
        .join("GLPI-Pilot")
        .join("operator-profile.json");
    let metadata = fs::symlink_metadata(&path).ok()?;
    if !metadata.is_file() || metadata.file_attributes() & 0x400 != 0 || metadata.len() > 128 {
        return None;
    }
    let mut text = String::new();
    fs::File::open(path)
        .ok()?
        .take(129)
        .read_to_string(&mut text)
        .ok()?;
    if text.len() > 128 {
        return None;
    }
    serde_json::from_str(text.trim_start_matches('\u{feff}')).ok()
}
// A session may narrow the configured profile, never extend it.
thread_local! {static SESSION:std::cell::Cell<Option<Role>>=const{std::cell::Cell::new(None)};}
thread_local! {
    static LOCKED:std::cell::Cell<bool>=const{std::cell::Cell::new(false)};
    static GENERATION:std::cell::Cell<i64>=const{std::cell::Cell::new(0)};
static INVALID:std::cell::Cell<bool>=const{std::cell::Cell::new(false)};
}
pub fn ceiling() -> Option<Role> {
    assignment().map(|a| a.0)
}
pub fn generation() -> i64 {
    GENERATION.get()
}
pub fn session(locked: bool) {
    GENERATION.set(generation().wrapping_add(1));
    LOCKED.set(locked);
    if locked {
        INVALID.set(true)
    }
}
pub fn blocked() -> bool {
    LOCKED.get() || INVALID.get()
}
pub fn needs_clear() -> bool {
    INVALID.replace(false)
}
pub fn cap() -> Role {
    Profile::from_assignment(assignment(), preferred().as_deref()).active()
}
pub fn select(index: usize) -> bool {
    let Some(&role) = cap().choices().get(index) else {
        return false;
    };
    SESSION.set(Some(role));
    true
}
pub fn label(r: Role) -> &'static str {
    match r {
        Role::Tech => "Technicien",
        Role::Admin => "Administrateur",
        Role::User => "Utilisateur",
    }
}
pub fn profile() -> Profile {
    if blocked() {
        return Profile::from_assignment(None, None);
    }
    let assigned = assignment();
    let desktop = Profile::from_assignment(assigned, preferred().as_deref());
    // The alternate tools may additionally narrow the current session.
    if let Some(role) = SESSION
        .get()
        .filter(|r| desktop.active().choices().contains(r))
    {
        Profile::from_assignment(Some((desktop.active(), role, false)), None)
    } else {
        desktop
    }
}
mod operator;
pub use operator::change;
