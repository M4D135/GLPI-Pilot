//! Replay real disposable documents with the native worker and encrypted store.
//! The picker, OCR and model runtimes are never invoked by this test.
use super::*;
use original::{Slot, queue::Job};
mod preparation;

fn complete(mut job: Job) -> Value {
    let start = Instant::now();
    while job.busy() {
        assert!(start.elapsed() < Duration::from_secs(30));
        std::thread::sleep(Duration::from_millis(5));
    }
    job.stop();
    job.view()
}

#[derive(Default)]
struct Session {
    engine: Option<std::sync::Arc<dyn original::preparation::Engine>>,
    progress: Value,
    batch: Slot,
    handles: BTreeMap<String, String>,
    imports: BTreeMap<String, String>,
}
impl Session {
    fn remember(&mut self, tag: char, raw: &str) {
        assert!(team::identifier(raw));
        assert!(!self.handles.values().any(|id| id == raw));
        let next = 1 + self.handles.keys().filter(|k| k.starts_with(tag)).count();
        self.handles.insert(format!("{tag}{next}"), raw.to_owned());
    }
    // Substitute IDs only in the fields whose contracts carry a handle.
    // Hashes, file names, excerpts, warnings and diagnostics must match verbatim.
    fn expand(&self, v: &mut Value) {
        match v {
            Value::Object(map) => {
                for (k, val) in map {
                    if matches!(
                        k.as_str(),
                        "selection"
                            | "previous"
                            | "id"
                            | "passageId"
                            | "documentId"
                            | "supersededBy"
                            | "key"
                    ) && let Some(s) = val.as_str()
                    {
                        let prefix = if k == "key" { "document:" } else { "" };
                        if let Some(raw) = s.strip_prefix(prefix) {
                            let name = raw.split(':').next().unwrap();
                            if let Some(id) = self.handles.get(name) {
                                *val = json!(format!("{prefix}{id}{}", &raw[name.len()..]));
                            }
                        }
                    } else {
                        self.expand(val);
                    }
                }
            }
            Value::Array(arr) => arr.iter_mut().for_each(|x| self.expand(x)),
            _ => {}
        }
    }
    fn dispatch(&mut self, dir: &Dir, entry: &Value) -> Result<Value> {
        let role = Role::parse(entry["role"].as_str().unwrap()).unwrap();
        let owner = (7, 5, role);
        let mut hub = Hub::open(&dir.0, "fixture", role)?;
        hub.engine = self.engine.clone();
        for g in &hub.catalog.items {
            if !self.handles.values().any(|s| s == &g.id) {
                self.remember('d', &g.id);
            }
            assert!(chrono::DateTime::parse_from_rfc3339(&g.imported).is_ok());
            let prior = self
                .imports
                .entry(g.id.clone())
                .or_insert_with(|| g.imported.clone());
            assert_eq!(prior.as_str(), g.imported);
        }
        let mut a = entry["args"].clone();
        self.expand(&mut a);
        let command = entry["command"].as_str().unwrap();
        let op = format!("relais.documents.{command}");
        let name = entry["pick"].as_str().unwrap();
        if !name.is_empty() {
            assert_eq!(Path::new(name).file_name().unwrap().to_str(), Some(name));
        }
        if let Some(answer) = original::idle(&op, &a, false)? {
            return Ok(answer);
        }
        match command {
            "@rewrite" => {
                dir.file(name, a["text"].as_str().unwrap());
                Ok(Value::Null)
            }
            "@reopen" => {
                self.batch = Slot::default();
                self.progress = Value::Null;
                Ok(Value::Null)
            }
            "import" if !name.is_empty() => {
                let answer =
                    self.batch
                        .preview(&hub, owner, dir.0.join(name).to_str().unwrap(), || role)?;
                self.remember('s', answer["selection"].as_str().unwrap());
                Ok(answer)
            }
            "import" | "ocr.select" => Ok(original::cancelled(command == "ocr.select")),
            "commit" => {
                let selected = self.batch.take(&hub, owner, &a)?;
                let started = selected.is_some();
                if let Some(batch) = selected
                    && batch.count() > 0
                {
                    self.progress = complete(Job::import(hub, batch, move || role)?);
                }
                Ok(json!({"started":started}))
            }
            "process" => {
                self.progress =
                    complete(Job::start(hub, &original::process_ids(&a)?, move || role)?);
                Ok(json!({"started":true}))
            }
            "status" | "read" | "enable" => {
                let mut answer = hub.original(&op, &a, || role)?;
                if command == "status" && !self.progress.is_null() {
                    answer["job"] = self.progress.clone();
                }
                Ok(answer)
            }
            "describe" | "versions" | "query" | "remove" => hub.original_ext(&op, &a, || role),
            _ => panic!("Unhandled command {op}"),
        }
    }
    fn project(&self, card: &mut Value, native: bool) {
        if let Some(array) = card.as_array_mut() {
            for c in array {
                self.project(c, native);
            }
        } else if let Some(map) = card.as_object_mut() {
            if map.contains_key("importedAt") {
                if native {
                    let id = map["id"].as_str().unwrap();
                    assert_eq!(map["importedAt"], self.imports[id].as_str());
                    map.insert("importedAt".into(), json!(true));
                    assert_eq!(map.remove("lexicalReady"), Some(json!(true)));
                } else {
                    assert_eq!(map["importedAt"], true);
                }
            }
            if map.contains_key("formats") {
                assert_eq!(
                    map.remove("formats").unwrap(),
                    if native {
                        json!(["docx", "md", "txt", "xlsx"])
                    } else {
                        json!(["pdf", "docx", "md", "txt", "xlsx"])
                    }
                );
            }
            for child in map.values_mut() {
                self.project(child, native);
            }
        }
    }
}

#[test]
fn guides_640_documents_queries_issued_sources_receipts_and_restart() {
    let oracle: Value =
        serde_json::from_str(include_str!("../../../../parity/relaisguides-session.json")).unwrap();
    let dir = Dir::new();
    let mut session = Session {
        engine: Some(std::sync::Arc::new(preparation::Failed)),
        ..Default::default()
    };
    for (name, text) in oracle["files"].as_object().unwrap() {
        assert_eq!(
            Path::new(name).file_name().unwrap().to_str(),
            Some(name.as_str())
        );
        dir.file(name, text.as_str().unwrap());
    }
    let mut denied = 0;
    let calls = oracle["calls"].as_array().unwrap();
    assert_eq!(calls.len(), 103);
    for (n, case) in calls.iter().enumerate() {
        let result = session.dispatch(&dir, case);
        let command = &case["command"];
        if case["error"] != "" {
            assert_eq!(case["error"], result.unwrap_err(), "step {n} {command}");
            assert!(case["answer"].is_null());
            denied += 1;
            continue;
        }
        let mut actual = result.unwrap_or_else(|e| panic!("step {n} {command}: {e}"));
        let mut expected = case["answer"].clone();
        session.expand(&mut expected);
        session.project(&mut actual, true);
        session.project(&mut expected, false);
        if case["pick"] == "refus.csv" {
            // The import button only offers formats currently readable by this port.
            assert_eq!(
                actual["rejected"],
                json!([
                    "refus.csv · Utilisez TXT, Markdown, DOCX ou XLSX. Pour un PDF scanné, ouvrez la reconnaissance de texte."
                ])
            );
            assert_eq!(
                expected["rejected"],
                json!(["refus.csv · Formats pris en charge : DOCX, PDF, MD, TXT et XLSX."])
            );
            actual["rejected"] = Value::Null;
            expected["rejected"] = Value::Null;
        }
        assert_eq!(actual, expected, "step {n} {command}");
    }
    assert_eq!(denied, 41);
    assert_eq!(session.imports.len(), 3);
    assert_eq!(session.handles.len(), 11);
    assert!(dir.hub().catalog.items.is_empty());
    assert!(
        Hub::open(&dir.0, "other-installation", tech())
            .unwrap()
            .catalog
            .counts
            .is_empty()
    );
}

#[test]
fn guides_selection_expiry_role_change_and_partial_batch() {
    let dir = Dir::new();
    let hub = dir.hub();
    let path = dir.file("premier.txt", "Clavier");
    let bad = dir.file("deuxième.txt", "Scanner");
    let last = dir.file("troisième.txt", "Inventaire");
    let owner = (0, 12, tech());
    let mut slot = Slot::default();
    let preview = slot
        .preview(&hub, owner, &format!("{path}\n{bad}\n{last}"), tech)
        .unwrap();
    let args = json!({"selection":preview["selection"],"confirmed":true});
    for changed in [(1, 12, tech()), (0, 13, tech()), (0, 12, Role::Admin)] {
        assert_eq!(
            slot.take(&hub, changed, &args).err(),
            Some(original::EXPIRED)
        );
    }
    let batch = slot.take(&hub, owner, &args).unwrap().unwrap();
    assert!(slot.is_none());
    assert_eq!(slot.take(&hub, owner, &args).err(), Some(original::EXPIRED));
    fs::write(&bad, "Altéré").unwrap();
    let view = complete(Job::import(hub, batch, tech).unwrap());
    assert_eq!(view["total"], 2);
    assert_eq!(view["completed"], 2);
    assert_eq!(view["issues"].as_array().unwrap().len(), 1);
    assert_eq!(view["issues"][0]["name"], "deuxième.txt");
    let hub = dir.hub();
    assert_eq!(hub.catalog.items.len(), 2);
    assert!(hub.catalog.items.iter().all(|g| g.index.is_some()));
    assert!(hub.search("Scanner", tech).unwrap().is_empty());
    let extra = dir.file("autre.md", "Bureau");
    let mut stale = Selection::preview(&hub, &extra).unwrap();
    stale.created -= Duration::from_secs(301);
    assert_eq!(Job::import(hub, stale, tech).err(), Some(original::EXPIRED));
}

#[test]
fn no_import_after_revocation_and_no_raw_queries_in_usage() {
    let dir = Dir::new();
    let hub = dir.hub();
    let pending = Selection::preview(
        &hub,
        &dir.file("privé.md", "Un dossier\n\nDe nombreux dossiers"),
    )
    .unwrap();
    let parent = std::thread::current().id();
    let job = Job::import(hub, pending, move || {
        if std::thread::current().id() == parent {
            tech()
        } else {
            Role::User
        }
    })
    .unwrap();
    assert_eq!(complete(job)["state"], "cancelled");
    let mut hub = dir.hub();
    assert!(hub.catalog.items.is_empty());
    add(
        &mut hub,
        &dir.file("privé.md", "Un dossier\n\nDe nombreux dossiers"),
    )
    .unwrap();
    let question = "Dossier motif-confidentiel";
    let revision = hub.revision();
    let response = hub
        .original_ext(
            "relais.documents.query",
            &json!({"question":question}),
            tech,
        )
        .unwrap();
    assert_eq!(response["sources"].as_array().unwrap().len(), 2);
    assert_eq!(hub.revision(), revision);
    let sealed = get(&hub.db, "catalog").unwrap().unwrap();
    let catalog: Catalog = unseal(&sealed).unwrap();
    assert_eq!(catalog.counts.len(), 1);
    assert!(!json!(catalog.counts).to_string().contains("confidentiel"));
    assert_eq!(json!(catalog.counts)[0]["count"], 1);
    // Revoke between the write and the commit. The failed count must
    // be absent on disk and from subsequent in-memory status projections.
    let enabled = std::cell::Cell::new(true);
    let result = hub.record_usage("introuvable", &[], &|| {
        if enabled.replace(false) {
            tech()
        } else {
            Role::User
        }
    });
    assert_eq!(hub.catalog.counts.len(), 1);
    assert!(result.is_err());
    drop(hub);
    assert_eq!(dir.hub().catalog.counts.len(), 1);
}

#[test]
fn lexical_weights_prefixes_accents_literals_and_version_preview() {
    let dir = Dir::new();
    let mut hub = dir.hub();
    let a = dir.file(
        "équipement.txt",
        "RÉSEAU dépannage dépannage dépannage\n\nRÉSEAU dépannage dépannage dépannage",
    );
    let note = "à".repeat(238) + " 😁terme";
    let b = dir.file("dépannage.txt", &format!("{note}\n\n{note}"));
    add(&mut hub, &format!("{a}\n{b}")).unwrap();
    let first = hub.catalog.items[0].id.clone();
    let next = hub.catalog.items[1].id.clone();
    let answer = hub
        .original_ext(
            "relais.documents.versions",
            &json!({"id":next,"previous":first}),
            tech,
        )
        .unwrap();
    assert_eq!(answer["added"], 1);
    assert_eq!(answer["removed"], 1);
    assert_eq!(
        answer["preview"][0],
        format!("Lignes 1–2 · {} ", "à".repeat(238))
    );
    let direct = hub.search("depannage", tech).unwrap();
    assert_eq!(direct.len(), 3);
    assert_eq!(direct[0].document, first);
    assert_eq!(direct[1].document, first);
    assert_eq!(hub.search("reseau", tech).unwrap().len(), 2);
    hub.prepare(&first, tech).unwrap();
    hub.prepare(&next, tech).unwrap();
    drop(hub);
    let hub = dir.hub();
    assert_eq!(hub.search("depannage", tech).unwrap()[0].document, first);
    assert_eq!(hub.search("depann", tech).unwrap().len(), 3);
    assert_eq!(hub.search("resea", tech).unwrap().len(), 2);
}
