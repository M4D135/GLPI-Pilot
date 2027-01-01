//! Run the same desk exercise as the native window in an isolated browser.
//! Modules are the original embedded bytes after applying the native overlay.
use super::{bundle, comfort};
use std::collections::BTreeMap;
use std::{fs, process::Command};

struct Temporary(std::path::PathBuf);
impl Drop for Temporary {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}

#[test]
fn atelier_edge_replays_desk_without_a_network_or_host() {
    let Some(browser) = std::env::var_os("GLPI_TEST_CHROMIUM") else {
        eprintln!("Configure GLPI_TEST_CHROMIUM for the standalone desk exercise.");
        return;
    };
    let path = std::env::temp_dir().join(format!("glpi-atelier-{}", std::process::id()));
    fs::create_dir(&path).unwrap();
    let scratch = Temporary(path);
    let modules: BTreeMap<_, _> = bundle::resources()
        .filter(|name| name.ends_with(".js"))
        .map(|name| {
            let js = comfort::adapt(name, bundle::asset(name).unwrap());
            (name, std::str::from_utf8(js).unwrap())
        })
        .collect();
    let html = include_str!("atelier.html")
        .replace(
            "@EXERCISE@",
            include_str!("../../ui/original/check/desk.js")
                .replace("import('/js/", "import('pilot/js/")
                .as_str(),
        )
        .replace(
            "@MODULES@",
            &serde_json::to_string(&modules)
                .unwrap()
                .replace('<', "\\u003c"),
        );
    let file = scratch.0.join("desk.html");
    fs::write(&file, html).unwrap();
    let output = Command::new(browser)
        .args([
            "--headless",
            "--disable-extensions",
            "--no-first-run",
            "--disable-background-networking",
            "--disable-sync",
            "--disable-component-update",
            "--virtual-time-budget=12000",
            "--dump-dom",
        ])
        .arg(format!(
            "--user-data-dir={}",
            scratch.0.join("profile").display()
        ))
        .arg(url::Url::from_file_path(file).unwrap().as_str())
        .output()
        .unwrap();
    assert!(output.status.success());
    let page = String::from_utf8_lossy(&output.stdout);
    let status = page
        .split_once("<body data-result=\"")
        .and_then(|(_, tail)| tail.split_once('"'))
        .map(|(value, _)| value);
    assert_eq!(status, Some("ok"), "desk exercise, state {status:?}");
}
