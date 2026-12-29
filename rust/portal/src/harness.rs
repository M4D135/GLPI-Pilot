//! OpenCode inventory and offline management. A matching receipt indicates installation
//! only, never permission to execute a binary.
use glpi_pilot::models::opencode::{ARCHIVE, EXECUTABLE, VERSION};
use serde::Deserialize;
#[cfg(windows)]
pub(crate) mod component;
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
    crate::workspace::require(role, false)?;
    if check {
        return Err("Diagnostic indisponible en simulation.");
    }
    let (installed, enabled, bundled) = component::Component::system()?.inspect()?;
    let yes = |v| if v { "oui" } else { "non" };
    Ok(format!(
        "OpenCode {VERSION}\r\nReçu et taille cohérents • {}\r\nLivré avec l’application • {}\r\nPréférence d’activation • {}\r\nLecture seule. Contenu du programme non vérifié. Aucun lancement.",
        yes(installed),
        yes(bundled),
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
