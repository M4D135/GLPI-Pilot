//! Projection of a current, confirmed ticket into the two knowledge views.
use super::{BAD, Doc, Result};
use serde_json::{Value as V, json};

fn url(value: &V) -> Result<()> {
    if value.is_null() || value == "" {
        return Ok(());
    }
    let s = value.as_str().ok_or(BAD)?;
    let v = url::Url::parse(s).map_err(|_| BAD)?;
    if s.len() > 32768
        || s.chars().any(|c| c.is_control() || c == ' ')
        || !matches!(v.scheme(), "https" | "http")
        || v.host_str().is_none()
        || v.password().is_some()
        || !v.username().is_empty()
        || v.fragment().is_some()
        || v.query_pairs().any(|(name, _)| {
            let key = name.to_lowercase().replace(['.', '-', '_'], "");
            [
                "pass",
                "token",
                "csrf",
                "secret",
                "cookie",
                "session",
                "authorization",
                "apikey",
                "credential",
                "saml",
                "relaystate",
                "accesskey",
                "signature",
                "auth",
                "code",
            ]
            .iter()
            .any(|k| key.contains(k))
        })
    {
        return Err("Une référence Relais contient une adresse non exportable.");
    }
    Ok(())
}
const FIELDS: &[&str] = &[
    "kind",
    "identity",
    "sourceSection",
    "title",
    "date",
    "author",
    "authorRole",
    "owner",
    "status",
    "due",
    "plannedStart",
    "plannedEnd",
    "completedAt",
    "requestedAt",
    "waitingStart",
    "waitingEnd",
    "waitingReason",
    "url",
    "relatedType",
];

impl Doc {
    pub(crate) fn relay_flags(&self) -> [bool; 5] {
        [
            self.detail.is_none(),
            !self.complete(),
            !self.confirmed(),
            self.confirmation_pending || self.pending,
            self.conflict_count() > 0,
        ]
    }
    pub(crate) fn relay_rows(&self, mut write: impl FnMut(&[V]) -> Result<()>) -> Result<()> {
        let d = self.detail.as_ref().ok_or(BAD)?;
        let s = &self.seed;
        let address = json!(s.ticket.url);
        url(&address)?;
        let mut row = vec![
            json!(self.key),
            json!(self.installation),
            json!(s.ticket.id),
            address.clone(),
            json!(s.title),
            json!("selected"),
            json!("selected"),
            json!(self.content_hash),
            json!(self.local_revision.to_string()),
            json!(self.central_revision.to_string()),
            json!(self.read_at),
            json!(s.last_modified_raw),
            json!(s.last_modified_at),
            json!(s.observed_at),
            json!(self.detail_modified_raw),
            json!(self.detail_modified_at),
            json!(1),
            json!(1),
            json!(0),
            json!(1),
            json!(i32::from(self.coverage.complete)),
            json!(0),
        ];
        let mut emit = |path: String,
                        kind: &str,
                        name: V,
                        key: V,
                        n: i64,
                        link: V,
                        at: V,
                        private: bool,
                        body: String|
         -> Result<()> {
            if body.is_empty() {
                return Ok(());
            }
            if path.encode_utf16().count() > 32768 || body.len() > 2 * 1024 * 1024 {
                return Err(BAD);
            }
            url(&link)?;
            let citation = format!("{}@{}/selected{path}", self.key, self.content_hash);
            row.truncate(22);
            row.extend([
                V::String(path),
                json!(kind),
                name,
                key,
                json!(n),
                link,
                at,
                json!(if private { "private" } else { "unknown" }),
                json!("collecting-session"),
                V::String(body),
                V::String(citation),
            ]);
            write(&row)
        };
        emit(
            "/seed".into(),
            "index-summary",
            json!("Index GLPI"),
            json!("index"),
            -1,
            address.clone(),
            json!(s.observed_at),
            false,
            format!("{}\n{}\n{}\n{}", s.ticket.id, s.title, s.category, s.status),
        )?;
        for (k, v) in &s.fields {
            let path = k.replace('~', "~0").replace('/', "~1");
            emit(
                format!("/seed/fields/{path}"),
                "seed-field",
                json!("Index GLPI"),
                json!("index"),
                -1,
                V::Null,
                V::Null,
                false,
                format!("{k}: {}", v.as_str().ok_or(BAD)?),
            )?;
        }
        for (i, v) in s.index_values.iter().enumerate() {
            let prefix = s
                .index_headers
                .get(i)
                .map(|name| format!("{name}: "))
                .unwrap_or_default();
            emit(
                format!("/seed/indexValues/{i}"),
                "index-column",
                json!("Index GLPI"),
                json!("index"),
                i as i64,
                V::Null,
                V::Null,
                false,
                format!("{prefix}{v}"),
            )?;
        }
        emit(
            "/detail/title".into(),
            "detail-title",
            json!("Titre de la fiche GLPI"),
            json!("detail"),
            -1,
            address,
            json!(self.read_at),
            false,
            d.title.clone(),
        )?;
        for (i, section) in d.sections.iter().enumerate() {
            let data = &section["data"];
            let headers = data["headers"].as_array().ok_or(BAD)?;
            for (j, values) in data["rows"].as_array().ok_or(BAD)?.iter().enumerate() {
                let private = section["kind"] == "timeline"
                    && headers
                        .get(4)
                        .and_then(V::as_str)
                        .is_some_and(|h| h.eq_ignore_ascii_case("Informations"))
                    && values[4].as_str().is_some_and(|v| {
                        v.lines().any(|l| l.eq_ignore_ascii_case("privé"))
                            || v.to_lowercase().contains("privé")
                    });
                let mut body = vec![];
                for (col, v) in values.as_array().ok_or(BAD)?.iter().enumerate() {
                    let v = v.as_str().ok_or(BAD)?;
                    if v.is_empty() {
                        continue;
                    }
                    body.push(
                        match headers
                            .get(col)
                            .and_then(V::as_str)
                            .filter(|s| !s.is_empty())
                        {
                            Some(name) => format!("{name}: {v}"),
                            None => v.into(),
                        },
                    );
                }
                emit(
                    format!("/detail/sections/{i}/data/rows/{j}"),
                    "section-row",
                    section["name"].clone(),
                    section["tabKey"].clone(),
                    j as i64,
                    data["sourceUrl"].clone(),
                    data["extractedAt"].clone(),
                    private,
                    body.join("\n"),
                )?;
            }
        }
        for (i, item) in d.observed_items.iter().enumerate() {
            let body = FIELDS
                .iter()
                .filter_map(|&k| {
                    item[k]
                        .as_str()
                        .filter(|v| !v.is_empty())
                        .map(|v| format!("{k}: {v}"))
                })
                .collect::<Vec<_>>()
                .join("\n");
            emit(
                format!("/detail/observedItems/{i}"),
                "observed-item",
                item["sourceSection"].clone(),
                item["sourceTabKey"].clone(),
                i as i64,
                item["url"].clone(),
                item["observedAt"].clone(),
                false,
                body,
            )?;
        }
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn addresses_and_query_parameters() {
        for value in [
            "file:///temp",
            "https://u@a.invalid/t",
            "https://a.invalid/?%74oken=x",
            "https://a.invalid/?api-key=x",
            "https://a.invalid/#auth",
        ] {
            assert!(url(&json!(value)).is_err())
        }
        assert!(
            url(&json!(
                "https://fixture.invalid/front/ticket.form.php?id=42"
            ))
            .is_ok()
        )
    }
}
