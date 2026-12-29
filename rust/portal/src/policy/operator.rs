//! Windows policy always takes precedence over the local preference.
//! Never prompt for elevation. Registry access only after the native confirmation.
use super::{assignment, blocked, profile};
use crate::team::{self, Result};
use glpi_pilot::permissions::{Profile, Role};
use std::path::{Path, PathBuf};
use windows_sys::{
    Win32::{Foundation::ERROR_SUCCESS, System::Registry::*},
    core::w,
};
const DENIED: &str = "La configuration du poste nécessite un administrateur Windows.";
const HIGH: &str = "Ce profil dépasse l’affectation du compte Windows.";
const LOCKED: &str = "Changement de profil indisponible dans cette session.";
const CHANGED: &str = "L’affectation Windows a changé. Rouvrez les réglages.";
type Assignment = Option<(Role, Role, bool)>;
fn admit(before: Assignment, target: Role, configure: bool) -> Result<()> {
    let (ceiling, _, can_set) = before.ok_or(LOCKED)?;
    if configure && !can_set {
        return Err(DENIED);
    }
    if !configure && !ceiling.choices().contains(&target) {
        return Err(HIGH);
    }
    Ok(())
}
fn resolve(now: Assignment, target: Role, configure: bool) -> Result<Role> {
    let (ceiling, initial, _) = now.ok_or(LOCKED)?;
    if ceiling.choices().contains(&target) {
        return Ok(target);
    }
    if configure && ceiling.choices().contains(&initial) {
        return Ok(initial);
    }
    Err(HIGH)
}
fn save(path: &Path, role: Role, guard: impl FnOnce() -> Result<()>) -> Result<()> {
    let data = serde_json::to_vec(&role).map_err(|_| team::INVALID)?;
    team::write_checked(path, &data, true, guard)
}
fn configure(target: Role) -> Result<()> {
    let name = match target {
        Role::Tech => "tech",
        Role::Admin => "admin",
        Role::User => "user",
    };
    let data = name.encode_utf16().chain([0]).collect::<Vec<_>>();
    let mut key = std::ptr::null_mut();
    // Fixed machine key only. Never edit the SID-specific assignment.
    unsafe {
        if RegCreateKeyExW(
            HKEY_LOCAL_MACHINE,
            w!(r"SOFTWARE\GLPI-AIPilot"),
            0,
            std::ptr::null(),
            REG_OPTION_NON_VOLATILE,
            KEY_SET_VALUE | KEY_WOW64_64KEY,
            std::ptr::null(),
            &mut key,
            std::ptr::null_mut(),
        ) != ERROR_SUCCESS
        {
            return Err(DENIED);
        }
        let status = RegSetValueExW(
            key,
            w!("Profile"),
            0,
            REG_SZ,
            data.as_ptr().cast(),
            (data.len() * 2) as u32,
        );
        RegCloseKey(key);
        if status != ERROR_SUCCESS {
            return Err(DENIED);
        }
    }
    Ok(())
}
pub fn change(
    current: Profile,
    target: Role,
    machine: bool,
    isolated: bool,
    confirm: impl FnOnce() -> bool,
) -> Result<Profile> {
    if isolated || blocked() || super::SESSION.get().is_some() || profile() != current {
        return Err(LOCKED);
    }
    let before = assignment();
    admit(before, target, machine)?;
    let dir = PathBuf::from(std::env::var_os("LOCALAPPDATA").ok_or(team::IO)?).join("GLPI-Pilot");
    let path = dir.join("operator-profile.json");
    if !confirm() {
        return Err("Choix annulé.");
    }
    team::make_local(&dir)?;
    let _guard = team::exclusive(&dir.join("operator-profile.lock"))?;
    if blocked() || profile() != current || assignment() != before {
        return Err(CHANGED);
    }
    if machine {
        configure(target)?
    }
    let actual = assignment();
    let role = resolve(actual, target, machine)?;
    save(&path, role, || {
        if blocked() || assignment() != actual {
            Err(CHANGED)
        } else {
            Ok(())
        }
    })?;
    let result = profile();
    if result.active() != role {
        return Err(CHANGED);
    }
    Ok(result)
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn operator_ceiling_precedence_matches_reference_and_does_not_change_windows() {
        let rows: Vec<serde_json::Value> = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/operator.json"
        )))
        .unwrap();
        for row in rows {
            let ceiling = Role::parse(row["ceiling"].as_str().unwrap()).unwrap();
            assert_eq!(serde_json::json!(ceiling.choices()), row["choices"]);
            for &role in Role::Admin.choices() {
                for admin in [false, true] {
                    let before = Some((ceiling, ceiling, admin));
                    assert_eq!(admit(before, role, true).is_ok(), admin);
                    assert_eq!(
                        admit(before, role, false).is_ok(),
                        ceiling.choices().contains(&role)
                    );
                    let expected = if ceiling.choices().contains(&role) {
                        role
                    } else {
                        ceiling
                    };
                    assert_eq!(resolve(before, role, true), Ok(expected));
                }
            }
        }
        assert!(admit(None, Role::User, false).is_err());
        let p = Profile::from_assignment(Some((Role::Admin, Role::Admin, true)), None);
        assert_eq!(
            change(p, Role::Tech, true, true, || panic!(
                "no prompt during check"
            )),
            Err(LOCKED)
        );
    }
    #[test]
    fn operator_preference_replace_is_atomic_and_rechecks_assignment() {
        let dir = std::env::temp_dir().join(team::guid().unwrap());
        std::fs::create_dir(&dir).unwrap();
        let target = dir.join("operator-profile.json");
        save(&target, Role::Tech, || Ok(())).unwrap();
        assert_eq!(save(&target, Role::Admin, || Err(CHANGED)), Err(CHANGED));
        assert_eq!(team::read(&target, 128).unwrap(), b"\"tech\"");
        save(&target, Role::User, || Ok(())).unwrap();
        assert_eq!(team::read(&target, 128).unwrap(), b"\"user\"");
        std::fs::remove_dir_all(&dir).unwrap();
    }
}
