//! Public v1 GLPI-Pilot ticket contract. Private desk data is never a source.
mod capture;
pub(crate) use capture::Modification;
mod native_capture;
pub(crate) use native_capture::IndexRow;
pub(crate) mod corpus;
mod relay;
use crate::{
    read::View,
    team::{self, Result},
};
use chrono::{DateTime, FixedOffset, TimeDelta};
use serde::{Deserialize, Serialize};
use serde_json::{Value as V, json};
use std::collections::BTreeMap;

pub const BAD: &str = "Fiche de bibliothèque invalide ou incompatible. Synchronisation suspendue.";
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Ticket {
    pub id: String,
    url: String,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Seed {
    pub ticket: Ticket,
    pub title: String,
    pub(crate) status: String,
    pub(crate) status_code: Option<i32>,
    pub(crate) category: String,
    pub last_modified_raw: String,
    pub(crate) last_modified_at: Option<String>,
    last_modified_reliable: bool,
    last_modified_precision: String,
    observed_at: String,
    fields: serde_json::Map<String, V>,
    pub(crate) index_headers: Vec<String>,
    pub(crate) index_values: Vec<String>,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Coverage {
    tabs_discovered: u32,
    tabs_loaded: u32,
    complete: bool,
    limitations: Vec<String>,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Detail {
    ticket: Ticket,
    title: String,
    read_at: String,
    sections: Vec<V>,
    tabs: Vec<V>,
    warnings: Vec<String>,
    observed_items: Vec<V>,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Doc {
    format: u8,
    pub key: String,
    pub installation: String,
    pub seed: Seed,
    detail: Option<Detail>,
    coverage: Coverage,
    reader_signature: String,
    detail_complete: bool,
    details_current: bool,
    #[serde(default)]
    confirmation_pending: bool,
    #[serde(default)]
    confirmation_id: String,
    #[serde(default)]
    confirmed_content_hash: String,
    detail_modified_raw: String,
    detail_modified_at: Option<String>,
    pub(crate) read_at: Option<String>,
    pub content_hash: String,
    pub local_revision: i64,
    pub central_revision: i64,
    pub pending: bool,
    conflicts: u32,
}
pub(crate) use crate::hash;
fn valid(s: &str, n: usize) -> bool {
    s.encode_utf16().count() <= n && !s.contains('\0')
}
fn at(s: &str) -> Result<DateTime<FixedOffset>> {
    DateTime::parse_from_rfc3339(s).map_err(|_| BAD)
}
fn project(row: &V, names: &str) -> V {
    V::Object(
        names
            .split_whitespace()
            .map(|name| (name.to_string(), row[name].clone()))
            .collect(),
    )
}
pub(crate) fn key(ticket: &Ticket, site: &str) -> Result<String> {
    let id = ticket.id.trim_start_matches('0');
    if id.is_empty() || ticket.id.len() > 20 || !id.bytes().all(|c| c.is_ascii_digit()) {
        return Err(BAD);
    }
    let mut expected =
        url::Url::parse(&format!("{site}/front/ticket.form.php")).map_err(|_| BAD)?;
    let mut actual = url::Url::parse(&ticket.url).map_err(|_| BAD)?;
    if !matches!(actual.scheme(), "https" | "http")
        || !actual.username().is_empty()
        || actual.password().is_some()
        || actual.fragment().is_some()
        || actual
            .query_pairs()
            .filter(|(k, _)| k == "id")
            .map(|(_, v)| v.into_owned())
            .collect::<Vec<_>>()
            .as_slice()
            != [ticket.id.as_str()]
    {
        return Err(BAD);
    }
    actual.set_query(None);
    expected.set_query(None);
    if expected != actual {
        return Err(BAD);
    }
    Ok(format!("{}:ticket:{id}", &hash(site)[..24]))
}
fn seed_shape(s: &Seed) -> V {
    let mut fields = s.fields.iter().collect::<Vec<_>>();
    fields.sort_by(|x, y| x.0.encode_utf16().cmp(y.0.encode_utf16()));
    let pairs = fields
        .iter()
        .map(|(k, v)| json!({"key":k,"value":v}))
        .collect::<Vec<_>>();
    json!({"title":s.title,"status":s.status,"statusCode":s.status_code,"category":s.category,"lastModifiedRaw":s.last_modified_raw,"lastModifiedAt":s.last_modified_at,"lastModifiedReliable":s.last_modified_reliable,"lastModifiedPrecision":s.last_modified_precision,"fields":pairs,"indexHeaders":s.index_headers,"indexValues":s.index_values})
}
fn detail_shape(d: &Detail) -> V {
    let sections = d
        .sections
        .iter()
        .map(|r| {
            let mut value = project(r, "name kind tabName tabKey");
            for name in ["headers", "rows", "complete"] {
                value[name] = r["data"][name].clone()
            }
            value
        })
        .collect::<Vec<_>>();
    let tabs = d
        .tabs
        .iter()
        .map(|v| project(v, "key name category loaded"))
        .collect::<Vec<_>>();
    let observed=d.observed_items.iter().map(|v|project(v,"kind identity sourceSection title date author authorRole owner status due plannedStart plannedEnd completedAt requestedAt waitingStart waitingEnd waitingReason url relatedType")).collect::<Vec<_>>();
    json!({"title":d.title,"sections":sections,"tabs":tabs,"observed":observed})
}
fn compare(a: &Seed, b: &Seed) -> Option<i8> {
    let interval = |s: &Seed| match s.last_modified_precision.as_str() {
        "seconds" => Some(TimeDelta::seconds(1)),
        "minutes" => Some(TimeDelta::minutes(1)),
        _ => None,
    };
    if !a.last_modified_reliable || !b.last_modified_reliable {
        return None;
    }
    let (x, y) = (
        at(a.last_modified_at.as_deref()?).ok()?,
        at(b.last_modified_at.as_deref()?).ok()?,
    );
    let (da, db) = (interval(a)?, interval(b)?);
    if x != y && a.last_modified_raw == b.last_modified_raw {
        return None;
    }
    if x == y && da == db {
        Some(0)
    } else if x >= y + db {
        Some(1)
    } else if x + da <= y {
        Some(-1)
    } else {
        None
    }
}
impl Doc {
    fn fingerprint(&self) -> Result<String> {
        let shape = json!({"key":self.key,"seed":seed_shape(&self.seed),"detailComplete":self.detail_complete,
      "detailModifiedRaw":self.detail_modified_raw,"detailModifiedAt":self.detail_modified_at,
      "detail":self.detail.as_ref().map(detail_shape),"coverage":self.coverage});
        let mut encoded = String::from_utf8(team::wire(&shape, false)?).map_err(|_| BAD)?;
        // System.Text.Json writes a typed DateTimeOffset with an unescaped plus.
        for (name, date) in [
            ("detailModifiedAt", &self.detail_modified_at),
            ("lastModifiedAt", &self.seed.last_modified_at),
        ] {
            if let Some(t) = date {
                let tag = format!("\"{name}\":\"{t}\"");
                encoded = encoded.replace(&tag.replace('+', "\\u002B"), &tag);
            }
        }
        Ok(hash(encoded))
    }
    pub fn validate(&self, site: &str) -> Result<()> {
        let s = &self.seed;
        let c = &self.coverage;
        if self.format != 1
            || self.installation != site
            || self.key != key(&s.ticket, site)?
            || self.local_revision < 0
            || self.central_revision < 0
            || !valid(&s.title, 10000)
            || !valid(&s.status, 2000)
            || !valid(&s.category, 10000)
            || !valid(&s.last_modified_raw, 1000)
            || !matches!(
                s.last_modified_precision.as_str(),
                "seconds" | "minutes" | "unknown"
            )
            || s.last_modified_reliable
                && (s.last_modified_raw.is_empty() || s.last_modified_precision == "unknown")
            || s.fields.len() > 500
            || s.fields
                .iter()
                .any(|(k, v)| !valid(k, 1000) || !v.as_str().is_some_and(|x| valid(x, 500000)))
            || s.index_headers.len() > 500
            || s.index_headers.len() != s.index_values.len()
            || s.index_headers.iter().any(|v| !valid(v, 10000))
            || s.index_values.iter().any(|v| !valid(v, 500000))
            || c.tabs_discovered > 200
            || c.tabs_loaded > c.tabs_discovered
            || c.limitations.len() > 500
            || c.limitations.iter().any(|v| !valid(v, 10000))
            || !valid(&self.reader_signature, 200)
            || !valid(&self.detail_modified_raw, 1000)
            || (!self.confirmation_id.is_empty() && !team::identifier(&self.confirmation_id))
            || self.confirmation_pending
                && (self.detail.is_none()
                    || self.details_current
                    || !self.confirmed_content_hash.is_empty())
            || !self.confirmed_content_hash.is_empty()
                && (!self.details_current
                    || self.confirmation_id.is_empty()
                    || self.confirmed_content_hash != self.content_hash)
            || !self.details_current
                && !self.confirmation_pending
                && !self.confirmation_id.is_empty()
        {
            return Err(BAD);
        }
        at(&s.observed_at)?;
        for time in [&s.last_modified_at, &self.detail_modified_at, &self.read_at]
            .into_iter()
            .flatten()
        {
            at(time)?;
        }
        if let Some(d) = &self.detail {
            if key(&d.ticket, site)? != self.key
                || self.read_at.as_ref() != Some(&d.read_at)
                || !valid(&d.title, 10000)
                || d.sections.len() > 200
                || d.tabs.len() > 200
                || d.warnings.len() > 500
                || d.observed_items.len() > 6000
                || d.tabs
                    .iter()
                    .any(|x| !x["key"].is_string() || !x["name"].is_string())
                || d.observed_items
                    .iter()
                    .any(|x| !x["title"].as_str().is_some_and(|s| valid(s, 500000)))
                || self.detail_complete
                    && (!c.complete
                        || d.sections.is_empty()
                        || c.tabs_loaded != c.tabs_discovered
                        || d.tabs.iter().any(|x| x["loaded"] != true))
                || self.details_current
                    && (self.detail_modified_raw != s.last_modified_raw
                        || self.detail_modified_at != s.last_modified_at)
            {
                return Err(BAD);
            }
            let mut cells = 0;
            for section in &d.sections {
                let data = &section["data"];
                let headers = data["headers"].as_array().ok_or(BAD)?;
                let rows = data["rows"].as_array().ok_or(BAD)?;
                if ["name", "kind", "tabKey"]
                    .iter()
                    .any(|k| !section[k].is_string())
                    || headers.len() > 500
                    || headers
                        .iter()
                        .any(|v| !v.as_str().is_some_and(|x| valid(x, 10000)))
                    || rows.len() > 100000
                    || self.detail_complete && data["complete"] != true
                {
                    return Err(BAD);
                }
                for row in rows {
                    let values = row.as_array().ok_or(BAD)?;
                    cells += values.len();
                    if cells > 120000
                        || values
                            .iter()
                            .any(|v| !v.as_str().is_some_and(|s| valid(s, 500000)))
                    {
                        return Err(BAD);
                    }
                }
            }
        } else if self.details_current || self.detail_complete || self.read_at.is_some() {
            return Err(BAD);
        }
        if self.content_hash != self.fingerprint()? || self.encode()?.len() > 8 * 1024 * 1024 {
            return Err(BAD);
        }
        Ok(())
    }
    pub fn encode(&self) -> Result<String> {
        serde_json::to_string(self).map_err(|_| BAD)
    }
    pub fn parse(raw: &str, site: &str) -> Result<Self> {
        if raw.len() > 8 * 1024 * 1024 {
            return Err(BAD);
        }
        let doc: Self = serde_json::from_str(raw).map_err(|_| BAD)?;
        doc.validate(site)?;
        Ok(doc)
    }
    pub fn capture(site: &str, id: u64, v: &View) -> Result<Self> {
        if v.sections.is_empty() || v.table.is_some() {
            return Err(BAD);
        }
        let now = team::stamp();
        let ticket = Ticket {
            id: id.to_string(),
            url: format!("{site}/front/ticket.form.php?id={id}"),
        };
        let seed = Seed {
            ticket: ticket.clone(),
            title: v.title.clone(),
            status: String::new(),
            status_code: None,
            category: String::new(),
            last_modified_raw: String::new(),
            last_modified_at: None,
            last_modified_reliable: false,
            last_modified_precision: "unknown".into(),
            observed_at: now.clone(),
            fields: serde_json::Map::new(),
            index_headers: vec![],
            index_values: vec![],
        };
        let run_id = team::guid()?;
        let sections=v.sections.iter().map(|s|json!({"name":s.name,"selector":"","kind":s.kind,"tabSelector":"","tabName":"","tabKey":"","data":{"headers":s.headers,"rows":s.rows,"sourceUrl":"","title":"","extractedAt":now,"pages":0,"expectedTotal":null,"scope":"Page courante","complete":false,"warnings":[],"status":"","provenance":{"runId":run_id,"requestedUrl":"","method":"unknown","sourceKind":"unknown","startedAt":now,"finishedAt":now,"searchVerified":false,"initialScopeVerified":false,"scopeVerified":false,"scopeFingerprint":"","originalFileName":"","observedSort":"","resumed":false,"resumeStartedAt":null,"stageSeconds":{},"columnPreparation":null},"quality":null}})).collect();
        let detail = Detail {
            ticket,
            title: v.title.clone(),
            read_at: now.clone(),
            sections,
            tabs: vec![],
            warnings: vec![],
            observed_items: vec![],
        };
        let mut doc = Self {
            format: 1,
            key: key(&seed.ticket, site)?,
            installation: site.into(),
            seed,
            detail: Some(detail),
            coverage: Coverage {
                tabs_discovered: 0,
                tabs_loaded: 0,
                complete: false,
                limitations: vec!["Sections visibles uniquement".into()],
            },
            reader_signature: "pilot-portal-visible-v1".into(),
            detail_complete: false,
            details_current: false,
            confirmation_pending: true,
            confirmation_id: team::guid()?,
            confirmed_content_hash: String::new(),
            detail_modified_raw: String::new(),
            detail_modified_at: None,
            read_at: Some(now),
            content_hash: String::new(),
            local_revision: 0,
            central_revision: 0,
            pending: false,
            conflicts: 0,
        };
        doc.content_hash = doc.fingerprint()?;
        doc.validate(site)?;
        Ok(doc)
    }
    pub(super) fn study_authors(&self) -> impl Iterator<Item = &str> {
        self.detail
            .iter()
            .flat_map(|d| &d.sections)
            .filter(|s| s["kind"] == "timeline")
            .filter_map(|s| s["data"]["rows"].as_array())
            .flatten()
            .filter_map(|row| row[2].as_str())
    }
    pub fn searchable(&self) -> Result<crate::conversations::Entry> {
        let id = self.seed.ticket.id.parse::<u64>().map_err(|_| BAD)?;
        let opened = self
            .seed
            .index_headers
            .iter()
            .zip(&self.seed.index_values)
            .find(|(h, _)| {
                matches!(
                    h.trim().to_lowercase().as_str(),
                    "date d’ouverture"
                        | "date d'ouverture"
                        | "date de création"
                        | "opening date"
                        | "created"
                )
            })
            .map(|(_, v)| v.as_str())
            .unwrap_or("");
        let mut entry =
            crate::conversations::Entry::new(id, &self.seed.title, opened, &self.seed.status)?;
        let mut sections = Vec::new();
        if let Some(detail) = &self.detail {
            for section in &detail.sections {
                let Some(kind @ ("timeline" | "fields")) = section["kind"].as_str() else {
                    continue;
                };
                let headers: Vec<String> =
                    serde_json::from_value(section["data"]["headers"].clone()).map_err(|_| BAD)?;
                let rows: Vec<Vec<String>> =
                    serde_json::from_value(section["data"]["rows"].clone()).map_err(|_| BAD)?;
                sections.push(glpi_pilot::ticket::treatment::Section {
                    kind: kind.into(),
                    name: section["name"].as_str().unwrap_or("").into(),
                    headers,
                    rows,
                });
            }
        }
        entry.read_sections(
            &sections,
            !self.detail_complete || !self.confirmed() || self.conflicts != 0,
        );
        Ok(entry)
    }
    pub fn display(&self) -> String {
        let state = if self.confirmed() && self.detail_complete {
            "complète et confirmée"
        } else if self.detail.is_some() {
            "à vérifier"
        } else {
            "index seul"
        };
        let mut parts = vec![format!(
            "#{} • {} • R{} • {}",
            self.seed.ticket.id, self.seed.title, self.central_revision, state
        )];
        let s = &self.seed;
        parts.push(s.ticket.url.clone());
        for (name, value) in [
            ("État", &s.status),
            ("Catégorie", &s.category),
            ("Modification", &s.last_modified_raw),
        ] {
            if !value.is_empty() {
                parts.push(format!("{name} • {value}"))
            }
        }
        for (key, value) in &s.fields {
            if let Some(value) = value.as_str() {
                parts.push(format!("{key} • {value}"))
            }
        }
        for (header, value) in s.index_headers.iter().zip(&s.index_values) {
            parts.push(format!("{header} • {value}"))
        }
        parts.push(format!(
            "Onglets • {}/{}",
            self.coverage.tabs_loaded, self.coverage.tabs_discovered
        ));
        parts.extend(self.coverage.limitations.iter().cloned());
        if let Some(d) = &self.detail {
            for tab in &d.tabs {
                let loaded = if tab["loaded"] == true {
                    "lu"
                } else {
                    "non lu"
                };
                parts.push(format!(
                    "{} • {loaded}",
                    tab["name"].as_str().unwrap_or_default()
                ))
            }
            for section in &d.sections {
                parts.push(section["name"].as_str().unwrap_or("").into());
                if let Some(headers) = section["data"]["headers"].as_array() {
                    parts.push(
                        headers
                            .iter()
                            .filter_map(V::as_str)
                            .collect::<Vec<_>>()
                            .join(" • "),
                    )
                }
                if let Some(rows) = section["data"]["rows"].as_array() {
                    for row in rows {
                        parts.push(
                            row.as_array()
                                .into_iter()
                                .flatten()
                                .filter_map(V::as_str)
                                .collect::<Vec<_>>()
                                .join(" • "),
                        )
                    }
                }
            }
            for observation in &d.observed_items {
                let line = [
                    "kind",
                    "date",
                    "author",
                    "title",
                    "status",
                    "due",
                    "owner",
                    "relatedType",
                    "url",
                ]
                .iter()
                .filter_map(|k| observation[*k].as_str())
                .filter(|s| !s.is_empty())
                .collect::<Vec<_>>()
                .join(" • ");
                parts.push(line)
            }
            parts.extend(d.warnings.iter().map(|s| format!("Avertissement • {s}")));
        }
        parts.join("\r\n").replace('\0', "�")
    }
    pub(crate) fn eligible_precedent(&self) -> bool {
        self.confirmed()
            && self.detail_complete
            && self.conflicts == 0
            && matches!(self.seed.status_code, Some(5 | 6))
    }
    pub(crate) fn portable(&self) -> Result<Self> {
        let mut d = self.clone();
        d.local_revision = 0;
        d.central_revision = 0;
        d.pending = false;
        if d.conflicts > 0 || d.confirmation_pending {
            d.details_current = false;
            d.confirmation_pending = false;
            d.confirmation_id.clear();
            d.confirmed_content_hash.clear();
        }
        d.conflicts = 0;
        d.validate(&self.installation)?;
        Ok(d)
    }
    pub(crate) fn conflict_count(&self) -> u32 {
        self.conflicts
    }
    /// Imported alternatives are append-only and do not rewrite a signed central
    /// revision. Project each recorded local dispute once on the read copy.
    pub(crate) fn with_disputes(mut self, count: usize) -> Result<Self> {
        if count > 0 {
            self.conflicts = self
                .conflicts
                .checked_add(u32::try_from(count).map_err(|_| BAD)?)
                .ok_or(BAD)?;
            self.local_revision = self
                .local_revision
                .checked_add(i64::try_from(count).map_err(|_| BAD)?)
                .ok_or(BAD)?;
            self.details_current = false;
            self.confirmation_pending = false;
            self.confirmation_id.clear();
            self.confirmed_content_hash.clear();
        }
        Ok(self)
    }
    pub(crate) fn mark_disputed(&mut self) {
        self.conflicts = self.conflicts.max(1);
    }
    /// Local original-GUI body and main-read receipt, never the seed alone.
    pub(crate) fn workplace_copy(&self, personal: &V) -> Result<Option<(V, V)>> {
        let Some(detail) = self.detail.as_ref() else {
            return Ok(None);
        };
        if personal["id"] != detail.ticket.id || personal["url"] != detail.ticket.url {
            return Err(BAD);
        }
        let confirmed = self.confirmed();
        let mut d = serde_json::to_value(detail).map_err(|_| BAD)?;
        let warning = if confirmed {
            "Copie chargée depuis la bibliothèque locale ; sa version est comparée au relevé courant."
        } else {
            "Copie chargée depuis la bibliothèque locale ; sa version ou sa couverture reste à vérifier."
        };
        d["warnings"]
            .as_array_mut()
            .ok_or(BAD)?
            .push(json!(warning));
        let complete = confirmed
            && !detail.sections.is_empty()
            && detail
                .sections
                .iter()
                .all(|s| s["data"]["complete"] == true);
        let receipt = json!({"hasContent":true,"readAt":detail.read_at,"fromLibrary":true,"version":{
            "ticketKey":personal["key"],"modifiedRaw":self.detail_modified_raw,"modifiedAt":self.detail_modified_at,
            "precision":self.seed.last_modified_precision,"reliable":confirmed&&self.seed.last_modified_reliable,
            "observedAt":self.seed.observed_at,"mainReadComplete":complete,"mainReadAt":detail.read_at}});
        Ok(Some((d, receipt)))
    }
    pub(crate) fn collection_description(&self) -> &str {
        self.detail
            .iter()
            .flat_map(|d| &d.sections)
            .filter(|s| s["kind"] == "fields")
            .filter_map(|s| s["data"]["rows"].as_array())
            .flatten()
            .find(|row| {
                row[0]
                    .as_str()
                    .is_some_and(|s| s.trim().eq_ignore_ascii_case("description"))
            })
            .and_then(|row| row[1].as_str())
            .unwrap_or_default()
    }

    fn basic_reader(&self) -> bool {
        matches!(
            self.reader_signature.as_str(),
            "glpi-browser-library-v2-confirmed"
                | "glpi-browser-library-v3-confirmed"
                | "glpi-browser-library-v4-confirmed"
        )
    }

    /// A preview has no authority to refresh a confirmation or a read time.
    pub(crate) fn collection_status(
        &self,
        raw: &str,
        observed: Option<(DateTime<FixedOffset>, i64)>,
        now: DateTime<FixedOffset>,
    ) -> (&'static str, Option<DateTime<FixedOffset>>) {
        let read = self.read_at.as_deref().and_then(|v| at(v).ok());
        if self.detail.is_none() {
            return ("missing", read);
        }
        if !self.complete() {
            return ("partial", read);
        }
        if let Some((stamp, seconds)) = observed
            && self.seed.last_modified_reliable
            && let Some(previous) = self.detail_modified_at.as_deref().and_then(|v| at(v).ok())
        {
            let precision = if seconds == 1 { "seconds" } else { "minutes" };
            if self.detail_modified_raw != raw
                || previous != stamp
                || self.seed.last_modified_precision != precision
            {
                return ("changed", read);
            }
            if self.conflicts == 0
                && self.confirmed()
                && (self.basic_reader()
                    || self.reader_signature == "glpi-browser-library-v4-all-tabs")
                && self.seed.last_modified_raw == raw
                && self
                    .seed
                    .last_modified_at
                    .as_deref()
                    .and_then(|v| at(v).ok())
                    == Some(stamp)
                && read.is_some_and(|v| {
                    v <= now && v - stamp >= chrono::TimeDelta::seconds(120 + seconds)
                })
            {
                return ("complete", read);
            }
        }
        ("unconfirmed", read)
    }
    pub(crate) fn complete(&self) -> bool {
        self.detail_complete
    }
    pub(crate) fn confirmed(&self) -> bool {
        self.details_current
            && !self.confirmation_pending
            && !self.confirmation_id.is_empty()
            && self.confirmed_content_hash == self.content_hash
    }
    fn qualify(&mut self) {
        if self.details_current && self.confirmed_content_hash.is_empty() {
            self.details_current = false;
            self.confirmation_pending = true;
            self.confirmation_id.clear()
        }
    }
    pub fn changed(&self, other: &Self) -> bool {
        self.content_hash != other.content_hash
            || self.details_current != other.details_current
            || self.confirmation_pending != other.confirmation_pending
            || self.confirmed_content_hash != other.confirmed_content_hash
            || self.confirmation_id != other.confirmation_id
            || self.read_at != other.read_at
            || self.reader_signature != other.reader_signature
    }
}

fn extends(a: &Doc, b: &Doc) -> bool {
    if b.reader_signature != "glpi-browser-library-v4-all-tabs"
        || !a.basic_reader()
        || a.conflicts != 0
        || b.conflicts != 0
        || a.detail_modified_raw != b.detail_modified_raw
        || a.detail_modified_at != b.detail_modified_at
        || compare(&b.seed, &a.seed) != Some(0)
        || seed_shape(&a.seed) != seed_shape(&b.seed)
    {
        return false;
    }
    let (Some(a), Some(b)) = (&a.detail, &b.detail) else {
        return false;
    };
    if a.title != b.title {
        return false;
    }
    let (a, b) = (detail_shape(a), detail_shape(b));
    for key in ["tabs", "sections", "observed"] {
        let mut counts = BTreeMap::new();
        for row in b[key].as_array().into_iter().flatten() {
            *counts.entry(row.to_string()).or_insert(0usize) += 1;
        }
        for row in a[key].as_array().into_iter().flatten() {
            let Some(n) = counts.get_mut(&row.to_string()) else {
                return false;
            };
            if *n == 0 {
                return false;
            }
            *n -= 1
        }
    }
    true
}
pub struct Merge(pub Doc, pub &'static str, pub bool);
pub fn merge(current: Option<Doc>, candidate: &Doc) -> Result<Merge> {
    let mut b = candidate.clone();
    b.qualify();
    let Some(mut a) = current else {
        return Ok(Merge(b, "inserted", false));
    };
    if a.key != b.key {
        return Err(BAD);
    }
    a.qualify();
    if extends(&a, &b) {
        return Ok(if b.detail_complete {
            Merge(b, "content-added", false)
        } else {
            Merge(a, "partial-extension", false)
        });
    }
    if extends(&b, &a) {
        return Ok(if a.detail_complete {
            Merge(a, "identical", false)
        } else {
            Merge(b, "content-added", false)
        });
    }
    if a.content_hash == b.content_hash {
        let matching = !a.confirmation_id.is_empty() && a.confirmation_id == b.confirmation_id
            || a.confirmation_pending && a.confirmation_id.is_empty() && b.confirmed();
        let replay = a.details_current
            && b.confirmation_pending
            && (matching || b.confirmation_id.is_empty());
        let current = a.details_current && b.details_current
            || replay
            || a.confirmation_pending && b.confirmed() && matching;
        let pending = !current
            && (a.confirmation_pending && (b.details_current || b.confirmation_pending)
                || a.details_current && b.confirmation_pending);
        let adopt = if current {
            b.details_current
                && (!a.details_current
                    || b.read_at.as_deref().map(at).transpose()?
                        > a.read_at.as_deref().map(at).transpose()?)
        } else {
            pending && b.confirmation_pending && !b.confirmation_id.is_empty()
        };
        if adopt {
            a.detail = b.detail;
            a.read_at = b.read_at;
            a.reader_signature = b.reader_signature;
            a.confirmation_id = b.confirmation_id;
            a.confirmed_content_hash = b.confirmed_content_hash;
        }
        if at(&b.seed.observed_at)? > at(&a.seed.observed_at)? {
            a.seed.observed_at = b.seed.observed_at
        }
        a.details_current = current;
        a.confirmation_pending = pending;
        if !current {
            a.confirmed_content_hash.clear();
            if !pending {
                a.confirmation_id.clear()
            }
        }
        return Ok(Merge(a, "identical", false));
    }
    let version = compare(&b.seed, &a.seed);
    if version == Some(-1) {
        return Ok(Merge(a, "older-source-version", true));
    }
    let same = seed_shape(&b.seed) == seed_shape(&a.seed);
    let (outcome, conflict) = if version == Some(1) {
        if b.detail.is_some() && (b.detail_complete || !a.detail_complete) {
            return Ok(Merge(b, "newer-source-version", false));
        }
        a.seed = b.seed;
        if b.detail.is_none() {
            ("newer-metadata", false)
        } else {
            ("newer-partial-read", true)
        }
    } else {
        if same
            && b.detail.is_some()
            && (a.detail.is_none()
                || b.detail_complete
                    && (!a.detail_complete
                        || !a.details_current && a.detail_modified_at != b.detail_modified_at))
        {
            return Ok(Merge(b, "content-added", false));
        }
        if same && b.detail.is_none() {
            return Ok(Merge(a, "identical", false));
        }
        (
            if version == Some(0) {
                "same-version-different-content"
            } else {
                "incomparable-source-version"
            },
            true,
        )
    };
    a.details_current = false;
    a.confirmation_pending = false;
    a.confirmation_id.clear();
    a.confirmed_content_hash.clear();
    a.content_hash = a.fingerprint()?;
    Ok(Merge(a, outcome, conflict))
}
#[cfg(test)]
pub fn precedent_example(input: &V) -> Doc {
    let mut d = index_example(input["n"].as_u64().unwrap(), "Exemple");
    d.seed.title = input["title"].as_str().unwrap().into();
    d.seed.category = input["category"].as_str().unwrap().into();
    d.seed.status_code = Some(input["status"].as_i64().unwrap() as i32);
    let detail = d.detail.as_mut().unwrap();
    detail.title.clone_from(&d.seed.title);
    detail.sections[0]["data"]["rows"] = json!([[
        "Solution",
        "2026-10-20",
        "Fictif",
        "Intervention effectuée",
        "",
        "Publique"
    ]]);
    d.content_hash = d.fingerprint().unwrap();
    d.confirmed_content_hash = d.content_hash.clone();
    d.validate(&d.installation).unwrap();
    d
}
#[cfg(test)]
pub(crate) fn bench_example(v: &V) -> Doc {
    let id = v["id"].as_str().unwrap().parse::<u64>().unwrap();
    let mut d =
        precedent_example(&json!({"n":id,"title":v["title"],"category":"Catégorie 1","status":6}));
    d.detail.as_mut().unwrap().sections[0]["data"]["rows"] = json!([
        [
            "Description initiale",
            "2026-10-19",
            "Fictif",
            v["problem"],
            "",
            "Publique"
        ],
        [
            "Solution",
            "2026-10-20",
            "Fictif",
            v["solution"],
            "",
            "Publique"
        ]
    ]);
    d.content_hash = d.fingerprint().unwrap();
    d.confirmed_content_hash = d.content_hash.clone();
    d.validate(&d.installation).unwrap();
    d
}
// Same validated timeline as the bench fixtures, using the installation of
// the disposable reference library. No imported identity or user document.
#[cfg(test)]
pub(crate) fn relay_example(site: &str, fact: &V) -> Doc {
    let mut doc = bench_example(
        &json!({"id":fact["id"],"title":fact["title"],"problem":"Lecture du voyant orange.","solution":fact["solution"]}),
    );
    // The pair is one solved ticket and one closed ticket in RelayDesk.cs.
    if fact["id"] == "42" {
        doc.seed.status_code = Some(5);
    }
    let ticket = &mut doc.seed.ticket;
    ticket.url = format!("{site}/front/ticket.form.php?id={}", ticket.id);
    doc.installation = site.into();
    doc.key = key(ticket, site).unwrap();
    assert_eq!(doc.key, fact["key"].as_str().unwrap());
    doc.detail.as_mut().unwrap().ticket = ticket.clone();
    doc.content_hash = doc.fingerprint().unwrap();
    doc.confirmed_content_hash = doc.content_hash.clone();
    doc.validate(site).unwrap();
    doc
}
#[cfg(test)]
pub fn public_index_example(id: u64) -> Doc {
    let mut d = index_example(id, "Synthèse BGE");
    d.detail.as_mut().unwrap().sections[0]["data"]["rows"]
        .as_array_mut()
        .unwrap()
        .pop();
    d.content_hash = d.fingerprint().unwrap();
    d.confirmed_content_hash = d.content_hash.clone();
    d.validate(&d.installation).unwrap();
    d
}
#[cfg(test)]
pub fn index_example(id: u64, term: &str) -> Doc {
    let mut d = sample();
    d.seed.ticket.id = id.to_string();
    d.seed.ticket.url = format!("{}/front/ticket.form.php?id={id}", d.installation);
    d.seed.index_headers.push("Date d’ouverture".into());
    d.seed.index_values.push("2026-10-19".into());
    d.seed.index_values[0] = id.to_string();
    d.key = key(&d.seed.ticket, &d.installation).unwrap();
    let detail = d.detail.as_mut().unwrap();
    detail.ticket = d.seed.ticket.clone();
    let data = &mut detail.sections[0]["data"];
    data["headers"] = json!([
        "Type",
        "Date",
        "Auteur",
        "Contenu",
        "Informations",
        "Visibilité"
    ]);
    data["rows"] = json!([
        [
            "Suivi",
            "2026-10-20T23:59:59+02:00",
            "Test",
            term,
            "",
            "Publique"
        ],
        [
            "Suivi",
            "2026-10-21T00:00:00+02:00",
            "Test",
            "Bureau",
            "",
            "Publique"
        ],
        [
            "Suivi",
            "2026-10-21",
            "Test",
            "ExempleInterdit",
            "",
            "Privée"
        ]
    ]);
    d.content_hash = d.fingerprint().unwrap();
    d.confirmed_content_hash = d.content_hash.clone();
    d.validate(&d.installation).unwrap();
    d
}
#[cfg(test)]
pub fn sample() -> Doc {
    Doc::parse(
        include_str!("../tests/ticket.json"),
        "https://fixture.example/glpi",
    )
    .unwrap()
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn collection_preview_respects_existing_readers_clock_margin_and_disputes() {
        let mut d = sample();
        let now = at("2026-10-20T12:40:00+00:00").unwrap();
        let modified = at("2026-10-20T12:34:00+00:00").unwrap();
        let state = |doc: &Doc| {
            doc.collection_status("2026-10-20 12:34", Some((modified, 60)), now)
                .0
        };
        assert_eq!(state(&d), "complete");
        assert_eq!(
            d.collection_status(
                "2026-10-20 12:35",
                Some((modified + TimeDelta::minutes(1), 60)),
                now
            )
            .0,
            "changed"
        );
        assert_eq!(d.collection_status("inconnue", None, now).0, "unconfirmed");
        d.read_at = Some("2026-10-20T12:36:59+00:00".into());
        assert_eq!(state(&d), "unconfirmed");
        d.read_at = Some("2026-10-20T12:37:00+00:00".into());
        for reader in ["v2-confirmed", "v3-confirmed", "v4-all-tabs"] {
            d.reader_signature = format!("glpi-browser-library-{reader}");
            assert_eq!(state(&d), "complete");
        }
        d.conflicts = 1;
        assert_eq!(state(&d), "unconfirmed");
        d.conflicts = 0;
        d.reader_signature = "unknown".into();
        assert_eq!(state(&d), "unconfirmed");
        d.detail_complete = false;
        assert_eq!(state(&d), "partial");
        d.detail = None;
        assert_eq!(state(&d), "missing");
    }
    #[test]
    fn reference_hash_and_no_silent_version_winner() {
        let a = sample();
        assert!(a.confirmed());
        let shown = a.display();
        let mut q =
            crate::conversations::Query::parse("impression;2026-10-20;2026-10-20", false, false)
                .unwrap();
        q.visit(&a.searchable().unwrap());
        assert!(q.report().contains("Redémarrer"));
        for field in [
            "Résolu",
            "Matériel",
            "Traitement • lu",
            "Onglets • 1/1",
            "Redémarrer",
        ] {
            assert!(shown.contains(field))
        }
        let mut b = a.clone();
        b.detail.as_mut().unwrap().sections[0]["data"]["rows"][0][3] = json!("texte modifié");
        assert!(b.validate(&a.installation).is_err());
        b.content_hash = b.fingerprint().unwrap();
        b.confirmed_content_hash = b.content_hash.clone();
        b.validate(&a.installation).unwrap();
        let Merge(result, reason, conflict) = merge(Some(a.clone()), &b).unwrap();
        assert!(conflict && !result.confirmed());
        assert_eq!(reason, "same-version-different-content");
        assert_eq!(result.content_hash, a.content_hash);
        assert!(!merge(Some(result), &a).unwrap().0.confirmed());
        assert!(a.validate("https://fixture.example/other").is_err())
    }
    #[test]
    fn partial_read_retains_entire_confirmed_body() {
        let a = sample();
        let mut b = a.clone();
        b.seed.last_modified_raw = "2026-10-20 12:35".into();
        b.seed.last_modified_at = Some("2026-10-20T12:35:00+00:00".into());
        b.detail_modified_raw = b.seed.last_modified_raw.clone();
        b.detail_modified_at = b.seed.last_modified_at.clone();
        b.detail_complete = false;
        b.coverage.complete = false;
        b.detail.as_mut().unwrap().sections.clear();
        b.content_hash = b.fingerprint().unwrap();
        b.confirmed_content_hash = b.content_hash.clone();
        b.validate(&a.installation).unwrap();
        let Merge(result, why, conflict) = merge(Some(a.clone()), &b).unwrap();
        assert!(conflict && !result.details_current);
        assert_eq!(why, "newer-partial-read");
        assert!(result.display().contains("Redémarrer"));
        result.validate(&a.installation).unwrap();
        let mut seed = a.seed.clone();
        seed.last_modified_at = b.seed.last_modified_at;
        assert_eq!(compare(&seed, &a.seed), None);
        seed.last_modified_raw = "12:34:30".into();
        seed.last_modified_at = Some("2026-10-20T12:34:30+00:00".into());
        seed.last_modified_precision = "seconds".into();
        assert_eq!(compare(&seed, &a.seed), None)
    }
    #[test]
    fn confirmation_matches_only_its_original_attempt() {
        let a = sample();
        let mut pending = a.clone();
        pending.confirmation_pending = true;
        pending.details_current = false;
        pending.confirmed_content_hash.clear();
        assert!(merge(Some(pending.clone()), &a).unwrap().0.confirmed());
        pending.confirmation_id = team::guid().unwrap();
        assert!(!merge(Some(pending), &a).unwrap().0.confirmed())
    }
}
