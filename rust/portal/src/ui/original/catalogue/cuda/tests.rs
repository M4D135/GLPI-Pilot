use super::*;

#[test]
fn cancel_cuda_is_repeatable_and_separate_from_model_transfers() {
    let owner = Owner {
        profile: Profile::from_assignment(Some((Role::Admin, Role::Admin, false)), None),
        revision: 1,
        epoch: 0,
    };
    let p = Arc::<Progress>::default();
    let mgr = Manager {
        cuda: Some(Job {
            owner,
            progress: p.clone(),
            worker: None,
        }),
        ..Default::default()
    };
    mgr.cancel(false);
    mgr.cancel(true);
    assert!(p.check().is_ok());
    mgr.cancel_cuda();
    mgr.cancel_cuda();
    assert_eq!(p.check(), Err(CANCELLED));
    Manager::default().cancel_cuda();
}
use sha2::{Digest, Sha256};
fn reference() -> Value {
    serde_json::from_str(include_str!("../../../../../../parity/cuda-lifecycle.json")).unwrap()
}
struct Temp(PathBuf);
impl Temp {
    fn new() -> Self {
        let p = std::env::temp_dir().join(format!("glpi-cuda-{}", team::guid().unwrap()));
        fs::create_dir(&p).unwrap();
        Self(p)
    }
}
impl Drop for Temp {
    fn drop(&mut self) {
        let _ = fs::remove_dir_all(&self.0);
    }
}
#[test]
fn pinned_release_and_driver_response() {
    assert_eq!(
        reference()["archives"],
        serde_json::from_str::<Value>(include_str!("../cuda.json")).unwrap()
    );
    assert_eq!(reference()["fit"], json!(FIT));
    for r in RELEASE.iter() {
        assert!(allowed(&r.archive.download_url));
        assert!(!allowed(&(r.archive.download_url.clone() + "?url=other")));
    }
    let mut args = vec!["-ngl".to_owned(), "0".into()];
    configure(&mut args).unwrap();
    assert_eq!(&args[..4], ["-ngl", "auto", "--device", "CUDA0"]);
    assert!(!compatible("Available devices:\n  CPU: Intel"));
    assert!(!compatible("  CUDA0: carte (100 MiB, 90 MiB free)"));
    assert!(!compatible(
        "Available devices:\n  CUDA1: carte (100 MiB, 90 MiB free)"
    ));
    assert!(compatible(
        "Available devices:\r\n  CUDA0: carte (100 MiB, 90 MiB free)\r\n"
    ));
}
#[test]
fn six_pinned_transitions_without_a_driver() {
    let tmp = Temp::new();
    let app = &tmp.0;
    let root = &private(app);
    let mut states = Vec::new();
    let mut snapshot = |stage: &str| {
        let s = status(root, app, false, "");
        states.push(json!({"stage":stage,"installed":s["installed"],"enabled":s["enabled"],"removable":s["removable"]}));
    };
    snapshot("initial");
    let id = team::guid().unwrap();
    let bin = root.join(&id).join("bin");
    fs::create_dir_all(&bin).unwrap();
    fs::write(root.join(CURRENT), &id).unwrap();
    fs::write(bin.join("intrus.dll"), "fixture").unwrap();
    fs::write(root.join("tiers.txt"), "fixture").unwrap();
    snapshot("incomplete");
    assert!(Activation::prepare(root, app, &Progress::default()).is_err());
    snapshot("rejected");
    let cancelled = Progress::default();
    cancelled.cancel();
    assert!(matches!(
        Stage::prepare(root, &*RELEASE, &cancelled, |_| -> Local<io::Empty> {
            panic!()
        }),
        Err(CANCELLED)
    ));
    snapshot("cancelled");
    fs::write(root.join(DEVICE), DEVICE).unwrap();
    unlink(&root.join(DEVICE)).unwrap();
    snapshot("cpu");
    remove(root, &*RELEASE, || Ok(())).unwrap();
    assert!(root.join("tiers.txt").exists() && bin.join("intrus.dll").exists());
    snapshot("removed");
    assert_eq!(json!(states), reference()["states"]);
}
fn fixture(name: &str) -> (Release, Vec<u8>) {
    let mut zip = zip::ZipWriter::new(io::Cursor::new(Vec::new()));
    zip.start_file(name, zip::write::SimpleFileOptions::default())
        .unwrap();
    zip.write_all(b"fiction").unwrap();
    let bytes = zip.finish().unwrap().into_inner();
    (
        Release {
            archive: Part {
                name: format!("{name}.zip"),
                bytes: bytes.len() as u64,
                sha256: format!("{:x}", Sha256::digest(&bytes)),
                download_url: name.into(),
            },
            entries: vec![Member {
                name: name.into(),
                bytes: 7,
                sha256: format!("{:x}", Sha256::digest(b"fiction")),
            }],
        },
        bytes,
    )
}
#[test]
fn cancelled_and_stale_installs_keep_previous_pointer_and_preserve_unowned_files() {
    let tmp = Temp::new();
    let root = &private(&tmp.0);
    let (a, one) = fixture("engine.dll");
    let (b, two) = fixture("libraries.dll");
    let parts: &'static [Release] = Box::leak(Box::new([a, b]));
    let p = Progress::default();
    let source = |url: &str| {
        Ok(io::Cursor::new(if url == "engine.dll" {
            one.clone()
        } else {
            two.clone()
        }))
    };
    let stage = Stage::prepare(root, parts, &p, source).unwrap();
    assert!(lock(root).is_err());
    stage.finish(|| Ok(())).unwrap();
    let old = pointer(root).unwrap();
    let first = Stage::prepare(root, parts, &p, source).unwrap();
    assert_eq!(first.finish(|| Err(CHANGED)), Err(CHANGED));
    assert!(Stage::prepare(root, parts, &p, |_| Ok(io::Cursor::new(b"wrong"))).is_err());
    let stop = Progress::default();
    assert!(
        Stage::prepare(root, parts, &stop, |url| {
            if url == "libraries.dll" {
                stop.cancel()
            }
            source(url)
        })
        .is_err()
    );
    assert_eq!(pointer(root).as_deref(), Some(old.as_str()));
    assert_eq!(
        fs::read_dir(root)
            .unwrap()
            .filter(|e| e.as_ref().unwrap().path().is_dir())
            .count(),
        1
    );
    let live = root.join(&old);
    let held = audit(&live, parts, &p, &|| false).unwrap();
    let dll = live.join("bin/engine.dll");
    assert!(fs::write(&dll, "trucage").is_err());
    drop(held);
    fs::write(&dll, "trucage").unwrap();
    assert!(audit(&live, parts, &p, &|| false).is_err());
    fs::write(&dll, "fiction").unwrap();
    let foreign = live.join("bin/tiers.dll");
    fs::write(&foreign, "tiers").unwrap();
    assert!(audit(&live, parts, &p, &|| false).is_err());
    assert_eq!(remove(root, parts, || Err(PROFILE)), Err(PROFILE));
    assert_eq!(pointer(root), Some(old));
    assert!(remove(root, parts, || Ok(())).is_err());
    assert!(foreign.is_file());
    assert!(pointer(root).is_none());
    fs::remove_file(foreign).unwrap();
    remove(root, parts, || Ok(())).unwrap();
    assert!(!live.exists());
}
