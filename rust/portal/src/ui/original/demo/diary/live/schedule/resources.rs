//! Resource changes from the original form share the actual encrypted roster
//! used by the personal identity selector. Browser-supplied revision, presence
//! and role metadata on a draft are never taken as storage instructions.
use super::*;
use crate::workspace::{Roster, Store};
mod shared;
pub(super) use shared::{participants, save_shared};
const EMPTY: &str = "Données de calendrier absentes ou trop volumineuses.";
const INVALID_RESOURCE: &str = "Ressource de planning invalide.";
const VERSION: &str = "Version du calendrier invalide.";

const LIMIT_PEOPLE: &str = "Le calendrier accepte au maximum 2 000 ressources.";

pub(super) fn attach(plan: &mut Plan, roster: &Roster) -> Local<()> {
    let mut keys = plan
        .resources
        .iter()
        .filter_map(|r| r["key"].as_str().map(str::to_owned))
        .collect::<BTreeSet<_>>();
    for raw in roster.calendar_resources()? {
        if !keys.insert(raw["key"].as_str().ok_or(INVALID_RESOURCE)?.to_owned()) {
            continue;
        }
        if keys.len() > 2000 {
            return Err(LIMIT_PEOPLE);
        }
        if raw["revision"] != 0 {
            plan.pending += 1
        }
        plan.resources.push(raw);
    }
    Ok(())
}

pub(super) fn project(row: &Value) -> Local<Value> {
    let zone = row["timeZoneId"].as_str().ok_or(INVALID_RESOURCE)?;
    if row["key"].as_str().is_none_or(str::is_empty) {
        return Err(INVALID_RESOURCE);
    }
    Ok(Edit::parse(&json!({"resource":row}), zone)?.row)
}
pub(super) struct Edit {
    row: Value,
    expected: Option<u64>,
    choose: bool,
}
impl Edit {
    pub(super) fn parse(a: &Value, default_zone: &str) -> Local<Self> {
        let raw = &a["resource"];
        if !raw.is_object() || raw.to_string().encode_utf16().count() > 2 * 1024 * 1024 {
            return Err(EMPTY);
        }
        let mut row = json!({"key":"","label":"","timeZoneId":default_zone,"active":true,
            "teamKeys":[],"workPeriods":[],"capacityDays":[]});
        for key in ["key", "label", "timeZoneId", "active", "teamKeys"] {
            if let Some(v) = raw.get(key) {
                row[key] = v.clone()
            }
        }
        if row["key"] == "" {
            row["key"] = json!(format!("resource:{}", team::guid()?))
        }
        if row["key"].as_str().is_none_or(|key| !label(key, 500)) {
            return Err(INVALID_RESOURCE);
        }
        if let Some(periods) = raw.get("workPeriods") {
            let list = periods
                .as_array()
                .filter(|v| v.len() <= 28)
                .ok_or(INVALID_RESOURCE)?;
            row["workPeriods"]=Value::Array(list.iter().map(|p|json!({
                "day":p["day"],"startMinute":p.get("startMinute").unwrap_or(&json!(540)),
                "endMinute":p.get("endMinute").unwrap_or(&json!(720)),"capacityMinutes":p["capacityMinutes"]
            })).collect());
        }
        if let Some(days) = raw.get("capacityDays") {
            let list = days
                .as_array()
                .filter(|v| v.len() <= 732)
                .ok_or(INVALID_RESOURCE)?;
            row["capacityDays"] = Value::Array(
                list.iter()
                    .map(|p| {
                        json!({"date":p["date"],
                "morningMinutes":p["morningMinutes"],"afternoonMinutes":p["afternoonMinutes"]})
                    })
                    .collect(),
            );
        }
        issues::validate_resource(&row)?;
        let expected = match &a["expectedRevision"] {
            Value::Null => None,
            v => Some(
                v.as_u64()
                    .filter(|n| *n <= i64::MAX as u64)
                    .ok_or(VERSION)?,
            ),
        };
        let choose = a
            .get("chooseAsMe")
            .map_or(Some(false), Value::as_bool)
            .ok_or("Choix invalide : chooseAsMe")?;
        Ok(Self {
            row,
            expected,
            choose,
        })
    }
    fn save(self, roster: &mut Roster) -> Local<(Value, bool)> {
        roster.calendar_save(&self.row, self.expected, self.choose)
    }
}
impl Host {
    pub(in crate::ui::original) fn save_calendar_resource(
        &mut self,
        web: &Original,
        args: &Value,
    ) -> Local<Value> {
        let profile = self.profile;
        let role = profile.active();
        let epoch = policy::generation();
        let valid = || {
            if role == Role::User
                || epoch != policy::generation()
                || policy::profile() != profile
                || policy::blocked()
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        valid()?;
        if self.demo.is_some()
            || self.relais_live.busy()
            || self.archives.busy()
            || self.pending.is_some()
            || self.revision == u64::MAX
        {
            return Err(CHANGED);
        }
        let edit = Edit::parse(args, &crate::library::local_zone_id())?;
        let (reply, changed) = if self.records_cache.testing() {
            valid()?;
            edit.save(
                &mut self
                    .records_cache
                    .file
                    .as_mut()
                    .ok_or(CHANGED)?
                    .simulated_roster,
            )?
        } else {
            let base = work::local(self.check)?;
            let _guard = team::exclusive(&base.join("source-bibliotheque.lock"))?;
            if archives::read(&base)? != self.archives.source {
                return Err(CHANGED);
            }
            let store = active_store(&self.settings.value, self.check, role)?;
            let site = if self.settings.value["portalUrl"] == "" {
                "original:private-local".to_owned()
            } else {
                archives::site(&self.settings.value)?
            };
            let prefs = crate::library::sharing::Settings::load(&base, &site, role)?;
            let author = prefs.calendar_author(&store)?;
            let mut roster = store.identity_roster(role)?;
            let output = if store.calendar_cache().1 == "local" {
                let output = edit.save(&mut roster)?;
                store.save_identity_checked(role, &roster, valid)?;
                output
            } else {
                save_shared(&store, role, &mut roster, edit, author, valid)?
            };
            if output.1 {
                self.settings.value["dashboard"]["personalTechnician"] =
                    output.0["personalTechnician"].clone()
            }
            output
        };
        if changed {
            self.after_identity_change()
        }
        Ok(reply)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn local_resource_640_document_errors_pending_identity_and_projection() {
        let f: Value = serde_json::from_str(
            include_str!("../../../../../../../../parity/agendaresources-session.json")
                .trim_start_matches('\u{feff}'),
        )
        .unwrap();
        let mut roster = Roster::default();
        let mut revision = 0u64;
        let mut compared = 0;
        for (i, c) in f["calls"].as_array().unwrap().iter().enumerate() {
            let a = &c["args"];
            let old = serde_json::to_value(&roster).unwrap();
            let before = revision;
            let response = match c["op"].as_str().unwrap() {
                "resource.save" => Edit::parse(a, "Europe/Paris")
                    .and_then(|edit| edit.save(&mut roster))
                    .map(|(value, changed)| {
                        revision += u64::from(changed);
                        value
                    }),
                "identity" => crate::ui::original::records_cache::people::run(
                    &mut roster,
                    None,
                    "calendar.identity",
                    a,
                    revision,
                ),
                "reminders.check" => {
                    let plan = Plan::collect(&Cache::default(), "local").unwrap();
                    view::Context {
                        plan: &plan,
                        tours: None,
                        settings: &Value::Null,
                        catalog: &[],
                        due: &[],
                        teams: &[],
                        personal: roster.personal().unwrap_or_default(),
                        loaded: false,
                        revision,
                        now: "2030-01-01T10:00:00Z".parse().unwrap(),
                        zone: "Europe/Paris",
                        simulated: false,
                    }
                    .reminders(a)
                }
                "get" => {
                    let mut plan = Plan::collect(&Cache::default(), "local").unwrap();
                    attach(&mut plan, &roster).unwrap();
                    view::Context {
                        plan: &plan,
                        tours: None,
                        settings: &Value::Null,
                        catalog: &[],
                        due: &[],
                        teams: &[],
                        personal: roster.personal().unwrap_or_default(),
                        loaded: false,
                        revision,
                        now: "2030-01-01T10:00:00Z".parse().unwrap(),
                        zone: "Europe/Paris",
                        simulated: false,
                    }
                    .render("calendar.get", a, None)
                }
                _ => continue,
            };
            compared += 1;
            assert_eq!(c["delta"], revision - before, "{i}");
            match response {
                Ok(answer) => assert_eq!(answer, c["answer"], "{i}"),
                Err(reason) => {
                    assert_eq!(reason, c["error"], "{i}");
                    assert_eq!(serde_json::to_value(&roster).unwrap(), old)
                }
            }
        }
        assert_eq!(compared, 23);
    }
    #[test]
    fn calendar_resource_editor_only_accepts_typed_fields_and_checked_revision() {
        let mut roster = Roster::default();
        let raw = json!({"resource":{"label":"Un","key":"manual:1","revision":300,"payload":{"hidden":true},"id":"foreign",
            "capacityDays":[],"workPeriods":[{"day":2}]},"expectedRevision":0});
        let (result, _) = Edit::parse(&raw, "Europe/Paris")
            .unwrap()
            .save(&mut roster)
            .unwrap();
        assert_eq!(result["revision"], 1);
        assert!(result["resource"].get("id").is_none());
        assert!(result["resource"].get("payload").is_none());
        assert_eq!(
            result["resource"]["workPeriods"][0],
            json!({"day":2,"startMinute":540,"endMinute":720,"capacityMinutes":null})
        );
        let mut next = raw;
        next["resource"]["label"] = json!("Deux");
        assert!(
            Edit::parse(&next, "Europe/Paris")
                .unwrap()
                .save(&mut roster)
                .is_err()
        );
        next["expectedRevision"] = json!(1);
        let (edited, _) = Edit::parse(&next, "Europe/Paris")
            .unwrap()
            .save(&mut roster)
            .unwrap();
        assert_eq!(edited["revision"], 2);
    }
}
