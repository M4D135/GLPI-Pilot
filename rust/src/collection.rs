//! Workstation collection policy. No browser, background task or replica sync.
//! The caller supplies its local time zone and owns the acquisition scope.

mod pacing;
pub mod pagination;
mod scope;

pub use pacing::{LibraryCollectionPacer, PacingHost};
pub use scope::{LibraryCollectionCoverage, LibraryCollectionFieldFilter, LibraryCollectionScope};

use chrono::{DateTime, NaiveDateTime, Timelike, Utc};
use serde::{Deserialize, Serialize};

const BAD_OPTIONS: &str =
    "Réglages de collecte invalides. Aucun rythme illimité ou parallèle n’est autorisé.";
const BAD_ZONE: &str = "Le fuseau de la plage de collecte n’est pas reconnu.";

/// The native host resolves Windows zone IDs and daylight-saving transitions.
/// A UTC-only host must refuse every other ID rather than guess a UTC offset.
pub trait TimeZones {
    fn known(&self, id: &str) -> bool;
    fn local_time(&self, id: &str, instant: DateTime<Utc>) -> Option<NaiveDateTime>;
}

impl TimeZones for Utc {
    fn known(&self, id: &str) -> bool {
        id.eq_ignore_ascii_case("UTC")
    }
    fn local_time(&self, id: &str, instant: DateTime<Utc>) -> Option<NaiveDateTime> {
        self.known(id).then(|| instant.naive_utc())
    }
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct LibraryCollectionOptions {
    pub version: i32,
    pub all_ticket_tabs: bool,
    pub large_inventory: bool,
    pub automatic: bool,
    pub interval_minutes: i32,
    pub delay_milliseconds: i32,
    pub batch_size: i32,
    pub batch_pause_seconds: i32,
    pub maximum_minutes: i32,
    pub start_minute: i32,
    pub end_minute: i32,
    pub time_zone: String,
    pub consecutive_error_limit: i32,
}

impl Default for LibraryCollectionOptions {
    // An absent local zone remains unresolved until the host supplies it.
    fn default() -> Self {
        Self {
            version: 1,
            all_ticket_tabs: false,
            large_inventory: false,
            automatic: false,
            interval_minutes: 120,
            delay_milliseconds: 3000,
            batch_size: 25,
            batch_pause_seconds: 30,
            maximum_minutes: 60,
            start_minute: 0,
            end_minute: 1440,
            time_zone: String::new(),
            consecutive_error_limit: 3,
        }
    }
}

impl LibraryCollectionOptions {
    pub fn new(local_zone: &str) -> Self {
        Self {
            time_zone: local_zone.into(),
            ..Self::default()
        }
    }

    pub fn validate(&self, zones: &impl TimeZones) -> Result<(), &'static str> {
        let minimum_delay = if self.large_inventory { 100 } else { 1000 };
        if self.version != 1
            || !(5..=10080).contains(&self.interval_minutes)
            || !(minimum_delay..=60000).contains(&self.delay_milliseconds)
            || !(1..=500).contains(&self.batch_size)
            || !(0..=3600).contains(&self.batch_pause_seconds)
            || !(1..=1440).contains(&self.maximum_minutes)
            || !(0..=1439).contains(&self.start_minute)
            || !(1..=1440).contains(&self.end_minute)
            || self.start_minute == self.end_minute
            || !(1..=10).contains(&self.consecutive_error_limit)
            || self.time_zone.encode_utf16().count() > 200
        {
            return Err(BAD_OPTIONS);
        }
        if self.time_zone.is_empty() || !zones.known(&self.time_zone) {
            return Err(BAD_ZONE);
        }
        Ok(())
    }

    pub fn allows(&self, utc: DateTime<Utc>, zones: &impl TimeZones) -> Result<bool, &'static str> {
        self.validate(zones)?;
        let local = zones.local_time(&self.time_zone, utc).ok_or(BAD_ZONE)?;
        let minute = (local.hour() * 60 + local.minute()) as i32;
        Ok(if self.start_minute < self.end_minute {
            (self.start_minute..self.end_minute).contains(&minute)
        } else {
            minute >= self.start_minute || minute < self.end_minute
        })
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct LibraryCollectionTiming {
    pub targeted: bool,
    pub all_tabs: bool,
    pub tickets: i32,
    pub reads: i32,
    pub requests: i32,
    pub work_seconds: f64,
}

#[derive(Clone, Debug, PartialEq, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct LibraryCollectionState {
    pub timings: Vec<LibraryCollectionTiming>,
    pub revision: i64,
    pub options: LibraryCollectionOptions,
    pub scope: LibraryCollectionScope,
    pub state: String,
    pub run_id: String,
    pub scope_run_id: String,
    pub next_at: Option<String>,
    pub last_success: Option<String>,
}

// C# exposes held as a computed read-only property. Never trust a saved value.
impl Serialize for LibraryCollectionState {
    fn serialize<S: serde::Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        use serde::ser::SerializeStruct;
        let mut state = serializer.serialize_struct("LibraryCollectionState", 10)?;
        state.serialize_field("timings", &self.timings)?;
        state.serialize_field("revision", &self.revision)?;
        state.serialize_field("options", &self.options)?;
        state.serialize_field("scope", &self.scope)?;
        state.serialize_field("state", &self.state)?;
        state.serialize_field("runId", &self.run_id)?;
        state.serialize_field("scopeRunId", &self.scope_run_id)?;
        state.serialize_field("nextAt", &self.next_at)?;
        state.serialize_field("lastSuccess", &self.last_success)?;
        state.serialize_field("held", &self.held())?;
        state.end()
    }
}

impl Default for LibraryCollectionState {
    fn default() -> Self {
        Self {
            timings: vec![],
            revision: 0,
            options: LibraryCollectionOptions::default(),
            scope: LibraryCollectionScope::default(),
            state: "idle".into(),
            run_id: String::new(),
            scope_run_id: String::new(),
            next_at: None,
            last_success: None,
        }
    }
}

impl LibraryCollectionState {
    pub fn held(&self) -> bool {
        matches!(
            self.state.as_str(),
            "paused" | "stopped" | "interrupted" | "attention"
        )
    }

    /// Input checks of TicketLibraryCollectionStore.SaveCollectionStateAsync.
    /// The revision comparison and durable write must still be atomic in the store.
    pub fn validate_for_save(
        &self,
        expected_revision: i64,
        zones: &impl TimeZones,
    ) -> Result<(), &'static str> {
        self.options.validate(zones)?;
        self.scope.validate()?;
        let valid_id =
            |id: &str| id.is_empty() || id.len() == 32 && id.bytes().all(|c| c.is_ascii_hexdigit());
        if expected_revision < 0
            || !matches!(
                self.state.as_str(),
                "idle"
                    | "running"
                    | "paused"
                    | "stopped"
                    | "interrupted"
                    | "attention"
                    | "completed"
                    | "budget"
            )
            || !valid_id(&self.run_id)
            || !valid_id(&self.scope_run_id)
            || [&self.next_at, &self.last_success]
                .into_iter()
                .flatten()
                .any(|d| DateTime::parse_from_rfc3339(d).is_err())
        {
            return Err("Point de reprise de collecte invalide.");
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests;
