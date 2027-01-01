//! Windows reference, pinned to a disposable directory and an unpublished
//! fixture. Include each technician request, response and verified write.
use super::*;
use base64::{Engine as _, engine::general_purpose::STANDARD};
use std::cell::Cell;
use std::collections::{BTreeMap, BTreeSet};
use std::fs;

const HOME: &str = "https://sites.example/glpi/";
const ADMIN_ROLE: Role = Role::Admin;
fn session() -> Value {
    serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/sitedesk-session.json"
    )))
    .unwrap()
}

struct Fixture {
    root: PathBuf,
    folder: PathBuf,
    old: PathBuf,
    selected: bool,
    picks: Cell<u64>,
    valid: Cell<bool>,
    refuse: bool,
    pause: bool,
    fail: bool,
    writes: usize,
}
impl Fixture {
    fn new() -> Self {
        let root = std::env::temp_dir().join(format!("glpi-sites65-{}", team::guid().unwrap()));
        fs::create_dir(&root).unwrap();
        let folder = root.join("publication");
        let old = root.join("alternative");
        for p in [&folder, &old] {
            fs::create_dir(p).unwrap();
        }
        Self {
            root,
            folder,
            old,
            selected: false,
            picks: Cell::new(0),
            valid: Cell::new(true),
            refuse: false,
            pause: false,
            fail: false,
            writes: 0,
        }
    }
    fn publish(&self, manifest: &Value) {
        let bytes = STANDARD.decode(s(manifest, "csv")).unwrap();
        fs::write(self.folder.join(files64::FILE_NAME), bytes).unwrap();
        fs::write(self.folder.join(files64::SUM_NAME), s(manifest, "manifest")).unwrap();
    }
    fn distribution(&self, folder: &Path) {
        workspace::Store::open(&self.root, HOME, ADMIN_ROLE)
            .unwrap()
            .set_distribution(ADMIN_ROLE, folder)
            .unwrap();
    }
    fn read(&self) -> Value {
        let bytes = fs::read(self.root.join("pilotage-v1.bin")).unwrap();
        assert!(!String::from_utf8_lossy(&bytes).contains("Atelier"));
        pilot::restore(&preferences::defaults(), &bytes).unwrap()
    }
    fn backups(&self) -> Vec<PathBuf> {
        let dir = self.root.join("Backups");
        if !dir.exists() {
            return vec![];
        }
        fs::read_dir(dir)
            .unwrap()
            .map(|e| e.unwrap().path())
            .collect()
    }
}
impl Drop for Fixture {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.root);
    }
}
impl Control for Fixture {
    fn guard(&self) -> Local<()> {
        if self.valid.get() {
            Ok(())
        } else {
            Err(PROFILE)
        }
    }
    fn choose(&self) -> Local<Option<PathBuf>> {
        self.picks.set(self.picks.get() + 1);
        Ok(self.selected.then(|| self.root.clone()))
    }
    fn confirm(&self, _: &str) -> bool {
        if self.pause {
            self.valid.set(false);
        }
        !self.refuse
    }
    fn save(&mut self, settings: &Value) -> Local<()> {
        if self.fail {
            return Err("écriture impossible");
        }
        let bytes = pilot::snapshot(settings)?;
        team::write_checked(&self.root.join("pilotage-v1.bin"), &bytes, true, || {
            self.guard()
        })?;
        self.writes += 1;
        Ok(())
    }
}

fn settings(r: &Value) -> Value {
    let mut defaults = preferences::defaults();
    defaults["cities"] = r["states"][0].clone();
    defaults
}

#[test]
fn sitedesk_76_steps_include_registered_technician_and_protect_admin_export() {
    let oracle = session();
    let mut io = Fixture::new();
    let mut state = State::default();
    let mut editor = Book::default();
    let mut current = settings(&oracle);
    let mut tokens = BTreeMap::<String, String>::new();
    let mut unique = BTreeSet::<String>::new();
    let mut folders = BTreeSet::new();
    let mut revision = 11_u64;
    let (mut matched, mut refused) = (0, 0);
    let calls = oracle["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 76);
    for (i, c) in calls.iter().enumerate() {
        let op = s(c, "command");
        let role = match s(c, "role") {
            "admin" => ADMIN_ROLE,
            "user" => Role::User,
            "tech" => Role::Tech,
            _ => panic!("role"),
        };
        match s(c, "setup") {
            "expire" => {
                state.review.as_mut().unwrap().expires = Instant::now() - Duration::from_secs(1)
            }
            "change" => current["cities"]["titleColumn"] = json!("Autre"),
            "restore" => current["cities"]["titleColumn"] = json!("Titre"),
            "" => {}
            _ => panic!("unexpected setup"),
        }
        let before = &oracle["states"][c["before"].as_u64().unwrap() as usize];
        assert_eq!(&current["cities"], before, "before #{i}");
        if c["dirty"] == true {
            editor.draft = before.clone();
            editor.baseline = Value::Null;
        } else {
            editor.draft = Value::Null;
        }
        let folder = match s(c, "folder") {
            "original" => io.folder.as_path(),
            "other" => io.old.as_path(),
            "" => Path::new(""),
            _ => panic!("folder"),
        };
        io.distribution(folder);
        let id = s(c, "publish");
        if !id.is_empty() {
            io.publish(&oracle["payloads"][id]);
        }
        io.selected = c["pick"] == true;
        io.picks.set(0);
        let mut args = c["args"].clone();
        if let Some(raw) = tokens.get(s(&args, "token")) {
            args["token"] = json!(raw);
        }
        let root = io.root.clone();
        let ctx = Context64 {
            root: &root,
            source: HOME,
            profile: Profile::from_assignment(Some((role, role, false)), None),
            settings: &current,
            editor: &editor,
            historical: c["historical"] == true,
            epoch: 7,
            revision,
        };
        let version = revision;
        let written = io.writes;
        let result = state.request(&ctx, op, &args, &mut io);
        assert_eq!(c["picks"], io.picks.get(), "picker #{i}");
        let (mut answer, error) = match result {
            Ok(out) => {
                revision = out.revision;
                if let Some(saved) = out.settings {
                    assert_eq!(op, "update.sites.apply");
                    current = io.read();
                    assert_eq!(current["cities"], saved["cities"]);
                    assert_eq!(
                        current["sitePatchAppliedHash"],
                        saved["sitePatchAppliedHash"]
                    );
                }
                (out.reply, "")
            }
            Err(e) => {
                refused += 1;
                (Value::Null, e)
            }
        };
        assert_eq!(error, s(c, "error"), "#{i} {op}");
        if let Some(actual) = answer.get("token").and_then(Value::as_str) {
            let label = s(&c["answer"], "token");
            if op == "update.sites.preview" {
                assert!(crate::analytics::guid(actual) && unique.insert(actual.to_owned()));
                assert!(tokens.insert(label.to_owned(), actual.to_owned()).is_none());
                let remaining = state
                    .review
                    .as_ref()
                    .unwrap()
                    .expires
                    .saturating_duration_since(Instant::now());
                assert!(remaining <= TTL && remaining > Duration::from_secs(29 * 60));
            }
            assert_eq!(tokens.get(label).map(String::as_str), Some(actual));
            answer["token"] = json!(label);
        }
        match &state.review {
            None => assert_eq!(s(c, "active"), "", "active #{i}"),
            Some(review) => assert_eq!(
                tokens.get(s(c, "active")),
                Some(&review.token),
                "active #{i}"
            ),
        }
        if let Some(dir) = answer.get("folder").and_then(Value::as_str) {
            let folder = PathBuf::from(dir);
            assert_eq!(folder.parent(), Some(root.as_path()));
            assert!(
                folder
                    .file_name()
                    .unwrap()
                    .to_string_lossy()
                    .starts_with("GLPI-Pilot-Sites-")
            );
            assert!(folders.insert(folder.clone()));
            assert_eq!(fs::read_dir(&folder).unwrap().count(), 2);
            let (_, body) = files64::read(&folder, None).unwrap();
            assert_eq!(STANDARD.encode(&body), s(&c["output"], "csv"), "CSV #{i}");
            assert_eq!(
                fs::read_to_string(folder.join(files64::SUM_NAME)).unwrap(),
                s(&c["output"], "manifest")
            );
            answer["folder"] = json!("@export");
        } else {
            assert!(c["output"].is_null());
        }
        if !s(&answer, "backupPath").is_empty() {
            let backup = PathBuf::from(s(&answer, "backupPath"));
            assert!(backup.starts_with(root.join("Backups")));
            let recovered: Value = workspace::decode(&backup).unwrap();
            assert_eq!(&recovered["cities"], before);
            assert_eq!(recovered["format"], 1);
            assert!(!String::from_utf8_lossy(&fs::read(backup).unwrap()).contains("Accueil"));
            answer["backupPath"] = json!("@backup");
        }
        assert_eq!(c["backups"], io.backups().len(), "backups #{i}");
        assert_eq!(answer, c["answer"], "#{i} {op}");
        assert_eq!(
            c["events"],
            io.writes - written,
            "terrain.reference.changed on successful save #{i}"
        );
        assert_eq!(c["revision"], revision - version, "revision #{i}");
        assert_eq!(s(c, "hash"), s(&current, "sitePatchAppliedHash"));
        assert_eq!(
            current["cities"],
            oracle["states"][c["after"].as_u64().unwrap() as usize],
            "after #{i}"
        );
        matched += 1;
    }
    assert_eq!((matched, refused, io.writes, folders.len()), (76, 54, 3, 2));
}

#[test]
fn sitedesk_technician_applies_compared_sites_only_on_configured_installation() {
    let oracle = session();
    let mut io = Fixture::new();
    io.publish(&oracle["payloads"]["valid"]);
    io.distribution(&io.folder);
    {
        let store = workspace::Store::open(&io.root, HOME, Role::Tech).unwrap();
        assert!(store.distribution(Role::Tech).is_err());
        assert!(store.update_policy(Role::Tech).is_err());
        assert!(store.set_distribution(Role::Tech, &io.old).is_err());
        assert!(store.site_patch_source(Role::User).is_err());
    }
    let root = io.root.clone();
    let current = settings(&oracle);
    let editor = Book::default();
    let mut ctx = Context64 {
        root: &root,
        source: HOME,
        settings: &current,
        editor: &editor,
        historical: false,
        profile: Profile::from_assignment(Some((Role::Tech, Role::Tech, false)), Some("admin")),
        epoch: 71,
        revision: 8,
    };
    assert_eq!(ctx.profile.active(), Role::Tech);
    let mut state = State::default();
    let row = state
        .request(
            &ctx,
            "update.sites.preview",
            &json!({"folder":io.old}),
            &mut io,
        )
        .unwrap();
    let mut args = json!({"token":row.reply["token"],"confirmed":true,"folder":io.old,"settings":{"portalUrl":"https://other.invalid"}});
    assert!(row.reply.get("folder").is_none());
    assert!(matches!(
        state.request(&ctx, "admin.sites.export", &args, &mut io),
        Err(ADMIN)
    ));
    assert_eq!(io.picks.get(), 0);
    ctx.profile = Profile::from_assignment(Some((ADMIN_ROLE, Role::Tech, false)), None);
    assert!(matches!(
        state.request(&ctx, "update.sites.page", &args, &mut io),
        Err(EXPIRED)
    ));
    ctx.profile = Profile::from_assignment(Some((Role::Tech, Role::Tech, false)), None);
    io.distribution(&io.old);
    assert!(matches!(
        state.request(&ctx, "update.sites.apply", &args, &mut io),
        Err(EXPIRED)
    ));
    io.distribution(&io.folder);
    args["confirmed"] = json!(false);
    assert!(matches!(
        state.request(&ctx, "update.sites.apply", &args, &mut io),
        Err(CONFIRM)
    ));
    args["confirmed"] = json!(true);
    io.refuse = true;
    assert!(matches!(
        state.request(&ctx, "update.sites.apply", &args, &mut io),
        Err("Choix annulé.")
    ));
    assert_eq!(io.writes, 0);
    assert!(io.backups().is_empty());
    io.refuse = false;
    let out = state
        .request(&ctx, "update.sites.apply", &args, &mut io)
        .unwrap();
    assert_eq!(io.writes, 1);
    assert_eq!(io.backups().len(), 1);
    let next = out.settings.unwrap();
    assert_ne!(next["cities"], current["cities"]);
    assert_eq!(next["portalUrl"], current["portalUrl"]);
    assert_eq!(io.read()["cities"], next["cities"]);
    assert!(matches!(
        state.request(&ctx, "update.sites.apply", &args, &mut io),
        Err(EXPIRED)
    ));
}

#[test]
fn sitedesk_confirmation_authority_and_persistence_failures_never_advance_the_review() {
    let oracle = session();
    let mut io = Fixture::new();
    io.publish(&oracle["payloads"]["valid"]);
    io.distribution(&io.folder);
    let root = io.root.clone();
    let editor = Book::default();
    let current = settings(&oracle);
    let mut ctx = Context64 {
        root: &root,
        source: HOME,
        settings: &current,
        editor: &editor,
        historical: false,
        profile: Profile::from_assignment(Some((ADMIN_ROLE, ADMIN_ROLE, false)), None),
        epoch: 41,
        revision: 7,
    };
    let mut state = State::default();
    let preview = state
        .request(&ctx, "update.sites.preview", &Value::Null, &mut io)
        .unwrap();
    let a = json!({"token":preview.reply["token"],"confirmed":true});
    let authorized = ctx.profile;
    for variant in ["profile", "epoch", "revision", "installation", "token"] {
        match variant {
            "profile" => {
                ctx.profile = Profile::from_assignment(Some((Role::Tech, Role::Tech, false)), None)
            }
            "epoch" => ctx.epoch += 1,
            "revision" => ctx.revision += 1,
            "installation" => ctx.source = "https://alt.example/glpi/",
            _ => {}
        }
        let wrong = json!({"token":"invalid","confirmed":true});
        let key = if variant == "token" { &wrong } else { &a };
        assert!(matches!(
            state.request(&ctx, "update.sites.apply", key, &mut io),
            Err(EXPIRED)
        ));
        ctx.profile = authorized;
        ctx.epoch = 41;
        ctx.revision = 7;
        ctx.source = HOME;
    }
    io.refuse = true;
    io.selected = true;
    let export = state
        .request(&ctx, "admin.sites.export", &Value::Null, &mut io)
        .unwrap();
    assert_eq!(export.reply, json!({"cancelled":true}));
    assert!(matches!(
        state.request(&ctx, "update.sites.apply", &a, &mut io),
        Err("Choix annulé.")
    ));
    io.refuse = false;
    io.pause = true;
    assert!(matches!(
        state.request(&ctx, "update.sites.apply", &a, &mut io),
        Err(PROFILE)
    ));
    assert!(io.backups().is_empty());
    io.pause = false;
    io.valid.set(true);
    io.fail = true;
    assert!(matches!(
        state.request(&ctx, "update.sites.apply", &a, &mut io),
        Err("écriture impossible")
    ));
    assert_eq!(io.writes, 0);
    assert!(!io.root.join("pilotage-v1.bin").exists());
    assert_eq!(io.backups().len(), 1);
    assert_eq!(
        state
            .request(&ctx, "update.sites.page", &a, &mut io)
            .unwrap()
            .reply,
        preview.reply
    );
}

#[test]
fn sitedesk_reordering_roundtrip_reserved_text_and_invalid_base64() {
    let oracle = session();
    let original = &oracle["states"][2];
    let (bytes, n) = codec::export(original).unwrap();
    assert_eq!(n, 8);
    let (roundtrip, changes) = codec::compare(original, &bytes).unwrap();
    assert_eq!(roundtrip, *original);
    assert!(changes.iter().all(|change| change["kind"] == "Identique"));
    let mut partial = original.clone();
    for family in ["sites", "buildings"] {
        partial[family] = json!([]);
    }
    partial["cities"].as_array_mut().unwrap().truncate(1);
    let patch = codec::export(&partial).unwrap().0;
    let (ordered, _) = codec::compare(original, &patch).unwrap();
    assert_eq!(ordered["cities"][2], original["cities"][0]);
    assert_eq!(ordered["sites"], original["sites"]);
    assert_eq!(ordered["buildings"], original["buildings"]);
    assert_eq!(ordered["sourcePriority"], original["sourcePriority"]);
    for bad in [
        "~glpi-list-v1:W11=",
        "~glpi-list-v1:W251bGxd",
        "~glpi-list-v1:e30=",
        "simple",
    ] {
        assert!(files64::list(bad).is_err());
    }
    for value in [
        "=formule",
        "+42",
        "-1",
        "@atelier",
        "\u{200b}=index",
        "~glpi-text-v1:abc",
        "~glpi-list-v1:aaaa",
        "'établi",
    ] {
        assert!(files64::field(value).starts_with("~glpi-text-v1:"));
    }
}

#[test]
fn export_refusal_retains_the_original_contract_and_current_brand() {
    let reason = access(Role::Tech, "admin.sites.export").unwrap_err();
    assert_eq!(reason, ADMIN);
    assert_eq!(
        displayed_error(reason).as_deref(),
        Some("Cette commande nécessite le profil Administrateur de GLPI Pilot.")
    );
    assert_eq!(displayed_error(DENIED), None);
    assert!(access(Role::Admin, "admin.sites.export").is_ok());
}
