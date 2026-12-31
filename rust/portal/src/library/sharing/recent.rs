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

/// What the last exchange of this session left behind. Kept in memory only:
/// after a restart the stored success is shown again, never an old failure.
#[derive(Clone, Debug, PartialEq, Eq)]
pub(crate) enum Outcome {
    Done {
        sent: u64,
        received: u64,
        pending: u64,
    },
    Interrupted,
    Unreachable,
    Unreadable,
}
impl Outcome {
    pub(crate) fn of(result: std::result::Result<&Value, &str>) -> Self {
        let count = |v: &Value| v.as_u64().unwrap_or(0);
        match result {
            Ok(v) => Self::Done {
                sent: count(&v["exchanged"]["sent"]),
                received: count(&v["exchanged"]["received"]),
                pending: count(&v["pendingTickets"]) + count(&v["pendingTeam"]),
            },
            // Only a missing destination is reported as unavailable. Any
            // other refusal asks a person to check the share.
            Err(e) if e == crate::team::IO || e == crate::central::DB => Self::Unreachable,
            Err(_) => Self::Unreadable,
        }
    }
    // What a person can do next. The detail of a refusal is never shown:
    // it may quote a path or a server answer.
    fn advice(&self, postgres: bool) -> &'static str {
        match self {
            Self::Done { .. } | Self::Interrupted => "",
            Self::Unreachable if postgres => {
                "Vérifiez la connexion, le certificat TLS et les droits PostgreSQL. Une prochaine synchronisation reprendra les échanges en attente."
            }
            Self::Unreachable => {
                "Vérifiez le dossier commun, la connexion réseau et les droits de la session Windows. La prochaine synchronisation reprendra les échanges en attente."
            }
            Self::Unreadable => {
                "Le registre partagé est incomplet, altéré ou associé à une autre réplique. Rien n’a été remplacé sur ce poste."
            }
        }
    }
    /// Same states and labels as the 6.4 calendar after a manual exchange.
    pub(crate) fn show(&self, postgres: bool, view: &mut Value) {
        let (state, label) = match self {
            Self::Done {
                sent,
                received,
                pending,
            } => {
                let mut label = format!("Synchronisé · {sent} envois, {received} réceptions");
                if *pending > 0 {
                    label.push_str(&format!(" · {pending} en attente"));
                }
                ("ready", label)
            }
            Self::Interrupted => (
                "paused",
                "Synchronisation interrompue · reprise possible".to_owned(),
            ),
            Self::Unreachable if postgres => (
                "offline",
                "Central indisponible · modifications conservées localement".to_owned(),
            ),
            Self::Unreachable => (
                "offline",
                "Dossier partagé indisponible · modifications conservées localement".to_owned(),
            ),
            Self::Unreadable => (
                "attention",
                "Partage à vérifier · données locales conservées".to_owned(),
            ),
        };
        view["state"] = json!(state);
        view["label"] = json!(label);
    }
}

/// The last exchange of this session as the library page reads it back:
/// its outcome, the documents of the last success and when it was tried.
pub(crate) struct Shown<'a> {
    pub(crate) outcome: &'a Outcome,
    pub(crate) counts: (u64, u64),
    pub(crate) at: &'a str,
}
impl Settings {
    /// The exchange block of library.get in 6.4. The publication chronology
    /// of the collector and the conflicts of the last exchange are not
    /// tracked by this client: they stay empty rather than guessed.
    pub(crate) fn exchange_state(
        &self,
        timing: &Value,
        shown: Option<Shown>,
        tickets: u64,
        team: u64,
    ) -> Value {
        let enabled = self.sync_mode != "local";
        let mut view = json!({"state":timing["state"],"label":timing["label"]});
        let (mut error, mut attempt, mut counts) = ("", Value::Null, (0, 0));
        if !enabled {
            view = json!({"state":"local","label":"Données enregistrées sur ce poste"});
        } else if let Some(shown) = shown.filter(|_| timing["state"] == "idle") {
            shown.outcome.show(self.postgres(), &mut view);
            error = shown.outcome.advice(self.postgres());
            attempt = json!(shown.at);
            counts = shown.counts;
        }
        json!({"state":view["state"],"label":view["label"],"lastError":error,"mode":self.sync_mode,
            "enabled":enabled,"simulated":false,"automatic":enabled&&self.auto_sync,
            "lastAttempt":attempt,"lastSuccess":timing["lastSuccess"],
            "lastTicketPublication":null,"lastTicketImport":null,"importDelayGrowing":false,"importBehind":false,
            "nextSync":timing["nextSync"],"pending":tickets+team,"pendingTickets":tickets,
            "pendingContributions":team,"pushed":counts.0,"pulled":counts.1,"conflicts":0})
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
