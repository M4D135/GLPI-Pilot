use super::*;
use std::path::PathBuf;
const SITE: &str = "https://reset.invalid/glpi";
const HOME: &str = "https://reset.invalid/glpi/";
const ADMIN: Role = Role::Admin;
fn ok() -> Result<()> {
    Ok(())
}
fn seed() -> PathBuf {
    let base = std::env::temp_dir().join(format!("glpi-reset-{}", team::guid().unwrap()));
    let mut lib = Library::open(&base, SITE, ADMIN).unwrap();
    lib.state.count = 1;
    lib.state.cursor = 7;
    let mut settings = LibraryCollectionState::default();
    settings.options.automatic = true;
    settings.options.batch_size = 47;
    let mut entries = vec![(OPTIONS.into(), encoded(OPTIONS, &settings).unwrap())];
    for key in [
        "ticket/7",
        "import/7",
        "import/8",
        "study/synthetic",
        "pending/9",
        "lexical/delay",
    ] {
        entries.push((key.into(), encoded(key, &3000_i64).unwrap()));
    }
    lib.commit(&entries, None, || ADMIN).unwrap();
    let share = base.join("common");
    team::make_local(&share).unwrap();
    let mut store = Store::open(&base, HOME, ADMIN).unwrap();
    store.attach(&share, true, || ADMIN).unwrap();
    store.edit().enter("HQ;Lieu confidentiel;49;2").unwrap();
    store.cache().unwrap().meeting(16,"Visite réseau\n2027-01-05T09:00;2027-01-05T10:00;Europe/Paris;tech;;;planned;weekly;1;3;2;\nNote publique").unwrap();
    store.save(ADMIN, true).unwrap();
    base
}
fn preview(base: &Path, team: bool) -> Preview {
    Preview::read(base, SITE, ADMIN, team, &ok).unwrap()
}
#[test]
fn reset_reopens_the_encrypted_pair_and_only_clears_the_requested_scope() {
    for include in [false, true] {
        let base = seed();
        let p = preview(&base, include);
        let before = p.report("abc");
        assert_eq!(before["tickets"], 2);
        assert_eq!(before["pendingTickets"], 1);
        assert_eq!(before["pendingTeam"], 1);
        let saved = p.records;
        let result = p.apply(&base, SITE, ADMIN, &ok).unwrap();
        let path = Path::new(result["backupPath"].as_str().unwrap());
        assert_eq!(file_hash(path, &ok).unwrap(), result["backupSha256"]);
        assert_eq!(
            file_hash(&path.with_file_name("workspace.v1"), &ok).unwrap(),
            result["teamBackupSha256"]
        );
        {
            let b = Database::open(path).unwrap();
            assert_eq!(digest(&b, SITE, &ok, |_, _| Ok(())).unwrap(), saved);
            assert_eq!(get::<i64>(&b, "pending/9").unwrap(), Some(3000));
            let (pending, atlas) =
                workspace::Store::read_reset_fixture(&path.with_file_name("workspace.v1"));
            assert_eq!(pending, 1);
            let lib = Library::open(&base, SITE, ADMIN).unwrap();
            assert_eq!(lib.state.cursor, 0);
            assert!(lib.local_ids().unwrap().is_empty());
            assert!(lib.keys("study/").unwrap().is_empty());
            assert!(lib.keys("pending/").unwrap().is_empty());
            assert_eq!(get::<i64>(&lib.db, "lexical/delay").unwrap(), Some(3000));
            let opts = get::<LibraryCollectionState>(&lib.db, OPTIONS)
                .unwrap()
                .unwrap()
                .options;
            assert_eq!(opts.batch_size, 47);
            assert!(!opts.automatic);
            let mut store = Store::open(&base, HOME, ADMIN).unwrap();
            assert_eq!(store.cache().unwrap().pending.len(), usize::from(!include));
            assert_eq!(store.folder(), base.join("common"));
            assert_eq!(serde_json::to_value(store.atlas()).unwrap(), atlas);
        }
        fs::remove_dir_all(base).unwrap();
    }
}

#[test]
fn no_reset_on_permission_loss_cancellation_corruption_or_unchanged_counts() {
    let base = seed();
    for role in [Role::Tech, Role::User] {
        assert!(Preview::read(&base, SITE, role, false, &ok).is_err());
        assert!(preview(&base, true).apply(&base, SITE, role, &ok).is_err());
    }
    let p = preview(&base, true);
    let cancel = std::cell::Cell::new(0);
    assert_eq!(
        preview(&base, true).apply(&base, SITE, ADMIN, &|| {
            cancel.set(cancel.get() + 1);
            if cancel.get() > 6 {
                Err("stop")
            } else {
                Ok(())
            }
        }),
        Err("stop")
    );
    assert_eq!(preview(&base, true), p);
    {
        let lib = Library::open(&base, SITE, ADMIN).unwrap();
        lib.commit(
            &[("ticket/7".into(), encoded("ticket/7", &2_i64).unwrap())],
            None,
            || ADMIN,
        )
        .unwrap();
    }
    assert_eq!(p.apply(&base, SITE, ADMIN, &ok), Err(STALE));
    let p = preview(&base, false);
    {
        let mut store = Store::open(&base, HOME, ADMIN).unwrap();
        store.save(ADMIN, true).unwrap();
    }
    assert_eq!(p.apply(&base, SITE, ADMIN, &ok), Err(STALE));
    {
        let lib = Library::open(&base, SITE, ADMIN).unwrap();
        lib.commit(
            &[("ticket/7".into(), encoded("ticket/8", &2_i64).unwrap())],
            None,
            || ADMIN,
        )
        .unwrap();
    }
    let before = preview(&base, true);
    assert!(preview(&base, true).apply(&base, SITE, ADMIN, &ok).is_err());
    assert_eq!(before, preview(&base, true));
    fs::remove_dir_all(base).unwrap()
}

#[test]
fn failed_replica_commit_compensates_team_cache_on_disk() {
    let base = seed();
    let before = preview(&base, true);
    {
        let mut store = Store::open(&base, HOME, ADMIN).unwrap();
        assert_eq!(
            store.reset_with(ADMIN, true, &ok, || Err("rollback")),
            Err("rollback")
        );
        assert_eq!(store.cache().unwrap().pending.len(), 1);
    }
    assert_eq!(preview(&base, true), before);
    fs::remove_dir_all(base).unwrap();
}
