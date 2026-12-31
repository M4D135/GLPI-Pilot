use super::*;
use base64::{Engine as _, engine::general_purpose::STANDARD};
use std::fs;
use std::io::Write;
use std::path::PathBuf;
use zip::{ZipWriter, write::SimpleFileOptions};

const SITE: &str = "https://updates.example/glpi";
const ADMIN: Role = Role::Admin;
const PROD: &str = "GLPI-Pilot_9.4.0_PROD_Windows-x64.zip";
const LIGHT: &str = "GLPI-Pilot_9.5.0_PROD-LIGHT_Windows-x64.zip";
fn fixture() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../parity/updatedesk-session.json"
    ))
    .unwrap()
}
struct TestDirectory(PathBuf);
impl TestDirectory {
    fn new() -> Self {
        let dir = std::env::temp_dir().join(format!("glpi-update-{}", team::guid().unwrap()));
        assert!(
            matches!(dir.components().next(),Some(Component::Prefix(p)) if matches!(p.kind(), Prefix::Disk(_)|Prefix::VerbatimDisk(_)))
        );
        fs::create_dir(&dir).unwrap();
        Self(dir)
    }
}
impl Drop for TestDirectory {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}
fn open(base: &Path) -> Local<Store> {
    Store::open(base, Site::parse(SITE).unwrap().home(), ADMIN)
}
fn no_residue(base: &Path) {
    assert!(fs::read_dir(base).unwrap().all(|e| {
        let p = e.unwrap().path();
        p.extension()
            .is_none_or(|x| x != "partial" && x != "tmp" && x != "exe")
    }));
}
#[test]
fn portal_calls_match_state_policy_selection_and_explicit_refusals() {
    let oracle = fixture();
    let scratch = TestDirectory::new();
    let dir = &scratch.0;
    let base = dir.join("desk");
    let app = dir.join("isolated");
    let folder = dir.join("diffusion");
    fs::create_dir(&app).unwrap();
    fs::create_dir(&folder).unwrap();
    let bytes = STANDARD
        .decode(oracle["archiveBytes"].as_str().unwrap())
        .unwrap();
    for path in [
        folder.join(PROD),
        folder.join(LIGHT),
        dir.join("atelier.zip"),
    ] {
        fs::write(path, &bytes).unwrap();
    }
    fs::write(dir.join("vide.zip"), []).unwrap();
    fs::write(dir.join("partie.ZIP.001"), [1]).unwrap();
    let mut selection = None;
    let mut offered = None;
    let mut tokens = BTreeMap::<String, String>::new();
    let calls = oracle["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 72);
    let mut narrowed = 0;
    for (n, item) in calls.iter().enumerate() {
        let command = item["command"].as_str().unwrap();
        let release = item["release"].as_str().unwrap();
        if !release.is_empty() {
            fs::write(
                folder.join("SHA256SUMS.txt"),
                oracle["releases"][release].as_str().unwrap(),
            )
            .unwrap();
        }
        let role = match item["role"].as_str().unwrap() {
            "user" => Role::User,
            "tech" => Role::Tech,
            "admin" => ADMIN,
            _ => panic!(),
        };
        let mut args = item["args"].clone();
        if args["folder"] == "@folder" {
            args["folder"] = json!(folder);
        }
        if let Some(value) = args["token"].as_str().and_then(|k| tokens.get(k)) {
            args["token"] = json!(value);
        }
        let mut progress = Vec::new();
        let result = (|| -> Local<Value> {
            access(role)?;
            match command {
                "policy" | "state" => {
                    let db = open(&base)?;
                    if command == "policy" {
                        let previous = db.update_policy(ADMIN)?;
                        let next = desktop::policy_arg(&args)?;
                        if previous != next {
                            desktop::set_policy(&db, &previous, &next, || Ok(()))?;
                            offered = None;
                        }
                    }
                    desktop::state(&db, &app, selection.as_ref(), SITE, 7)
                }
                "shared.pick" => shared::picked(Err("Choix annulé.")),
                "shared.save" => {
                    let db = open(&base)?;
                    let previous = db.distribution(ADMIN)?;
                    let folder = shared::save_arg(&args)?;
                    let result = shared::save(&db, &previous, &folder, || Ok(()))?;
                    offered = None;
                    selection = None;
                    Ok(result)
                }
                "shared.find" => {
                    let db = open(&base)?;
                    let path = db.distribution(ADMIN)?;
                    shared::find_args(&args, &path)?;
                    offered = None;
                    let latest = shared::Shared::find(&db, &app, path, SITE, 7)?;
                    let mut view = latest.available()?;
                    let raw = view["token"].as_str().unwrap().to_owned();
                    assert!(raw.len() >= 32 && !tokens.values().any(|k| k == &raw));
                    let name = format!("offer{}", tokens.len() + 1);
                    tokens.insert(name.clone(), raw);
                    view["token"] = json!(name);
                    offered = Some(Box::new(latest));
                    Ok(view)
                }
                "shared.prepare" => {
                    let selected = shared::Shared::take(&mut offered, &args, SITE, 7)?;
                    selected.prepare(
                        &base,
                        &app,
                        || Ok(()),
                        || progress.push(json!({"message":shared::PROGRESS})),
                    )
                }
                "selectArchive" => {
                    let chosen = item["pick"].as_str().unwrap();
                    let path = (!chosen.is_empty()).then(|| {
                        assert!(matches!(
                            chosen,
                            "atelier.zip" | "vide.zip" | "partie.ZIP.001" | "absent.zip"
                        ));
                        dir.join(chosen)
                    });
                    selected(&mut selection, path.as_deref(), SITE, 7)
                }
                "prepareLocal" => {
                    let selected = take(&mut selection, SITE, 7, &args, |message| {
                        progress.push(json!({"message":message}));
                        Ok(())
                    })?;
                    selected.prepare(&base, &args, || Ok(()))
                }
                "install" | "prepareRollback" => denied(&format!("update.{command}"), &args),
                _ => panic!("Unknown {command}"),
            }
        })();
        if role == Role::Tech {
            // 6.4 exposes these to technicians. The protected Rust store
            // requires admin; a C# success here must never become authorization.
            assert_eq!(item["error"], "");
            assert_eq!(result, Err(desktop::ADMIN));
            narrowed += 1;
        } else {
            let mut answer = match result {
                Ok(v) => {
                    assert_eq!(item["error"], "", "{n}");
                    v
                }
                Err(error) => {
                    assert_eq!(item["error"], error, "{n}: {command}");
                    Value::Null
                }
            };
            if answer.get("installRoot").is_some() {
                assert_eq!(answer["installRoot"], json!(app));
                assert_eq!(answer["version"], env!("CARGO_PKG_VERSION"));
                answer["installRoot"] = json!("@app");
                answer["version"] = json!("@version");
            }
            for key in ["sharedFolder", "folder"] {
                if answer[key] == json!(folder) {
                    answer[key] = json!("@folder");
                }
            }
            assert_eq!(answer, item["answer"], "{n}: {command}");
        }
        if command == "prepareRollback" && args["confirmed"] == true {
            assert_eq!(item["progress"].as_array().unwrap().len(), 1);
            assert!(progress.is_empty()); // no fictitious inspection of a legacy backup
        } else {
            assert_eq!(json!(progress), item["progress"], "progress {n}");
        }
        let db = open(&base).unwrap();
        let state = desktop::state(&db, &app, selection.as_ref(), SITE, 7).unwrap();
        assert_eq!(state["policy"], item["policy"], "policy {n}");
        assert_eq!(state["archive"]["name"], item["selected"], "selection {n}");
        assert_eq!(
            state["sharedFolder"],
            if item["share"] == "@folder" {
                json!(folder)
            } else {
                json!("")
            },
            "share {n}"
        );
        assert!(state["prepared"].is_null() && state["outcome"].is_null());
        no_residue(&base);
    }
    assert_eq!((narrowed, tokens.len()), (3, 4));
    assert!(offered.is_none());
    assert_eq!(fs::read(folder.join(PROD)).unwrap(), bytes);
    assert_eq!(fs::read(folder.join(LIGHT)).unwrap(), bytes);
    assert_eq!(fs::read_dir(&app).unwrap().count(), 0);
}

#[test]
fn reject_only_archives_match_before_any_staging() {
    let oracle = fixture();
    let cases = oracle["packages"].as_array().unwrap();
    assert_eq!(cases.len(), 25);
    let scratch = TestDirectory::new();
    let path = scratch.0.join("archive.zip");
    let base = scratch.0.join("desk");
    for row in cases {
        let bytes = STANDARD.decode(row["bytes"].as_str().unwrap()).unwrap();
        fs::write(&path, &bytes).unwrap();
        let cmd = json!({"sha256":row["sha256"],"commit":row["commit"]});
        let answer = select(&path, SITE, 7)
            .unwrap()
            .prepare(&base, &cmd, || Ok(()));
        assert_eq!(
            answer.unwrap_err(),
            row["error"].as_str().unwrap(),
            "{}",
            row["name"]
        );
        assert_eq!(fs::read(&path).unwrap(), bytes);
        no_residue(&base);
    }
}

#[test]
fn confirmations_are_bound_to_policy_scope_session_and_folder() {
    let scratch = TestDirectory::new();
    let base = scratch.0.join("desk");
    let path = scratch.0.join("fake.zip");
    fs::write(&path, b"no program").unwrap();
    let root = open(&base).unwrap();
    let new = Policy {
        require_signature: true,
        trusted_publisher_sha256: "d".repeat(64),
    };
    let old = Policy::default();
    let current = Path::new("");
    let folder = scratch.0.join("fictif");
    assert_eq!(
        desktop::set_policy(&root, &old, &new, || Err("locked")),
        Err("locked")
    );
    assert_eq!(
        shared::save(&root, current, &folder, || Err("locked")),
        Err("locked")
    );
    assert_eq!(root.update_policy(ADMIN).unwrap(), old);
    assert_eq!(root.distribution(ADMIN).unwrap(), current);
    desktop::set_policy(&root, &old, &new, || Ok(())).unwrap();
    shared::save(&root, current, &folder, || Ok(())).unwrap();
    assert!(desktop::set_policy(&root, &old, &old, || Ok(())).is_err());
    assert!(shared::save(&root, current, current, || Ok(())).is_err());
    assert!(root.update_policy(Role::Tech).is_err());
    assert!(root.distribution(Role::Tech).is_err());
    drop(root);
    assert_eq!(open(&base).unwrap().update_policy(ADMIN).unwrap(), new);
    let other = Store::open(&base, "https://other.invalid/", ADMIN).unwrap();
    assert_eq!(other.update_policy(ADMIN).unwrap(), old);
    assert_eq!(other.distribution(ADMIN).unwrap(), current);
    for (site, epoch) in [(SITE, 8), ("https://other.invalid/", 7)] {
        let mut choice = Some(select(&path, SITE, 7).unwrap());
        assert!(take(&mut choice, site, epoch, &json!({}), |_| panic!()).is_err());
        assert!(choice.is_none());
    }
    assert!(desktop::policy_arg(&json!({"policy":{"requireSignature":"yes"}})).is_err());
    assert!(desktop::policy_arg(&json!({"policy":{"requireSignatur":false}})).is_err());
}

#[test]
fn complete_light_inventory_still_does_not_authorize_an_install() {
    let scratch = TestDirectory::new();
    let base = scratch.0.join("desk");
    let app = scratch.0.join("app");
    let wad = app.join("wad");
    fs::create_dir_all(&wad).unwrap();
    fs::write(
        wad.join("version.json"),
        br#"{"webview2_loader":"evergreen-installed"}"#,
    )
    .unwrap();
    let folder = scratch.0.join("folder");
    fs::create_dir(&folder).unwrap();
    let path = folder.join(LIGHT);
    let hash = |data: &[u8]| format!("{:x}", Sha256::digest(data));
    let sha = hash(b"fiction");
    let mut zip = ZipWriter::new(File::create_new(&path).unwrap());
    let mut sums = String::new();
    for name in [
        CLIENT,
        "wad/.playwright/node/win32_x64/node.exe",
        "wad/.playwright/package/cli.js",
        "wad/web/index.html",
        "wad/web/css/app.css",
        "wad/web/js/app.js",
        "wad/web/js/bridge.js",
        "wad/web/js/ui.js",
        "wad/licenses/WebView2-SDK-LICENSE.txt",
    ] {
        zip.start_file(name, SimpleFileOptions::default()).unwrap();
        zip.write_all(b"fiction").unwrap();
        sums.push_str(&format!("{sha}  {name}\n"));
    }
    let metadata=json!({"version":"9.5.0","self_contained":true,"application":"GLPI Pilot","executable_sha256":sha,
        "distribution":"PROD-LIGHT","target":"win-x64","source_commit":"a".repeat(40),
        "ui":"webview2","webview2_loader":"evergreen-installed","webview2_sdk":"1.0.1.0"}).to_string();
    zip.start_file(VERSION, SimpleFileOptions::default())
        .unwrap();
    zip.write_all(metadata.as_bytes()).unwrap();
    sums.push_str(&format!("{}  {VERSION}\n", hash(metadata.as_bytes())));
    zip.start_file(INVENTORY, SimpleFileOptions::default())
        .unwrap();
    zip.write_all(sums.as_bytes()).unwrap();
    drop(zip.finish().unwrap());
    let digest = hash(&fs::read(&path).unwrap());
    let args = json!({"sha256":digest,"confirmed":true});
    let read = || {
        select(&path, SITE, 7)
            .unwrap()
            .prepare(&base, &args, || Ok(()))
    };
    assert!(
        read()
            .unwrap_err()
            .starts_with("Intégrité des fichiers contrôlée.")
    );
    let pin = Policy {
        require_signature: true,
        trusted_publisher_sha256: "a".repeat(64),
    };
    let store = open(&base).unwrap();
    store.set_update_policy(ADMIN, &pin).unwrap();
    store.set_distribution(ADMIN, &folder).unwrap();
    drop(store);
    assert!(read().unwrap_err().contains("Authenticode"));
    let name = "GLPI-Pilot_9.8.0_PROD_Windows-x64.zip";
    fs::write(folder.join(name), b"invalid").unwrap();
    fs::write(
        folder.join("SHA256SUMS.txt"),
        format!("{}  {name}\n{digest}  {LIGHT}\n", hash(b"invalid")),
    )
    .unwrap();
    let offer = shared::Shared::find(&open(&base).unwrap(), &app, folder.clone(), SITE, 7).unwrap();
    let view = offer.available().unwrap();
    assert_eq!(view["archiveName"], LIGHT);
    let mut slot = Some(Box::new(offer));
    let approval = json!({"token":view["token"],"consent":true});
    let checked = shared::Shared::take(&mut slot, &approval, SITE, 7).unwrap();
    assert!(
        checked
            .prepare(&base, &app, || Ok(()), || {})
            .unwrap_err()
            .contains("Authenticode")
    );
    assert!(shared::Shared::take(&mut slot, &approval, SITE, 7).is_err());
    assert_eq!(fs::read_dir(&wad).unwrap().count(), 1);
    no_residue(&base);
}
#[test]
fn public_prefers_patch_on_tie_and_an_offer_expires_on_edition_change() {
    let scratch = TestDirectory::new();
    let base = scratch.0.join("desk");
    let app = scratch.0.join("app");
    let folder = scratch.0.join("diffusion");
    fs::create_dir(&folder).unwrap();
    let wad = app.join("wad");
    fs::create_dir_all(&wad).unwrap();
    fs::write(
        wad.join("version.json"),
        br#"{"publication_scope":"public"}"#,
    )
    .unwrap();
    let patch = "GLPI-Pilot_6.4.0-vers-9.4.0_Windows-x64.zip";
    let mut list = String::new();
    for file in [PROD, patch] {
        fs::write(folder.join(file), b"zip").unwrap();
        list.push_str(&format!("{:x}  {file}\n", Sha256::digest(b"zip")));
    }
    fs::write(folder.join("SHA256SUMS.txt"), list).unwrap();
    let db = open(&base).unwrap();
    db.set_distribution(ADMIN, &folder).unwrap();
    let offer = shared::Shared::find(&db, &app, folder.clone(), SITE, 7).unwrap();
    assert_eq!(offer.available().unwrap()["archiveName"], patch);
    fs::write(wad.join("version.json"), b"{}").unwrap();
    let next = shared::Shared::find(&db, &app, folder, SITE, 7).unwrap();
    assert_eq!(next.available().unwrap()["archiveName"], PROD);
    drop(db);
    assert!(
        offer
            .prepare(&base, &app, || Ok(()), || panic!("must not copy"))
            .is_err()
    );
    no_residue(&base);
}

#[test]
fn reject_links_and_special_entries_before_writing_anything() {
    let scratch = TestDirectory::new();
    let path = scratch.0.join("archive.zip");
    for attrs in [0x400u32, 0xa0000000, 0x40000000, 0x10000000] {
        let mut zip = ZipWriter::new(File::create(&path).unwrap());
        for (name, flags) in [(CLIENT, attrs), (VERSION, 0), (INVENTORY, 0)] {
            zip.start_file(
                name,
                SimpleFileOptions::default().external_attributes(flags),
            )
            .unwrap();
            zip.write_all(b"synthetic").unwrap();
        }
        drop(zip.finish().unwrap());
        let hash = format!("{:x}", Sha256::digest(fs::read(&path).unwrap()));
        let result = select(&path, SITE, 7)
            .unwrap()
            .verify(&json!({"sha256":hash}), || Ok(()));
        assert!(result.unwrap_err().contains("liens et entrées spéciales"));
        assert_eq!(fs::read_dir(&scratch.0).unwrap().count(), 1);
    }
}
