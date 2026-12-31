//! Native implementation of the format 1 ticket and evidence stream.
use super::{BAD, Doc, Result, V, hash, json};
use std::io::Write;

pub(crate) fn line(out: &mut impl Write, record: &V) -> Result<()> {
    serde_json::to_writer(&mut *out, record).map_err(|_| crate::team::IO)?;
    out.write_all(b"\r\n").map_err(|_| crate::team::IO)
}
fn parts(mut text: &str, mut emit: impl FnMut(&str) -> Result<()>) -> Result<()> {
    if text.trim().is_empty() {
        return Ok(());
    }
    while !text.is_empty() {
        let mut units = 0;
        let size = text
            .char_indices()
            .find_map(|(i, c)| {
                units += c.len_utf16();
                (units > 3000).then_some(i)
            })
            .unwrap_or(text.len());
        let (part, next) = text.split_at(size);
        emit(part)?;
        text = next
    }
    Ok(())
}
struct Citation<'a> {
    section: &'a str,
    key: &'a str,
    row: i64,
    solution: bool,
    path: Option<String>,
}
impl<'a> Citation<'a> {
    fn new(section: &'a str, key: &'a str, row: i64) -> Self {
        Self {
            section,
            key,
            row,
            solution: false,
            path: None,
        }
    }
    fn supplemental(mut self, path: String) -> Self {
        self.path = Some(path);
        self
    }
}
fn text(row: &[V], headers: &[V], omit_body: bool) -> String {
    row.iter()
        .enumerate()
        .filter_map(|(i, value)| {
            let value = value.as_str().filter(|s| !s.trim().is_empty())?;
            if omit_body && i == 3 {
                return None;
            }
            Some(match headers.get(i).and_then(V::as_str) {
                Some(name) => format!("{name}: {value}"),
                None => value.to_owned(),
            })
        })
        .collect::<Vec<_>>()
        .join("\n")
}
impl Doc {
    pub(crate) fn export_fragments(
        &self,
        out: &mut impl Write,
        guard: impl Fn() -> Result<()>,
    ) -> Result<usize> {
        self.visit_fragments(guard, |record| line(out, record))
    }
    pub(crate) fn shelf_line(&self, citation: &V) -> Option<(&[V], &[V])> {
        let section = self.detail.as_ref()?.sections.iter().find(|s| {
            s["kind"] == "timeline"
                && s["name"] == citation["section"]
                && s["tabKey"] == citation["sectionKey"]
        })?;
        let data = &section["data"];
        let i = usize::try_from(citation["row"].as_u64()?).ok()?;
        Some((
            data["headers"].as_array()?,
            data["rows"].get(i)?.as_array()?,
        ))
    }
    pub(crate) fn visit_fragments(
        &self,
        guard: impl Fn() -> Result<()>,
        mut visit: impl FnMut(&V) -> Result<()>,
    ) -> Result<usize> {
        let mut count = 0usize;
        let mut ordinal = 0usize;
        let mut send = |source: Citation<'_>, value: &str| -> Result<()> {
            let mut part = 0usize;
            parts(value, |excerpt| {
                guard()?;
                let tag = match &source.path {
                    None => {
                        ordinal += 1;
                        (ordinal - 1).to_string()
                    }
                    Some(path) => {
                        part += 1;
                        format!("knowledge-v1\n{path}\n{}", part - 1)
                    }
                };
                let chunk = hash(format!("{}\n{}\n{tag}", self.key, self.content_hash));
                let ticket = &self.seed.ticket;
                let citation = json!({"ticket":ticket,"section":source.section,"sectionKey":source.key,"row":source.row,"url":ticket.url,
                    "observedAt":self.read_at.as_ref().unwrap_or(&self.seed.observed_at),"isSolution":source.solution,"current":self.details_current,"contentHash":self.content_hash});
                visit(
                    &json!({"recordType":"chunk","format":1,"chunkKey":chunk,"ticketKey":self.key,"text":excerpt,"citation":citation}),
                )?;
                count += 1;
                Ok(())
            })
        };
        let seed = &self.seed;
        send(
            Citation::new("Index GLPI", "index", -1),
            &format!("{}\n{}\n{}", seed.ticket.id, seed.title, seed.category),
        )?;
        let mut metadata = Vec::new();
        if let Some(detail) = &self.detail {
            for (i, section) in detail.sections.iter().enumerate() {
                let name = section["name"].as_str().ok_or(BAD)?;
                let key = section["tabKey"].as_str().unwrap_or("");
                let headers = section["data"]["headers"].as_array().ok_or(BAD)?;
                for (j, row) in section["data"]["rows"]
                    .as_array()
                    .ok_or(BAD)?
                    .iter()
                    .enumerate()
                {
                    let row = row.as_array().ok_or(BAD)?;
                    let mut source = Citation::new(name, key, j as i64);
                    let body = row.get(3).and_then(V::as_str).unwrap_or_default();
                    if self.details_current
                        && self.detail_complete
                        && matches!(seed.status_code, Some(5 | 6))
                        && section["kind"] == "timeline"
                        && row
                            .first()
                            .and_then(V::as_str)
                            .is_some_and(|s| s.eq_ignore_ascii_case("solution"))
                        && !body.trim().is_empty()
                    {
                        source.solution = !glpi_pilot::history::administrative_closure(body);
                        send(source, body)?;
                        metadata.push((
                            Citation::new(name, key, j as i64).supplemental(format!(
                                "/detail/sections/{i}/data/rows/{j}/metadata"
                            )),
                            text(row, headers, true),
                        ));
                    } else {
                        send(source, &text(row, headers, false))?;
                    }
                }
            }
        }
        let mut fields = seed.fields.iter().collect::<Vec<_>>();
        fields.sort_by(|a, b| a.0.encode_utf16().cmp(b.0.encode_utf16()));
        for (k, v) in fields {
            let pointer = k.replace('~', "~0").replace('/', "~1");
            send(
                Citation::new("Champs de l’index GLPI", "index", -1)
                    .supplemental(format!("/seed/fields/{pointer}")),
                &format!("{k}: {}", v.as_str().ok_or(BAD)?),
            )?;
        }
        for (i, (k, v)) in seed
            .index_headers
            .iter()
            .zip(&seed.index_values)
            .enumerate()
        {
            send(
                Citation::new("Colonnes de l’index GLPI", "index", i as i64)
                    .supplemental(format!("/seed/indexValues/{i}")),
                &format!("{k}: {v}"),
            )?;
        }
        send(
            Citation::new("Statut GLPI", "index", -1).supplemental("/seed/status".into()),
            &seed.status,
        )?;
        if let Some(detail) = &self.detail {
            send(
                Citation::new("Titre de la fiche GLPI", "detail", -1)
                    .supplemental("/detail/title".into()),
                &detail.title,
            )?;
            for (source, v) in metadata {
                send(source, &v)?
            }
            for (i, item) in detail.observed_items.iter().enumerate() {
                let fields = [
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
                let values = fields
                    .iter()
                    .filter_map(|k| {
                        item[*k]
                            .as_str()
                            .filter(|v| !v.trim().is_empty())
                            .map(|v| format!("{k}: {v}"))
                    })
                    .collect::<Vec<_>>()
                    .join("\n");
                let section = item["sourceSection"]
                    .as_str()
                    .filter(|v| !v.is_empty())
                    .unwrap_or("Éléments observés");
                send(
                    Citation::new(
                        section,
                        item["sourceTabKey"].as_str().unwrap_or(""),
                        i as i64,
                    )
                    .supplemental(format!("/detail/observedItems/{i}")),
                    &values,
                )?;
            }
        }
        Ok(count)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn corpus_parts_preserve_utf16_boundaries() {
        let text = format!("{}😀{}", "z".repeat(2999), "a".repeat(3000));
        let mut pieces = vec![];
        parts(&text, |s| {
            pieces.push(s.to_string());
            Ok(())
        })
        .unwrap();
        assert_eq!(
            pieces
                .iter()
                .map(|s| s.encode_utf16().count())
                .collect::<Vec<_>>(),
            [2999, 3000, 2]
        );
        assert_eq!(pieces.concat(), text)
    }
}
