//! The private agenda has a distinct durable queue. Attaching a team folder
//! or PostgreSQL must never turn local visits into outgoing contributions.
use super::*;
use std::borrow::Cow;

const FILE: &str = "calendar-private.v1";
const SHARED: &str =
    "Cette modification demande un calendrier local. Le registre partagé n’a pas été modifié.";
const STALE: &str = "L’intervention a changé. Rechargez sa version actuelle avant d’enregistrer ; saisie conservée.";

#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct Private {
    version: u8,
    site: String,
    cache: Cache,
}

impl Store {
    pub(crate) fn agenda_snapshot(&self, role: Role) -> Result<(Cow<'_, Cache>, &'static str)> {
        require(role, false)?;
        let (original, mode) = self.calendar_cache();
        if mode != "local" || !original.identity.is_empty() {
            return Ok((Cow::Borrowed(original), mode));
        }
        let path = self.root.join(FILE);
        if !path.try_exists().map_err(|_| IO)? {
            return Ok((Cow::Borrowed(original), mode));
        }
        let saved = decode::<Private>(&path)?;
        if saved.version != 1
            || saved.site != self.data.site
            || !saved.cache.identity.is_empty()
            || !saved.cache.conflicts.is_empty()
        {
            return Err(INVALID);
        }
        for (id, change) in &saved.cache.pending {
            if *id != change.item.id
                || change.item.kind != "calendar-intervention"
                || change.base_revision != 0
                || change.item.central_revision != 0
                || !team::identifier(&change.mutation_id)
            {
                return Err(INVALID);
            }
            change.item.validate()?;
        }
        Ok((Cow::Owned(saved.cache), mode))
    }

    /// The Store holds local.lock throughout read/validation/publication.
    /// No in-memory journal changes are acknowledged until this succeeds.
    pub(crate) fn commit_appointments(
        &self,
        role: Role,
        updates: Vec<(u64, Item)>,
        valid: impl Fn() -> Result<()>,
    ) -> Result<()> {
        valid()?;
        let (book, mode) = self.agenda_snapshot(role)?;
        if mode != "local" || !book.identity.is_empty() || !book.conflicts.is_empty() {
            return Err(SHARED);
        }
        if !(1..=100).contains(&updates.len()) {
            return Err(INVALID);
        }
        let mut next = book.into_owned();
        let mut ids = std::collections::BTreeSet::new();
        for (expected, item) in updates {
            let id = item.id.clone();
            if !ids.insert(id.clone())
                || item.kind != "calendar-intervention"
                || item.central_revision != 0
                || item.local_revision() != expected.checked_add(1).ok_or(INVALID)?
                || expected >= i64::MAX as u64
            {
                return Err(INVALID);
            }
            item.validate()?;
            let current = next
                .pending
                .get(&id)
                .map(|p| &p.item)
                .or_else(|| next.items.get(&id));
            if current.is_some_and(|p| {
                p.kind != "calendar-intervention"
                    || p.central_revision != 0
                    || p.local_revision() == 0
            }) || current.map_or(0, Item::local_revision) != expected
            {
                return Err(STALE);
            }
            next.pending.insert(
                id,
                team::Change {
                    mutation_id: team::guid()?,
                    base_revision: 0,
                    item,
                },
            );
        }
        let bytes = sealed(&Private {
            version: 1,
            site: self.data.site.clone(),
            cache: next,
        })?;
        if bytes.len() > 16 * 1024 * 1024 {
            return Err(INVALID);
        }
        team::write_checked(&self.root.join(FILE), &bytes, true, valid)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn private_agenda_is_encrypted_site_bound_atomic_and_separate_from_the_team_queue() {
        let base =
            std::env::temp_dir().join(format!("glpi-appointments-{}", team::guid().unwrap()));
        fs::create_dir(&base).unwrap();
        let open = |site| Store::open(&base, site, Role::Tech).unwrap();
        let first = team::guid().unwrap();
        let second = team::guid().unwrap();
        let visit = |id: &str, rev: u64| {
            Item::private_visit(
                &json!({"id":id,"revision":rev,"title":"Visite confidentielle fictive"}),
                "Test",
                false,
                None,
            )
            .unwrap()
        };
        let one = || vec![(0, visit(&first, 1))];
        {
            let store = open("https://a.example/");
            assert!(
                store
                    .commit_appointments(Role::User, one(), || Ok(()))
                    .is_err()
            );
            assert!(!store.root.join(FILE).exists());
            store
                .commit_appointments(Role::Tech, one(), || Ok(()))
                .unwrap();
            let raw = fs::read(store.root.join(FILE)).unwrap();
            assert!(!String::from_utf8_lossy(&raw).contains("Visite confidentielle"));
            let count = std::cell::Cell::new(0);
            let all = || vec![(1, visit(&first, 2)), (0, visit(&second, 1))];
            assert_eq!(
                store.commit_appointments(Role::Tech, all(), || {
                    count.set(count.get() + 1);
                    if count.get() > 1 {
                        Err("revoked")
                    } else {
                        Ok(())
                    }
                }),
                Err("revoked")
            );
            assert_eq!(
                store.commit_appointments(
                    Role::Admin,
                    vec![(0, visit(&second, 1)), (0, visit(&first, 1))],
                    || Ok(())
                ),
                Err(STALE)
            );
            assert_eq!(raw, fs::read(store.root.join(FILE)).unwrap());
            assert!(store.data.cache.pending.is_empty());
            store
                .commit_appointments(Role::Tech, all(), || Ok(()))
                .unwrap();
        }
        {
            let store = open("https://a.example/");
            let other = open("https://b.example/");
            let (book, mode) = store.agenda_snapshot(Role::Tech).unwrap();
            assert_eq!(mode, "local");
            assert_eq!(book.pending.len(), 2);
            assert_eq!(book.pending[&first].item.local_revision(), 2);
            assert!(
                other
                    .agenda_snapshot(Role::Tech)
                    .unwrap()
                    .0
                    .pending
                    .is_empty()
            );
            fs::copy(store.root.join(FILE), other.root.join(FILE)).unwrap();
            assert!(other.agenda_snapshot(Role::Tech).is_err());
            assert!(store.agenda_snapshot(Role::User).is_err());
        }
        fs::remove_dir_all(&base).unwrap();
    }
}
