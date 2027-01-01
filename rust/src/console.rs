//! Small, typed command set shared by the local console, pipes and Relais.
//! A snapshot is data, never an authenticated handle to a running portal.
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::time::{SystemTime, UNIX_EPOCH};

pub const COMMANDS: &[(&str, &str)] = &[
    ("inventory.count", "Nombre de lignes du relevé chargé"),
    ("inventory.summary", "Date et taille du relevé chargé"),
    ("workspace.sections", "Rubriques liées à cette conversation"),
    ("ticket.summary", "Numéro et titre du ticket autorisé"),
    (
        "tickets.search",
        "Chercher un numéro ou des mots dans les titres de la sélection autorisée",
    ),
];
pub const HELP: &str = "inventory count | inventory summary | workspace sections | ticket show NUMÉRO | tickets search MOTS";
#[derive(Clone, PartialEq, Debug)]
pub enum Command {
    Count,
    Inventory,
    Sections,
    Ticket(Option<u64>),
    Search(String),
}
impl Command {
    pub fn parse(line: &str) -> Option<Self> {
        if line.len() > 128 || line.contains(['\n', '\r']) {
            return None;
        }
        if let Some(q) = line
            .strip_prefix("tickets search ")
            .or_else(|| line.strip_prefix("tickets.search "))
        {
            return Self::search(q);
        }
        let mut words = line.split_ascii_whitespace();
        match (words.next()?, words.next(), words.next(), words.next()) {
            ("inventory", Some("count"), None, None) => Some(Self::Count),
            ("inventory", Some("summary"), None, None) => Some(Self::Inventory),
            ("workspace", Some("sections"), None, None) => Some(Self::Sections),
            ("ticket", Some("show"), Some(s), None)
                if !s.starts_with('0') && s.bytes().all(|c| c.is_ascii_digit()) =>
            {
                Some(Self::Ticket(Some(s.parse().ok()?)))
            }
            (name, None, None, None) => Self::named(name),
            _ => None,
        }
    }
    pub fn named(name: &str) -> Option<Self> {
        match name {
            "inventory.count" => Some(Self::Count),
            "inventory.summary" => Some(Self::Inventory),
            "workspace.sections" => Some(Self::Sections),
            "ticket.summary" => Some(Self::Ticket(None)),
            _ => None,
        }
    }
    fn search(q: &str) -> Option<Self> {
        (q.len() <= 110 && plain(q)).then(|| Self::Search(q.trim().to_owned()))
    }
    pub fn from_call(name: &str, args: &Value) -> Option<Self> {
        if name == "tickets.search" && args.as_object()?.len() == 1 {
            return Self::search(args.get("query")?.as_str()?);
        }
        if args != &json!({}) {
            return None;
        }
        Self::named(name)
    }
    pub fn params(name: &str) -> Value {
        if name == "tickets.search" {
            json!({"query":"text"})
        } else {
            json!({})
        }
    }
    pub fn name(&self) -> &'static str {
        COMMANDS[match self {
            Self::Count => 0,
            Self::Inventory => 1,
            Self::Sections => 2,
            Self::Ticket(_) => 3,
            Self::Search(_) => 4,
        }]
        .0
    }
}
#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
pub struct Ticket {
    pub id: u64,
    pub title: String,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Snapshot {
    pub revision: u64,
    pub read_at: String,
    pub rows: usize,
    pub ticket: Option<Ticket>,
    #[serde(default)]
    pub selection: Vec<Ticket>,
}
fn plain(s: &str) -> bool {
    !s.trim().is_empty()
        && s.encode_utf16().count() <= 180
        && !s
            .chars()
            .any(|c| c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
}
// Every authorized title must fit in the product's confirmation dialog.
pub const MAX_SELECTION: usize = 10;
impl Snapshot {
    pub fn valid(&self) -> bool {
        let mut ids = std::collections::BTreeSet::new();
        self.selection.len() <= MAX_SELECTION
            && self.selection.len() <= self.rows
            && (self.selection.is_empty() || self.ticket.is_none())
            && self
                .selection
                .iter()
                .all(|t| t.id > 0 && ids.insert(t.id) && plain(&t.title))
            && self.revision > 0
            && plain(&self.read_at)
            && self
                .ticket
                .as_ref()
                .is_none_or(|t| t.id > 0 && self.rows > 0 && plain(&t.title))
    }
    pub fn execute(&self, command: Command) -> Option<Value> {
        if !self.valid() {
            return None;
        }
        Some(match command {
            Command::Count => json!(self.rows),
            Command::Inventory => json!({"rows":self.rows,"readAt":self.read_at}),
            Command::Sections => {
                if self.ticket.is_some() || !self.selection.is_empty() {
                    json!(["inventory", "ticket"])
                } else {
                    json!(["inventory"])
                }
            }
            Command::Search(query) => {
                if self.selection.is_empty() || Command::search(&query).is_none() {
                    return None;
                }
                let query = query.to_lowercase();
                let result: Vec<_> = self
                    .selection
                    .iter()
                    .filter(|t| {
                        let data = format!("#{} {}", t.id, t.title.to_lowercase());
                        query.split_whitespace().all(|word| {
                            if let Some(number) = word.strip_prefix('#') {
                                return number == t.id.to_string();
                            }
                            if word.chars().count() < 3 || word.bytes().all(|b| b.is_ascii_digit())
                            {
                                return data
                                    .split(|c: char| !c.is_alphanumeric())
                                    .any(|part| part == word);
                            }
                            data.contains(word)
                        })
                    })
                    .collect();
                json!(result)
            }
            Command::Ticket(id) => {
                let t = self
                    .ticket
                    .as_ref()
                    .filter(|t| id.is_none_or(|n| n == t.id))?;
                json!({"id":t.id,"title":t.title})
            }
        })
    }
}
#[derive(Serialize, Clone, Copy)]
#[serde(rename_all = "lowercase")]
pub enum Origin {
    Cli,
    Gui,
    Relais,
    Api,
}
#[derive(Serialize, Clone, Copy)]
#[serde(rename_all = "lowercase")]
pub enum Status {
    Started,
    Ok,
    Denied,
    Error,
    Cancelled,
}
#[derive(Serialize, Clone, Copy)]
pub struct Trace {
    ts: u64,
    app: &'static str,
    revision: u64,
    id: u64,
    name: &'static str,
    origin: Origin,
    status: Status,
}
impl Trace {
    /// Name must come from the compiled registry, never from a caller's string.
    pub fn new(revision: u64, id: u64, name: &'static str, origin: Origin) -> Self {
        Self {
            ts: now(),
            app: "GLPI-Pilot",
            revision,
            id,
            name,
            origin,
            status: Status::Started,
        }
    }
    pub fn finish(self, status: Status) -> Self {
        Self {
            ts: now(),
            status,
            ..self
        }
    }
    pub fn line(self) -> String {
        json!(self).to_string()
    }
}
pub fn now() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(u64::MAX, |d| d.as_secs())
}
