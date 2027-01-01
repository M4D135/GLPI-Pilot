//! The original UI advertises automatic offline retention for a real import.
//! Never reuse a test workspace, a browser credential, or a voluntary list slot.
use super::*;
use crate::ui::lists::retained::{BrowserSource, Cache, Observation, Snapshot};
use std::path::Path;

const WARNING: &str = "Le relevé est chargé. La copie hors connexion n’a pas pu être enregistrée. Le cache précédent reste conservé. ";
const EMPTY: &str = "Aucun relevé n’est conservé sur ce poste. Une importation ou collecte réussie prépare automatiquement la prochaine consultation.";
const DETAIL: &str = "Copie locale du dernier relevé réussi, avec sa date et son interprétation. Aucun fichier original ni réseau nécessaire. Rappels et partage continuent. Une collecte, lancée ici ou programmée, actualise les données.";
const SIM: &str = "La démonstration reste séparée du cache réel.";

fn read(base: &Path, role: Role) -> Local<Option<Snapshot>> {
    match Cache::automatic(base, role, false)? {
        Some(store) => store.snapshot(),
        None => Ok(None),
    }
}
fn confirm_clear(a: &Value) -> Local<()> {
    match a.get("confirmed") {
        Some(Value::Bool(true)) => Ok(()),
        Some(Value::Bool(false)) | None => Err(ERR_CACHE_CONFIRM),
        _ => Err("Choix invalide : confirmed"),
    }
}
fn valid(profile: Profile, epoch: i64) -> bool {
    profile.active() != Role::User
        && !policy::blocked()
        && policy::profile() == profile
        && policy::generation() == epoch
}
impl LocalFileState {
    pub(super) fn retain(&self, base: &Path, role: Role, guard: impl Fn() -> bool) -> Local<()> {
        if self.shelf.is_some()
            || self.browser.is_some()
            || self.cached
            || self.test_mode
            || !guard()
        {
            return Err(PROFILE);
        }
        let scope = self.fingerprint.clone().ok_or(ERR_BAD_FILE)?;
        let observation = Observation {
            browser: None,
            extracted: self.loaded_at.clone(),
            scope,
            missing: self.missing,
            hidden: self.hidden,
            interpretation: self.mapping.interpretation(),
        };
        Cache::automatic(base, role, true)?
            .ok_or(ERR_NO_CACHE)?
            .remember(&self.name, &self.table, observation, guard)
    }
    fn retain_browser(&self, base: &Path, role: Role, guard: impl Fn() -> bool) -> Local<()> {
        if role == Role::User
            || self.test_mode
            || self.cached
            || self.archive.is_some()
            || self.shelf.is_some()
            || !guard()
        {
            return Err(PROFILE);
        }
        let home = self.browser.as_deref().ok_or(PROFILE)?;
        let installation = home.strip_suffix('/').ok_or(PROFILE)?;
        let session = self.describe(json!({}), false);
        let source = BrowserSource {
            installation: installation.into(),
            method: session["provenance"]["method"]
                .as_str()
                .ok_or(PROFILE)?
                .into(),
            run: session["provenance"]["runId"].as_str().map(str::to_string),
            expected: session["expectedTotal"]
                .as_u64()
                .and_then(|n| usize::try_from(n).ok())
                .ok_or(PROFILE)?,
        };
        let observation = Observation {
            browser: Some(source),
            scope: self.fingerprint.clone().ok_or(PROFILE)?,
            extracted: self.loaded_at.clone(),
            missing: 0,
            hidden: false,
            interpretation: self.mapping.interpretation(),
        };
        Cache::automatic(base, role, true)?
            .ok_or(ERR_NO_CACHE)?
            .remember(&self.name, &self.table, observation, guard)
    }
    fn restored(snapshot: Snapshot) -> Local<Self> {
        let obs = snapshot.observation;
        let mut file = Self::new(snapshot.name, snapshot.table, false);
        file.mapping = demo::correspondance::State::restored(&obs.interpretation)?;
        file.cached = true;
        file.cached_browser = obs.browser;
        file.saved = Some(snapshot.saved);
        file.loaded_at = obs.extracted;
        file.fingerprint = Some(obs.scope);
        file.missing = obs.missing;
        file.hidden = obs.hidden;
        file.recovered = snapshot.recovered;
        Ok(file)
    }
}
impl State {
    fn summary(&self, sim: bool, saved: Option<&Snapshot>) -> Value {
        let live = self
            .file
            .as_ref()
            .filter(|v| v.cached && v.archive.is_none() && !sim);
        let recovered = live.is_some_and(|v| v.recovered);
        let saved = saved.filter(|_| !sim);
        let available = saved.is_some();
        let data = if let (Some(active), Some(_)) = (live.filter(|_| recovered), saved) {
            Some((
                &active.name,
                &active.table,
                &active.loaded_at,
                active.saved.as_ref(),
            ))
        } else {
            saved.map(|s| (&s.name, &s.table, &s.observation.extracted, Some(&s.saved)))
        };
        let name = data.map_or("", |x| x.0.as_str());
        let browser = if recovered && saved.is_some() {
            live.and_then(|v| v.cached_browser.as_ref())
        } else {
            saved.and_then(|s| s.observation.browser.as_ref())
        };
        let complete =
            browser.is_some_and(|b| data.is_some_and(|d| b.expected == d.1.rows().len()));
        json!({
            "available":available,"simulation":sim,"cachedSource":live.is_some(),
            "sourceKind":if browser.is_some(){"browser"}else if available{"file"}else{""},"fileName":if browser.is_some(){""}else{name},"title":name,
            "source":browser.map(BrowserSource::address).unwrap_or_default(),
            "extractedAt":data.map(|x|x.2),"savedAt":data.and_then(|x|x.3),
            "rows":data.map_or(0,|x|x.1.rows().len()),"columns":data.map_or(0,|x|x.1.headers.len()),
            "complete":complete,"recovered":recovered,"error":if sim{""}else{self.cache_error.as_str()},
            "detail":if sim{SIM}else if available{DETAIL}else{EMPTY}
        })
    }
    fn install(&mut self, snapshot: Snapshot, guard: impl FnOnce() -> bool) -> Local<()> {
        let file = LocalFileState::restored(snapshot)?;
        if !guard() {
            return Err(PROFILE);
        }
        *self = Self::default();
        self.activate(file);
        Ok(())
    }
}
impl Host {
    pub(in crate::ui::original) fn cached_collection(
        &self,
        web: &Original,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        use crate::library::{Library, capture::desktop::offline};
        let profile = self.profile;
        let role = profile.active();
        let epoch = policy::generation();
        let file = self
            .records_cache
            .file
            .as_ref()
            .filter(|f| f.cached && !f.test_mode && f.browser.is_none() && f.shelf.is_none())
            .ok_or(PROFILE)?;
        let installation = file
            .cached_browser
            .as_ref()
            .map_or("", |s| s.installation.as_str());
        let guard = || {
            if valid(profile, epoch) && web.local_source().is_some() {
                Ok(())
            } else {
                Err(PROFILE)
            }
        };
        if role == Role::User
            || installation.is_empty()
            || matches!(
                op,
                "library.collection.settings"
                    | "library.collection.status"
                    | "library.collection.reception"
            )
        {
            return offline::without_journal(role, self.revision, op, a, installation);
        }
        guard()?;
        let base = work::local(self.check)?;
        let db = Library::for_saved_source(&base, installation, role)?;
        guard()?;
        let Some(db) = db else {
            return offline::without_journal(role, self.revision, op, a, installation);
        };
        offline::stored(&db.journal(role, &guard)?, role, self.revision, op, a)
    }
    pub(in crate::ui::original) fn startup_source(&mut self) -> Local<()> {
        if self.started
            || self.profile.active() == Role::User
            || self.demo.is_some()
            || self.records_cache.file.is_some()
        {
            return Ok(());
        }
        let loaded = match self.restore_snapshot() {
            Err(ERR_NO_CACHE) => self.last_history(),
            other => other,
        };
        match loaded {
            Ok(()) => Ok(()),
            Err(PROFILE) => Err(PROFILE),
            Err(e) => {
                self.records_cache.cache_error = e.to_owned();
                Ok(())
            }
        }
    }
    fn restore_snapshot(&mut self) -> Local<()> {
        let profile = self.profile;
        let epoch = policy::generation();
        let snapshot = read(&work::local(self.check)?, profile.active())?.ok_or(ERR_NO_CACHE)?;
        let revision = self.revision.checked_add(1).ok_or(UNAVAILABLE)?;
        self.records_cache
            .install(snapshot, || valid(profile, epoch))?;
        self.relais_live.clear();
        self.personal.after_reopen();
        self.revision = revision;
        self.feedback = None;
        self.proposed = None;
        self.memory_review = None;
        Ok(())
    }
    pub(in crate::ui::original) fn remember_grid(&mut self, web: &Original) -> Local<()> {
        if self.check || self.demo.is_some() || !self.records_cache.live() {
            return Err(PROFILE);
        }
        let p = self.profile;
        let epoch = policy::generation();
        let file = self.records_cache.file.as_ref().ok_or(PROFILE)?;
        let home = file.browser.as_deref().ok_or(PROFILE)?;
        let result = work::local(false).and_then(|base| {
            let guard = || {
                valid(p, epoch)
                    && web.local_source().is_some()
                    && self.archives.source.is_some()
                    && archives::read(&base).is_ok_and(|s| s == self.archives.source)
                    && archives::site(&self.settings.value)
                        .is_ok_and(|s| s == home.trim_end_matches('/'))
            };
            file.retain_browser(&base, p.active(), guard)
        });
        if !valid(p, epoch) || web.local_source().is_none() {
            return Err(PROFILE);
        }
        let saved = result.is_ok();
        self.records_cache.cache_error = result
            .err()
            .map_or_else(String::new, |e| format!("{WARNING}{e}"));
        event(
            web,
            "cache.changed",
            json!({"saved":saved,"message":self.records_cache.cache_error}),
        )
        .map_err(|_| PROFILE)
    }
    pub(in crate::ui::original) fn remember_import(&mut self, epoch: i64) -> Local<()> {
        let p = self.profile;
        let current = self.records_cache.file.as_ref().ok_or(ERR_NO_FILE)?;
        if current.shelf.is_some()
            || current.test_mode
            || current.cached
            || current.browser.is_some()
        {
            return Ok(());
        }
        let result = work::local(self.check)
            .and_then(|base| current.retain(&base, p.active(), || valid(p, epoch)));
        if !valid(p, epoch) {
            return Err(PROFILE);
        }
        self.records_cache.cache_error = result
            .err()
            .map_or_else(String::new, |e| format!("{WARNING}{e}"));
        Ok(())
    }
    pub(super) fn offline_action(&mut self, op: &str, a: &Value) -> Local<Value> {
        if !a.is_object() {
            return Err("Les paramètres de l’opération doivent être un objet.");
        }
        let sim = self.demo.is_some() || self.records_cache.testing();
        let p = self.profile;
        let epoch = policy::generation();
        if !valid(p, epoch) {
            return Err(PROFILE);
        }
        match op {
            "cache.state" if sim => Ok(self.records_cache.summary(true, None)),
            "cache.state" => {
                let snapshot = work::local(self.check)
                    .and_then(|base| read(&base, p.active()))
                    .unwrap_or_else(|e| {
                        self.records_cache.cache_error = e.to_owned();
                        None
                    });
                if !valid(p, epoch) {
                    return Err(PROFILE);
                }
                Ok(self.records_cache.summary(false, snapshot.as_ref()))
            }
            "cache.restore" => {
                if sim {
                    return Err(ERR_SIM_CACHE_RESTORE);
                }
                if self.relais_live.busy() || self.journal.active() || self.archives.busy() {
                    return Err("Terminez l’activité en cours avant de changer de relevé.");
                }
                if let Err(e) = self.restore_snapshot() {
                    if e != ERR_NO_CACHE && e != PROFILE {
                        self.records_cache.cache_error = e.to_owned()
                    }
                    return Err(e);
                }
                Ok(self.current())
            }
            "cache.clear" => {
                if sim {
                    return Err(ERR_SIM_CACHE_CLEAR);
                }
                confirm_clear(a)?;
                if let Some(store) = Cache::automatic(&work::local(self.check)?, p.active(), false)?
                {
                    store.clear(|| valid(p, epoch))?;
                }
                if !valid(p, epoch) {
                    return Err(PROFILE);
                }
                // Keep the displayed snapshot and its basket. Only disk generations are cleared.
                self.records_cache.cache_error.clear();
                Ok(self.records_cache.summary(false, None))
            }
            _ => Err(UNAVAILABLE),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn source() -> LocalFileState {
        let table = read_list(
            "essai.csv",
            b"ID;Titre;X;Y;Z;Autre\n13;A;1;2;3;Nord\n14;B;1;2;3;Est\n15;C;1;2;3;Ouest",
        )
        .unwrap();
        let mut f = LocalFileState::new("source.csv".into(), table, false);
        f.fingerprint = Some(format!("file:{}", "f".repeat(64)));
        f.loaded_at = "1970-01-01T00:00:00+00:00".into();
        f.mapping =
            demo::correspondance::State::restored(&json!({"columnMappings":{"group":"Autre"}}))
                .unwrap();
        f
    }
    fn fixture() -> Snapshot {
        let f = source();
        Snapshot {
            name: f.name,
            table: f.table,
            saved: f.loaded_at.clone(),
            recovered: false,
            observation: Observation {
                browser: None,
                extracted: f.loaded_at,
                scope: f.fingerprint.unwrap(),
                missing: 0,
                hidden: false,
                interpretation: f.mapping.interpretation(),
            },
        }
    }
    #[test]
    fn original_640_six_cache_states() {
        let data: Value =
            serde_json::from_str(include_str!("../../../../../parity/cells-640.json")).unwrap();
        let mut state = State::default();
        let snapshot = fixture();
        let saved = Some(&snapshot);
        let mut observed = vec![
            state.summary(false, None),
            state.summary(false, saved),
            state.summary(true, saved),
        ];
        state.install(fixture(), || true).unwrap();
        observed.push(state.summary(false, saved));
        state.file.as_mut().unwrap().recovered = true;
        observed.push(state.summary(false, saved));
        observed.push(state.summary(false, None));
        assert_eq!(json!(observed), data["cache"]);
    }
    #[test]
    fn encrypted_file_cache_is_scoped_atomic_and_independent_from_the_display() {
        let dir = std::env::temp_dir().join(format!("glpi-obs-{}", team::guid().unwrap()));
        let role = Role::Tech;
        assert!(read(&dir, role).unwrap().is_none() && !dir.exists());
        let mut f = source();
        assert!(f.retain(&dir, Role::User, || true).is_err());
        f.test_mode = true;
        assert!(f.retain(&dir, role, || true).is_err() && !dir.exists());
        f.test_mode = false;
        f.retain(&dir, role, || true).unwrap();
        assert!(!dir.join("retained-files").exists());
        assert!(read(&dir, Role::Admin).unwrap().is_none());
        assert!(read(&dir, Role::User).is_err());
        let mut current = State::default();
        current.activate(source());
        let latest = || read(&dir, role).unwrap().unwrap();
        assert!(current.install(latest(), || false).is_err());
        assert!(!current.file.as_ref().unwrap().cached);
        let mut invalid = latest();
        invalid.observation.interpretation = json!({"dateCulture":"xx"});
        assert!(current.install(invalid, || true).is_err());
        assert!(!current.file.as_ref().unwrap().cached);
        f.name = "changed.csv".into();
        let count = std::cell::Cell::new(0);
        assert!(
            f.retain(&dir, role, || {
                count.set(count.get() + 1);
                count.get() < 3
            })
            .is_err()
        );
        assert_eq!(latest().name, "source.csv");
        current.install(latest(), || true).unwrap();
        let session = current.describe(home::session(7));
        assert_eq!(session["cachedSource"], true);
        assert_eq!(session["date"], "1970-01-01T00:00:00+00:00");
        assert_eq!(session["capabilities"]["ticketDetails"], false);
        assert!(
            current
                .check_operation("workplace.actions.execute")
                .is_err()
        );
        let cell = json!({"column":5,"revision":7});
        assert_eq!(
            current.grid("records.cell", &cell, &session, 7).unwrap()["role"],
            "group"
        );
        let basket = json!({"rows":[2,1],"revision":7});
        current
            .grid("records.basket", &basket, &session, 7)
            .unwrap();
        let cache = Cache::automatic(&dir, role, false).unwrap().unwrap();
        assert!(cache.clear(|| false).is_err());
        assert!(cache.snapshot().unwrap().is_some());
        cache.clear(|| true).unwrap();
        drop(cache);
        assert!(read(&dir, role).unwrap().is_none());
        assert_eq!(
            current
                .grid("records.basket", &json!({}), &session, 7)
                .unwrap()["rows"],
            json!([1, 2])
        );
        assert_eq!(
            current.grid("records.cell", &cell, &session, 7).unwrap()["raw"],
            "Nord"
        );
        std::fs::remove_dir_all(dir).unwrap();
    }
    #[test]
    fn browsercache_640_encrypted_snapshot_reopens_without_a_controller() {
        let evidence: Value = serde_json::from_str(include_str!(
            "../../../../../parity/browsercache-session.json"
        ))
        .unwrap();
        for case in evidence.as_array().unwrap() {
            let role = Role::Tech;
            let dir =
                std::env::temp_dir().join(format!("glpi-browser-cache-{}", team::guid().unwrap()));
            let list = List::from_snapshot(
                ["ID", "Titre", "Statut", "Autre ID", "Autre titre"]
                    .iter()
                    .map(|s| s.to_string())
                    .collect(),
                vec![
                    [
                        "42",
                        "Observation A",
                        "Nouveau",
                        "84",
                        "Autre interprétation",
                    ]
                    .iter()
                    .map(|s| s.to_string())
                    .collect(),
                ],
            )
            .unwrap();
            let mut active = State::default();
            active
                .install_displayed(
                    "https://cache.invalid/desk/",
                    list,
                    "a".repeat(64),
                    "b".repeat(32),
                    None,
                    role,
                )
                .unwrap();
            let total = if case["complete"] == true { 1 } else { 3 };
            if total > 1 {
                active.mark_single_page(total).unwrap()
            }
            let file = active.file.as_mut().unwrap();
            file.loaded_at = "2026-10-22T09:00:00+00:00".into();
            let mut restored = State::default();
            let calls = case["calls"].as_array().unwrap();
            assert_eq!(calls.len(), 8);
            for (i, c) in calls.iter().enumerate() {
                if i == 1 {
                    assert!(file.retain_browser(&dir, Role::User, || true).is_err());
                    assert!(file.retain_browser(&dir, role, || false).is_err());
                    file.retain_browser(&dir, role, || true).unwrap();
                    assert!(read(&dir, Role::Admin).unwrap().is_none());
                    file.browser = Some("https://cache.invalid/desk/?filter=discard".into());
                    assert!(file.retain_browser(&dir, role, || true).is_err());
                }
                let snapshot = read(&dir, role).unwrap();
                let result = match c["op"].as_str().unwrap() {
                    "cache.state" => Ok(restored.summary(false, snapshot.as_ref())),
                    "cache.clear" if i == 4 => {
                        confirm_clear(&json!({"confirmed":false})).map(|_| Value::Null)
                    }
                    "cache.clear" => {
                        confirm_clear(&json!({"confirmed":true})).unwrap();
                        Cache::automatic(&dir, role, false)
                            .unwrap()
                            .unwrap()
                            .clear(|| true)
                            .unwrap();
                        Ok(restored.summary(false, None))
                    }
                    "cache.restore" => snapshot.ok_or(ERR_NO_CACHE).and_then(|saved| {
                        restored.install(saved, || true)?;
                        assert!(!restored.live() && restored.restored_file());
                        assert_eq!(restored.check_operation("library.capture"), Err(OFFLINE));
                        let session = restored.describe(home::session(2));
                        let mut out = json!({});
                        for k in [
                            "loaded",
                            "cachedSource",
                            "title",
                            "source",
                            "installation",
                            "fileName",
                            "fileSource",
                            "historical",
                            "rows",
                            "columns",
                            "complete",
                            "expectedTotal",
                            "cachedRecovered",
                        ] {
                            out[k] = session[k].clone();
                        }
                        out["sourceKind"] = session["provenance"]["sourceKind"].clone();
                        out["automaticCollection"] =
                            session["capabilities"]["automaticCollection"].clone();
                        Ok(out)
                    }),
                    _ => panic!("unknown cache operation"),
                };
                assert_eq!(
                    result.as_ref().err().copied().unwrap_or(""),
                    c["error"],
                    "step {i}"
                );
                let mut value = result.unwrap_or(Value::Null);
                if let Some(saved) = value["savedAt"].as_str() {
                    chrono::DateTime::parse_from_rfc3339(saved).unwrap();
                    value["savedAt"] = json!("observed");
                }
                assert_eq!(value, c["result"], "step {i}");
            }
            assert!(restored.restored_file() && read(&dir, role).unwrap().is_none());
            std::fs::remove_dir_all(dir).unwrap();
        }
    }
}
