//! Immutable, separately sealed bodies. Their only committed names are in
//! the encrypted workplace. A cancelled write cannot replace a readable copy.
use super::*;
use std::collections::BTreeSet;

const INVALID_COPY: &str = "La fiche hors connexion ne correspond pas au ticket demandé.";
const MAX: usize = 8 * 1024 * 1024;
#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(super) struct Link {
    digest: String,
    bytes: usize,
}

impl Link {
    fn name(&self, key: &str) -> Result<String> {
        if self.bytes == 0
            || self.bytes > MAX
            || [key, self.digest.as_str()]
                .iter()
                .any(|s| s.len() != 64 || !s.bytes().all(|b| b.is_ascii_hexdigit()))
        {
            return Err(INVALID);
        }
        // The encrypted payload already binds site and key. A second 64-digit
        // identifier would exceed MAX_PATH in a normal Windows profile.
        Ok(format!("offline-{}.v1", self.digest))
    }
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Body {
    site: String,
    key: String,
    detail: Value,
}
fn check(doc: &Value, key: &str, detail: &Value) -> Result<()> {
    let ticket = doc["tickets"]
        .as_array()
        .and_then(|a| a.iter().find(|t| t["key"] == key && t["offline"] == true))
        .ok_or(INVALID_COPY)?;
    let id = ticket["id"].as_str().ok_or(INVALID_COPY)?;
    let url = ticket["url"].as_str().ok_or(INVALID_COPY)?;
    if detail["ticket"]["id"] != id
        || detail["ticket"]["url"] != url
        || crate::hash(format!(
            "{}\n{id}",
            url.split('?').next().ok_or(INVALID_COPY)?
        )) != key
    {
        return Err(INVALID_COPY);
    }
    let invalid = "La structure de la fiche hors connexion est invalide.";
    if detail["title"]
        .as_str()
        .is_none_or(|s| s.encode_utf16().count() > 10000)
        || chrono::DateTime::parse_from_rfc3339(detail["readAt"].as_str().ok_or(invalid)?).is_err()
    {
        return Err(invalid);
    }
    for (field, cap) in [
        ("sections", 100),
        ("tabs", 100),
        ("warnings", 200),
        ("observedItems", 6000),
    ] {
        if detail[field].as_array().is_none_or(|a| a.len() > cap) {
            return Err(invalid);
        }
    }
    let mut cells = 0;
    for s in detail["sections"].as_array().ok_or(invalid)? {
        let section = "Une section de la fiche hors connexion est invalide.";
        let data = &s["data"];
        if !s["name"].is_string()
            || !s["kind"].is_string()
            || !s["tabKey"].is_string()
            || data["headers"]
                .as_array()
                .is_none_or(|a| a.len() > 500 || a.iter().any(|item| !item.is_string()))
        {
            return Err(section);
        }
        for row in data["rows"]
            .as_array()
            .filter(|a| a.len() <= 100000)
            .ok_or(section)?
        {
            let items = row.as_array().ok_or(section)?;
            if items.iter().any(|item| !item.is_string()) {
                return Err(section);
            }
            cells += items.len();
            if cells > 120000 {
                return Err("La fiche hors connexion contient trop de cellules.");
            }
        }
    }
    if detail["tabs"]
        .as_array()
        .ok_or(invalid)?
        .iter()
        .any(|t| !t["key"].is_string() || !t["name"].is_string() || !t["selector"].is_string())
    {
        return Err("Un onglet de la fiche hors connexion est invalide.");
    }
    Ok(())
}
pub(super) fn prepare(
    next: &mut Personal,
    copy: Option<(&str, &Value)>,
) -> Result<Option<(String, Vec<u8>)>> {
    let kept = next.document["tickets"]
        .as_array()
        .ok_or(INVALID)?
        .iter()
        .filter(|t| t["offline"] == true)
        .map(|t| t["key"].as_str().ok_or(INVALID))
        .collect::<Result<BTreeSet<_>>>()?;
    next.copies.retain(|key, _| kept.contains(key.as_str()));
    let staged = if let Some((key, detail)) = copy {
        check(&next.document, key, detail)?;
        let bytes = serde_json::to_vec_pretty(detail)
            .map_err(|_| INVALID)?
            .len();
        if bytes > MAX {
            return Err("La fiche hors connexion dépasse la limite autorisée.");
        }
        let payload = sealed(&Body {
            site: next.site.clone(),
            key: key.to_owned(),
            detail: detail.clone(),
        })?;
        let link = Link {
            digest: crate::hash(&payload),
            bytes,
        };
        let name = link.name(key)?;
        next.copies.insert(key.to_owned(), link);
        Some((name, payload))
    } else {
        None
    };
    if next.copies.len() != kept.len() {
        return Err(INVALID_COPY);
    }
    let mut total = 0;
    for (key, link) in &next.copies {
        link.name(key)?;
        total += link.bytes;
        if total > 8 * MAX {
            return Err(
                "Le cache hors connexion atteint 64 Mo. Retirez une fiche hors connexion avant d’en conserver une autre.",
            );
        }
    }
    Ok(staged)
}
impl Store {
    pub(crate) fn read_personal_copy(
        &self,
        role: Role,
        before: &Personal,
        key: &str,
    ) -> Result<Option<Value>> {
        require(role, false)?;
        if before.site != self.data.site {
            return Err(INVALID_COPY);
        }
        let Some(link) = before.copies.get(key) else {
            return Ok(None);
        };
        let bytes = team::read(&self.root.join(link.name(key)?), MAX + 65536)?;
        if crate::hash(&bytes) != link.digest {
            return Err(INVALID_COPY);
        }
        let body: Body = super::super::unseal(&bytes)?;
        if body.site != before.site || body.key != key {
            return Err(INVALID_COPY);
        }
        check(&before.document, key, &body.detail)?;
        Ok(Some(body.detail))
    }
}
pub(super) fn retire(store: &Store, before: &Personal, next: &Personal) {
    for (key, link) in &before.copies {
        if next.copies.get(key) != Some(link)
            && let Ok(name) = link.name(key)
        {
            let path = store.root.join(name);
            if team::read(&path, MAX + 65536).is_ok_and(|bytes| crate::hash(bytes) == link.digest) {
                let _ = std::fs::remove_file(path);
            }
        }
    }
}
