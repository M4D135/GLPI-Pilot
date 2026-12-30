//! The dialog supplies the only path. JavaScript can return a short-lived
//! selection id, never a path. Re-read the same bytes before replacing a table.
use super::*;
use sha2::{Digest, Sha256};
use std::{
    path::PathBuf,
    time::{Duration, Instant},
};

const EXPIRED: &str = "La sélection du fichier a expiré. Ouvrez à nouveau le fichier.";
const CHANGED: &str = "Le fichier a changé depuis sa sélection. Ouvrez à nouveau le fichier.";
const SHEET: &str = "Choisissez la feuille contenant la liste des incidents.";

pub(super) struct Draft {
    token: String,
    path: PathBuf,
    hash: [u8; 32],
    test: bool,
    revision: u64,
    epoch: i64,
    since: Instant,
    sheets: Vec<String>,
    profile: Option<(Value, Value)>,
}
fn read(path: &std::path::Path) -> Local<Vec<u8>> {
    crate::guides::local_read(path, LIMIT).map_err(|_| ERR_BAD_FILE)
}
impl Draft {
    fn prepare(path: PathBuf, test: bool, revision: u64, epoch: i64) -> Local<Self> {
        let bytes = read(&path)?;
        let ext = path
            .extension()
            .and_then(|v| v.to_str())
            .ok_or(ERR_BAD_FILE)?
            .to_ascii_lowercase();
        let sheets = match ext.as_str() {
            "xlsx" | "xlsm" => List::workbook_sheets(&bytes)?,
            "csv" | "tsv" | "txt" => vec![],
            _ => return Err(ERR_BAD_FILE),
        };
        Ok(Self {
            token: team::guid()?,
            path,
            test,
            revision,
            epoch,
            sheets,
            profile: None,
            hash: Sha256::digest(&bytes).into(),
            since: Instant::now(),
        })
    }
    fn inspect(&mut self, settings: &Value) -> Local<()> {
        if self.sheets.is_empty() {
            return Ok(());
        }
        let bytes = self.bytes()?;
        if let Ok((mut preview, next)) =
            glpi_pilot::copies::workbook::inspect(self.name()?, &bytes, settings)
        {
            let mut profile = preview["profile"].take();
            if let Some(fields) = profile.as_object_mut() {
                fields.retain(|name, _| {
                    matches!(
                        name.as_str(),
                        "available"
                            | "parameterSheet"
                            | "weatherRuleCount"
                            | "visibleWeatherRuleCount"
                            | "siteCount"
                            | "aliasCount"
                            | "notes"
                            | "freshnessWarningHours"
                            | "warnings"
                    )
                });
            }
            profile["warnings"] = preview["warnings"].take();
            self.profile = Some((profile, next));
        }
        drop(bytes);
        drop(self.bytes()?);
        Ok(())
    }
    fn fingerprint(&self, a: &Value) -> Local<String> {
        let path = self.path.to_str().ok_or(ERR_BAD_FILE)?.to_uppercase();
        let sheet = a["sheetName"].as_str().unwrap_or_default();
        let row = a["headerRow"].as_u64().unwrap_or_default();
        Ok(format!(
            "file:{:x}",
            Sha256::digest(format!("{path}\n{sheet}\n{row}").as_bytes())
        ))
    }
    fn name(&self) -> Local<&str> {
        self.path
            .file_name()
            .and_then(|v| v.to_str())
            .ok_or(ERR_BAD_FILE)
    }
    fn offer(&self) -> Local<Value> {
        let mut offer = json!({"token":self.token,"fileName":self.name()?});
        if self.sheets.is_empty() {
            offer["readyToImport"] = json!(true);
        } else {
            offer["selectionRequired"] = json!(true);
            offer["workbookProfile"] = self.profile.as_ref().map_or_else(
                || json!({"available":false}),
                |(summary, _)| summary.clone(),
            );
            offer["warnings"] = json!([]);
            offer["sheets"] = json!(self.sheets);
            offer["suggestedSheet"] = json!(
                self.sheets
                    .iter()
                    .find(|name| matches!(name.to_lowercase().as_str(), "tickets" | "incidents"))
                    .unwrap_or(&self.sheets[0])
            );
            offer["suggestedHeaderRow"] = json!(0);
        }
        Ok(offer)
    }
    fn check(&self, token: &Value, test: bool, rev: u64, epoch: i64) -> Local<()> {
        if token != &self.token
            || self.test != test
            || self.revision != rev
            || self.epoch != epoch
            || self.since.elapsed() >= Duration::from_secs(1200)
        {
            return Err(EXPIRED);
        }
        Ok(())
    }
    fn bytes(&self) -> Local<Vec<u8>> {
        let bytes = read(&self.path)?;
        if <[u8; 32]>::from(Sha256::digest(&bytes)) != self.hash {
            return Err(CHANGED);
        }
        Ok(bytes)
    }
    fn parse(&self, a: &Value) -> Local<LocalFileState> {
        let bytes = self.bytes()?;
        let name = self.name()?;
        let (table, missing, hidden) = if self.sheets.is_empty() {
            (read_list(name, &bytes)?, 0, false)
        } else {
            let sheet = a["sheetName"]
                .as_str()
                .filter(|n| self.sheets.iter().any(|k| k == n))
                .ok_or(SHEET)?;
            let row = a
                .get("headerRow")
                .map_or(Some(0), Value::as_u64)
                .filter(|v| *v <= 1_048_576)
                .ok_or(SHEET)?;
            List::excel_sheet(&bytes, sheet, row as usize)?
        };
        drop(bytes);
        drop(self.bytes()?);
        let mut file = LocalFileState::new(name.to_owned(), table, self.test);
        if !self.test {
            file.fingerprint = Some(self.fingerprint(a)?);
        }
        if let Some((_, settings)) = &self.profile
            && a["useWorkbookProfile"] != false
        {
            file.settings = Some(settings.clone());
            file.workbook_profile = true;
        }
        file.missing = missing;
        file.hidden = hidden;
        Ok(file)
    }
}
impl State {
    fn finish(
        &mut self,
        a: &Value,
        test: bool,
        rev: u64,
        epoch: i64,
        guard: impl FnOnce() -> Local<()>,
    ) -> Local<bool> {
        let draft = self.draft.as_ref().ok_or(EXPIRED)?;
        draft.check(&a["token"], test, rev, epoch)?;
        if a["cancelled"] == true {
            self.draft = None;
            return Ok(false);
        }
        let next = draft.parse(a)?;
        guard()?;
        draft.check(&a["token"], test, rev, epoch)?;
        self.activate(next);
        Ok(true)
    }
}
impl Host {
    pub(in crate::ui::original) fn check_csv(&mut self, path: PathBuf, test: bool) -> Local<()> {
        if !self.check || self.demo.is_some() || self.records_cache.file.is_some() {
            return Err(PROFILE);
        }
        let draft = Draft::prepare(path, test, self.revision, policy::generation())?;
        self.records_cache.draft = Some(draft);
        Ok(())
    }
    pub(super) fn import_file(&mut self, win: &Window, test: bool, a: &Value) -> Local<Value> {
        if self.demo.is_some()
            || (self.records_cache.testing() && !test)
            || self.relais_live.busy()
            || self.journal.active()
            || self.archives.busy()
        {
            return Err("Terminez l’activité en cours avant de changer de relevé.");
        }
        let epoch = policy::generation();
        let profile = self.profile;
        let guard = || {
            if policy::blocked()
                || policy::profile() != profile
                || profile.active() == Role::User
                || epoch != policy::generation()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        guard()?;
        let mut request = a.clone();
        if a.get("token").is_none() {
            if self.check
                && a["prepareOnly"] == true
                && let Some(draft) = &self.records_cache.draft
                && draft.test == test
            {
                return draft.offer();
            }
            self.records_cache.draft = None;
            if self.check {
                return Ok(json!({"cancelled":true,"testMode":test}));
            }
            let path = match files::dialog(
                win,
                None,
                "",
                "Listes (*.csv;*.tsv;*.txt;*.xlsx;*.xlsm)\0*.csv;*.tsv;*.txt;*.xlsx;*.xlsm\0",
            ) {
                Ok(p) => p,
                Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
                Err(e) => return Err(e),
            };
            guard()?;
            let mut draft = Draft::prepare(path, test, self.revision, epoch)?;
            draft.inspect(&self.settings.value)?;
            let offer = draft.offer()?;
            let prompt = !draft.sheets.is_empty() || a["prepareOnly"] == true;
            guard()?;
            self.records_cache.draft = Some(draft);
            if prompt {
                return Ok(offer);
            }
            request = offer;
        }
        let mapping = demo::correspondance::State::restored(&self.settings.value["dashboard"])?;
        let next = self.revision.checked_add(1).ok_or(EXPIRED)?;
        if !self
            .records_cache
            .finish(&request, test, self.revision, epoch, guard)?
        {
            return Ok(json!({"cancelled":true}));
        }
        self.records_cache.apply_mapping(mapping);
        self.revision = next;
        self.remember_import(epoch)?;
        self.feedback = None;
        self.proposed = None;
        self.memory_review = None;
        Ok(self.current())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn workbook_preview_discloses_only_summary_and_sheet_identity_is_stable() {
        use base64::Engine;
        let fixture: Value =
            serde_json::from_str(include_str!("../../../../../parity/workbook.json")).unwrap();
        let bytes = base64::engine::general_purpose::STANDARD
            .decode(fixture["workbook"].as_str().unwrap())
            .unwrap();
        let path = std::env::temp_dir().join(format!("glpi-{}.xlsx", team::guid().unwrap()));
        std::fs::write(&path, bytes).unwrap();
        let settings = preferences::defaults();
        let mut draft = Draft::prepare(path.clone(), false, 8, 2).unwrap();
        draft.inspect(&settings).unwrap();
        let offer = draft.offer().unwrap();
        let profile = &offer["workbookProfile"];
        assert_eq!(profile["available"], true);
        assert_eq!(profile["weatherRuleCount"], 3);
        assert_eq!(profile["visibleWeatherRuleCount"], 2);
        assert_eq!(profile["siteCount"], 2);
        assert!(profile.get("sites").is_none() && profile.get("weatherRules").is_none());
        let a = json!({"sheetName":"Tickets","headerRow":2});
        let key = draft.fingerprint(&a).unwrap();
        assert_eq!(key.len(), 69);
        assert_ne!(
            key,
            draft
                .fingerprint(&json!({"sheetName":"Autre","headerRow":2}))
                .unwrap()
        );
        assert_ne!(
            key,
            draft
                .fingerprint(&json!({"sheetName":"Tickets","headerRow":1}))
                .unwrap()
        );
        std::fs::remove_file(path).unwrap();
    }
    #[test]
    fn file_choice_is_ephemeral_revision_bound_and_rechecked_before_activation() {
        let path = std::env::temp_dir().join(format!("glpi-{}.csv", team::guid().unwrap()));
        let data = "Titre;ID;Statut\nPanne;18;Nouveau";
        std::fs::write(&path, data).unwrap();
        let draft = Draft::prepare(path.clone(), false, 4, 10).unwrap();
        let offer = draft.offer().unwrap();
        assert_eq!(offer["readyToImport"], true);
        assert!(offer.get("path").is_none());
        let mut state = State {
            draft: Some(draft),
            ..Default::default()
        };
        for (t, r, e) in [(true, 4, 10), (false, 5, 10), (false, 4, 11)] {
            assert_eq!(state.finish(&offer, t, r, e, || Ok(())), Err(EXPIRED));
        }
        std::fs::write(&path, "ID;Titre\n18;Autre").unwrap();
        assert_eq!(state.finish(&offer, false, 4, 10, || Ok(())), Err(CHANGED));
        std::fs::write(&path, data).unwrap();
        assert_eq!(
            state.finish(&offer, false, 4, 10, || Err(PROFILE)),
            Err(PROFILE)
        );
        assert!(state.file.is_none());
        assert_eq!(state.finish(&offer, false, 4, 10, || Ok(())), Ok(true));
        assert_eq!(state.finish(&offer, false, 4, 10, || Ok(())), Err(EXPIRED));
        let mut draft = Draft::prepare(path.clone(), true, 5, 11).unwrap();
        draft.since -= Duration::from_secs(1200);
        assert_eq!(
            draft.check(&draft.offer().unwrap()["token"], true, 5, 11),
            Err(EXPIRED)
        );
        let draft = Draft::prepare(path.clone(), true, 5, 11).unwrap();
        let mut cancel = draft.offer().unwrap();
        cancel["cancelled"] = json!(true);
        state.draft = Some(draft);
        assert_eq!(state.finish(&cancel, true, 5, 11, || Ok(())), Ok(false));
        assert_eq!(state.file.unwrap().table.rows()[0][0], "Panne");
        std::fs::remove_file(path).unwrap();
    }
}
