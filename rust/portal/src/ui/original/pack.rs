//! Inventory of this application directory only. Never execute, auto-install or
//! advertise an unverified component as active in the WebView2 host.
use super::*;
use sha2::{Digest, Sha256};
use std::os::windows::fs::MetadataExt;
use std::path::{Path, PathBuf};
const FILE: &str = "GLPI-Pilot.deployment.json";
const INVALID: &str = "Impossible de lire le répertoire du client en toute sécurité.";
pub(super) fn root() -> Local<PathBuf> {
    let dir = std::env::current_exe()
        .map_err(|_| INVALID)?
        .parent()
        .ok_or(INVALID)?
        .to_owned();
    team::directory(&dir)?;
    Ok(dir)
}
fn present(path: &Path) -> Local<bool> {
    match path.symlink_metadata() {
        Ok(meta) if meta.file_attributes() & 0x400 == 0 => Ok(true),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(false),
        _ => Err(INVALID),
    }
}
pub(super) fn regular(base: &Path, name: &str) -> bool {
    let path = base.join(name);
    path.parent().is_some_and(|p| team::directory(p).is_ok())
        && path
            .symlink_metadata()
            .is_ok_and(|m| m.is_file() && m.file_attributes() & 0x400 == 0)
}
pub(super) fn firefox(dir: &Path) -> bool {
    let base = dir.join(".local-browsers");
    if team::directory(&base).is_err() {
        return false;
    }
    std::fs::read_dir(base).is_ok_and(|e| {
        e.flatten().take(2048).any(|folder| {
            folder
                .file_name()
                .to_string_lossy()
                .to_ascii_lowercase()
                .starts_with("firefox-")
                && (regular(&folder.path(), "firefox/firefox.exe")
                    || regular(&folder.path(), "firefox.exe"))
        })
    })
}
pub(super) fn components(dir: &Path) -> Value {
    let wad = dir.join("wad");
    let known=[
        ("webview2-fixed","Runtime WebView2 à version fixe",regular(&wad,"runtime/webview2/msedgewebview2.exe"),"Le client Rust utilise WebView2 Evergreen."),
        ("playwright-driver","Pilote Playwright et son nœud",regular(&wad,".playwright/node/win32_x64/node.exe")&&regular(&wad,".playwright/package/cli.js"),"Le client Rust n’exécute pas Playwright."),
        ("firefox","Build Firefox pilotable",firefox(&wad),"Le client Rust n’exécute pas Firefox.")
    ].map(|(id,label,available,message)|json!({"id":id,"label":label,"installed":false,"available":available,"optional":!available,
        "status":if available{"Fourni avec le pack"}else{"Facultatif"},"message":message,"component":null}));
    json!({"known":known,"folder":""})
}
pub(super) fn deployment(dir: &Path) -> Local<Value> {
    team::directory(dir)?;
    let wad = dir.join("wad");
    let default = wad.join(FILE);
    if present(&wad)? {
        team::directory(&wad)?
    }
    let packed = present(&default)?;
    let legacy = dir.join(FILE);
    let path = if !packed && present(&legacy)? {
        &legacy
    } else {
        &default
    };
    let mut sha = String::new();
    let (state, message) = if present(path)? {
        let bytes = team::read(path, 8 * 1024 * 1024)?;
        if packed {
            sha = format!("{:X}", Sha256::digest(&bytes))
        }
        if serde_json::from_slice::<Value>(&bytes).is_ok_and(|doc| {
            (doc["schema"] == "glpi-pilot.deployment"
                && doc["schemaVersion"] == 1
                && doc["settings"].is_object())
                || (doc["Schema"] == "glpi-pilot.deployment"
                    && doc["SchemaVersion"] == 1
                    && doc["Settings"].is_object())
        }) {
            (
                "pending",
                "Configuration détectée. Import complet non disponible dans ce client. Aucune option appliquée.",
            )
        } else {
            (
                "error",
                "Format de configuration non reconnu. Aucune option appliquée.",
            )
        }
    } else {
        ("absent", "Aucune configuration fournie dans ce pack.")
    };
    Ok(
        json!({"fileName":FILE,"seedPath":path,"defaultPath":default,"defaultSha256":sha,
        "seedStatus":state,"seedAppliedAt":null,"seedMessage":message,"simulation":false,"offer":{"available":false}}),
    )
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_packing_matches_pinned_markers_and_precedence() {
        let cases: Vec<Value> =
            serde_json::from_str(include_str!("../../../../parity/packing.json")).unwrap();
        assert_eq!(cases.len(), 7);
        let root = std::env::temp_dir().join(format!("glpi-components-{}", team::guid().unwrap()));
        std::fs::create_dir(&root).unwrap();
        for row in cases {
            for raw in row["files"].as_array().unwrap() {
                let name = raw.as_str().unwrap();
                assert!(
                    Path::new(name)
                        .components()
                        .all(|c| matches!(c, std::path::Component::Normal(_)))
                );
                let path = root.join(name);
                std::fs::create_dir_all(path.parent().unwrap()).unwrap();
                std::fs::write(path, "{}").unwrap();
            }
            let app = components(&root);
            assert_eq!(app["known"].as_array().unwrap().len(), 3);
            for (i, k) in row["known"].as_array().unwrap().iter().enumerate() {
                for name in ["id", "label", "available", "installed"] {
                    assert_eq!(app["known"][i][name], k[name], "{i} {name}");
                }
            }
            let state = deployment(&root).unwrap();
            assert_eq!(
                Path::new(state["seedPath"].as_str().unwrap()),
                root.join(row["path"].as_str().unwrap())
            );
            for name in ["fileName", "seedStatus", "defaultSha256"] {
                assert_eq!(state[name], row[name])
            }
            assert_eq!(state["offer"]["available"], row["offer"]);
        }
        std::fs::remove_dir_all(&root).unwrap();
    }
}
