//! Same encrypted schedule as the native Sources panel. Reading or saving
//! settings is not a request to attach a browser, a share or a background task.
use super::*;
use crate::workspace::{
    automation::{Policy, now},
    sources::{self, Catalog, health::Binding},
};

const STALE: &str = "Les réglages ont changé. Rouvrez la page Programmation avant d’enregistrer.";
const INVALID: &str = "Les réglages de programmation ne sont pas valides.";
const OFF: (&str, &str) = ("off", "Aucun partage n’est activé sur ce poste.");
const PAUSED: &str =
    "La surveillance doit être lancée dans Sources GLPI avec une recherche vérifiée.";
const FILE: &str = "Suspendues : un fichier est affiché. Elles reprennent après une collecte GLPI.";

#[derive(Default)]
pub(super) struct Desk {
    seen: Option<Catalog>,
    next: Option<String>,
}
pub(super) fn hydrate(settings: &mut Value, check: bool, role: Role) {
    if check || role == Role::User {
        return;
    }
    match work::local(false).and_then(|root| sources::load(&root, role)) {
        Ok(catalog) => settings["automation"] = json!(catalog.automation),
        // Do not activate defaults or overwrite unreadable settings.
        Err(_) => settings["automation"]["collectOnStartup"] = json!(false),
    }
}
fn skipped(restoration: bool) -> Value {
    if restoration {
        return json!({"skipped":true,"reason":"restoration-pending","message":archives::recovery::HOLD});
    }
    json!({"skipped":true})
}
fn access(role: Role) -> Local<()> {
    if role == Role::User {
        Err(records_cache::personal::DENIED)
    } else {
        Ok(())
    }
}
fn merge(target: &mut Value, input: &Value) -> Local<()> {
    for (field, value) in input.as_object().ok_or(INVALID)? {
        *target.get_mut(field).ok_or(INVALID)? = value.clone();
    }
    Ok(())
}
// Fill missing fields only on the original WebView wire. A corrupt encrypted
// policy must still fail strict deserialization on disk.
fn parse(input: &Value) -> Local<Policy> {
    let mut defaults = json!(Policy::default());
    merge(&mut defaults, input)?;
    let steps = defaults["steps"].as_array_mut().ok_or(INVALID)?;
    if steps.len() <= 20 {
        for step in steps {
            let mut item =
                json!({"kind":"quality","condition":"always","minimumRows":0,"enabled":true});
            merge(&mut item, step)?;
            *step = item;
        }
    }
    serde_json::from_value::<Policy>(defaults)
        .map_err(|_| INVALID)?
        .normalize()
}
fn deadline(p: &Policy, stamp: i64) -> Local<String> {
    chrono::DateTime::<chrono::Utc>::from_timestamp(p.next(stamp)?, 0)
        .map(|d| d.to_rfc3339())
        .ok_or(INVALID)
}
#[derive(Clone, Copy)]
struct Services {
    sharing: (&'static str, &'static str),
    ready: bool,
    restoration: bool,
}
impl Default for Services {
    fn default() -> Self {
        Self {
            sharing: OFF,
            ready: false,
            restoration: false,
        }
    }
}
fn services(identity: bool, status: Services, pause: &str) -> Value {
    let line = |label: &str, (state, detail): (&str, &str)| json!({"label":label,"state":state,"detail":detail});
    json!([
        line(
            "Rappels",
            if identity {
                (
                    "active",
                    "Ils sont contrôlés tant que l’application est ouverte, même avec un relevé conservé ou pendant une collecte.",
                )
            } else {
                (
                    "attention",
                    "Choisissez votre identité dans le planning pour recevoir les rappels de vos interventions.",
                )
            }
        ),
        line("Partage", status.sharing),
        line(
            "Collectes programmées",
            if pause.is_empty() {
                ("off", "Aucune collecte programmée.")
            } else {
                ("attention", pause)
            }
        ),
        line(
            "Sauvegardes",
            if status.ready {
                (
                    "active",
                    "Vos interventions, notes et réglages sont copiés avant chaque nouvelle version.",
                )
            } else {
                (
                    "attention",
                    "La copie faite avant cette version est incomplète. Lancez-la depuis Bibliothèque, Réglages.",
                )
            }
        )
    ])
}
impl Desk {
    fn view(
        &mut self,
        catalog: &Catalog,
        identity: bool,
        file: bool,
        status: Services,
        health: &Value,
        alerts: &[String],
    ) -> Value {
        if self.seen.as_ref() != Some(catalog) {
            self.seen = Some(catalog.clone());
            self.next = None;
        }
        let pause = if !catalog.automation.scheduled_extraction {
            ""
        } else if status.restoration {
            archives::recovery::HOLD
        } else if file {
            FILE
        } else {
            PAUSED
        };
        let detail = if status.restoration {
            archives::recovery::HOLD
        } else {
            pause
        };
        let paused = !detail.is_empty();
        if status.restoration {
            self.next = None;
        }
        json!({"settings":catalog.automation,"next":self.next.as_ref().filter(|_|!paused),
               "suspended":paused,"suspensionReason":detail,"services":services(identity,status,pause),
               "health":health,"alerts":alerts})
    }
    fn save(
        &mut self,
        catalog: &Catalog,
        input: &Value,
        stamp: i64,
        install: impl FnOnce(&sources::Change) -> Local<()>,
    ) -> Local<Value> {
        if self.seen.as_ref() != Some(catalog) {
            return Err(STALE);
        }
        let settings = parse(input)?;
        let change = catalog.edit(8, &catalog.form(&settings)?, "")?;
        let next = deadline(&settings, stamp)?;
        let mut stored = catalog.clone();
        stored.automation = settings;
        stored.revision = stored.revision.checked_add(1).ok_or(STALE)?;
        install(&change)?;
        let reply = json!({"settings":stored.automation,"next":next});
        self.seen = Some(stored);
        self.next = Some(next);
        Ok(reply)
    }
}
impl Host {
    pub(super) fn routine_request(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        args: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        access(role)?;
        // This isolated renderer has no authenticated portal controller.
        // Never start a second collector alongside the native watch.
        if op == "automation.tick" {
            let pending = !self.check
                && !self.records_cache.testing()
                && self.demo.is_none()
                && !self.editing
                && !policy::blocked()
                && archives::recovery::Limits::read(&self.settings.value, &work::local(false)?)
                    .pending;
            if pending {
                self.routine.next = None;
            }
            return Ok(skipped(pending));
        }
        if self.check || self.records_cache.testing() || self.demo.is_some() {
            return Err(PROFILE);
        }
        let epoch = policy::generation();
        let profile = self.profile;
        let guard =
            || !policy::blocked() && policy::profile() == profile && policy::generation() == epoch;
        let base = work::local(false)?;
        let catalog = sources::load(&base, role)?;
        if op == "automation.save" {
            let reply = self.routine.save(&catalog, args, now(), |change| {
                if !guard() {
                    return Err(PROFILE);
                }
                if !web.confirming(id, || win.confirm(&change.prompt)) {
                    return Err(glpi_pilot::models::local::CANCELLED);
                }
                sources::save(&base, role, &catalog, change, guard)
            })?;
            self.settings.value["automation"] = reply["settings"].clone();
            return Ok(reply);
        }
        let operations = self.operations(false)?;
        let settings = &self.settings.value;
        let mut projection = json!({"sources":[]});
        let mut status = Services {
            restoration: archives::recovery::Limits::read(settings, &base).pending,
            ..Services::default()
        };
        if self.archives.source.is_some() {
            let url = archives::site(settings)?;
            let home = Site::parse(&url).ok_or(PROFILE)?;
            status.sharing = self.service_state(&base, &url, role)?;
            status.ready = admin_backup::version_ready(&base, &home, profile).unwrap_or(false);
            if let Some(binding) = Binding::read(&base, role, home.home(), settings)? {
                projection = binding.settings;
            } else {
                projection["sources"] = settings["sources"].clone();
            }
        }
        projection["automation"] = json!(catalog.automation);
        let alerts = records_cache::alerts::routine_health(&projection, &operations)?;
        if sources::load(&base, role)? != catalog || !guard() {
            return Err(STALE);
        }
        let identity = settings["dashboard"]["personalTechnician"]
            .as_str()
            .is_some_and(|s| !s.trim().is_empty());
        let reply = self.routine.view(
            &catalog,
            identity,
            self.records_cache.restored_file(),
            status,
            &operations["health"],
            &alerts,
        );
        self.settings.value["automation"] = reply["settings"].clone();
        Ok(reply)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::PathBuf;
    struct Temp(PathBuf);
    impl Temp {
        fn new() -> Self {
            let path = std::env::temp_dir().join(format!(
                "glpi-routine-{}-{:?}-{}",
                std::process::id(),
                std::thread::current().id(),
                now()
            ));
            std::fs::create_dir(&path).unwrap();
            Self(path)
        }
    }
    impl Drop for Temp {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }
    fn observations(phase: u64) -> Value {
        if phase == 0 {
            return json!([]);
        }
        let at = phase.min(4);
        let last = if at == 4 { 4 } else { 1 };
        json!([{"sourceId":"11111111111111111111111111111111","name":"Source A",
          "lastSuccess":format!("2021-01-01T09:0{last}:00+00:00"),"lastAttempt":format!("2021-01-01T09:0{at}:00+00:00"),
          "lastError":if at==last {""}else{"Relevé incomplet"},"consecutiveFailures":at-last}])
    }
    #[test]
    fn routinedesk_640_get_save_and_refusals_do_not_replace_the_previous_policy() {
        let fixture: Value = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/routinedesk-session.json"
        )))
        .unwrap();
        let calls = fixture["calls"].as_array().unwrap();
        assert_eq!(calls.len(), 29);
        let mut desk = Desk::default();
        let temp = Temp::new();
        let when = 1_800_000_000;
        for (i, c) in calls.iter().enumerate() {
            let role = Role::parse(c["role"].as_str().unwrap()).unwrap();
            let phase = c["phase"].as_u64().unwrap();
            let catalog = sources::load(&temp.0, Role::Tech).unwrap();
            let op = c["op"].as_str().unwrap();
            let result=access(role).and_then(|_|match op{
                "automation.get"=>{
                    let health=observations(phase);
                    let settings=json!({"sources":[{"name":"Source A","id":"11111111111111111111111111111111","includedInCampaign":true}],"automation":catalog.automation});
                    let messages=records_cache::alerts::routine_health(&settings,&json!({"health":health}))?;
                    Ok(desk.view(&catalog,phase==5,false,Services::default(),&health,&messages))
                }
                "automation.save"=>desk.save(&catalog,&c["input"],when,|change|sources::save(&temp.0,role,&catalog,change,||true)),
                "automation.tick" if !catalog.automation.scheduled_extraction=>Ok(skipped(false)),
                _=>panic!("Unexpected operation"),
            });
            let after = sources::load(&temp.0, Role::Tech).unwrap();
            assert_eq!(json!(after.automation), c["after"], "{i}");
            match result {
                Err(e) => {
                    assert_eq!(e, c["error"].as_str().unwrap(), "{i}");
                    assert!(catalog == after);
                }
                Ok(mut v) => {
                    assert_eq!(c["error"], "");
                    if let Some(t) = v["next"].as_str() {
                        assert_eq!(t, deadline(&after.automation, when).unwrap());
                        v["next"] = json!(true);
                    }
                    let mut expected = c["result"].clone();
                    if phase == 3 {
                        // Fixture records a UTC offset. On the workstation the
                        // same instant is displayed using the Windows zone.
                        let utc = chrono::DateTime::parse_from_rfc3339("2021-01-01T09:03:00+00:00")
                            .unwrap();
                        let label = crate::schedule::local_time(utc.timestamp())
                            .unwrap()
                            .format("%d/%m %H:%M")
                            .to_string();
                        expected["alerts"][0] = json!(
                            expected["alerts"][0]
                                .as_str()
                                .unwrap()
                                .replace("01/01 09:03", &label)
                        );
                    }
                    assert_eq!(v, expected, "{i}");
                }
            }
        }
    }
    #[test]
    fn collectionlimits_640_suspends_timer_even_without_a_schedule() {
        let fixture: Value = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/collectionlimits-session.json"
        )))
        .unwrap();
        let mut desk = Desk::default();
        let mut catalog = Catalog::default();
        catalog.automation.scheduled_extraction = false;
        for row in fixture["calls"].as_array().unwrap() {
            let restoration = row["startupBlocked"].as_bool().unwrap();
            let status = Services {
                restoration,
                ..Services::default()
            };
            let view = desk.view(&catalog, false, false, status, &json!([]), &[]);
            assert_eq!(view["suspended"], row["suspended"]);
            assert_eq!(view["services"][2]["state"], "off");
            let tick = skipped(restoration);
            assert_eq!(tick["reason"], row["tickReason"]);
            if restoration {
                assert_eq!(view["suspensionReason"], archives::recovery::HOLD);
                assert_eq!(tick["message"], view["suspensionReason"]);
                assert_eq!(tick["skipped"], true);
                assert!(view["next"].is_null());
            }
        }
        catalog.automation.scheduled_extraction = true;
        let view = desk.view(
            &catalog,
            false,
            true,
            Services {
                restoration: true,
                ..Services::default()
            },
            &json!([]),
            &[],
        );
        assert_eq!(view["services"][2]["state"], "attention");
        assert_eq!(view["services"][2]["detail"], archives::recovery::HOLD);
    }
    #[test]
    fn routinedesk_conflicts_cancel_and_unverified_sources_never_activate_a_collection() {
        let mut desk = Desk::default();
        let mut catalog = Catalog::default();
        let input = json!({"scheduledExtraction":true,"intervalMinutes":13});
        let when = 1_800_000_000;
        assert_eq!(desk.save(&catalog, &input, when, |_| panic!()), Err(STALE));
        desk.view(&catalog, false, false, Services::default(), &json!([]), &[]);
        assert_eq!(
            desk.save(&catalog, &input, when, |_| Err("annulé")),
            Err("annulé")
        );
        assert!(desk.next.is_none());
        catalog.revision += 1;
        assert_eq!(desk.save(&catalog, &input, when, |_| panic!()), Err(STALE));
        catalog.automation = parse(&input).unwrap();
        for (file, reason) in [(true, FILE), (false, PAUSED)] {
            let view = desk.view(&catalog, false, file, Services::default(), &json!([]), &[]);
            assert_eq!(view["suspended"], true);
            assert_eq!(view["suspensionReason"], reason);
            assert_eq!(view["next"], Value::Null);
            assert_eq!(view["services"][2]["state"], "attention");
        }
        assert!(parse(&json!({"revision":2})).is_err());
        let services = services(
            true,
            Services {
                sharing: ("active", "En cours"),
                ready: true,
                restoration: false,
            },
            "",
        );
        assert_eq!(services[1]["state"], "active");
        assert_eq!(services[3]["state"], "active");
    }
}
