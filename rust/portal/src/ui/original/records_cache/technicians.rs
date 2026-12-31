//! The original technician workspace uses the current installation's local
//! preferences, independently of any dispatch scenario or GLPI assignments.
use super::*;
use crate::{harvest::dispatch::Book, workspace::Store};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "workplace.planning.save",
    "workplace.planning.get",
    "workplace.planning.assign",
    "workplace.planning.remove",
    "workplace.planning.recommend",
    "workplace.planning.export",
    "workplace.planning.handover",
    "workplace.technicians.get",
    "workplace.technicians.rows",
    "workplace.technicians.preference",
    "workplace.technicians.save",
    "workplace.technicians.me",
    "workplace.technicians.export",
    "workplace.technicians.coverage",
    "workplace.technicians.relief",
];
const SAVE: &str = "workplace.technicians.save";
const CHANGED: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
pub(in crate::ui::original) fn key() -> String {
    crate::hash("original.technicians.preferences.v1")
}

impl Store {
    pub(in crate::ui::original) fn calendar_directory(
        &self,
        role: Role,
        file: Option<&LocalFileState>,
    ) -> Local<crate::harvest::dispatch::calendar::Directory> {
        let mut directory = self.dispatch(role, &key())?.calendar_directory();
        if let Some(f) = file
            && let Some(&col) = f.mapping.indices(&f.table.headers).get("assignee")
        {
            for row in f.table.rows() {
                let Some(raw) = row.get(col) else { continue };
                for label in f.mapping.names("assignee", raw.trim()) {
                    let id = glpi_pilot::context::technician_display(&label).to_uppercase();
                    if !id.is_empty() {
                        directory.names.entry(id).or_insert(label);
                    }
                }
            }
        }
        Ok(directory)
    }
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
    if op == SAVE || workload::planning::writes(op, a) {
        store.save_dispatch_checked(role, &before, next, valid)?;
    } else {
        valid()?;
    }
    Ok(result)
}
impl Host {
    pub(in crate::ui::original) fn export_technicians(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        a: &Value,
        proposals: bool,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let role = profile.active();
        let valid = || {
            if role == Role::User
                || self.demo.is_some()
                || self.journal.active()
                || self.change
                || policy::blocked()
                || policy::profile() != profile
                || policy::generation() != epoch
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            if self.archives.busy()
                || self.relais_live.busy()
                || self.pending.is_some()
                || a["revision"] != self.revision
            {
                return Err(CHANGED);
            }
            Ok(())
        };
        let build = || {
            valid()?;
            let file = self.records_cache.file.as_ref();
            let session = self.current();
            let data = file.map(|f| f.workload_source(&session)).transpose()?;
            let catalog = if proposals {
                file.map(|f| f.dispatch_catalog(&self.settings.value))
                    .transpose()?
                    .unwrap_or_default()
            } else {
                vec![]
            };
            let ctx = workload::Context {
                data: data.as_ref(),
                historical: session["historical"] == true,
                catalog: &catalog,
                today: demo::now()?.date(),
                identity: "",
                extracted_at: "",
                revision: self.revision,
            };
            let render = |prefs: &Book| {
                if proposals {
                    workload::planning::csv(&ctx, prefs, a)
                } else {
                    ctx.csv(role, a, prefs)
                }
            };
            if self.records_cache.testing() {
                let draft = file.and_then(|f| f.simulated_technicians.as_ref());
                return render(draft.unwrap_or(&Book::new(&key())));
            }
            let base = work::local(self.check)?;
            let _guard = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            if archives::read(&base)? != self.archives.source {
                return Err(CHANGED);
            }
            let store = people::active_store(&self.settings.value, self.check, role)?;
            let prefs = store.dispatch(role, &key())?;
            render(&prefs)
        };
        let doc = build()?;
        if self.check {
            return Ok(
                json!({"saved":false,"preparedRows":doc.rows,"preparedBytes":doc.bytes.len()}),
            );
        }
        let cancel = || json!({"saved":false});
        let path = match files::dialog(win, Some("csv"), &doc.name, "CSV\0*.csv\0") {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(cancel()),
            Err(e) => return Err(e),
        };
        let file = path.to_str().ok_or(team::IO)?;
        let target = metrics::file_path(file, "csv")?;
        let name = target
            .file_name()
            .and_then(|n| n.to_str())
            .ok_or(team::IO)?;
        let description = if proposals {
            "proposition(s) locale(s), notes incluses"
        } else {
            "technicien(s) avec leur charge et leur capacité"
        };
        if !web.confirming(id, || {
            win.confirm(&format!(
                "Créer un nouveau CSV en clair contenant {} {description} ?\n{file}",
                doc.rows
            ))
        }) {
            return Ok(cancel());
        }
        if doc != build()? {
            return Err(CHANGED);
        }
        team::write_checked(target, &doc.bytes, false, valid)?;
        Ok(doc.result(name))
    }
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
        let catalog = if op.ends_with(".coverage")
            || op.ends_with(".relief")
            || op.starts_with("workplace.planning.")
        {
            file.map(|f| f.dispatch_catalog(settings))
                .transpose()?
                .unwrap_or_default()
        } else {
            Vec::new()
        };
        let ctx = workload::Context {
            historical: session["historical"] == true,
            catalog: &catalog,
            data: data.as_ref(),
            extracted_at: file.map_or("", LocalFileState::workload_date),
            today: demo::now()?.date(),
            identity,
            revision: self.revision,
        };
        if op == "workplace.technicians.me" {
            let technician = ctx.choose(role, a)?;
            valid()?;
            self.active_identity(
                web,
                "calendar.identity",
                &json!({"key":technician}),
                &mut None,
            )?;
            return Ok(json!({"personalTechnician":technician}));
        }
        let answer = if self.records_cache.testing() {
            // The test workbook cannot inspect or replace the real preferences.
            let mut draft = file
                .and_then(|f| f.simulated_technicians.clone())
                .unwrap_or_else(|| Book::new(&key()));
            let result = ctx.request(role, op, a, &mut draft)?;
            valid()?;
            if op == SAVE || workload::planning::writes(op, a) {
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
            historical: false,
            catalog: &[],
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
