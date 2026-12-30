//! Interpret only the headers and explicit overrides of the current file.
use super::Result;
use regex::Regex;
use std::{collections::BTreeMap, sync::LazyLock};
use unicode_normalization::{UnicodeNormalization, char::is_combining_mark};
#[derive(serde::Deserialize, serde::Serialize)]
pub struct Role {
    pub key: String,
    pub label: String,
    pub aliases: Vec<String>,
}
pub static ROLES: LazyLock<Vec<Role>> =
    LazyLock::new(|| serde_json::from_str(include_str!("roles.json")).expect("built-in roles"));
pub type Overrides = BTreeMap<String, String>;
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Binding {
    pub key: &'static str,
    pub label: &'static str,
    pub index: Option<usize>,
    pub header: String,
    pub state: &'static str,
}
pub fn norm(s: &str) -> String {
    s.nfd()
        .filter(|c| !is_combining_mark(*c))
        .flat_map(char::to_lowercase)
        .map(|c| if c.is_alphanumeric() { c } else { ' ' })
        .collect::<String>()
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
}
/// A subgroup path is a sequence of NFC labels. A literal filter preserves
/// spaces and punctuation. This key is for matching, never for display.
pub fn category_key(raw: &str, hierarchical: bool) -> String {
    let value = if hierarchical {
        raw.nfc()
            .collect::<String>()
            .split('>')
            .map(str::trim)
            .collect::<Vec<_>>()
            .join(">")
    } else {
        raw.to_owned()
    };
    value
        .chars()
        .map(|c| {
            let mut upper = c.to_uppercase();
            let first = upper.next().unwrap_or(c);
            if upper.next().is_some() { c } else { first }
        })
        .collect()
}
fn stripped(raw: &str) -> Option<&str> {
    let (a, b) = raw.trim().strip_suffix(')')?.rsplit_once('(')?;
    (a.ends_with(char::is_whitespace)
        && !b.starts_with('0')
        && b.bytes().all(|d| d.is_ascii_digit())
        && (b.len() > 1 || b > "1"))
        .then_some(a.trim_end())
}
struct Header {
    full: String,
    simple: String,
    location: String,
}
impl Header {
    fn new(raw: &str) -> Self {
        static PARTS: LazyLock<Regex> =
            LazyLock::new(|| Regex::new(r"\s+(?:-|–|—|>|/)\s+|\s*[:：>]\s*|[\r\n]+").unwrap());
        let parts = PARTS
            .split(raw.trim())
            .map(norm)
            .filter(|s| !s.is_empty())
            .collect::<Vec<_>>();
        let mut words = &parts[..];
        if words.len() > 1 && matches!(words[0].as_str(), "ticket" | "tickets") {
            words = &words[1..]
        }
        if words.len() > 1
            && matches!(
                words[0].as_str(),
                "general" | "caracteristiques" | "characteristics"
            )
        {
            words = &words[1..]
        }
        let simple = words.join(" ");
        let location = if words.len() == 2
            && matches!(words[0].as_str(), "lieu" | "location" | "localisation")
        {
            words[1].clone()
        } else {
            String::new()
        };
        Self {
            full: norm(raw),
            simple,
            location,
        }
    }
    fn matches(&self, key: &str, aliases: &[String]) -> bool {
        aliases.iter().any(|a| {
            *a == self.full
                || *a == self.simple
                || matches!(key, "postal" | "city") && *a == self.location
        })
    }
}
pub fn validate(headers: &[String], map: &Overrides) -> Result<()> {
    if map.iter().any(|(k, v)| {
        !ROLES.iter().any(|r| &r.key == k) || !headers.contains(v) || v.encode_utf16().count() > 500
    }) {
        return Err("Rôle ou colonne inconnus. Utilisez les intitulés du relevé ouvert.");
    }
    Ok(())
}
pub fn resolve(headers: &[String], settings: &Overrides) -> Vec<Binding> {
    let inputs = headers.iter().map(|h| Header::new(h)).collect::<Vec<_>>();
    let bases = headers
        .iter()
        .map(|h| stripped(h).map(Header::new))
        .collect::<Vec<_>>();
    ROLES
        .iter()
        .map(|role| {
            let key = role.key.as_str();
            let aliases = role.aliases.iter().map(|a| norm(a)).collect::<Vec<_>>();
            let auto = || {
                inputs
                    .iter()
                    .enumerate()
                    .filter(|(i, h)| {
                        h.matches(key, &aliases)
                            || bases[*i].as_ref().is_some_and(|b| {
                                b.matches(key, &aliases) && inputs.iter().any(|s| s.full == b.full)
                            })
                    })
                    .map(|(i, _)| i)
                    .collect::<Vec<_>>()
            };
            let target = settings.get(key).map(String::as_str).unwrap_or("");
            let exact = !target.trim().is_empty();
            let mut state = if exact { "configured" } else { "auto" };
            let mut indices = if exact {
                headers
                    .iter()
                    .enumerate()
                    .filter(|(_, h)| *h == target)
                    .map(|(i, _)| i)
                    .collect::<Vec<_>>()
            } else {
                auto()
            };
            if exact && indices.is_empty() {
                state = "configured-normalized";
                let v = Header::new(target);
                if !v.full.is_empty() && inputs.iter().any(|s| s.full == v.full) {
                    indices = (0..inputs.len())
                        .filter(|&i| {
                            inputs[i].full == v.full
                                || bases[i].as_ref().is_some_and(|b| b.full == v.full)
                        })
                        .collect();
                } else if v.matches(key, &aliases) {
                    state = "configured-alias";
                    indices = auto();
                }
            }
            let index = match indices.as_slice() {
                [i] => Some(*i),
                _ => {
                    state = if indices.is_empty() {
                        if exact { "missing-override" } else { "missing" }
                    } else {
                        "ambiguous"
                    };
                    None
                }
            };
            Binding {
                key,
                label: &role.label,
                index,
                header: index.map_or_else(|| target.to_string(), |i| headers[i].clone()),
                state,
            }
        })
        .collect()
}
