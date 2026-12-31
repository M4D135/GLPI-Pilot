//! List the same matched places as the correction editor. This path never
//! creates a correction draft, accepts one, writes a register or opens a ticket.
use super::*;
use std::collections::BTreeSet;
use std::path::Path;

struct Records<'a> {
    settings: &'a Value,
    session: &'a Value,
    role: Role,
    epoch: i64,
    book: &'a Book,
    root: Option<&'a Path>,
}

fn identity(headers: &[String], index: usize) -> Option<&str> {
    let label = headers.get(index)?;
    (!label.trim().is_empty() && headers.iter().filter(|h| *h == label).count() == 1)
        .then_some(label.as_str())
}

impl Records<'_> {
    /// Only a live, verified installation can associate successive collections.
    /// Fallback to no relocation on an unknown scope. The ticket number alone
    /// is not a capability, and the page cannot supply any of these identities.
    fn binding(&self, file: &LocalFileState, a: &Value) -> Option<String> {
        if self.role == Role::User
            || file.cached
            || file.archive.is_some()
            || file.shelf.is_some()
            || !a["indices"].is_null()
            || !a["locationScope"].is_null()
        {
            return None;
        }
        // A simulated write increments the revision of the very same table.
        // Never allow another import (even the same path or IDs) to inherit it.
        let source = if file.test_mode && file.browser.is_none() {
            json!(["exercise", file.observation_id])
        } else {
            if file.test_mode
                || self.session["provenance"]["scopeVerified"] != true
                || self.session["complete"] != true
            {
                return None;
            }
            let site = file.calendar_site(self.settings).ok()??;
            let scope = file.calendar_scope()?.trim();
            if scope.is_empty() || self.session["provenance"]["scopeFingerprint"] != scope {
                return None;
            }
            json!(["verified", site.home(), scope])
        };
        let headers = native(file).ok()?;
        let mapping = file.mapping.indices(headers);
        let id = identity(headers, *mapping.get("id")?)?;
        let mut filters = a["transform"]["filters"].clone();
        if let Some(items) = filters.as_array_mut() {
            for rule in items {
                let col = usize::try_from(rule["column"].as_u64()?).ok()?;
                rule["column"] = json!(identity(&file.table.headers, col)?);
            }
        }
        // A displayed page carries the GLPI entity/profile proof but no
        // fingerprint of the displayed GLPI criteria. Do not equate separate
        // displayed-page imports merely because the same entities were active.
        let displayed = file.displayed.is_some().then_some(file.observation_id);
        let teams = (!a["focusKeys"].is_null())
            .then_some(&file.settings(self.settings)["dashboard"]["business"]["weatherRules"]);
        let key = json!([
            "records-v1",
            self.role,
            self.epoch,
            source,
            displayed,
            self.settings["activeSourceId"],
            file.calendar_person(self.settings),
            id,
            file.mapping.interpretation()["columnMappings"],
            a["search"],
            a["statusScope"],
            a["mine"],
            a["focusKeys"],
            a["technicianKeys"],
            teams,
            a["basketOnly"],
            filters
        ]);
        Some(crate::hash(key.to_string()))
    }

    fn overrides(&self, file: &LocalFileState, key: &str) -> Local<Value> {
        if file.test_mode {
            return Ok(self
                .book
                .exercise
                .as_ref()
                .filter(|(stamp, _)| stamp == &file.loaded_at)
                .and_then(|(_, book)| book.test_decisions.clone())
                .unwrap_or_else(overrides::empty));
        }
        if key.is_empty() {
            return Ok(overrides::empty());
        }
        overrides::Snapshot::read_only(self.root.ok_or(PROFILE)?)
    }

    fn render(&self, file: &mut LocalFileState, a: &Value) -> Local<Value> {
        if self.role == Role::User {
            return Err(personal::DENIED);
        }
        let revision = self.session["revision"].as_u64().ok_or(grid::REVISION)?;
        if a.get("revision").is_some_and(|r| r != revision) {
            return Err(grid::REVISION);
        }
        let include = a
            .get("includeLocations")
            .map_or(Some(false), Value::as_bool)
            .ok_or("Choix invalide : includeLocations")?;
        let filtered = file.scoped(a, self.settings, revision)?;
        let scope = if a["rememberPosition"] == true {
            self.binding(file, a)
        } else {
            None
        };
        let mut result = grid::mapped_in(
            &mut file.table,
            self.session,
            "records.list",
            filtered.as_ref().unwrap_or(a),
            &file.mapping,
            scope.as_deref(),
        )?;
        if file.views.has_columns(&file.table.headers) {
            result["columns"] = json!(file.views.columns);
        }
        let key = overrides::source(self.session);
        let ctx = Context {
            role: self.role,
            revision,
            file: Some(file),
            historical: file.cached,
            saved: &self.settings["cities"],
            effective: host::observed_cities(Some(file), self.settings),
        };
        // Same immutable source as terrain.correction.prepare. A source
        // without an identity cannot safely enable a batch correction.
        result["correctionAllowed"] = json!(
            !key.is_empty()
                && file.shelf.is_none()
                && corrections::read_only_reason(&ctx).is_empty()
        );
        if !include {
            return Ok(result);
        }
        result["locationsAvailable"] = json!(true);
        let page = result["rows"].as_array_mut().ok_or(STALE)?;
        let wanted = page
            .iter()
            .map(|r| r["index"].as_u64().map(|i| i as usize).ok_or(STALE))
            .collect::<Local<BTreeSet<_>>>()?;
        let store = self.overrides(file, &key)?;
        let found = projection::enrich_rows(file, ctx.effective, &key, &store, Some(&wanted))?;
        let mut by_row = BTreeMap::new();
        for m in &found.matches {
            let i = m["rowIndex"].as_u64().ok_or(STALE)? as usize;
            if !wanted.contains(&i) || by_row.insert(i, m).is_some() {
                return Err(STALE);
            }
        }
        for r in page {
            let i = r["index"].as_u64().ok_or(STALE)? as usize;
            if let Some(m) = by_row.get(&i) {
                let site = s(m, "siteName");
                let city = s(m, "cityName");
                let label = if !site.is_empty() {
                    site
                } else if !city.trim().is_empty() {
                    city
                } else if m["state"] == 2 {
                    "Localisation ambiguë"
                } else {
                    "Lieu non reconnu"
                };
                r["location"] = json!({"label":label,"isOverride":m["isOverride"]==true});
            }
        }
        Ok(result)
    }
}

impl Host {
    pub(in crate::ui::original::records_cache) fn records_page(
        &mut self,
        session: &Value,
        args: &Value,
    ) -> Local<Value> {
        let profile = self.profile;
        let epoch = policy::generation();
        let valid =
            || !policy::blocked() && policy::profile() == profile && policy::generation() == epoch;
        if !valid() {
            return Err(PROFILE);
        }
        let file = self.records_cache.file.as_mut().ok_or(UNAVAILABLE)?;
        let root = if args["includeLocations"] == true && !file.test_mode {
            Some(work::local(self.check)?)
        } else {
            None
        };
        let result = Records {
            settings: &self.settings.value,
            session,
            role: profile.active(),
            epoch,
            book: &self.terrain_book,
            root: root.as_deref(),
        }
        .render(file, args)?;
        if !valid() || session["revision"] != self.revision {
            return Err(PROFILE);
        }
        Ok(result)
    }
}

#[cfg(test)]
mod tests;
