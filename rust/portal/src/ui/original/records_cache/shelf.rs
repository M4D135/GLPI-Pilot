//! Activate a projected library list in the window, without installing a
//! browser session, a saved export or an authorisation to edit the source.
use super::*;
const INVALID: &str = "Relevé de la bibliothèque locale invalide.";
const CHANGED: &str = "Source ou profil modifié. Rouvrez la bibliothèque.";
const DETAIL: &str =
    "Ouvrez la fiche dans la bibliothèque locale pour consulter son dernier contenu conservé.";
impl LocalFileState {
    fn from_shelf(mut data: Value, settings: &Value, site: &str) -> Local<Self> {
        let url = data["sourceUrl"].as_str().ok_or(INVALID)?;
        let rows = data["rows"].as_u64().ok_or(INVALID)?;
        if data["sourceKind"] != "local"
            || data["method"] != "ticket-library"
            || data["complete"] != false
            || data["expectedTotal"] != rows
            || !data["warnings"].is_array()
            || (rows == 0 && !url.is_empty())
            || (rows > 0 && url != format!("{site}/front/ticket.php"))
        {
            return Err(INVALID);
        }
        let headers: Vec<String> =
            serde_json::from_value(data["headers"].take()).map_err(|_| INVALID)?;
        let values: Vec<Vec<String>> =
            serde_json::from_value(data["values"].take()).map_err(|_| INVALID)?;
        let standard = [
            "ID",
            "Titre",
            "Statut",
            "Catégorie",
            "Dernière modification",
        ];
        if !headers.starts_with(&standard.map(String::from)) || values.len() as u64 != rows {
            return Err(INVALID);
        }
        let table = List::from_library(headers, values)?;
        let mut file = Self::new(
            data["title"].as_str().ok_or(INVALID)?.to_owned(),
            table,
            false,
        );
        let mut dashboard = settings["dashboard"].clone();
        if dashboard.is_null() {
            dashboard = json!({})
        }
        let mut columns = dashboard["columnMappings"]
            .as_object()
            .cloned()
            .unwrap_or_default();
        columns.retain(|_, v| {
            v.as_str()
                .is_none_or(|s| !standard.iter().any(|name| name.eq_ignore_ascii_case(s)))
        });
        for (role, name) in ["id", "title", "status", "category", "updated"]
            .into_iter()
            .zip(standard)
        {
            columns.insert(role.into(), json!(name));
        }
        if !dashboard.is_object() {
            return Err(INVALID);
        }
        dashboard["columnMappings"] = Value::Object(columns);
        file.mapping = demo::correspondance::State::restored(&dashboard)?;
        file.shelf = Some(data);
        Ok(file)
    }
    pub(super) fn describe_shelf(&self, s: &Value, mut session: Value) -> Value {
        let rows = self.table.rows().len();
        let meta = json!({
            "loaded":true,"title":self.name,"scope":s["scope"],"rows":rows,"columns":self.table.headers.len(),
            "date":self.loaded_at,"loadedAt":self.loaded_at,"sourceKind":"local","source":s["sourceUrl"],
            "sourceUrl":s["sourceUrl"],"status":s["status"],"warnings":s["warnings"],"complete":false,
            "historical":false,"cachedSource":false,"fileSource":false,"testMode":false,
            "expectedTotal":rows,"quality":{"sourceRows":rows,"expectedRows":rows,"allPagesRequested":false,"rowCountVerified":false},
            "provenance":{"method":"ticket-library","sourceKind":"local","searchVerified":false,"scopeVerified":false,"finishedAt":self.loaded_at},
            "capabilities":{"ticketDetails":false,"ticketDetailsReason":DETAIL,"automaticCollection":false}
        });
        if let (Some(target), Value::Object(fields)) = (session.as_object_mut(), meta) {
            target.extend(fields)
        }
        session
    }
}
impl State {
    fn install_shelf(&mut self, revision: &mut u64, file: LocalFileState) -> Local<()> {
        let next = revision.checked_add(1).ok_or(CHANGED)?;
        *self = Self {
            file: Some(file),
            ..Self::default()
        };
        *revision = next;
        Ok(())
    }
}
fn publish(
    session: Value,
    count: usize,
    send: impl FnOnce(&str, Value) -> Local<()>,
) -> Local<Value> {
    send("session.changed", session.clone())?;
    Ok(json!({"rows":count,"session":session}))
}
impl Host {
    pub(in crate::ui::original) fn shelf_available(&self) -> Local<()> {
        if self.check
            || self.demo.is_some()
            || self.profile.active() == Role::User
            || self.records_cache.testing()
            || self.relais_live.busy()
            || self.journal.active()
            || self.assistant.busy()
            || self.pending.is_some()
            || self.personal.reading_brief()
            || self.admin_backup.preparing()
            || self.editing
        {
            return Err("Terminez l’activité en cours avant de changer de relevé.");
        }
        Ok(())
    }
    pub(in crate::ui::original) fn accept_shelf(
        &mut self,
        web: &Original,
        data: Value,
        epoch: i64,
        revision: u64,
    ) -> Local<Value> {
        self.shelf_available()?;
        let site = archives::site(&self.settings.value)?;
        let file = LocalFileState::from_shelf(data, &self.settings.value, &site)?;
        let count = file.table.rows().len();
        let base = work::local(false)?;
        {
            let _lock = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            if self.revision != revision
                || policy::generation() != epoch
                || policy::blocked()
                || self.profile != policy::profile()
                || web.local_source().is_none()
                || archives::read(&base)? != self.archives.source
            {
                return Err(CHANGED);
            }
            self.records_cache.install_shelf(&mut self.revision, file)?;
            self.relais_live.clear();
            self.personal.after_reopen();
            self.fichier = None;
            self.proposed = None;
            self.feedback = None;
            self.memory_review = None;
            self.picture = None;
            self.conversation = None;
            self.assistant = Assistant::default();
        }
        publish(self.current(), count, |topic, data| {
            event(web, topic, data).map_err(|_| CHANGED)
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn libraryshelf_640_loads_only_local_cells_without_live_authority() {
        let sample: Value = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/libraryshelf-session.json"
        )))
        .unwrap();
        let site = sample["site"].as_str().unwrap();
        let mut loaded = 0;
        for call in sample["calls"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|v| v["command"] == "loadRecords" && v["error"] == "")
        {
            let source = &call["answer"];
            let settings = json!({"dashboard":{"columnMappings":{"id":"Ancien"}}});
            let file = LocalFileState::from_shelf(source.clone(), &settings, site).unwrap();
            assert!(
                file.browser.is_none()
                    && file.fingerprint.is_none()
                    && !file.cached
                    && !file.test_mode
            );
            assert_eq!(json!(file.table.rows()), source["values"]);
            assert_eq!(json!(file.table.headers), source["headers"]);
            assert_eq!(settings["dashboard"]["columnMappings"]["id"], "Ancien");
            assert_eq!(file.mapping.interpretation()["columnMappings"]["id"], "ID");
            let count = file.table.rows().len();
            let mut active = State::default();
            let mut revision = 19u64;
            active.install_shelf(&mut revision, file).unwrap();
            let session = active.describe(json!({"revision":revision}));
            let mut topics = vec![];
            let result = publish(session.clone(), count, |topic, payload| {
                assert_eq!(payload, session);
                topics.push(topic.to_string());
                Ok(())
            })
            .unwrap();
            assert_eq!(result["rows"], source["rows"]);
            assert_eq!(result["session"]["revision"], revision);
            assert_eq!(call["delta"], revision - 19);
            assert_eq!(call["events"], json!(topics));
            for field in [
                "title",
                "scope",
                "rows",
                "complete",
                "expectedTotal",
                "sourceUrl",
                "status",
                "warnings",
                "sourceKind",
            ] {
                assert_eq!(session[field], source[field], "{field}")
            }
            assert_eq!(session["provenance"]["method"], source["method"]);
            assert_eq!(session["provenance"]["searchVerified"], false);
            assert!(active.check_operation("workplace.actions.confirm").is_err());
            assert!(active.check_operation("library.ticket").is_ok());
            assert!(active.forget_history() && active.file.is_none());
            let mut damaged = source.clone();
            damaged["complete"] = json!(true);
            assert!(LocalFileState::from_shelf(damaged, &settings, site).is_err());
            if source["rows"] != 0 {
                assert!(
                    LocalFileState::from_shelf(source.clone(), &settings, "https://other.invalid")
                        .is_err()
                )
            }
            loaded += 1;
        }
        assert_eq!(loaded, 3)
    }
}
