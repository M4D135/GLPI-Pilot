//! Calendar resource documents belong to the same team transaction as the
//! affected visits. The selection of a personal identity is never replicated.
use super::*;

const STALE: &str =
    "Cette contribution a changé. Actualisez-la avant d’enregistrer la modification.";
const GONE: &str =
    "La ressource choisie n’existe plus. Ajoutez-la au calendrier avant de l’utiliser.";

fn count(cache: &Cache) -> usize {
    cache
        .items
        .values()
        .filter(|item| !cache.pending.contains_key(&item.id))
        .chain(cache.pending.values().map(|p| &p.item))
        .filter(|item| item.kind == "calendar-resource" && !item.deleted)
        .count()
}

fn document(row: &Value) -> Local<Value> {
    issues::validate_resource(row)?;
    Ok(
        json!({"key":row["key"],"label":row["label"],"teamKeys":row["teamKeys"],
        "timeZoneId":row["timeZoneId"],"workPeriods":row["workPeriods"],"capacityDays":row["capacityDays"],
        "active":row["active"]}),
    )
}

// Only participants of this edit are eligible, including replacements.
// Do not publish the whole technician directory or send UI metadata.
pub(in super::super) fn participants(
    cache: &Cache,
    keys: BTreeSet<&str>,
    resources: Vec<Value>,
    author: &str,
    zone: &str,
) -> Local<Vec<(u64, team::Item)>> {
    let existing = count(cache);
    let known = resources
        .iter()
        .filter_map(|row| Some((row["key"].as_str()?, row)))
        .collect::<BTreeMap<_, _>>();
    let mut additional = Vec::new();
    for key in keys {
        let id = view::resource_id(key);
        if let Some(item) = changes::current(cache, &id) {
            if item.kind != "calendar-resource" || item.deleted {
                return Err(STALE);
            }
            continue;
        }
        if existing + additional.len() >= 2000 {
            return Err(LIMIT_PEOPLE);
        }
        let raw = match known.get(key) {
            Some(row) => document(row)?,
            None => document(
                &json!({"key":key,"label":key,"teamKeys":[],"timeZoneId":zone,
                "workPeriods":[],"capacityDays":[],"active":true}),
            )?,
        };
        additional.push((0, team::Item::calendar_resource(&raw, author, 0)?));
    }
    Ok(additional)
}

pub(in super::super) fn save_shared(
    store: &Store,
    role: Role,
    roster: &mut Roster,
    edit: Edit,
    author: &str,
    guard: impl Fn() -> Local<()>,
) -> Local<(Value, bool)> {
    slots::access(role)?;
    guard()?;
    let (cache, mode) = store.calendar_cache();
    if cache.identity.is_empty() || mode == "local" {
        return Err(CHANGED);
    }
    let doc = document(&edit.row)?;
    let key = doc["key"].as_str().ok_or(INVALID_RESOURCE)?;
    let id = view::resource_id(key);
    let old = changes::current(cache, &id);
    let mut pending = cache.pending.contains_key(&id);
    let previous = old
        .map(|r| r.agenda_revision(pending))
        .transpose()?
        .unwrap_or_default();
    if old.is_none() && count(cache) >= 2000 {
        return Err(LIMIT_PEOPLE);
    }
    if edit.expected.unwrap_or_default() != previous {
        return Err(STALE);
    }
    let mut entry = team::Item::calendar_resource(&doc, author, previous)?;
    let unchanged = if let Some(row) = old {
        row.validate()?;
        if row.kind != "calendar-resource" {
            return Err(INVALID_RESOURCE);
        }
        let past = serde_json::to_value(row).map_err(|_| INVALID_RESOURCE)?;
        if past["payload"]["key"] != key {
            return Err(INVALID_RESOURCE);
        }
        // Semantically equal C# payloads may have a different property order.
        !row.deleted
            && row.author == author
            && row.status == entry.status
            && row.title == entry.title
            && row.body.is_empty()
            && row.assignee.is_empty()
            && row.ticket_key.is_empty()
            && project(&past["payload"])? == doc
    } else {
        false
    };
    let changed = edit.choose && roster.calendar_personal().ok() != Some(key);
    if changed {
        roster.select_shared_resource(key, &entry.title, doc["active"] == true)?;
    }
    let revision = if unchanged {
        if changed {
            store.save_identity_checked(role, roster, &guard)?;
        } else {
            guard()?;
        }
        previous
    } else {
        if let Some(previous) = old {
            forward::keep(previous, &mut entry)?;
        }
        let revision = entry.local_revision();
        if changed {
            store.commit_shared_identity(role, roster, (previous, entry), &guard)?;
        } else {
            store.commit_shared_agenda(role, vec![(previous, entry)], &guard)?;
        }
        pending = true;
        revision
    };
    Ok((
        json!({"saved":true,"resource":doc,"id":id,"revision":revision,"pending":pending,
        "personalTechnician":roster.calendar_personal().unwrap_or_default()}),
        changed,
    ))
}

impl Store {
    /// The private roster and the shared calendar are different scopes.
    /// A remembered local label must never resurrect a removed shared item.
    pub(in crate::ui::original) fn calendar_identity_labels(
        &self,
        role: Role,
        roster: &Roster,
        only: Option<&str>,
    ) -> Local<BTreeMap<String, String>> {
        slots::access(role)?;
        let (cache, mode) = self.calendar_cache();
        if cache.identity.is_empty() != (mode == "local") {
            return Err(CHANGED);
        }
        if mode == "local" {
            return Ok(roster
                .identity_rows()
                .filter(|(k, _, _)| only.is_none_or(|id| id == *k))
                .map(|(k, name, _)| (k.to_owned(), name.to_owned()))
                .collect());
        }
        let mut labels = BTreeMap::new();
        let mut add = |item: &team::Item| -> Local<()> {
            if item.kind != "calendar-resource" || item.deleted {
                return Ok(());
            }
            item.validate()?;
            let raw = serde_json::to_value(item).map_err(|_| INVALID_RESOURCE)?;
            let doc = document(&raw["payload"])?;
            let key = doc["key"].as_str().ok_or(INVALID_RESOURCE)?;
            let name = doc["label"].as_str().ok_or(INVALID_RESOURCE)?;
            if item.id != view::resource_id(key)
                || only.is_some_and(|id| id != key)
                || labels.insert(key.to_owned(), name.to_owned()).is_some()
            {
                return Err(INVALID_RESOURCE);
            }
            if labels.len() > 2000 {
                return Err(LIMIT_PEOPLE);
            }
            Ok(())
        };
        if let Some(key) = only {
            if !key.is_empty()
                && let Some(item) = changes::current(cache, &view::resource_id(key))
            {
                add(item)?
            }
        } else {
            for item in cache
                .items
                .values()
                .filter(|item| !cache.pending.contains_key(&item.id))
                .chain(cache.pending.values().map(|p| &p.item))
            {
                add(item)?;
            }
        }
        Ok(labels)
    }

    pub(in crate::ui::original) fn retired_identity(&self, key: &str) -> bool {
        changes::current(self.calendar_cache().0, &view::resource_id(key))
            .is_some_and(|item| item.deleted)
    }

    /// The caller supplies only an engine-generated key, display label and
    /// resolved local zone. Never forward a page's resource or expected version.
    pub(in crate::ui::original) fn create_calendar_identity(
        &self,
        role: Role,
        roster: &mut Roster,
        resource: &Value,
        author: &str,
        guard: impl Fn() -> Local<()>,
    ) -> Local<()> {
        slots::access(role)?;
        guard()?;
        let zone = resource["timeZoneId"].as_str().ok_or(INVALID_RESOURCE)?;
        if resource["key"].as_str().is_none_or(str::is_empty) {
            return Err(INVALID_RESOURCE);
        }
        let edit = Edit::parse(
            &json!({"resource":resource,"expectedRevision":0,"chooseAsMe":true}),
            zone,
        )?;
        let (cache, mode) = self.calendar_cache();
        if cache.identity.is_empty() != (mode == "local") {
            return Err(CHANGED);
        }
        if mode == "local" {
            edit.save(roster)?;
            self.save_identity_checked(role, roster, guard)?;
        } else {
            save_shared(self, role, roster, edit, author, guard)?;
        }
        Ok(())
    }

    // The selection remains private. Publish only the validated resource
    // and couple its commit with any change to the local choice.
    pub(in crate::ui::original) fn choose_calendar_person(
        &self,
        role: Role,
        roster: &mut Roster,
        args: &Value,
        author: &str,
        guard: impl Fn() -> Local<()>,
        source: (Option<&LocalFileState>, &Value, &str),
    ) -> Local<Value> {
        slots::access(role)?;
        guard()?;
        let (cache, mode) = self.calendar_cache();
        if cache.identity.is_empty() != (mode == "local") {
            return Err(CHANGED);
        }
        let key = args
            .get("key")
            .map_or(Some(""), Value::as_str)
            .filter(|k| k.encode_utf16().count() <= 400)
            .ok_or("Une sélection de la carte est invalide. Rechargez les choix.")?;
        if key.is_empty() {
            return Err("Sélectionner une identité dans les ressources du calendrier.");
        }
        if let Some(item) = changes::current(cache, &view::resource_id(key)) {
            item.validate()?;
            if item.kind != "calendar-resource" || item.deleted {
                return Err(GONE);
            }
            let raw = serde_json::to_value(item).map_err(|_| INVALID_RESOURCE)?;
            let doc = document(&raw["payload"])?;
            if doc["key"] != key {
                return Err(GONE);
            }
            let label = doc["label"].as_str().ok_or(INVALID_RESOURCE)?;
            if roster.calendar_personal().ok() != Some(key) {
                roster.select_shared_resource(key, label, doc["active"] == true)?;
                self.save_identity_checked(role, roster, &guard)?;
            }
            return Ok(json!({"personalTechnician":key,"label":label}));
        }
        let (file, settings, local_zone) = source;
        let directory = self.calendar_directory(role, file)?;
        let local = roster
            .calendar_resources()?
            .into_iter()
            .find(|row| row["key"] == key);
        let tour = if let Some(scope) = file.and_then(LocalFileState::calendar_scope) {
            self.tours(role, scope)?
                .scheduled_people()
                .any(|k| k == key)
        } else {
            false
        };
        if !tour && local.is_none() && !directory.keys().any(|k| k == key) {
            return Err(GONE);
        }
        let catalog = file
            .map(|f| f.calendar_catalog(settings))
            .transpose()?
            .unwrap_or_default();
        let mut teams = Vec::new();
        for row in &catalog {
            if row["participantKeys"]
                .as_array()
                .is_some_and(|people| people.iter().any(|k| k == key))
            {
                for group in row["teamKeys"]
                    .as_array()
                    .into_iter()
                    .flatten()
                    .filter_map(Value::as_str)
                {
                    if !teams.contains(&group) {
                        teams.push(group);
                    }
                }
            }
        }
        let zone = zone(local_zone)?;
        let stored = local.as_ref().filter(|row| row["revision"] != 0);
        let mut person = stored
            .cloned()
            .unwrap_or_else(|| directory.person(key, zone.name(), teams));
        if let Some(row) = &local
            && stored.is_none()
            && !directory.names.contains_key(key)
        {
            person["label"] = row["label"].clone();
        }
        let label = person["label"].as_str().ok_or(INVALID_RESOURCE)?;
        let same = roster.calendar_personal().ok() == Some(key);
        if mode == "local" {
            if stored.is_none() || !same {
                let revision = person["revision"].as_u64().ok_or(INVALID_RESOURCE)?;
                roster.calendar_save(&document(&person)?, Some(revision), true)?;
                self.save_identity_checked(role, roster, &guard)?;
            }
        } else {
            if count(cache) >= 2000 {
                return Err(LIMIT_PEOPLE);
            }
            let item = team::Item::calendar_resource(&document(&person)?, author, 0)?;
            if same {
                self.commit_shared_agenda(role, vec![(0, item)], guard)?;
            } else {
                roster.select_shared_resource(key, label, person["active"] == true)?;
                self.commit_shared_identity(role, roster, (0, item), guard)?;
            }
        }
        Ok(json!({"personalTechnician":key,"label":label}))
    }
}
