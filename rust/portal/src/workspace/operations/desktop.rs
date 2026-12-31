//! Same user, lock and atomic encrypted file as the operation list. No
//! payloads, query strings, exception text or ticket contents in this journal.
use super::*;
use serde_json::{Value, json};
use std::collections::{BTreeSet, VecDeque};

const SOURCES: usize = 100;
fn valid_id(id: &str) -> bool {
    id.len() <= 80
        && id
            .bytes()
            .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'-' | b'_'))
}
fn valid_name(name: &str) -> bool {
    !name.is_empty()
        && name.encode_utf16().count() <= 120
        && name
            .chars()
            .all(|c| c.is_alphanumeric() || " ._()-'’".contains(c))
}

pub(crate) struct Source {
    id: String,
    name: String,
    ticket_path: bool,
}

impl Source {
    pub(crate) fn checked(home: &str, settings: &Value) -> Result<Self> {
        let portal = settings["portalUrl"].as_str().ok_or(INVALID)?;
        let url = url::Url::parse(portal).map_err(|_| INVALID)?;
        if url.scheme() != "https"
            || !url.username().is_empty()
            || url.password().is_some()
            || portal.contains(['\\', '@'])
            || portal.chars().any(char::is_control)
            || crate::site::Site::parse(home).is_none_or(|s| s.home() != home)
        {
            return Err(INVALID);
        }
        let mut clean = url;
        clean.set_query(None);
        clean.set_fragment(None);
        let full = format!("{home}front/ticket.php");
        let ticket_path = clean.as_str() == full;
        if !ticket_path && clean.as_str().trim_end_matches('/') != home.trim_end_matches('/') {
            return Err(INVALID);
        }
        let id = settings["activeSourceId"].as_str().unwrap_or_default();
        let mut profiles = settings["sources"]
            .as_array()
            .into_iter()
            .flatten()
            .filter(|s| s["id"] == id);
        let matched = profiles.next();
        let bound = !id.is_empty()
            && valid_id(id)
            && profiles.next().is_none()
            && matched.is_some_and(|s| s["url"] == portal);
        let name = matched
            .filter(|_| bound)
            .and_then(|s| s["name"].as_str())
            .filter(|s| valid_name(s))
            .unwrap_or("Source courante");
        Ok(Self {
            id: if bound { id.to_owned() } else { String::new() },
            name: name.into(),
            ticket_path,
        })
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct Health {
    id: String,
    name: String,
    success: Option<i64>,
    attempt: i64,
    failures: u16,
    last: State,
}

impl Health {
    fn view(&self) -> Value {
        let at = |t| chrono::DateTime::<chrono::Utc>::from_timestamp(t, 0).map(|d| d.to_rfc3339());
        json!({"sourceId":self.id,"name":self.name,"lastSuccess":self.success.and_then(at),
        "lastAttempt":at(self.attempt),"consecutiveFailures":self.failures,"lastError":detail(self.last,None)})
    }
}
fn detail(state: State, count: Option<usize>) -> String {
    match state {
        State::Running => "",
        State::Cancelled => "Opération annulée.",
        State::Collected => return count.map(|n| format!("{n} titres")).unwrap_or_default(),
        State::Review => "Lecture incomplète.",
        State::Interrupted => {
            "La session précédente s’est arrêtée avant la fin de cette opération."
        }
        State::Timeout => "Délai dépassé.",
        State::Denied => "Accès refusé.",
        State::Io => "Lecture du fichier impossible.",
        State::Invalid => "Données invalides.",
        State::Failed => "Échec de la collecte.",
    }
    .into()
}
impl Book {
    pub(super) fn valid_health(&self) -> bool {
        let mut seen = BTreeSet::new();
        let ok = |t| t >= 0 && chrono::DateTime::<chrono::Utc>::from_timestamp(t, 0).is_some();
        self.health.len() <= SOURCES
            && self.health.iter().all(|h| {
                valid_id(&h.id)
                    && seen.insert(&h.id)
                    && valid_name(&h.name)
                    && ok(h.attempt)
                    && h.success.is_none_or(ok)
                    && h.failures <= 999
                    && !matches!(
                        h.last,
                        State::Running | State::Interrupted | State::Cancelled
                    )
                    && (h.failures == 0) == (h.last == State::Collected)
                    && (h.failures != 0 || h.success == Some(h.attempt))
            })
    }
    fn record(&mut self, source: &Source, state: State, at: i64) {
        if matches!(
            state,
            State::Running | State::Interrupted | State::Cancelled
        ) {
            return;
        }
        let index = match self.health.iter().position(|v| v.id == source.id) {
            Some(n) => n,
            None => {
                if self.health.len() == SOURCES {
                    self.health.remove(0);
                }
                self.health.push(Health {
                    id: source.id.clone(),
                    name: source.name.clone(),
                    success: None,
                    attempt: at,
                    failures: 0,
                    last: state,
                });
                self.health.len() - 1
            }
        };
        let row = &mut self.health[index];
        row.attempt = at;
        row.last = state;
        if state == State::Collected {
            row.success = Some(at);
            row.failures = 0;
        } else {
            row.failures = (row.failures + 1).min(999);
        }
    }
}

impl Entry {
    pub(super) fn desktop_detail(&self) -> String {
        detail(self.state, self.count)
    }
}

impl Log {
    fn start_at(&mut self, source: &Source, id: String, start: i64) -> Result<()> {
        if self.book.rows.first().is_some_and(|e| e.end.is_none())
            || !team::identifier(&id)
            || self.book.rows.iter().any(|e| e.id == id)
            || start < 0
        {
            return Err(INVALID);
        }
        self.book.insert(id, start);
        self.book.rows[0].portal = Some(source.ticket_path);
        self.save()
    }
    pub(crate) fn start_desktop(&mut self, source: &Source) -> Result<()> {
        self.start_at(source, team::guid()?, automation::now())
    }
    fn finish_at(
        &mut self,
        source: &Source,
        state: State,
        count: Option<usize>,
        at: i64,
    ) -> Result<()> {
        if state == State::Running
            || at < 0
            || self
                .book
                .rows
                .first()
                .is_none_or(|row| row.portal != Some(source.ticket_path))
        {
            return Err(INVALID);
        }
        self.book
            .finish(state, count.filter(|&n| n <= 100_000), at)?;
        self.book.record(source, state, at);
        self.save().map_err(|_| UNSAVED)
    }
    pub(crate) fn finish_desktop(
        mut self,
        source: &Source,
        state: State,
        count: Option<usize>,
    ) -> Result<()> {
        self.finish_at(source, state, count, automation::now())
    }
    pub(crate) fn matches_site(&self, home: &str) -> bool {
        self.home == home
    }
    pub(crate) fn snapshot(&self, trace: &Trace) -> Value {
        let health: Vec<_> = self.book.health.iter().map(Health::view).collect();
        let log = trace.lines(&self.home);
        json!({"entries":self.entries(),"log":log,"health":health})
    }
}

/// Like 6.4, messages belong only to the running session and are FIFO.
/// They are generated from typed outcomes, never raw browser events.
#[derive(Default)]
pub(crate) struct Trace {
    home: String,
    messages: VecDeque<String>,
}
impl Trace {
    fn push(&mut self, home: &str, message: String) {
        if self.home != home {
            self.home = home.to_owned();
            self.messages.clear();
        }
        if self.messages.len() == CAP {
            self.messages.pop_front();
        }
        self.messages.push_back(message);
    }
    pub(crate) fn record(&mut self, home: &str, state: State) {
        let (label, code) = state.label();
        self.push(home, format!("{label} · {code}"));
    }
    fn lines(&self, home: &str) -> Vec<&str> {
        if self.home != home {
            return Vec::new();
        }
        self.messages.iter().map(String::as_str).collect()
    }
}

#[cfg(test)]
mod tests;
