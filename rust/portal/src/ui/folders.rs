//! Windows folder choices. Structural validation of a shared location must
//! not cause a network access. Picking a path never moves or opens a database.
use super::{Window, policy, wide, work};
use crate::{
    team::{self, Result},
    workspace,
};
use glpi_pilot::permissions::Role;
use std::path::{Component, Path, PathBuf, Prefix};
use windows::{
    Win32::{
        Foundation::HWND,
        System::Com::{CLSCTX_INPROC_SERVER, CoCreateInstance, CoTaskMemFree},
        UI::Shell::{
            FOS_DONTADDTORECENT, FOS_FORCEFILESYSTEM, FOS_NOCHANGEDIR, FOS_NODEREFERENCELINKS,
            FOS_PATHMUSTEXIST, FOS_PICKFOLDERS, FileOpenDialog, IFileOpenDialog, SIGDN_FILESYSPATH,
        },
    },
    core::HSTRING,
};
use windows_sys::Win32::Storage::FileSystem::GetDriveTypeW;
const BAD: &str = "Choisissez un dossier Windows absolu, sans liaison ni chemin de périphérique.";
const LOCAL: &str = "Choisissez un dossier existant sur un disque local.";
const FAILED: &str = "Sélecteur de dossiers Windows indisponible.";
pub(crate) fn checked(raw: &str, shared: bool) -> Result<PathBuf> {
    let p = Path::new(raw);
    if raw.trim().is_empty()
        || raw.encode_utf16().count() > 3000
        || raw
            .chars()
            .any(|c| c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
        || !p.is_absolute()
    {
        return Err(BAD);
    }
    let Some(Component::Prefix(prefix)) = p.components().next() else {
        return Err(BAD);
    };
    let letter = match prefix.kind() {
        Prefix::Disk(letter) => Some(letter),
        Prefix::UNC(server, share) if shared && !server.is_empty() && !share.is_empty() => None,
        _ => return Err(BAD),
    };
    if p.components()
        .any(|c| matches!(c,Component::Normal(name) if name.to_string_lossy().contains(':')))
    {
        return Err(BAD);
    }
    let full = std::path::absolute(p).map_err(|_| BAD)?;
    if shared {
        if full.parent().is_some() || letter.is_none() {
            return Ok(PathBuf::from(
                full.to_str().ok_or(BAD)?.trim_end_matches(['\\', '/']),
            ));
        }
        return Ok(full);
    }
    let letter = letter.ok_or(LOCAL)? as char;
    let root = wide(&format!("{letter}:\\"));
    // SAFETY: NUL terminated drive root lives until GetDriveTypeW returns.
    if !matches!(unsafe { GetDriveTypeW(root.as_ptr()) }, 2 | 3 | 6) {
        return Err(LOCAL);
    }
    team::directory(&full).map_err(|_| LOCAL)?;
    Ok(full)
}

pub(super) fn pick(win: &Window, check: bool, op: usize) -> Result<PathBuf> {
    let active = policy::profile().active();
    workspace::require(active, false)?;
    let title = match op {
        31 => "Choisir le dossier local de la bibliothèque",
        32 => "Choisir le dossier commun aux postes GLPI Pilot",
        33 => "Choisir le dossier des exports",
        34 => "Choisir le dossier de diffusion",
        35 => "Créer le MasterPack sans données de tickets",
        _ => return Err(BAD),
    };
    // SAFETY: UI thread runs in a COM STA. The owner window stays alive
    // during Show. The shell-allocated string is freed even on invalid UTF-16.
    let text = unsafe {
        let dialog: IFileOpenDialog =
            CoCreateInstance(&FileOpenDialog, None, CLSCTX_INPROC_SERVER).map_err(|_| FAILED)?;
        dialog
            .SetOptions(
                FOS_PICKFOLDERS
                    | FOS_FORCEFILESYSTEM
                    | FOS_PATHMUSTEXIST
                    | FOS_NOCHANGEDIR
                    | FOS_DONTADDTORECENT
                    | FOS_NODEREFERENCELINKS,
            )
            .map_err(|_| FAILED)?;
        dialog.SetTitle(&HSTRING::from(title)).map_err(|_| FAILED)?;
        if check {
            return Err("Choix annulé.");
        }
        if let Err(e) = dialog.Show(Some(HWND(win.hwnd))) {
            return Err(if e.code().0 as u32 == 0x800704c7 {
                "Choix annulé."
            } else {
                FAILED
            });
        }
        let item = dialog.GetResult().map_err(|_| FAILED)?;
        let data = item.GetDisplayName(SIGDN_FILESYSPATH).map_err(|_| FAILED)?;
        let text = data.to_string();
        CoTaskMemFree(Some(data.0.cast()));
        text.map_err(|_| BAD)?
    };
    if policy::blocked() || policy::profile().active() != active {
        return Err("Profil modifié. Choix annulé.");
    }
    checked(&text, matches!(op, 32 | 34))
}
fn save(base: &Path, path: &Path, role: Role, guard: impl FnOnce() -> bool) -> Result<()> {
    workspace::require(role, false)?;
    let text = path.to_str().ok_or(LOCAL)?;
    let value = checked(text, false)?;
    team::make_local(base)?;
    team::write_checked(
        &base.join("export-folder.v1"),
        &workspace::sealed(&value)?,
        true,
        || {
            if guard() {
                Ok(())
            } else {
                Err("Changement annulé.")
            }
        },
    )
}
pub(super) fn load(base: &Path, role: Role) -> Result<PathBuf> {
    workspace::require(role, false)?;
    team::directory(base)?;
    let p: PathBuf = workspace::unseal(&team::read(&base.join("export-folder.v1"), 32768)?)?;
    checked(p.to_str().ok_or(LOCAL)?, false)
}
pub(super) fn remember(path: &Path, role: Role, guard: impl FnOnce() -> bool) -> Result<()> {
    save(&work::local(false)?, path, role, guard)
}
pub(super) fn initial() -> Option<Vec<u16>> {
    if std::env::args_os().nth(1).is_some() || policy::blocked() {
        return None;
    }
    let path = load(&work::local(false).ok()?, policy::profile().active()).ok()?;
    Some(wide(path.to_str()?))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn corpus_folder_reference_distinguishes_network_and_local_without_contacting_share() {
        let sample: serde_json::Value =
            serde_json::from_str(include_str!("../../../parity/corpus.json")).unwrap();
        for row in sample["folders"].as_array().unwrap() {
            // The chosen drive may have no Temp directory away from the test PC.
            let raw = row["path"].as_str().unwrap();
            for shared in [true, false] {
                let target = row[if shared { "shared" } else { "local" }]
                    .as_str()
                    .map(PathBuf::from);
                if !shared && target.as_ref().is_some_and(|p| !p.is_dir()) {
                    continue;
                }
                assert_eq!(checked(raw, shared).ok(), target)
            }
        }
        for bad in [r"\\?\C:\Temp", r"\\.\pipe\name", r"C:\Temp\file:alternate"] {
            assert!(checked(bad, true).is_err());
        }
    }
    #[test]
    fn corpus_private_export_folder_reread_cancel_replacement_and_role() {
        let base = std::env::temp_dir().join(team::guid().unwrap());
        let target = base.join("destination");
        team::make_local(&target).unwrap();
        assert!(save(&base, &target, Role::User, || true).is_err());
        save(&base, &target, Role::Tech, || true).unwrap();
        assert!(save(&base, &base, Role::Tech, || false).is_err());
        assert_eq!(load(&base, Role::Tech).unwrap(), target);
        assert!(load(&base, Role::User).is_err());
        std::fs::remove_dir_all(base).unwrap()
    }
}
