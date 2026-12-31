//! These adapters are test-only, injected in exactly the same place as the
//! scripted callbacks in the Windows oracle. Real production BGE is separate.
use super::*;
use glpi_pilot::sheets::DIMENSION;
use original::preparation::{Engine, notes};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex};
mod cpu;

pub(super) struct Failed;
impl Engine for Failed {
    fn model(&self) -> Option<&str> {
        Some("test-document")
    }
    fn available(&self) -> bool {
        true
    }
    fn write(&self, _: &str, _: bool, _: &dyn Fn() -> bool) -> Result<String> {
        Err("Analyse indisponible dans cet essai.")
    }
    fn embed(&self, _: &[String], _: &dyn Fn() -> bool) -> Result<Vec<Vec<u8>>> {
        Ok(vec![])
    }
}

#[derive(Default)]
struct Fixture {
    attempt: AtomicUsize,
    generation: AtomicUsize,
    embedded: AtomicUsize,
    runs: Mutex<Vec<Value>>,
}
impl Fixture {
    fn trace(&self, kind: &str, start: usize, size: usize) {
        let generation = self.generation.load(Ordering::Acquire);
        self.runs
            .lock()
            .unwrap()
            .push(json!({"generation":generation,"kind":kind,"start":start,"size":size}));
    }
}
impl Engine for Fixture {
    fn model(&self) -> Option<&str> {
        Some("test-document")
    }
    fn available(&self) -> bool {
        true
    }
    fn write(&self, prompt: &str, insist: bool, stop: &dyn Fn() -> bool) -> Result<String> {
        assert!(!stop());
        let a: Value = serde_json::from_str(prompt).unwrap();
        let list = a["passages"].as_array().unwrap();
        assert_eq!(a["document"], "Mémento.md");
        let p = &list[0];
        let key = p["id"].as_str().unwrap();
        let start = key.split_once(':').unwrap().1.parse::<usize>().unwrap();
        self.trace("analysis", start, list.len());
        let attempt = self.attempt.fetch_add(1, Ordering::AcqRel) + 1;
        assert_eq!(insist, attempt == 2);
        if attempt == 1 {
            return Ok(json!({"informations":[]}).to_string());
        }
        let quote = if attempt == 3 {
            "Repère inventé"
        } else {
            p["texte"].as_str().unwrap()
        };
        let item = json!({"passage":key,"extrait":quote,"information":format!("Consigne fictive {start}")});
        Ok(json!({"informations":[item,item]}).to_string())
    }
    fn embed(&self, texts: &[String], stop: &dyn Fn() -> bool) -> Result<Vec<Vec<u8>>> {
        assert!(!stop());
        let start = texts[0]
            .split_whitespace()
            .nth(1)
            .unwrap()
            .parse::<usize>()
            .unwrap();
        self.trace("vectors", start, texts.len());
        let valid = self.embedded.fetch_add(1, Ordering::AcqRel) != 1;
        let mut output = vec![vec![0; DIMENSION]; texts.len()];
        if valid {
            for (i, v) in output.iter_mut().enumerate() {
                v[start + i] = 127;
            }
        }
        Ok(output)
    }
}
fn reference() -> Value {
    serde_json::from_str(include_str!(
        "../../../../../parity/relaispreparation-session.json"
    ))
    .unwrap()
}
#[test]
fn guides_640_batch_retry_checkpoints_reopen_and_erase() {
    let oracle = reference();
    let dir = Dir::new();
    let engine = Arc::new(Fixture::default());
    let mut session = Session {
        engine: Some(engine.clone()),
        ..Default::default()
    };
    dir.file(
        "Mémento.md",
        oracle["files"]["Mémento.md"].as_str().unwrap(),
    );
    let calls = oracle["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 20);
    for (n, case) in calls.iter().enumerate() {
        if n == 6 || n == 9 {
            engine.generation.fetch_add(1, Ordering::AcqRel);
        }
        let result = session.dispatch(&dir, case);
        if case["error"] != "" {
            assert_eq!(case["error"], result.unwrap_err(), "step {n}");
            continue;
        }
        let mut actual = result.unwrap_or_else(|e| panic!("step {n}: {e}"));
        let mut expected = case["answer"].clone();
        session.expand(&mut expected);
        session.project(&mut actual, true);
        session.project(&mut expected, false);
        assert_eq!(actual, expected, "step {n}");
        if matches!(n, 2 | 7 | 19) {
            let h = dir.hub();
            let id = &session.handles["d1"];
            for key in ["analysis", "bge/0", "bge/8"] {
                let stored = get(&h.db, &format!("{id}/{key}/0")).unwrap();
                assert_eq!(stored.is_some(), n != 19 && (n >= 7 || key != "bge/8"));
                if let Some(data) = stored {
                    assert!(!String::from_utf8_lossy(&data).contains("Consigne fictive"));
                    if let Some(from) = key.strip_prefix("bge/") {
                        let raw = desk::protect(&data, false).unwrap();
                        let start = from.parse::<usize>().unwrap();
                        assert_eq!(raw.len(), (if start == 0 { 8 } else { 6 }) * DIMENSION);
                        for (i, v) in raw.chunks_exact(DIMENSION).enumerate() {
                            assert_eq!(v[start + i + 1], 127);
                            assert_eq!(v.iter().filter(|x| **x != 0).count(), 1);
                        }
                    }
                }
            }
        }
    }
    assert_eq!(json!(*engine.runs.lock().unwrap()), oracle["runs"]);
}
#[test]
fn guides_640_quotes_retry_limits_and_sha256() {
    let data = &reference()["parser"];
    let parts = data["parts"]
        .as_array()
        .unwrap()
        .iter()
        .enumerate()
        .map(|(i, s)| {
            let text = s.as_str().unwrap().to_owned();
            Part {
                source: format!("Repère {}", i + 1),
                hash: hash(text.as_bytes()),
                text,
            }
        })
        .collect::<Vec<_>>();
    let key = data["key"].as_str().unwrap();
    let counts = (0..=parts.len())
        .map(|i| notes::next(&parts[i..]).len())
        .collect::<Vec<_>>();
    assert_eq!(json!(counts), data["counts"]);
    for test in data["reads"].as_array().unwrap() {
        let result = notes::parse(test["raw"].as_str().unwrap(), key, 0, &parts);
        if test["error"] == "" {
            assert_eq!(test["answer"], result.unwrap());
        } else {
            assert_eq!(test["error"], result.unwrap_err());
        }
    }
    for test in data["totals"].as_array().unwrap() {
        let (body, bounded) = notes::append(
            &"a".repeat(test["count"].as_u64().unwrap() as usize),
            "🌟 abcdefg",
        );
        assert_eq!(test["bounded"], bounded);
        assert_eq!(test["digest"], hash(body.as_bytes()));
        assert_eq!(test["length"], body.encode_utf16().count());
    }
    assert!(notes::parse(&"a".repeat(24001), key, 0, &parts).is_err());
    let invalid = json!({"informations":[],"nested":[[[[[[[[[[]]]]]]]]]]});
    assert!(notes::parse(&invalid.to_string(), key, 0, &parts).is_err());
}
#[test]
fn guides_stop_before_vector_publication_if_profile_revoked() {
    use std::sync::atomic::AtomicBool;
    struct Revoked(Arc<AtomicBool>);
    impl Engine for Revoked {
        fn available(&self) -> bool {
            true
        }
        fn embed(&self, texts: &[String], stop: &dyn Fn() -> bool) -> Result<Vec<Vec<u8>>> {
            assert!(!stop());
            self.0.store(true, Ordering::Release);
            assert!(stop());
            Ok(vec![vec![1; DIMENSION]; texts.len()])
        }
    }
    let dir = Dir::new();
    let mut hub = dir.hub();
    add(&mut hub, &dir.file("privé.md", "Donnée fictive")).unwrap();
    let id = hub.catalog.items[0].id.clone();
    let revoked = Arc::new(AtomicBool::new(false));
    hub.engine = Some(Arc::new(Revoked(revoked.clone())));
    let view = complete(
        Job::start(hub, &[], move || {
            if revoked.load(Ordering::Acquire) {
                Role::User
            } else {
                tech()
            }
        })
        .unwrap(),
    );
    assert_eq!(view["state"], "cancelled");
    let hub = dir.hub();
    assert!(hub.guide(&id).unwrap().preparation.is_none());
    assert!(get(&hub.db, &format!("{id}/bge/0/0")).unwrap().is_none());
}
