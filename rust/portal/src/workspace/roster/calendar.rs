//! Private per-installation calendars. The older personal roster stores a
//! display preference, not an edited calendar document. Track their revisions
//! separately so choosing an identity never invalidates someone else's form.
use super::*;
use serde_json::{Value, json};
const OUTDATED: &str =
    "Cette contribution a changé. Actualisez-la avant d’enregistrer la modification.";

impl Roster {
    /// A calendar identity is a display/filter preference. Selecting a
    /// deactivated resource does not grant presence or assignment rights.
    pub(crate) fn calendar_personal(&self) -> Result<&str> {
        self.personal
            .as_deref()
            .filter(|key| self.people.contains_key(*key))
            .ok_or(MISSING)
    }
    pub(crate) fn select_shared_resource(
        &mut self,
        key: &str,
        label: &str,
        active: bool,
    ) -> Result<()> {
        if let Some(person) = self.people.get_mut(key) {
            let revision = self.revision.checked_add(1).ok_or(BAD)?;
            person.check()?;
            self.personal = Some(key.to_owned());
            self.revision = revision;
        } else {
            self.select_identity(Some((key, label)))?;
        }
        let row = self.people.get_mut(key).ok_or(BAD)?;
        row.active = active;
        row.label = label.into();
        row.check()
    }
    pub(crate) fn calendar_resources(&self) -> Result<Vec<Value>> {
        let mut rows = Vec::with_capacity(self.people.len());
        for (key, person) in &self.people {
            person.check()?;
            let mut row = serde_json::to_value(person).map_err(|_| BAD)?;
            let rev = self
                .calendar_revisions
                .get(key)
                .copied()
                .unwrap_or_default();
            row["revision"] = json!(rev);
            rows.push(row);
        }
        Ok(rows)
    }
    // Called with the per-site lock. Validate the whole candidate before
    // changing any of the three coupled fields. Persistence is one seal/write.
    pub(crate) fn calendar_save(
        &mut self,
        raw: &Value,
        expected: Option<u64>,
        choose: bool,
    ) -> Result<(Value, bool)> {
        let next: Resource = serde_json::from_value(raw.clone()).map_err(|_| BAD)?;
        next.check()?;
        let key = next.key.clone();
        let rev = self
            .calendar_revisions
            .get(&key)
            .copied()
            .unwrap_or_default();
        if expected.unwrap_or_default() != rev {
            return Err(OUTDATED);
        }
        if self.people.len() >= 2000 && !self.people.contains_key(&key) {
            return Err("Le calendrier accepte au maximum 2 000 ressources.");
        }
        let choose = choose && self.personal.as_ref() != Some(&key);
        let canonical = serde_json::to_value(&next).map_err(|_| BAD)?;
        let changed = rev == 0
            || self
                .people
                .get(&key)
                .and_then(|r| serde_json::to_value(r).ok())
                .as_ref()
                != Some(&canonical);
        let version = rev
            .checked_add(u64::from(changed))
            .filter(|n| *n <= i64::MAX as u64)
            .ok_or(BAD)?;
        let new = self.revision.checked_add(1).ok_or(BAD)?;
        let id = next.id();
        if choose {
            self.personal = Some(key.clone())
        }
        self.calendar_revisions.insert(key.clone(), version);
        self.people.insert(key, next);
        self.revision = new;
        Ok((
            json!({"saved":true,"resource":canonical,"id":id,"revision":version,"pending":true,
            "personalTechnician":self.calendar_personal().unwrap_or_default()}),
            choose,
        ))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn person() -> Value {
        json!({"key":"manual:1","label":"A","active":true,"timeZoneId":"Europe/Paris","teamKeys":[],"workPeriods":[],"capacityDays":[]})
    }
    #[test]
    fn calendar_resource_atomic_recheck_survives_reload_and_revoked_writes() {
        let base = std::env::temp_dir().join(format!("glpi-resources-{}", team::guid().unwrap()));
        std::fs::create_dir(&base).unwrap();
        let role = Role::Admin;
        let open = || Store::open(&base, "https://planning.example/", role).unwrap();
        let mut row = person();
        {
            let store = open();
            let mut roster = store.identity_roster(role).unwrap();
            let (answer, changed) = roster.calendar_save(&row, Some(0), true).unwrap();
            assert!(changed);
            assert_eq!(answer["revision"], 1);
            store.save_identity(role, &roster).unwrap();
        }
        {
            let store = open();
            let mut roster = store.identity_roster(role).unwrap();
            assert_eq!(roster.personal().unwrap(), "manual:1");
            assert_eq!(roster.calendar_resources().unwrap()[0]["label"], "A");
            row["label"] = json!("B");
            assert!(roster.calendar_save(&row, None, false).is_err());
            assert!(roster.calendar_save(&row, Some(0), false).is_err());
            let (answer, changed) = roster.calendar_save(&row, Some(1), false).unwrap();
            assert!(!changed);
            assert_eq!(answer["revision"], 2);
            assert!(
                store
                    .save_identity_checked(role, &roster, || Err("profil changé"))
                    .is_err()
            );
            assert_eq!(
                store
                    .identity_roster(role)
                    .unwrap()
                    .calendar_resources()
                    .unwrap()[0]["label"],
                "A"
            );
            store.save_identity(role, &roster).unwrap();
            assert!(store.save_identity(role, &roster).is_err());
        }
        {
            let store = open();
            assert!(store.identity_roster(Role::User).is_err());
            let r = store
                .identity_roster(role)
                .unwrap()
                .calendar_resources()
                .unwrap();
            assert_eq!(r[0]["label"], "B");
            assert_eq!(r[0]["revision"], 2);
        }
        let other = Store::open(&base, "https://another.example/", role).unwrap();
        assert!(
            other
                .identity_roster(role)
                .unwrap()
                .calendar_resources()
                .unwrap()
                .is_empty()
        );
        drop(other);
        std::fs::remove_dir_all(&base).unwrap();
    }
}
