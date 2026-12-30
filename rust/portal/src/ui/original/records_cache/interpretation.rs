//! The nine fields editable in the original column editor follow the selected GLPI
//! installation. A local file or a simulation must never change this profile.
use super::history::Store;
use super::*;
use demo::correspondance::{State as Mapping, Target};

const CHANGED: &str = "La source ou ses correspondances ont changé. Actualisez cet écran.";
fn key(settings: &Value) -> Local<String> {
    let identity = if settings["portalUrl"] == "" {
        "unconfigured".to_owned()
    } else {
        archives::site(settings)?
    };
    let id = settings["activeSourceId"].as_str().unwrap_or("");
    Ok(crate::hash(format!("interpretation-v1|{identity}|{id}")))
}
fn profile_matches(settings: &Value, source: &str) -> bool {
    if !archives::site(settings).is_ok_and(|s| s == source.trim_end_matches('/')) {
        return false;
    }
    let Some(id) = settings["activeSourceId"]
        .as_str()
        .filter(|s| !s.is_empty())
    else {
        return true;
    };
    let mut profiles = settings["sources"]
        .as_array()
        .into_iter()
        .flatten()
        .filter(|p| p["id"] == id);
    profiles.next().is_some_and(|p| {
        archives::site(&json!({"portalUrl":p["url"]}))
            .is_ok_and(|s| s == source.trim_end_matches('/'))
    }) && profiles.next().is_none()
}
fn target(file: Option<&LocalFileState>, settings: &Value) -> Target {
    let Some(f) = file else {
        return Target::Current;
    };
    if f.cached {
        return Target::Archive;
    }
    let Some(home) = f.browser.as_deref() else {
        return Target::Local;
    };
    // Only the two-pass reader can install this source. Unknown context, an
    // unverified scope or a different active profile cannot write a mapping.
    if f.fingerprint.as_ref().is_some_and(|s| !s.is_empty()) && profile_matches(settings, home) {
        Target::Current
    } else {
        Target::Unavailable
    }
}
fn merge(dashboard: &mut Value, mapping: &Mapping) -> Local<()> {
    let dict = dashboard.as_object_mut().ok_or(CHANGED)?;
    dict.extend(mapping.interpretation().as_object().ok_or(CHANGED)?.clone());
    Ok(())
}
fn apply_active(settings: &mut Value, mapping: &Mapping) -> Local<()> {
    merge(&mut settings["dashboard"], mapping)?;
    if let Some(id) = settings["activeSourceId"]
        .as_str()
        .filter(|s| !s.is_empty())
        .map(str::to_owned)
    {
        let home = archives::site(settings)?;
        if !profile_matches(settings, &home) {
            return Err(CHANGED);
        }
        let dashboard = settings["dashboard"].clone();
        let p = settings["sources"]
            .as_array_mut()
            .and_then(|l| l.iter_mut().find(|p| p["id"] == id))
            .ok_or(CHANGED)?;
        p["interpretation"] = dashboard;
    }
    Ok(())
}

pub(in crate::ui::original) fn load_active(
    settings: &mut Value,
    check: bool,
    role: Role,
) -> Local<()> {
    if role == Role::User {
        return Ok(());
    }
    let base = work::local(check)?;
    let store = Store::new(&base, role, || {
        !policy::blocked() && policy::profile().active() == role
    })?;
    let mapping = store.change(&key(settings)?, |prev: Option<Value>| {
        Ok((
            prev.as_ref()
                .map(Mapping::restored)
                .transpose()?
                .unwrap_or_default(),
            None::<Value>,
        ))
    })?;
    apply_active(settings, &mapping)
}

fn save_active(store: &Store<impl Fn() -> bool>, settings: &Value, next: &Mapping) -> Local<Value> {
    let mut updated = settings.clone();
    apply_active(&mut updated, next)?;
    let old = Mapping::restored(&settings["dashboard"])?.interpretation();
    store.change(&key(settings)?, |prev: Option<Value>| {
        if prev.unwrap_or_else(|| Mapping::default().interpretation()) != old {
            return Err(CHANGED);
        }
        Ok((updated, Some(next.interpretation())))
    })
}

impl LocalFileState {
    fn set_interpretation(&mut self, mapping: Mapping) {
        self.mapping = mapping;
        self.boards = Default::default();
        self.instance = None;
        if let Some(settings) = &mut self.settings
            && let Some(obj) = settings["dashboard"].as_object_mut()
            && let Value::Object(data) = self.mapping.interpretation()
        {
            obj.extend(data);
        }
    }
}

impl Host {
    pub(in crate::ui::original) fn mapping_request(
        &mut self,
        web: &Original,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User {
            return Err(PROFILE);
        }
        if let Some(sim) = self.demo.as_mut() {
            let result = sim.correspondance(op, a, self.revision)?;
            if op == "mapping.save" {
                self.revision += 1
            }
            return Ok(result);
        }
        let epoch = policy::generation();
        let file = self.records_cache.file.as_ref();
        let dest = target(file, &self.settings.value);
        let mut mapping = match file {
            Some(f) => f.mapping.clone(),
            None => Mapping::restored(&self.settings.value["dashboard"])?,
        };
        let mut result = mapping.answer(
            file.map(|f| &f.table),
            file.map(|f| f.loaded_at.as_str()),
            dest,
            op,
            a,
            self.revision,
        )?;
        if op != "mapping.preview" {
            let settings = file.map_or(&self.settings.value, |f| f.settings(&self.settings.value));
            let mut dashboard = settings["dashboard"].clone();
            merge(&mut dashboard, &mapping)?;
            result["settings"] = dashboard;
        }
        if op != "mapping.save" {
            return Ok(result);
        }
        if self.relais_live.busy() || self.archives.busy() || self.pending.is_some() {
            return Err(CHANGED);
        }
        let profile = self.profile;
        let valid = || {
            !policy::blocked()
                && policy::generation() == epoch
                && policy::profile() == profile
                && web.local_source().is_some()
        };
        if !valid() {
            return Err(PROFILE);
        }
        if dest == Target::Current {
            self.check_live_grid(web)?;
            let base = work::local(self.check)?;
            let _guard = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            let store = Store::new(&base, role, || {
                valid() && archives::read(&base).is_ok_and(|s| s == self.archives.source)
            })?;
            self.settings.value = save_active(&store, &self.settings.value, &mapping)?;
        }
        if let Some(f) = self.records_cache.file.as_mut() {
            f.set_interpretation(mapping)
        }
        self.revision += 1;
        self.remap_grid();
        self.feedback = None;
        self.proposed = None;
        self.memory_review = None;
        if dest == Target::Local {
            self.remember_import(epoch)?
        }
        Ok(result)
    }
}

impl State {
    pub(in crate::ui::original) fn apply_mapping(&mut self, mapping: Mapping) {
        if let Some(file) = &mut self.file
            && !file.workbook_profile
            && !file.cached
        {
            file.set_interpretation(mapping)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const HOME: &str = "https://session-glpi.test/glpi";
    fn setup() -> Value {
        let mut settings = preferences::defaults();
        settings["portalUrl"] = json!(HOME);
        settings["activeSourceId"] = json!("a");
        settings["sources"] =
            json!([{"id":"a","url":HOME},{"id":"b","url":"https://other.invalid/glpi"}]);
        settings
    }
    fn source(kind: &str) -> Option<LocalFileState> {
        if kind == "none" {
            return None;
        }
        let mut table = List::from_snapshot(
            [
                "ID",
                "Titre",
                "Statut",
                "Autre ID",
                "Autre titre",
                "Créé le",
                "Intervenants",
                "Note",
            ]
            .map(String::from)
            .to_vec(),
            (0..7)
                .map(|i| {
                    vec![
                        (42 + i).to_string(),
                        "Observation".into(),
                        "Nouveau".into(),
                        "84".into(),
                        "Alternative".into(),
                        if i == 1 {
                            "inconnue"
                        } else {
                            "2026-03-19T23:10:00Z"
                        }
                        .into(),
                        "A;B|C".into(),
                        "4,5".into(),
                    ]
                })
                .collect(),
        )
        .unwrap();
        table.clear();
        let mut file = LocalFileState::new("tickets".into(), table, false);
        file.loaded_at = "2026-10-22T11:00:00+02:00".into();
        if kind != "file" {
            file.browser = Some(
                if kind == "other" {
                    "https://other.invalid/glpi"
                } else {
                    HOME
                }
                .into(),
            );
            file.fingerprint = match kind {
                "scope" => None,
                "unknown" => Some(String::new()),
                _ => Some("verified".into()),
            };
        }
        Some(file)
    }
    #[test]
    fn mapping_session_640_projection_targets_rights_revision_and_events() {
        let fixture: Value =
            serde_json::from_str(include_str!("../../../../../parity/mapping-session.json"))
                .unwrap();
        let candidate = json!({"columnMappings":{"id":"Autre ID","title":"Autre titre","status":"Statut","created":"Créé le","assignee":"Intervenants","satisfaction":"Note"},
        "staleDays":3,"dueSoonHours":72,"valueDictionaries":{"status":{"Nouveau":"Ouvert"}}});
        for case in fixture.as_array().unwrap() {
            let name = case["source"].as_str().unwrap();
            let file = source(name);
            let mut profile = setup();
            let mut mapping = Mapping::restored(
                &json!({"columnMappings":{"id":"ID","title":"Titre","status":"Statut"}}),
            )
            .unwrap();
            apply_active(&mut profile, &mapping).unwrap();
            let mut rev = 2;
            for step in case["calls"].as_array().unwrap() {
                let op = format!("mapping.{}", step["op"].as_str().unwrap());
                let dest = target(file.as_ref(), &profile);
                let a = json!({"settings":candidate,"revision":if step["stale"]==true {rev-1}else{rev}});
                let mut events = vec![];
                let result = mapping.answer(
                    file.as_ref().map(|f| &f.table),
                    file.as_ref().map(|f| f.loaded_at.as_str()),
                    dest,
                    &op,
                    &a,
                    rev,
                );
                if let Ok(mut response) = result {
                    assert_eq!(step["error"], "");
                    if op == "mapping.save" {
                        rev += 1;
                        events.push("session.changed");
                        if dest == Target::Current {
                            apply_active(&mut profile, &mapping).unwrap();
                            events.push("settings.changed");
                        }
                    }
                    if response.is_object() {
                        assert_eq!(response["revision"], rev);
                        response["revision"] = json!(rev - 2);
                        for (k, v) in response.as_object().unwrap() {
                            assert_eq!(*v, step["response"][k], "{name} {op} {k}");
                        }
                    }
                    assert_eq!(response, step["response"], "{name} {op}");
                } else {
                    assert_eq!(result.unwrap_err(), step["error"], "{name} {op}")
                }
                assert_eq!(json!(events), step["events"]);
                assert_eq!(rev - 2, step["delta"]);
                assert_eq!(
                    profile["dashboard"]["columnMappings"]["title"],
                    step["saved"]
                );
                assert_eq!(
                    profile["sources"][0]["interpretation"]["columnMappings"]["title"],
                    step["profile"]
                );
                assert!(profile["sources"][1].get("interpretation").is_none());
            }
        }
    }

    #[test]
    fn encrypted_interpretation_refuses_rollback_and_cannot_cross_installations_or_profiles() {
        let base = std::env::temp_dir().join(format!("glpi-mapping-{}", team::guid().unwrap()));
        let mut settings = setup();
        let next = Mapping::restored(&json!({"columnMappings":{"title":"Confidentiel"}})).unwrap();
        let store = Store::new(&base, Role::Tech, || true).unwrap();
        let first = save_active(&store, &settings, &next).unwrap();
        assert_eq!(
            first["dashboard"]["columnMappings"]["title"],
            "Confidentiel"
        );
        assert_eq!(
            first["dashboard"]["layout"],
            settings["dashboard"]["layout"]
        );
        assert_eq!(
            save_active(&store, &settings, &Mapping::default()).unwrap_err(),
            CHANGED
        );
        let read = |s: &Value, role| {
            Store::new(&base, role, || true)
                .unwrap()
                .change(&key(s).unwrap(), |prev: Option<Value>| {
                    Ok((prev, None::<Value>))
                })
                .unwrap()
        };
        assert_eq!(read(&settings, Role::Tech), Some(next.interpretation()));
        assert!(read(&settings, Role::Admin).is_none());
        assert!(Store::new(&base, Role::User, || true).is_err());
        settings["portalUrl"] = json!("https://other.invalid/glpi");
        assert!(read(&settings, Role::Tech).is_none());
        assert!(save_active(&store, &settings, &next).is_err());
        let mut file = source("file").unwrap();
        file.cached = true;
        let dest = target(Some(&file), &settings);
        assert!(dest == Target::Archive);
        let mut m = Mapping::default();
        assert!(
            m.answer(
                Some(&file.table),
                None,
                dest,
                "mapping.save",
                &json!({"revision":1,"settings":next.interpretation()}),
                1
            )
            .is_err()
        );
        assert_eq!(m.interpretation(), Mapping::default().interpretation());
        std::fs::remove_dir_all(base).unwrap();
    }
}
