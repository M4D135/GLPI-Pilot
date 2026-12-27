//! Read-only OpenCode inventory. A matching receipt indicates installation
//! only, never permission to execute a binary.
use serde::Deserialize;
const VERSION: &str = "2.4.2";
const ARCHIVE: &str = "f91dad3466d573dca1c359f1a9ba65801c4c4412a8ad619f2dc730db9f31c2db";
const EXECUTABLE: &str = "b4b4cbf6270d5bfaac54c08933a3a7c6068f9288bdc20cbe435f7621d7d0eda6";
#[derive(Deserialize)]
#[serde(rename_all = "PascalCase")]
struct Receipt {
    version: String,
    archive: String,
    sha256: String,
    bytes: u64,
}
fn state(
    raw: &[u8],
    size: u64,
    accepted: Option<&str>,
    disabled: bool,
    bundled: bool,
) -> (bool, bool) {
    let installed = raw.len() <= 4096
        && size > 0
        && serde_json::from_slice::<Receipt>(raw).is_ok_and(|r| {
            r.version == VERSION
                && r.bytes == size
                && r.archive.eq_ignore_ascii_case(ARCHIVE)
                && r.sha256.eq_ignore_ascii_case(EXECUTABLE)
        });
    let enabled = !disabled
        && accepted.map_or(bundled && installed, |v| {
            v.len() <= 64 && v.trim() == VERSION
        });
    (installed, enabled)
}
#[cfg(windows)]
pub fn inventory(role: glpi_pilot::permissions::Role, check: bool) -> crate::team::Result<String> {
    use crate::team;
    use std::{os::windows::fs::MetadataExt, path::PathBuf};
    crate::workspace::require(role, false)?;
    if check {
        return Err("Diagnostic indisponible en simulation.");
    }
    let root = PathBuf::from(std::env::var_os("LOCALAPPDATA").ok_or(team::IO)?)
        .join("GLPI-Pilot")
        .join("Relais")
        .join("assistant");
    let component = format!("opencode-{VERSION}");
    let local = root.join(&component);
    let bundled = std::env::current_exe()
        .map_err(|_| team::IO)?
        .with_file_name("wad")
        .join("components")
        .join(component);
    let exists = |path: &std::path::Path| path.try_exists().map_err(|_| team::IO);
    if exists(&root)? {
        team::directory(&root)?
    }
    let use_local = exists(&local.join("recu.json"))? || exists(&local.join("opencode.exe"))?;
    let dir = if use_local { &local } else { &bundled };
    if exists(dir)? {
        team::directory(dir)?;
    }
    let path = dir.join("opencode.exe");
    let size = if exists(&path)? {
        let m = path.symlink_metadata().map_err(|_| team::IO)?;
        if !m.is_file() || m.file_attributes() & 0x400 != 0 {
            return Err(team::INVALID);
        }
        m.len()
    } else {
        0
    };
    let read = |path: PathBuf, limit| -> team::Result<Option<Vec<u8>>> {
        if exists(&path)? {
            team::read(&path, limit).map(Some)
        } else {
            Ok(None)
        }
    };
    let raw = read(dir.join("recu.json"), 4096)?.unwrap_or_default();
    let choice = read(root.join("actif"), 64)?;
    let choice = choice
        .as_deref()
        .map(std::str::from_utf8)
        .transpose()
        .map_err(|_| team::INVALID)?;
    let (installed, enabled) = state(
        &raw,
        size,
        choice,
        exists(&root.join("desactive"))?,
        !use_local,
    );
    let yes = |v| if v { "oui" } else { "non" };
    Ok(format!(
        "OpenCode {VERSION}\r\nReçu et taille cohérents • {}\r\nLivré avec l’application • {}\r\nPréférence d’activation • {}\r\nLecture seule. Contenu du programme non vérifié. Aucun lancement.",
        yes(installed),
        yes(!use_local && installed),
        yes(enabled)
    ))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn pinned_receipt_and_opt_out() {
        let data: serde_json::Value =
            serde_json::from_str(include_str!("../../parity/alerts.json")).unwrap();
        let cases = data["harness"].as_array().unwrap();
        assert_eq!(cases.len(), 20);
        for c in cases {
            let raw = serde_json::to_vec(&c["receipt"]).unwrap();
            let actual = state(
                &raw,
                9,
                c["accepted"].as_str(),
                c["disabled"].as_bool().unwrap(),
                false,
            );
            assert_eq!(actual.0, c["installed"]);
            assert_eq!(actual.1, c["enabled"]);
        }
        let raw = serde_json::to_vec(&cases[0]["receipt"]).unwrap();
        assert_eq!(state(&raw, 9, None, false, true), (true, true));
        assert_eq!(state(&raw, 9, None, true, true), (true, false));
        assert_eq!(state(&[], 9, None, false, true), (false, false));
        println!("C# / Rust • 20 états OpenCode, reçus et préférences")
    }
}
