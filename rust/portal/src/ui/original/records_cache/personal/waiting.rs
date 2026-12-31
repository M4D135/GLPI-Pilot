//! Evidence for the personal handover. This is called only on a main read.
//! A separate tab never rewrites the last action or a manual correction.
use super::*;
use chrono::NaiveDateTime;
use glpi_pilot::{copies::lists::mapping::norm, history::parse_date, ticket::treatment::contains};
use sections::dates::occurrence;
#[cfg(test)]
mod tests;

struct Entry<'a> {
    time: NaiveDateTime,
    stamp: String,
    value: &'a Value,
}

#[derive(Default)]
struct Newest<'a> {
    entry: Option<Entry<'a>>,
    tied: bool,
}

impl<'a> Newest<'a> {
    fn consider(&mut self, raw: &str, value: &'a Value) -> Option<()> {
        // DateTime compares ticks of wall time, even when the displayed
        // timestamp carries the workstation's explicit local offset.
        let (_, stamp) = occurrence(raw)?;
        let time = parse_date(&stamp).or_else(|| {
            DateTime::parse_from_rfc3339(&stamp)
                .ok()
                .map(|t| t.naive_local())
        })?;
        if let Some(top) = &self.entry
            && time <= top.time
        {
            self.tied |= time == top.time;
        } else {
            self.entry = Some(Entry { time, stamp, value });
            self.tied = false;
        }
        Some(())
    }
}

fn author(raw: &str) -> String {
    let name = norm(raw);
    if name.is_empty() {
        String::new()
    } else {
        crate::hash(name).to_ascii_uppercase()
    }
}

fn action(raw: &str) -> &'static str {
    let message = norm(raw);
    if message.contains("attente du fournisseur")
        || message.contains("attente de la reponse du fournisseur")
        || message.contains("attente retour fournisseur")
    {
        "supplier"
    } else if message.contains("attente du demandeur")
        || message.contains("attente de votre reponse")
        || message.contains("attente retour demandeur")
    {
        "requester"
    } else if message.contains("a traiter en interne")
        || message.contains("attente de notre equipe")
    {
        "team"
    } else {
        "unknown"
    }
}

pub(super) fn latest(detail: &Value) -> Option<Value> {
    let mut timeline = Newest::default();
    for section in detail["sections"]
        .as_array()?
        .iter()
        .filter(|s| s["kind"] == "timeline")
    {
        let data = &section["data"];
        if data["complete"] != true {
            return None;
        }
        for row in data["rows"].as_array()? {
            if row.as_array()?.len() >= 4 {
                timeline.consider(row[1].as_str()?, row)?
            }
        }
    }
    // Keep individual observations. The insight table's deduplication
    // would hide a tie and incorrectly identify a party to contact.
    let mut native = Newest::default();
    let items = match detail.get("observedItems") {
        Some(value) => value.as_array()?.as_slice(),
        None => &[],
    };
    for item in items {
        if matches!(
            item["kind"].as_str(),
            Some("followup" | "task" | "solution")
        ) {
            native.consider(item["date"].as_str()?, item)?;
        }
    }
    if native.tied || timeline.tied {
        return None;
    }
    let observed = native.entry.as_ref();
    let row = timeline.entry.as_ref();
    let winner = match (observed, row) {
        (Some(a), Some(b)) if b.time > a.time => b,
        (Some(a), _) => a,
        (None, b) => b?,
    };
    let observed = observed.filter(|e| e.time == winner.time).map(|e| e.value);
    let row = row.filter(|e| e.time == winner.time).map(|e| e.value);
    if observed.is_some_and(|item| item["kind"] != "followup") {
        return None;
    }
    if let Some(row) = row {
        let kind = row[0].as_str()?;
        if !contains(kind, "suivi") && !contains(kind, "followup") {
            return None;
        }
    }
    let item = observed.unwrap_or(&Value::Null);
    let role = match norm(item["authorRole"].as_str().unwrap_or_default()).as_str() {
        "requester" | "demandeur" => "requester",
        "technician" | "technicien" => "team",
        "supplier" | "fournisseur" => "supplier",
        _ => "",
    };
    let native_author = author(item["author"].as_str().unwrap_or_default());
    let row_author = author(row.and_then(|r| r[2].as_str()).unwrap_or_default());
    if !native_author.is_empty() && !row_author.is_empty() && native_author != row_author {
        return None;
    }
    let fingerprint = if native_author.is_empty() {
        row_author
    } else {
        native_author
    };
    let message = match row {
        Some(row) => row[3].as_str()?,
        None => item["title"].as_str().unwrap_or_default(),
    };
    Some(
        json!({"at":winner.stamp,"role":role,"authorFingerprint":fingerprint,"action":action(message)}),
    )
}
