//! Same user-scoped, selected catalogue entry as the reader's limits.
//! This is an internal view only. It never writes to the catalogue, changes
//! the active source or repairs missing IDs by matching display names.
use super::*;
use serde_json::{Value, json};

pub(crate) struct Binding {
    revision: u64,
    pub(crate) settings: Value,
}
impl Binding {
    pub(crate) fn read(
        root: &Path,
        role: Role,
        installation: &str,
        settings: &Value,
    ) -> Result<Option<Self>> {
        require(role, false)?;
        if settings["activeSourceId"] != ""
            || !settings["sources"].as_array().is_some_and(Vec::is_empty)
        {
            return Ok(None);
        }
        let Some(portal) = settings["portalUrl"].as_str() else {
            return Ok(None);
        };
        let trimmed = portal.strip_suffix("/front/ticket.php").unwrap_or(portal);
        if portal.trim() != portal || !home(trimmed).is_ok_and(|value| value == installation) {
            return Ok(None);
        }
        let catalog = load(root, role)?;
        if catalog.selected.is_empty() || catalog.limits(installation).is_none() {
            return Ok(None);
        }
        let selected = catalog.source(&catalog.selected)?;
        let policy = serde_json::to_value(&catalog.automation).map_err(|_| INVALID_SOURCE)?;
        let projection = json!({
            "portalUrl":portal,"activeSourceId":selected.id,
            "sources":[{"id":selected.id,"name":selected.name,"url":portal,"includedInCampaign":selected.included}],
            "automation":{"freshnessHours":policy["freshnessHours"],"failureAlertThreshold":policy["failureAlertThreshold"]}
        });
        Ok(Some(Self {
            revision: catalog.revision,
            settings: projection,
        }))
    }
    pub(crate) fn verify(&self, root: &Path, role: Role, installation: &str) -> Result<()> {
        let catalog = load(root, role)?;
        if catalog.revision != self.revision
            || self.settings["activeSourceId"] != catalog.selected
            || catalog.limits(installation).is_none()
        {
            return Err(CHANGED);
        }
        Ok(())
    }
    pub(crate) fn guard(
        &self,
        root: &Path,
        role: Role,
        installation: &str,
    ) -> Result<std::fs::File> {
        require(role, false)?;
        let lock = team::exclusive(&root.join("sources.lock"))?;
        self.verify(root, role, installation)?;
        Ok(lock)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::workspace::operations::{
        Log, State,
        desktop::{Source as Recorded, Trace},
    };
    const SITE: &str = "https://health.invalid/glpi/";
    struct Disk(std::path::PathBuf);
    impl Drop for Disk {
        fn drop(&mut self) {
            let _ = std::fs::remove_dir_all(&self.0);
        }
    }
    #[test]
    fn alertdesk_selected_source_id_survives_log_restart_but_never_crosses_profiles_or_sites() {
        let path = std::env::temp_dir().join(format!("glpi-alert-link-{}", team::guid().unwrap()));
        std::fs::create_dir(&path).unwrap();
        let private = Disk(path);
        let root = &private.0;
        let mut settings = json!({"portalUrl":SITE,"sources":[],"activeSourceId":""});
        assert!(Binding::read(root, Role::User, SITE, &settings).is_err());
        assert!(
            Binding::read(root, Role::Tech, SITE, &settings)
                .unwrap()
                .is_none()
        );
        let empty = load(root, Role::Tech).unwrap();
        let capture = empty.edit(2, "0;;Source exemple", SITE).unwrap();
        save(root, Role::Tech, &empty, &capture, || true).unwrap();
        let first = Binding::read(root, Role::Tech, SITE, &settings)
            .unwrap()
            .unwrap();
        assert_eq!(first.settings["sources"][0]["name"], "Source exemple");
        assert_eq!(first.settings["automation"]["freshnessHours"], 24);
        assert!(first.verify(root, Role::User, SITE).is_err());
        assert!(
            first
                .verify(root, Role::Tech, "https://health.invalid/other/")
                .is_err()
        );
        let source = Recorded::checked(SITE, &first.settings).unwrap();
        let mut jobs = Log::open(root, SITE, Role::Tech).unwrap();
        jobs.start_desktop(&source).unwrap();
        let lock = first.guard(root, Role::Tech, SITE).unwrap();
        jobs.finish_desktop(&source, State::Review, Some(3))
            .unwrap();
        drop(lock);
        let view = Log::open(root, SITE, Role::Tech)
            .unwrap()
            .snapshot(&Trace::default());
        let entry = &view["health"][0];
        assert_eq!(entry["sourceId"], first.settings["activeSourceId"]);
        assert_eq!(entry["consecutiveFailures"], 1);
        assert!(entry["lastSuccess"].is_null());
        for raw in [
            "https://health.invalid/other/",
            "https://else.invalid/glpi/",
            "https://health.invalid/glpi/?id=8",
            "https://health.invalid/glpi/front/ticket.php?search=1",
        ] {
            settings["portalUrl"] = raw.into();
            assert!(
                Binding::read(root, Role::Tech, SITE, &settings)
                    .unwrap()
                    .is_none()
            );
        }
        settings["portalUrl"] = format!("{SITE}front/ticket.php").into();
        assert!(
            Binding::read(root, Role::Tech, SITE, &settings)
                .unwrap()
                .is_some()
        );
        settings["activeSourceId"] = "different".into();
        assert!(
            Binding::read(root, Role::Tech, SITE, &settings)
                .unwrap()
                .is_none()
        );
        settings["activeSourceId"] = "".into();
        settings["sources"] = json!([{"id":"other","name":"Source exemple","url":SITE}]);
        assert!(
            Binding::read(root, Role::Tech, SITE, &settings)
                .unwrap()
                .is_none()
        );
        settings["sources"] = json!([]);
        let old = load(root, Role::Tech).unwrap();
        let other = old.edit(2, "1;;Source exemple", SITE).unwrap();
        save(root, Role::Tech, &old, &other, || true).unwrap();
        let second = Binding::read(root, Role::Tech, SITE, &settings)
            .unwrap()
            .unwrap();
        assert_ne!(second.settings["activeSourceId"], entry["sourceId"]);
        assert!(first.guard(root, Role::Tech, SITE).is_err());
        assert!(second.guard(root, Role::Tech, SITE).is_ok());
    }
}
