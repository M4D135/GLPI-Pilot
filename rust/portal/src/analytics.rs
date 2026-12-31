//! Dated local inventories. The source binds both settings and denominators
//! to the verified GLPI context. No ticket, cookie or raw profile is saved.
#[cfg(windows)]
pub mod business;
use crate::{boards::Journal, queries::Query};
use chrono::NaiveDate;
use glpi_pilot::permissions::Role;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, HashMap, HashSet};
pub type Result<T> = std::result::Result<T, &'static str>;
pub const INVALID: &str = "Données statistiques invalides ou format non pris en charge.";
pub const LIMIT: usize = 4 * 1024 * 1024;
pub const STALE: &str = "Les données ou le périmètre ont changé. Relancez l’opération.";
pub fn bytes(v: &impl Serialize, limit: usize) -> Result<Vec<u8>> {
    let b = serde_json::to_vec_pretty(v).map_err(|_| INVALID)?;
    if b.len() > limit {
        return Err("Fichier statistique trop volumineux.");
    }
    Ok(b)
}
pub fn parse<T: serde::de::DeserializeOwned>(data: &[u8], limit: usize) -> Result<T> {
    if data.len() > limit {
        return Err(INVALID);
    }
    serde_json::from_slice(data.strip_prefix(b"\xef\xbb\xbf").unwrap_or(data)).map_err(|_| INVALID)
}
pub fn text(s: &str, n: usize) -> bool {
    !s.trim().is_empty() && s.encode_utf16().count() <= n && !s.chars().any(char::is_control)
}
pub fn guid(id: &str) -> bool {
    id.len() == 32 && id.bytes().all(|b| b.is_ascii_hexdigit()) && id.bytes().any(|b| b != b'0')
}
pub(crate) fn canonical(id: &str) -> Option<String> {
    if id.len() != 32
        && !(id.len() == 36 && [8, 13, 18, 23].iter().all(|&i| id.as_bytes()[i] == b'-'))
    {
        return None;
    }
    let s = id.replace('-', "").to_ascii_lowercase();
    (s.len() == 32 && s.bytes().all(|b| b.is_ascii_hexdigit())).then_some(s)
}
pub fn site_id(id: &str) -> String {
    canonical(id).unwrap_or_else(|| format!("{:x}", Sha256::digest(id))[..32].to_owned())
}
pub fn scope(site: &str, role: Role, context: &[[String; 2]]) -> Result<String> {
    if role == Role::User || context.is_empty() {
        return Err(STALE);
    }
    let mut keys = context.to_vec();
    keys.sort();
    Ok(format!(
        "{:x}",
        Sha256::digest(bytes(&(site, role, keys), 65536)?)
    ))
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(deny_unknown_fields)]
pub struct Book {
    pub key: String,
    pub version: u8,
    pub revision: u64,
    pub inventory: Inventory,
    pub queries: Vec<Query>,
    #[cfg(windows)]
    #[serde(default)]
    pub business: business::Business,
    pub journal: Journal,
}
impl Book {
    pub fn new(key: &str) -> Self {
        Self {
            key: key.into(),
            version: 1,
            revision: 0,
            inventory: Inventory {
                version: 1,
                entries: vec![],
            },
            queries: vec![],
            #[cfg(windows)]
            business: Default::default(),
            journal: Journal::default(),
        }
    }
    pub fn validate(&self, key: &str) -> Result<()> {
        if self.key != key || self.version != 1 {
            return Err(STALE);
        }
        self.inventory.validate(key)?;
        crate::queries::validate(&self.queries)?;
        #[cfg(windows)]
        self.business.check()?;
        self.journal.validate()?;
        Ok(())
    }
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Inventory {
    pub version: u8,
    pub entries: Vec<Population>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Population {
    pub source_key: String,
    pub site_id: String,
    pub site_label: String,
    pub unit: String,
    pub from_date: String,
    pub until_date: String,
    pub count: u32,
    #[serde(default)]
    pub reference: String,
    // Computed property in C#. Never trust a label supplied by the file.
    #[serde(default, skip_serializing)]
    pub unit_label: Option<String>,
}
pub(crate) fn date(s: &str) -> bool {
    s.len() == 10
        && s.as_bytes()[..4] != *b"0000"
        && NaiveDate::parse_from_str(s, "%Y-%m-%d").is_ok_and(|d| d.to_string() == s)
}
impl Population {
    pub fn key(&self) -> (String, &str, &str) {
        (site_id(&self.site_id), &self.unit, &self.from_date)
    }
}
impl Inventory {
    pub fn validate(&self, key: &str) -> Result<()> {
        if self.version != 1 || self.entries.len() > 10000 {
            return Err(INVALID);
        }
        let mut sorted = Vec::new();
        for row in &self.entries {
            if row.source_key != key
                || !text(key, 200)
                || canonical(&row.site_id).is_none()
                || !text(&row.site_label, 300)
                || !matches!(row.unit.as_str(), "people" | "workstations")
                || !(1..=1_000_000_000).contains(&row.count)
                || row.reference.encode_utf16().count() > 1000
                || row.reference.contains('\0')
                || !date(&row.from_date)
                || !date(&row.until_date)
                || row.from_date > row.until_date
            {
                return Err(
                    "Vérifiez la source, le site, l’unité, l’effectif et les deux dates ISO.",
                );
            }
            sorted.push((row.key(), row.until_date.as_str()));
        }
        sorted.sort_unstable();
        for w in sorted.windows(2) {
            let [((id, unit, _), end), ((other, u, start), _)] = w else {
                unreachable!()
            };
            if id == other && unit == u && end >= start {
                return Err(
                    "Périodes d’effectifs qui se chevauchent. Les deux dates sont incluses.",
                );
            }
        }
        bytes(self, LIMIT)?;
        Ok(())
    }
    pub fn merge(&self, key: &str, input: Self) -> Result<(Self, [usize; 3])> {
        input.validate(key)?;
        let mut next = self.clone();
        let indices: HashMap<_, _> = self
            .entries
            .iter()
            .enumerate()
            .map(|(i, e)| (e.key(), i))
            .collect();
        let mut counts = [0; 3];
        for mut row in input.entries {
            row.unit_label = None;
            if let Some(&i) = indices.get(&row.key()) {
                if next.entries[i] == row {
                    counts[2] += 1
                } else {
                    counts[1] += 1;
                    next.entries[i] = row
                }
            } else {
                counts[0] += 1;
                next.entries.push(row)
            }
        }
        next.validate(key)?;
        Ok((next, counts))
    }
}
pub type Sites = Vec<(String, String)>;
#[derive(Default, Debug)]
pub struct Coverage {
    pub rows: Vec<usize>,
    pub population: u64,
    pub sites: Vec<(String, usize, Option<u32>)>,
}
pub fn rate(n: usize, count: u64) -> Option<f64> {
    (count > 0).then(|| 100.0 * n as f64 / count as f64)
}
impl Inventory {
    pub fn coverage(
        &self,
        sites: &Sites,
        locations: &[String],
        indices: &[usize],
        unit: &str,
        when: &str,
        filtered: bool,
    ) -> Result<Coverage> {
        if !date(when) || !matches!(unit, "people" | "workstations") {
            return Err(INVALID);
        }
        let mut names = HashMap::new();
        let mut ids = HashSet::new();
        for (id, name) in sites {
            if !ids.insert(id) {
                return Err("Identifiants de sites ambigus.");
            }
            names
                .entry(name)
                .and_modify(|v| *v = None)
                .or_insert(Some(id));
        }
        let mut grouped: BTreeMap<_, Vec<usize>> = BTreeMap::new();
        for &idx in indices {
            if let Some(Some(id)) = names.get(locations.get(idx).ok_or(STALE)?) {
                grouped.entry(*id).or_default().push(idx);
            }
        }
        let valid: HashMap<_, _> = self
            .entries
            .iter()
            .filter(|e| {
                e.unit == unit && e.from_date.as_str() <= when && when <= e.until_date.as_str()
            })
            .map(|e| (site_id(&e.site_id), e.count))
            .collect();
        let mut out = Coverage::default();
        for (id, name) in sites {
            let mut rows = grouped.remove(id).unwrap_or_default();
            rows.sort_unstable();
            rows.dedup();
            let count = valid.get(id).copied();
            if rows.is_empty() && (filtered || count.is_none()) {
                continue;
            }
            out.sites.push((name.clone(), rows.len(), count));
            if let Some(n) = count {
                out.rows.extend(rows);
                out.population += u64::from(n);
            }
        }
        out.rows.sort_unstable();
        Ok(out)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    fn fixture() -> Value {
        serde_json::from_str(include_str!("../../parity/analytics.json")).unwrap()
    }
    fn inventory() -> Inventory {
        Inventory {
            version: 1,
            entries: serde_json::from_value(fixture()["cases"][0]["entries"].clone()).unwrap(),
        }
    }
    #[test]
    fn book_rejects_another_source_or_unknown_format() {
        let mut book = Book::new("source");
        book.validate("source").unwrap();
        assert!(book.validate("other").is_err());
        book.inventory.version += 1;
        assert!(book.validate("source").is_err());
    }
    #[test]
    fn reference_631_intervals_and_totals() {
        let f = fixture();
        for case in f["cases"].as_array().unwrap() {
            let inventory = Inventory {
                version: 1,
                entries: serde_json::from_value(case["entries"].clone()).unwrap(),
            };
            assert_eq!(inventory.validate("fixture").is_ok(), case["ok"], "{case}");
        }
        let inv = inventory();
        let sites = inv
            .entries
            .iter()
            .map(|e| (e.site_id.clone(), e.site_label.clone()))
            .collect();
        let names = ["Nord", "Nord", "Autre"].map(String::from);
        for case in f["rates"].as_array().unwrap() {
            let c = inv
                .coverage(
                    &sites,
                    &names,
                    &[0, 1, 2],
                    "people",
                    case["date"].as_str().unwrap(),
                    case["filtered"].as_bool().unwrap(),
                )
                .unwrap();
            assert_eq!(json!(c.rows), case["Rows"]);
            assert_eq!(c.population, case["Sample"]);
            assert_eq!(rate(c.rows.len(), c.population), case["Value"].as_f64());
        }
    }
    #[test]
    fn scope_ambiguous_names_and_strict_dates() {
        let ctx = [
            ["entities_id".into(), "9".into()],
            ["profiles_id".into(), "3".into()],
        ];
        assert!(scope("A", Role::User, &ctx).is_err());
        let k = scope("A", Role::Tech, &ctx).unwrap();
        assert_ne!(k, scope("B", Role::Tech, &ctx).unwrap());
        assert_ne!(k, scope("A", Role::Admin, &ctx).unwrap());
        assert_ne!(k, scope("A", Role::Tech, &ctx[..1]).unwrap());
        assert!(!date("0000-01-02") && !date("2024-2-29"));
        let inv = inventory();
        let mut sites: Sites = inv
            .entries
            .iter()
            .map(|e| (e.site_id.clone(), "Nord".into()))
            .collect();
        let cover = |sites: &Sites| {
            inv.coverage(
                sites,
                &["Nord".into(), "École".into()],
                &[0, 1],
                "people",
                "2024-02-29",
                false,
            )
            .unwrap()
        };
        assert!(cover(&sites).rows.is_empty());
        sites[1].1 = "E\u{301}cole".into();
        assert_eq!(cover(&sites).rows, vec![0]);
    }
    #[test]
    fn preview_is_atomic_and_scope_bound() {
        let mut inv = inventory();
        for r in &mut inv.entries {
            r.unit_label = None
        }
        let mut incoming = inv.clone();
        incoming.entries[0].count += 1;
        let (updated, counts) = inv.merge("fixture", incoming.clone()).unwrap();
        assert_eq!(counts, [0, 1, 1]);
        assert_eq!(updated.entries[0].count, 26);
        assert!(inv.merge("wrong", incoming.clone()).is_err());
        incoming.entries[0].from_date = "2024-02-02".into();
        assert!(inv.merge("fixture", incoming).is_err());
        assert_eq!(inv.entries[0].count, 25);
    }
}
