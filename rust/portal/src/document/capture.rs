//! Body confirmation is possible only for the run which observed the exact
//! provisional revision. Last-modified is a GLPI timestamp, not a local clock.
use super::*;

/// A compact observation from the GLPI index. A missing or ambiguous date
/// cannot be reconstructed from today's copy of a ticket.
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Modification {
    raw: String,
    instant: String,
    seconds: i64,
}
impl Modification {
    pub(crate) fn classify(
        observed: Option<&Self>,
        stored: Option<&Doc>,
        reader: &str,
        now: DateTime<FixedOffset>,
    ) -> Result<&'static str> {
        let Some(doc) = stored else {
            return Ok("missing");
        };
        let stamp = match observed {
            Some(m) if matches!(m.seconds, 1 | 60) && !m.raw.is_empty() && valid(&m.raw, 1000) => {
                Some((at(&m.instant)?, m.seconds))
            }
            Some(_) => return Err(BAD),
            None => None,
        };
        let raw = observed.map_or("", |m| m.raw.as_str());
        let state = doc.collection_status(raw, stamp, now).0;
        if state == "complete"
            && reader != "glpi-browser-library-v4-confirmed"
            && reader != doc.reader_signature
        {
            return Ok("unconfirmed");
        }
        Ok(state)
    }
}
impl Doc {
    pub(crate) fn capture_modification(&self) -> Option<Modification> {
        if !self.capture_dated() {
            return None;
        }
        Some(Modification {
            raw: self.seed.last_modified_raw.clone(),
            instant: self.seed.last_modified_at.clone()?,
            seconds: match self.seed.last_modified_precision.as_str() {
                "seconds" => 1,
                "minutes" => 60,
                _ => return None,
            },
        })
    }
}

impl Doc {
    #[cfg(test)]
    pub(crate) fn capture_example(&self, id: usize) -> Self {
        if id == 1 {
            return self.clone();
        }
        let mut d = self.clone();
        d.seed.ticket.id = id.to_string();
        d.seed.ticket.url = format!("{}/front/ticket.form.php?id={id}", d.installation);
        d.key = key(&d.seed.ticket, &d.installation).unwrap();
        d.seed.index_values[0] = id.to_string();
        d.content_hash = d.fingerprint().unwrap();
        d
    }
    #[cfg(test)]
    pub(crate) fn capture_altered_seed(&self) -> Self {
        let mut d = self.clone();
        d.seed.title.push_str(" (autre version)");
        d.content_hash = d.fingerprint().unwrap();
        d
    }
    pub(crate) fn capture_matches(&self, seed: &Self) -> bool {
        self.key == seed.key
            && self.installation == seed.installation
            && seed_shape(&self.seed) == seed_shape(&seed.seed)
    }
    pub(crate) fn capture_limitations(&self) -> &[String] {
        &self.coverage.limitations
    }
    pub(crate) fn capture_dated(&self) -> bool {
        self.seed.last_modified_reliable
            && self.seed.last_modified_at.is_some()
            && self.seed.last_modified_precision != "unknown"
    }
    pub(crate) fn capture_provisional(&self, run: &str) -> Result<Self> {
        if self.detail.is_none() || self.conflicts != 0 || !team::identifier(run) {
            return Err(BAD);
        }
        let mut d = self.clone();
        d.local_revision = 0;
        d.central_revision = 0;
        d.pending = false;
        d.details_current = false;
        d.confirmation_pending = true;
        d.confirmation_id = run.into();
        d.confirmed_content_hash.clear();
        Ok(d)
    }
    pub(crate) fn capture_confirm(&mut self, run: &str) -> Result<bool> {
        if self.conflicts != 0 || self.confirmation_id != run || self.detail.is_none() {
            return Ok(false);
        }
        if self.confirmed() {
            return Ok(true);
        }
        if !self.confirmation_pending {
            return Ok(false);
        }
        self.confirmation_pending = false;
        self.details_current = true;
        self.confirmed_content_hash.clone_from(&self.content_hash);
        self.local_revision = self.local_revision.checked_add(1).ok_or(BAD)?;
        self.validate(&self.installation)?;
        Ok(true)
    }
}
