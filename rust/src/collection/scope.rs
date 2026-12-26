//! Validate every filter before using a scope. Unknown columns must still be
//! rejected by the inventory planner rather than dropped from the selection.

use chrono::NaiveDate;
use serde::{Deserialize, Serialize};
use std::collections::HashSet;

#[derive(Clone, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct LibraryCollectionFieldFilter {
    pub column: String,
    pub values: Vec<String>,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct LibraryCollectionScope {
    pub version: i32,
    pub enabled: bool,
    pub date_role: String,
    pub from_date: String,
    pub to_date: String,
    pub ticket_ids: Vec<String>,
    pub text: String,
    pub similar_subject: String,
    pub fields: Vec<LibraryCollectionFieldFilter>,
}

impl Default for LibraryCollectionScope {
    fn default() -> Self {
        Self {
            version: 1,
            enabled: false,
            date_role: "created".into(),
            from_date: String::new(),
            to_date: String::new(),
            ticket_ids: vec![],
            text: String::new(),
            similar_subject: String::new(),
            fields: vec![],
        }
    }
}

fn valid_date(value: &str) -> bool {
    value.is_empty()
        || value.len() == 10
            && !value.starts_with("0000")
            && NaiveDate::parse_from_str(value, "%Y-%m-%d")
                .is_ok_and(|day| day.to_string() == value)
}

impl LibraryCollectionScope {
    pub fn validate(&self) -> Result<(), &'static str> {
        let over = |s: &str, limit| s.encode_utf16().nth(limit).is_some();
        let mut columns = HashSet::new();
        if self.version != 1
            || !matches!(
                self.date_role.as_str(),
                "created" | "updated" | "resolved" | "closed" | "due"
            )
            || !valid_date(&self.from_date)
            || !valid_date(&self.to_date)
            || !self.to_date.is_empty() && self.from_date > self.to_date
            || self.ticket_ids.len() > 10000
            || self.ticket_ids.iter().any(|id| {
                id.len() > 20
                    || !id.bytes().all(|c| c.is_ascii_digit())
                    || id.parse::<u64>().unwrap_or_default() == 0
            })
            || over(&self.text, 2000)
            || over(&self.similar_subject, 2000)
            || self.fields.len() > 20
            || self.fields.iter().any(|field| {
                field.column.trim().is_empty()
                    || over(&field.column, 10000)
                    || !columns.insert(&field.column)
                    || !(1..=2048).contains(&field.values.len())
                    || field
                        .values
                        .iter()
                        .any(|v| v.trim().is_empty() || over(v, 2000))
            })
        {
            return Err(
                "Le périmètre de collecte contient un filtre invalide, une date incorrecte ou trop de valeurs.",
            );
        }
        Ok(())
    }
}

#[derive(Default, Debug, PartialEq, Eq)]
pub struct LibraryCollectionCoverage {
    selected: u64,
    complete: u64,
    missing: u64,
    partial: u64,
    changed: u64,
    unconfirmed: u64,
}

impl LibraryCollectionCoverage {
    pub fn add(&mut self, state: &str) -> Result<(), &'static str> {
        let count = match state {
            "complete" => &mut self.complete,
            "missing" => &mut self.missing,
            "partial" => &mut self.partial,
            "changed" => &mut self.changed,
            "unconfirmed" => &mut self.unconfirmed,
            _ => return Err("État de couverture de collecte inconnu."),
        };
        *count += 1;
        self.selected += 1;
        Ok(())
    }

    pub fn to_read(&self) -> u64 {
        self.selected - self.complete
    }

    pub fn percent(&self) -> Option<f64> {
        (self.selected != 0).then(|| {
            ((100.0 * self.complete as f64 / self.selected as f64) * 10.0).round_ties_even() / 10.0
        })
    }
}

impl Serialize for LibraryCollectionCoverage {
    fn serialize<S: serde::Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
        use serde::ser::SerializeStruct;
        let mut state = serializer.serialize_struct("LibraryCollectionCoverage", 8)?;
        state.serialize_field("selected", &self.selected)?;
        state.serialize_field("complete", &self.complete)?;
        state.serialize_field("missing", &self.missing)?;
        state.serialize_field("partial", &self.partial)?;
        state.serialize_field("changed", &self.changed)?;
        state.serialize_field("unconfirmed", &self.unconfirmed)?;
        state.serialize_field("toRead", &self.to_read())?;
        state.serialize_field("percent", &self.percent())?;
        state.end()
    }
}
