//! Only the native all-status reader supplies these values. The workload and
//! the private ticket cache are deliberately not accepted as library sources.
use super::*;

pub(crate) struct IndexRow<'a> {
    pub id: u64,
    pub headers: &'a [String],
    pub cells: &'a [String],
    pub title: &'a str,
    pub status: &'a str,
    pub category: &'a str,
    pub modified: &'a str,
    pub reliable: Option<(DateTime<FixedOffset>, i64)>,
}

impl Doc {
    pub(crate) fn from_index(site: &str, signature: &str, row: IndexRow<'_>) -> Result<Self> {
        if row.id == 0 || row.cells.len() != row.headers.len() || row.cells.is_empty() {
            return Err(BAD);
        }
        let ticket = Ticket {
            id: row.id.to_string(),
            url: format!("{site}/front/ticket.form.php?id={}", row.id),
        };
        let key = key(&ticket, site)?;
        let mut fields = serde_json::Map::new();
        for (h, v) in row.headers.iter().zip(row.cells) {
            if fields.insert(h.clone(), V::String(v.clone())).is_some() {
                return Err(BAD);
            }
        }
        let status = crate::signals::status(row.status);
        let seed = Seed {
            ticket,
            title: row.title.into(),
            status: row.status.into(),
            status_code: (status != 0).then_some(i32::from(status)),
            category: row.category.into(),
            last_modified_raw: row.modified.into(),
            last_modified_at: row.reliable.map(|v| v.0.to_rfc3339()),
            last_modified_reliable: row.reliable.is_some(),
            last_modified_precision: match row.reliable {
                Some((_, 1)) => "seconds",
                Some((_, 60)) => "minutes",
                None => "unknown",
                _ => return Err(BAD),
            }
            .to_owned(),
            observed_at: team::stamp(),
            fields,
            index_headers: row.headers.to_vec(),
            index_values: row.cells.to_vec(),
        };
        let mut d = Self {
            format: 1,
            key,
            installation: site.into(),
            seed,
            detail: None,
            coverage: Coverage {
                tabs_discovered: 0,
                tabs_loaded: 0,
                complete: false,
                limitations: vec![],
            },
            reader_signature: signature.into(),
            detail_complete: false,
            details_current: false,
            confirmation_pending: false,
            confirmation_id: String::new(),
            confirmed_content_hash: String::new(),
            detail_modified_raw: String::new(),
            detail_modified_at: None,
            read_at: None,
            content_hash: String::new(),
            local_revision: 0,
            central_revision: 0,
            pending: false,
            conflicts: 0,
        };
        d.content_hash = d.fingerprint()?;
        d.validate(site)?;
        Ok(d)
    }
    pub(crate) fn attach_read(&self, native: V) -> Result<Self> {
        let detail: Detail = serde_json::from_value(native).map_err(|_| BAD)?;
        if self.detail.is_some()
            || detail.ticket.id != self.seed.ticket.id
            || detail.ticket.url != self.seed.ticket.url
            || detail.sections.is_empty()
        {
            return Err(BAD);
        }
        let loaded = detail.tabs.iter().filter(|v| v["loaded"] == true).count();
        let mut limitations = detail.warnings.clone();
        if loaded != detail.tabs.len() {
            limitations.push("Certains onglets de cette fiche n’ont pas été lus.".into())
        }
        if detail
            .sections
            .iter()
            .any(|v| v["data"]["complete"] != true)
        {
            limitations.push("Une rubrique est incomplète.".into())
        }
        if detail.tabs.is_empty() {
            limitations.push("La liste des onglets n’a pas pu être confirmée.".into())
        }
        let mut body = self.clone();
        body.detail_complete = limitations.is_empty();
        body.coverage = Coverage {
            tabs_discovered: detail.tabs.len() as u32,
            tabs_loaded: loaded as u32,
            complete: body.detail_complete,
            limitations,
        };
        body.read_at = Some(detail.read_at.clone());
        body.detail_modified_raw = self.seed.last_modified_raw.clone();
        body.detail_modified_at = self.seed.last_modified_at.clone();
        body.detail = Some(detail);
        body.content_hash = body.fingerprint()?;
        body.validate(&self.installation)?;
        Ok(body)
    }
}
