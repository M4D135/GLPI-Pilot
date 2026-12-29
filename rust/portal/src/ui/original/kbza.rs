//! Report the packaged component, never the developer's KBZA installation.
//! No process, service or connection is opened by this inventory.
use super::*;
use std::path::Path;
const FOLDER: &str = "kbza-2.36.16";
const UPSTREAM: &str = "1b553e8c8ede001b24e7371fd9442e1df656a889";
fn installed(root: &Path) -> bool {
    let dir = root.join("wad/components").join(FOLDER);
    ["glpi_bridge.py", "runtime.json", "upstream/upstream.json"]
        .iter()
        .all(|n| pack::regular(&dir, n))
}
pub(super) fn status(root: &Path, simulation: bool, sleeping: bool, role: Role) -> Value {
    let present = installed(root);
    let (state, message) = if simulation {
        (
            "simulation",
            "La démonstration ne prépare ni ne consulte la mémoire réelle du poste. Revenez aux données réelles pour utiliser KBZA.",
        )
    } else if sleeping {
        (
            "sleeping",
            "La mémoire est en veille. Aucun service n’a été démarré.",
        )
    } else if present {
        (
            "runtime_unavailable",
            "Les fichiers KBZA sont présents. Ce client n’exécute pas la passerelle Python.",
        )
    } else {
        (
            "not_installed",
            "La mémoire KBZA n’est pas présente dans ce pack.",
        )
    };
    let spaces = if simulation || sleeping || role == Role::User {
        vec![]
    } else {
        vec!["poste-local"]
    };
    json!({"installed":present,"available":false,"working":false,"state":state,"message":message,"spaces":spaces,"upstreamCommit":UPSTREAM})
}
#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;
    #[test]
    fn published_component_prerequisites_and_privacy() {
        let expected: Value =
            serde_json::from_str(include_str!("../../../../parity/assistant-status.json")).unwrap();
        assert_eq!(FOLDER, expected["folder"]);
        assert_eq!(UPSTREAM, expected["upstream"]);
        let base = std::env::temp_dir().join(team::guid().unwrap());
        let dir = base.join("wad/components").join(FOLDER);
        fs::create_dir_all(dir.join("upstream")).unwrap();
        let mut steps = vec![installed(&base)];
        assert_eq!(
            status(&base, false, false, Role::Tech)["state"],
            "not_installed"
        );
        for path in ["glpi_bridge.py", "runtime.json", "upstream/upstream.json"] {
            fs::write(dir.join(path), []).unwrap();
            steps.push(installed(&base));
        }
        assert_eq!(json!(steps), expected["checks"]);
        for (demo, sleep, state) in [
            (true, true, "simulation"),
            (false, true, "sleeping"),
            (false, false, "runtime_unavailable"),
        ] {
            let s = status(&base, demo, sleep, Role::User);
            assert_eq!(s["state"], state);
            assert_eq!(s["spaces"], json!([]));
            assert_eq!(s["available"], false);
        }
        fs::remove_dir_all(&base).unwrap()
    }
}
