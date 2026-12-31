//! A receipt of a *completed* exchange, never a request to repeat one.
//! Only a date and a binding are persisted. Credentials, ticket data,
//! paths and queue contents do not belong in this file.
use super::*;

fn receipt(base: &Path, site: &str) -> PathBuf {
    base.join(hash(site)).join("sharing-success.v1")
}

impl Settings {
    fn replica(&self, site: &str, db: &workspace::Store) -> Result<String> {
        self.calendar_author(db)?;
        let (cache, mode) = db.calendar_cache();
        if mode == "local" || cache.identity.is_empty() {
            return Err(OTHER);
        }
        let target = match mode {
            "folder" => json!(self.shared_folder),
            "postgresql" => json!([self.host, self.port, self.database, self.username]),
            _ => return Err(OTHER),
        };
        Ok(hash(
            json!([site, self.local_folder, mode, target, cache.identity]).to_string(),
        ))
    }

    pub(super) fn completed(
        &self,
        base: &Path,
        site: &str,
        db: &workspace::Store,
        role: Role,
        active: impl Fn() -> Role,
    ) -> Result<()> {
        let binding = self.replica(site, db)?;
        let bytes = workspace::sealed(&(1u32, binding, team::stamp()))?;
        team::write_checked(&receipt(base, site), &bytes, true, || {
            require(active(), false)?;
            if active() != role || Self::load(base, site, role)? != *self {
                return Err(CHANGED);
            }
            Ok(())
        })
    }

    fn last(&self, base: &Path, site: &str, db: &workspace::Store) -> Result<Option<String>> {
        let expected = self.replica(site, db)?;
        let file = receipt(base, site);
        if !file.try_exists().map_err(|_| IO)? {
            return Ok(None);
        }
        team::directory(file.parent().ok_or(IO)?)?;
        let (v, binding, stamp): (u32, String, String) =
            workspace::unseal(&team::read(&file, 4096)?)?;
        if v != 1 || binding != expected {
            return Ok(None);
        }
        let time = chrono::DateTime::parse_from_rfc3339(&stamp).map_err(|_| INVALID)?;
        let now: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
        if time > now {
            return Err(INVALID);
        }
        Ok(Some(stamp))
    }

    pub(crate) fn timing(
        &self,
        base: &Path,
        site: &str,
        db: &workspace::Store,
        role: Role,
        next: Option<String>,
    ) -> Value {
        let shared = self.sync_mode != "local";
        let ready = role != Role::User && self.calendar_author(db).is_ok();
        let (last, issue) = if ready && shared {
            match self.last(base, site, db) {
                Ok(t) => (t, false),
                Err(_) => (None, true),
            }
        } else {
            (None, !ready)
        };
        let next = next.filter(|_| ready && shared && self.auto_sync);
        exchange_clock(shared, issue, last, next)
    }
}

pub(crate) fn exchange_clock(
    shared: bool,
    issue: bool,
    last: Option<String>,
    next: Option<String>,
) -> Value {
    // A stored success is historical information. It is not evidence that
    // the connection is currently live or that the queues are empty.
    let (state, label) = if issue {
        ("attention", "État de synchronisation à vérifier")
    } else if !shared {
        ("idle", "Planning enregistré sur ce poste")
    } else {
        ("idle", "Prêt pour la synchronisation")
    };
    json!({"state":state,"label":label,"lastSuccess":last,"nextSync":next})
}
