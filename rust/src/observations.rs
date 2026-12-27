//! Ticket observations. No URL, filename, content, user name, or browser state.
use serde::{Deserialize, Serialize};

#[derive(Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Link {
    ticket: String,
    identity: String,
    resource: String,
    path_matches: bool,
    require_ticket: bool,
    parameters: Vec<(String, String)>,
}

fn valid_id(id: &str) -> bool {
    (1..=20).contains(&id.len())
        && id.bytes().all(|c| c.is_ascii_digit())
        && id.bytes().any(|c| c != b'0')
}

impl Link {
    pub fn allowed(&self) -> bool {
        if !self.path_matches
            || !valid_id(&self.ticket)
            || !valid_id(&self.identity)
            || self.parameters.len() > 4
        {
            return false;
        }
        let mut keys = std::collections::HashSet::new();
        for (key, value) in &self.parameters {
            if !keys.insert(key.as_str())
                || !match key.as_str() {
                    "id" | "docid" => value == &self.identity,
                    "tickets_id" | "items_id" => value == &self.ticket,
                    "itemtype" => value == "Ticket",
                    _ => false,
                }
            {
                return false;
            }
        }
        if self.resource == "document" {
            // GLPI can display a bare docid. A redirect must never strip a
            // binding already established by the previous hop.
            let pair = keys.contains("items_id");
            return keys.contains("docid")
                && !keys.contains("id")
                && pair == keys.contains("itemtype")
                && (!self.require_ticket || keys.contains("tickets_id") || pair);
        }
        matches!(
            self.resource.as_str(),
            "ticket"
                | "problem"
                | "change"
                | "computer"
                | "monitor"
                | "printer"
                | "networkequipment"
                | "peripheral"
                | "phone"
                | "software"
                | "user"
                | "group"
        ) && keys.len() == 1
            && keys.contains("id")
            && (self.resource != "ticket"
                || self.ticket.trim_start_matches('0') != self.identity.trim_start_matches('0'))
    }
}

pub fn extension(suffix: &str) -> &str {
    match suffix {
        ".pdf" | ".txt" | ".csv" | ".png" | ".jpg" | ".jpeg" | ".gif" | ".webp" | ".docx"
        | ".xlsx" | ".pptx" | ".zip" | ".odt" | ".ods" => suffix,
        _ => ".bin",
    }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Task {
    // All values are DateTime ticks on the same local time scale as the
    // observation. A supplied but unreadable deadline blocks any fallback.
    observed: i64,
    explicit: bool,
    due: Option<i64>,
    planned_end: Option<i64>,
    finished: bool,
    status: String,
}

#[derive(Serialize, Debug, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct Deadline {
    pub source: &'static str,
    pub completed: Option<bool>,
    pub overdue: Option<bool>,
}

impl Task {
    pub fn assess(&self) -> Deadline {
        let completed = match self.status.as_str() {
            _ if self.finished => Some(true),
            "fait" | "faite" | "terminee" | "termine" | "done" | "completed" | "2" => Some(true),
            "a faire" | "en cours" | "todo" | "to do" | "not done" | "1" => Some(false),
            _ => None,
        };
        let (source, date) = if self.explicit {
            ("due", self.due)
        } else {
            ("plannedEnd", self.planned_end)
        };
        Deadline {
            source: if date.is_some() { source } else { "unknown" },
            completed,
            overdue: date
                .zip(completed)
                .map(|(due, done)| !done && due < self.observed),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn link(resource: &str, query: &str) -> Link {
        Link {
            ticket: "42".into(),
            identity: "7".into(),
            resource: resource.into(),
            path_matches: true,
            require_ticket: false,
            parameters: query
                .split('&')
                .map(|pair| {
                    let (k, v) = pair.split_once('=').unwrap();
                    (k.into(), v.into())
                })
                .collect(),
        }
    }

    #[test]
    fn redirects_cannot_detach_an_attachment() {
        let mut doc = link("document", "docid=7");
        assert!(doc.allowed());
        doc.require_ticket = true;
        assert!(!doc.allowed());
        for binding in [
            "tickets_id=42",
            "items_id=42&itemtype=Ticket",
            "itemtype=Ticket&tickets_id=42&items_id=42",
        ] {
            let mut doc = link("document", &format!("docid=7&{binding}"));
            doc.require_ticket = true;
            assert!(doc.allowed());
        }
    }

    #[test]
    fn malformed_or_ambiguous_documents_are_rejected() {
        for query in [
            "id=7",
            "docid=8",
            "docid=7&docid=7",
            "docid=7&items_id=42",
            "docid=7&itemtype=Ticket",
            "docid=7&tickets_id=41",
            "docid=7&itemtype=Problem&items_id=42",
            "docid=7&tickets_id=42&items_id=42",
            "docid=7&update=1",
        ] {
            assert!(!link("document", query).allowed(), "{query}");
        }
    }

    #[test]
    fn relations_bind_the_type_path_and_identity() {
        for kind in [
            "ticket",
            "problem",
            "change",
            "computer",
            "monitor",
            "printer",
            "networkequipment",
            "peripheral",
            "phone",
            "software",
            "user",
            "group",
        ] {
            let mut item = link(kind, "id=7");
            assert!(item.allowed());
            item.path_matches = false;
            assert!(!item.allowed());
        }
        assert!(!link("other", "id=7").allowed());
        assert!(!link("ticket", "id=7&withtemplate=1").allowed());
        let mut own = link("ticket", "id=0042");
        own.identity = "0042".into();
        assert!(!own.allowed());
        own.resource = "problem".into();
        assert!(own.allowed());
        for id in ["0", "00", "-1", "１２", "1.5", "123456789012345678901"] {
            assert!(!valid_id(id));
        }
    }

    #[test]
    fn archive_only_preserves_known_suffixes() {
        for suffix in [".pdf", ".ods", ".png", ".docx", ".zip"] {
            assert_eq!(extension(suffix), suffix);
        }
        for suffix in [".exe", ".lnk", ".pdf:stream", "../a", ""] {
            assert_eq!(extension(suffix), ".bin");
        }
    }

    #[test]
    fn due_is_measured_at_observation_and_never_guessed_from_creation() {
        let mut task = Task {
            observed: 20,
            explicit: true,
            due: Some(20),
            planned_end: Some(18),
            finished: false,
            status: "a faire".into(),
        };
        assert_eq!(
            task.assess(),
            Deadline {
                source: "due",
                completed: Some(false),
                overdue: Some(false)
            }
        );
        task.due = None;
        assert_eq!(task.assess().overdue, None);
        task.explicit = false;
        assert_eq!(
            task.assess(),
            Deadline {
                source: "plannedEnd",
                completed: Some(false),
                overdue: Some(true)
            }
        );
        task.status.clear();
        assert_eq!(task.assess().overdue, None);
        task.finished = true;
        assert_eq!(task.assess().overdue, Some(false));
        task.planned_end = None;
        assert_eq!(task.assess().source, "unknown");
    }
}
