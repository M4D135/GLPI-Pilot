//! Archives remain immutable observations. They may replace the displayed
//! rows but never confer a live identity or replace the offline startup cache.
use super::*;

struct Receipt {
    metadata: Value,
    file: LocalFileState,
}
impl Receipt {
    fn latest(book: &Book<'_>) -> Local<Option<LocalFileState>> {
        let Some(first) = book.list().next() else {
            return Ok(None);
        };
        let receipt = Self::fetch(book, &json!({"id":first["id"]}))?;
        Ok(Some(receipt.file))
    }
    fn fetch(book: &Book<'_>, a: &Value) -> Local<Self> {
        let id = field(a, "id", 96, "Champ texte invalide : id")?;
        if !team::identifier(id) || id.bytes().all(|v| v == b'0') {
            return Err("Identifiant de relevé invalide.");
        }
        let meta = book
            .list()
            .find(|m| m["id"] == id)
            .ok_or("Le relevé historique n’est plus disponible.")?;
        let data = book.read(meta)?;
        let list = List::from_snapshot(data.headers, data.rows).map_err(|_| TOO_LARGE)?;
        let mut file = LocalFileState::new("Archive GLPI".into(), list, false);
        file.mapping = demo::correspondance::State::restored(&data.mapping)?;
        file.cached = true;
        file.archive = Some(meta.clone());
        file.loaded_at = meta["capturedAt"].as_str().ok_or(BROKEN)?.to_owned();
        Ok(Self {
            metadata: meta.clone(),
            file,
        })
    }
    fn open(self, revision: u64) -> Local<(LocalFileState, Value)> {
        let next = revision.checked_add(1).ok_or(BROKEN)?;
        Ok((self.file, json!({"revision":next,"metadata":self.metadata})))
    }
    fn export(
        &self,
        a: &Value,
        save: impl FnOnce(&'static str, &str, Vec<u8>, usize) -> Local<Option<String>>,
    ) -> Local<Value> {
        let ext = if field(a, "format", 10, "Champ texte invalide : format")? == "csv" {
            "csv"
        } else {
            "xlsx"
        };
        let stamp = instant(&self.metadata["capturedAt"]).ok_or(BROKEN)?;
        let proposed = format!("GLPI-archive-{}.{ext}", stamp.format("%Y%m%d-%H%M%S"));
        let bytes = self.file.archive_bytes(ext)?;
        let rows = self.file.table.rows().len();
        Ok(match save(ext, &proposed, bytes, rows)? {
            None => json!({"cancelled":true}),
            Some(path) => json!({"path":path,"rows":rows}),
        })
    }
}

impl Host {
    // Match manual re-opening: this supplies no online identity or write access.
    // The usual startup cache always takes precedence over an archive.
    pub(in crate::ui::original) fn last_history(&mut self) -> Local<()> {
        if self.check
            || self.started
            || self.demo.is_some()
            || self.records_cache.file.is_some()
            || self.profile.active() == Role::User
            || self.settings.value["history"]["restoreLastOnStartup"] != true
            || self.archives.source.is_none()
        {
            return Ok(());
        }
        let base = work::local(false)?;
        let home = archives::site(&self.settings.value)?;
        let profile = self.profile;
        let epoch = policy::generation();
        let guard = || {
            if policy::blocked()
                || policy::profile() != profile
                || policy::generation() != epoch
                || archives::read(&base)? != self.archives.source
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
        let file = {
            let book = Book::open(&base, &home, profile.active(), &guard)?;
            Receipt::latest(&book)?
        };
        if let Some(file) = file {
            let revision = self.revision.checked_add(1).ok_or(BROKEN)?;
            guard()?;
            self.records_cache.file = Some(file);
            self.personal.after_reopen();
            self.revision = revision;
        }
        Ok(())
    }

    pub(in crate::ui::original) fn archive_after_collection(
        &self,
        web: &Original,
        session: &Value,
    ) -> Local<()> {
        let profile = self.profile;
        let role = profile.active();
        let settings = &self.settings.value;
        if self.check
            || self.demo.is_some()
            || self.records_cache.testing()
            || role == Role::User
            || settings["history"]["enabled"] != true
            || session["historical"] == true
            || self.archives.source.is_none()
        {
            return Ok(());
        }
        let mut source = session.clone();
        self.bind_verified_search(&mut source);
        let work = Work {
            role,
            revision: self.revision,
            identity: "",
            settings,
            now: host::local_now()?,
            file: self.records_cache.file.as_ref(),
            auto_read: false,
        };
        if !adapters::reference::can_write(&work, &source) {
            return Ok(());
        }
        let base = work::local(false)?;
        let site = archives::site(settings)?;
        let epoch = policy::generation();
        let guard = || {
            if policy::blocked()
                || policy::profile() != profile
                || policy::generation() != epoch
                || web.local_source().is_none()
                || archives::read(&base)? != self.archives.source
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        let saved = {
            let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            let mut book = Book::open(&base, &site, role, &guard)?;
            book.request(
                &work,
                &source,
                "history.archive",
                &json!({"revision":self.revision}),
                team::guid,
            )?
        };
        guard()?;
        event(
            web,
            "history.changed",
            json!({"id":saved["id"],"rows":saved["rows"]}),
        )
        .map_err(|_| BROKEN)
    }

    pub(in crate::ui::original::records_cache::personal) fn read_receipt(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let profile = self.profile;
        let role = profile.active();
        let epoch = policy::generation();
        if role == Role::User {
            return Err(DENIED);
        }
        if self.records_cache.testing()
            || self.pending.is_some()
            || self.assistant.busy()
            || self.admin_backup.preparing()
        {
            return Err(PROFILE);
        }
        let base = work::local(self.check)?;
        let home = archives::site(&self.settings.value)?;
        let guard = || {
            if policy::profile() != profile
                || policy::blocked()
                || policy::generation() != epoch
                || web.local_source().is_none()
                || archives::read(&base)? != self.archives.source
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        let receipt = {
            let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            let book = Book::open(&base, &home, role, &guard)?;
            Receipt::fetch(&book, a)?
        };
        guard()?;
        if op == "history.export" {
            return receipt.export(a,|ext,proposed,bytes,rows|{
                if self.check{return Ok(None)}
                let filter=if ext=="csv"{"CSV\0*.csv\0"}else{"Classeur Excel\0*.xlsx\0"};
                let path=match files::dialog(win,Some(ext),proposed,filter){
                    Ok(path)=>path,Err("Choix annulé.")=>return Ok(None),Err(e)=>return Err(e)
                };
                guard()?;
                let name=path.to_str().ok_or(team::IO)?;
                let target=metrics::file_path(name,ext)?;
                if !web.confirming(id,||win.confirm(&format!("Créer un nouveau fichier en clair contenant les {rows} lignes de cette archive ?\n{name}"))){
                    return Ok(None)
                }
                let _lock=team::exclusive(&base.join("source-bibliotheque.lock"))?;
                let book=Book::open(&base,&home,role,&guard)?;
                if !book.list().any(|m|m["id"]==receipt.metadata["id"]&&m["runId"]==receipt.metadata["runId"]){
                    return Err(BROKEN)
                }
                team::write_checked(target,&bytes,false,guard)?;
                Ok(Some(name.to_owned()))
            });
        }
        let (file, value) = receipt.open(self.revision)?;
        let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
        guard()?;
        self.relais_live.clear();
        self.records_cache = Default::default();
        self.records_cache.file = Some(file);
        self.personal.after_reopen();
        self.fichier = None;
        self.feedback = None;
        self.proposed = None;
        self.picture = None;
        self.conversation = None;
        self.assistant = Assistant::default();
        self.revision += 1;
        Ok(value)
    }
}

#[test]
fn readreceipts_640_opens_readonly_and_compares_actual_csv_and_excel_cells() {
    let root = std::env::temp_dir().join(format!("glpi-receipts-{}", team::guid().unwrap()));
    std::fs::create_dir(&root).unwrap();
    let data: Value = serde_json::from_str(include_str!(
        "../../../../../../../parity/readreceipts-session.json"
    ))
    .unwrap();
    let settings = json!({"portalUrl":"https://recurrence.invalid/glpi/front/ticket.php"});
    let now = DateTime::parse_from_rfc3339("2026-01-30T09:00:00+01:00").unwrap();
    super::tests::populate(&root, &data, &settings, now, 0);
    let mut revision = data["revision"].as_u64().unwrap();
    let mut exported = 0;
    for (i, c) in data["calls"].as_array().unwrap().iter().enumerate() {
        let role = match c["role"].as_str().unwrap() {
            "admin" => Role::Admin,
            "tech" => Role::Tech,
            _ => Role::User,
        };
        let mut events = vec![];
        assert_eq!(c["prior"], revision);
        let result = Book::open(&root, "https://recurrence.invalid/glpi/", role, &|| Ok(()))
            .and_then(|book| {
                let receipt = Receipt::fetch(&book, &c["input"])?;
                if c["name"] == "open" {
                    let (file, mut value) = receipt.open(revision)?;
                    let meta = value["metadata"].as_object_mut().unwrap();
                    assert!(meta.remove("compressedBytes").unwrap().as_u64().unwrap() > 0);
                    assert_eq!(
                        meta.remove("rulesFingerprint")
                            .unwrap()
                            .as_str()
                            .unwrap()
                            .len(),
                        64
                    );
                    revision += 1;
                    events.push("session.changed");
                    let session = file.describe(json!({"revision":revision}), false);
                    assert!(file.cached && file.browser.is_none());
                    assert_eq!(session["historical"], true);
                    assert_eq!(session["cachedSource"], false);
                    assert_eq!(session["archive"], value["metadata"]["sourceKey"]);
                    assert_eq!(session["complete"], value["metadata"]["complete"]);
                    assert_eq!(session["expectedTotal"], value["metadata"]["expectedTotal"]);
                    let work = Work {
                        role,
                        revision,
                        file: Some(&file),
                        now,
                        identity: "",
                        auto_read: false,
                        settings: &settings,
                    };
                    assert!(!adapters::reference::can_write(&work, &session));
                    assert_eq!(
                        snapshot(&work, &session, "https://recurrence.invalid/glpi"),
                        Err(SCOPE)
                    );
                    Ok(value)
                } else {
                    receipt.export(&c["input"], |ext, proposed, bytes, _| {
                        assert!(proposed.ends_with(ext));
                        let Some(name) = c["file"].as_str() else {
                            return Ok(None);
                        };
                        exported += 1;
                        if ext == "csv" {
                            assert_eq!(String::from_utf8(bytes).unwrap(), c["exported"]["csv"])
                        } else {
                            super::super::super::export::tests::check_cells(&bytes, &c["exported"]);
                        }
                        Ok(Some(name.to_owned()))
                    })
                }
            });
        assert_eq!(
            result.as_ref().err().copied().unwrap_or(""),
            c["error"],
            "{i}"
        );
        assert_eq!(result.unwrap_or(Value::Null), c["result"], "{i}");
        assert_eq!(json!(events), c["events"]);
        assert_eq!(revision, c["revision"]);
    }
    assert_eq!((revision, exported), (3, 4));
    std::fs::remove_dir_all(&root).unwrap();
}

#[test]
fn retentiondesk_640_encrypted_restart_and_capture_refuse_unverified_sources() {
    let root = std::env::temp_dir().join(format!("glpi-archive-auto-{}", team::guid().unwrap()));
    std::fs::create_dir(&root).unwrap();
    let fixture: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/retentiondesk-session.json"
    )))
    .unwrap();
    let data: Value = serde_json::from_str(include_str!(concat!(
        env!("CARGO_MANIFEST_DIR"),
        "/../parity/archivebook-session.json"
    )))
    .unwrap();
    let raw = &data["sources"][0];
    let site = "https://recurrence.invalid/glpi";
    let mut settings = json!({"portalUrl":format!("{site}/front/ticket.php"),"history":{"storageBudgetMb":32,"retentionDays":3650,"maximumSnapshots":2}});
    let mut count = 0;
    for c in fixture["calls"]
        .as_array()
        .unwrap()
        .iter()
        .filter(|v| v["op"] == "capture")
    {
        let index = c["index"].as_i64().unwrap();
        let now =
            DateTime::parse_from_rfc3339(&format!("2026-01-{index:02}T12:00:00+00:00")).unwrap();
        settings["history"]["enabled"] = c["enabled"].clone();
        let mut f = LocalFileState::new(
            "source fictive".into(),
            List::from_snapshot(
                serde_json::from_value(raw["headers"].clone()).unwrap(),
                serde_json::from_value(raw["rows"].clone()).unwrap(),
            )
            .unwrap(),
            false,
        );
        f.loaded_at = now.to_rfc3339();
        f.browser = Some(format!("{site}/"));
        f.mapping = demo::correspondance::State::restored(
            &json!({"columnMappings":data["columnMappings"]}),
        )
        .unwrap();
        let mut source = json!({"complete":raw["complete"],"expectedTotal":raw["expectedTotal"],
            "provenance":{"method":raw["method"],"sourceKind":"browser","scopeVerified":true,"searchVerified":true,
                "requestedUrl":raw["requestedUrl"],"runId":format!("{index:032}"),"scopeFingerprint":raw["scopeFingerprint"]}});
        let work = Work {
            file: Some(&f),
            identity: "",
            role: Role::Tech,
            revision: 7,
            now,
            settings: &settings,
            auto_read: false,
        };
        {
            let mut book = Book::open(&root, site, Role::Tech, &|| Ok(())).unwrap();
            if work.settings["history"]["enabled"] == true {
                book.request(
                    &work,
                    &source,
                    "history.archive",
                    &json!({"revision":7}),
                    team::guid,
                )
                .unwrap();
            }
            source["provenance"]["searchVerified"] = json!(false);
            assert!(
                book.request(
                    &work,
                    &source,
                    "history.archive",
                    &json!({"revision":7}),
                    team::guid
                )
                .is_err()
            );
        }
        let book = Book::open(&root, site, Role::Tech, &|| Ok(())).unwrap();
        let mut runs = book
            .list()
            .map(|m| m["runId"].as_str().unwrap())
            .collect::<Vec<_>>();
        runs.sort();
        assert_eq!(json!(runs), c["runs"]);
        let restored = Receipt::latest(&book).unwrap();
        if let Some(archive) = restored {
            assert!(archive.cached && archive.browser.is_none());
            assert_eq!(
                archive.archive.as_ref().unwrap()["runId"],
                format!("{index:032}")
            );
            assert_eq!(archive.table.rows(), f.table.rows());
        } else {
            assert!(runs.is_empty());
        }
        count += 1;
    }
    assert_eq!(count, 5);
    assert!(Book::open(&root, site, Role::User, &|| Ok(())).is_err());
    let other = "https://elsewhere.invalid/glpi";
    {
        let book = Book::open(&root, other, Role::Tech, &|| Ok(())).unwrap();
        assert!(Receipt::latest(&book).unwrap().is_none());
    }
    std::fs::remove_dir_all(root).unwrap();
}
