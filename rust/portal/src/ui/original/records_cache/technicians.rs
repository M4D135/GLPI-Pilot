//! The original technician workspace uses the current installation's local
//! preferences, independently of any dispatch scenario or GLPI assignments.
use super::*;
use crate::{harvest::dispatch::Book, workspace::Store};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "workplace.technicians.get",
    "workplace.technicians.rows",
    "workplace.technicians.preference",
    "workplace.technicians.save",
];
const SAVE: &str = "workplace.technicians.save";
const CHANGED: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
fn key() -> String {
    crate::hash("original.technicians.preferences.v1")
}

fn execute(
    store: &Store,
    context: &workload::Context<'_>,
    role: Role,
    op: &str,
    a: &Value,
    valid: impl Fn() -> Local<()>,
) -> Local<Value> {
    valid()?;
    let before = store.dispatch(role, &key())?;
    let mut next = before.clone();
    let result = context.request(role, op, a, &mut next)?;
    if op == SAVE {
        store.save_dispatch_checked(role, &before, next, valid)?;
    } else {
        valid()?;
    }
    Ok(result)
}
impl Host {
    pub(in crate::ui::original) fn technicians(
        &mut self,
        web: &Original,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        let valid = || {
            if role == Role::User
                || epoch != policy::generation()
                || profile != policy::profile()
                || policy::blocked()
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        valid()?;
        if self.demo.is_some()
            || self.archives.busy()
            || self.pending.is_some()
            || self.relais_live.busy()
            || self.journal.active()
        {
            return Err(CHANGED);
        }
        let session = self.current();
        let file = self.records_cache.file.as_ref();
        let data = file.map(|f| f.workload_source(&session)).transpose()?;
        let settings = &self.settings.value;
        let identity = file.map_or_else(
            || {
                settings["dashboard"]["personalTechnician"]
                    .as_str()
                    .unwrap_or_default()
            },
            |f| f.calendar_person(settings),
        );
        let ctx = workload::Context {
            data: data.as_ref(),
            extracted_at: file.map_or("", LocalFileState::workload_date),
            today: demo::now()?.date(),
            identity,
            revision: self.revision,
        };
        let answer = if self.records_cache.testing() {
            // The test workbook cannot inspect or replace the real preferences.
            let mut draft = file
                .and_then(|f| f.simulated_technicians.clone())
                .unwrap_or_else(|| Book::new(&key()));
            let result = ctx.request(role, op, a, &mut draft)?;
            valid()?;
            if op == SAVE {
                self.records_cache
                    .file
                    .as_mut()
                    .ok_or(CHANGED)?
                    .simulated_technicians = Some(draft);
            }
            result
        } else {
            let base = work::local(self.check)?;
            let _guard = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            if archives::read(&base)? != self.archives.source {
                return Err(CHANGED);
            }
            let store = people::active_store(settings, self.check, role)?;
            execute(&store, &ctx, role, op, a, valid)?
        };
        if op == SAVE {
            let _ = event(web, "technicians.changed", json!({"key":answer["key"]}));
        }
        Ok(answer)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn encrypted_preference_is_installation_bound_and_stops_before_publish_on_revocation() {
        let base = std::env::temp_dir().join(format!("glpi-workload-{}", team::guid().unwrap()));
        std::fs::create_dir(&base).unwrap();
        let role = Role::Tech;
        let ctx = workload::Context {
            data: None,
            extracted_at: "",
            today: "2026-10-22".parse().unwrap(),
            identity: "",
            revision: 9,
        };
        let site = "https://workload.example/";
        let query = json!({"technicianKey":"Rappel"});
        let change =
            json!({"technicianKey":"Rappel","preference":{"favorite":true,"activeTarget":4}});
        let lookup = |installation: &str| {
            let store = Store::open(&base, installation, role).unwrap();
            execute(
                &store,
                &ctx,
                role,
                "workplace.technicians.preference",
                &query,
                || Ok(()),
            )
            .unwrap()
        };
        let empty = lookup(site);
        let saved = {
            let store = Store::open(&base, site, role).unwrap();
            let step = std::cell::Cell::new(0);
            let result = execute(&store, &ctx, role, SAVE, &change, || {
                step.set(step.get() + 1);
                if step.get() == 1 {
                    Ok(())
                } else {
                    Err(PROFILE)
                }
            });
            assert_eq!(result, Err(PROFILE));
            assert_eq!(store.dispatch(role, &key()).unwrap().revision, 0);
            execute(&store, &ctx, role, SAVE, &change, || Ok(())).unwrap()
        };
        assert_eq!(saved["preference"]["activeTarget"], 4);
        assert_eq!(saved["preference"]["favorite"], true);
        assert_eq!(lookup(site), saved);
        assert_eq!(lookup("https://elsewhere.example/"), empty);
        {
            let store = Store::open(&base, site, role).unwrap();
            execute(
                &store,
                &ctx,
                role,
                SAVE,
                &json!({"technicianKey":"Rappel","preference":{}}),
                || Ok(()),
            )
            .unwrap();
        }
        assert_eq!(lookup(site), empty);
        std::fs::remove_dir_all(&base).unwrap();
    }
}
