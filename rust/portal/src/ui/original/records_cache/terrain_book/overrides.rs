//! Manual locations belong to this Windows account. All batch updates replace
//! a single protected document, including the tombstones for cleared places.
use super::*;
use crate::workspace;
use std::collections::BTreeSet;
use std::path::Path;
const KEY: &str = "city-overrides-v1";
const MAX: usize = 4 * 1024 * 1024;
const INVALID: &str = "Le fichier des corrections locales est invalide.";
const LARGE: &str = "Les corrections locales dépassent la taille autorisée.";
const STALE: &str = "Les corrections ont changé. Rouvrez la sélection avant de les enregistrer.";

fn file_key(s: &str) -> bool {
    s.strip_prefix("file:").is_some_and(|k| {
        k.len() == 64
            && k.bytes()
                .all(|c| c.is_ascii_digit() || matches!(c, b'a'..=b'f'))
    })
}
pub(super) fn canonical(input: &str) -> Option<String> {
    if file_key(input) {
        return Some(input.into());
    }
    let url = url::Url::parse(input).ok()?;
    if !matches!(url.scheme(), "http" | "https") || url.host().is_none() {
        return None;
    }
    let path = url.path();
    let prefix = path
        .to_ascii_lowercase()
        .find("/front/")
        .map_or_else(|| path.trim_end_matches('/'), |n| &path[..n]);
    Some(format!(
        "{}{prefix}",
        url.origin().ascii_serialization().to_ascii_lowercase()
    ))
}
pub(super) fn source(session: &Value) -> String {
    let proof = &session["provenance"];
    let file = proof["scopeFingerprint"].as_str().unwrap_or_default();
    if (proof["sourceKind"] == "file" || proof["sourceKind"] == "cache") && file_key(file) {
        return file.to_owned();
    }
    proof["requestedUrl"]
        .as_str()
        .and_then(canonical)
        .unwrap_or_default()
}
pub(super) fn empty() -> Value {
    json!({"version":1,"overrides":[],"removedCorrections":[]})
}
fn valid_id(id: &str) -> bool {
    id.is_empty() || team::identifier(id) && id.bytes().any(|b| b != b'0')
}
pub(super) fn validate(v: &Value) -> Local<()> {
    let active = v["overrides"].as_array().ok_or(INVALID)?;
    let removed = v["removedCorrections"].as_array().ok_or(INVALID)?;
    if v["version"] != 1 || active.len() + removed.len() > 10_000 {
        return Err(INVALID);
    }
    let mut keys = BTreeSet::new();
    for row in active.iter().chain(removed) {
        let home = row["sourceKey"].as_str().ok_or(INVALID)?;
        let ticket = row["ticketId"].as_str().ok_or(INVALID)?;
        if home.encode_utf16().count() > 1000
            || canonical(home).as_deref() != Some(home)
            || home.chars().any(char::is_control)
            || ticket.trim().is_empty()
            || ticket.encode_utf16().count() > 120
            || ticket.chars().any(char::is_control)
            || !keys.insert((home, ticket))
            || row["updatedUtc"]
                .as_str()
                .and_then(|s| chrono::DateTime::parse_from_rfc3339(s).ok())
                .is_none()
        {
            return Err(INVALID);
        }
    }
    for row in active {
        let city = row["cityId"].as_str().ok_or(INVALID)?;
        let site = row["siteId"].as_str().ok_or(INVALID)?;
        let reason = row["reason"].as_str().ok_or(INVALID)?;
        if !valid_id(city)
            || !valid_id(site)
            || city.is_empty() && site.is_empty()
            || reason.encode_utf16().count() > 1000
            || reason.chars().any(char::is_control)
        {
            return Err(INVALID);
        }
    }
    if serde_json::to_vec_pretty(v).map_err(|_| INVALID)?.len() > MAX {
        return Err(LARGE);
    }
    Ok(())
}
pub(super) struct Snapshot<'a> {
    root: &'a Path,
    bytes: Option<Vec<u8>>,
}
fn read(root: &Path) -> Local<Option<Vec<u8>>> {
    let path = root.join(KEY);
    if !path.try_exists().map_err(|_| team::IO)? {
        return Ok(None);
    }
    team::read(&path, MAX * 2).map(Some)
}
impl<'a> Snapshot<'a> {
    pub(super) fn open(root: &'a Path) -> Local<Self> {
        team::make_local(root)?;
        team::directory(root)?;
        Ok(Self {
            root,
            bytes: read(root)?,
        })
    }
    /// Passive grid reads neither create a directory nor take a write lease.
    pub(super) fn read_only(root: &'a Path) -> Local<Value> {
        if !root.try_exists().map_err(|_| team::IO)? {
            return Ok(empty());
        }
        team::directory(root)?;
        Self {
            root,
            bytes: read(root)?,
        }
        .load()
    }
    pub(super) fn load(&self) -> Local<Value> {
        let Some(data) = self.bytes.as_deref() else {
            return Ok(empty());
        };
        let (tag, store): (String, Value) = workspace::unseal(data)?;
        if tag != KEY {
            return Err(INVALID);
        }
        validate(&store)?;
        Ok(store)
    }
    pub(super) fn save(self, v: &Value, guard: impl Fn() -> Local<()>) -> Local<()> {
        guard()?;
        validate(v)?;
        let bytes = workspace::sealed(&(KEY, v))?;
        if bytes.len() > MAX * 2 {
            return Err(LARGE);
        }
        let _lock = team::exclusive(&self.root.join("city-overrides.lock"))?;
        team::write_checked(&self.root.join(KEY), &bytes, self.bytes.is_some(), || {
            if read(self.root)? != self.bytes {
                return Err(STALE);
            }
            guard()
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn separate_installations_file_identity_and_private_correction_transactions() {
        assert_eq!(
            canonical("HTTPS://ExAmple.invalid:443/GLPI/FRONT/ticket.php?id=42#x").as_deref(),
            Some("https://example.invalid/GLPI")
        );
        assert!(canonical("file:///C:/test").is_none());
        let hash = format!("file:{}", "d".repeat(64));
        assert_eq!(
            source(&json!({"provenance":{"sourceKind":"file","scopeFingerprint":hash}})),
            hash
        );
        let root = std::env::temp_dir().join(format!("glpi-override-{}", team::guid().unwrap()));
        let mut v = empty();
        v["removedCorrections"] =
            json!([{"sourceKey":hash,"ticketId":"123","updatedUtc":"2026-01-01T00:00:00Z"}]);
        Snapshot::open(&root).unwrap().save(&v, || Ok(())).unwrap();
        let stale = Snapshot::open(&root).unwrap();
        assert_eq!(stale.load().unwrap(), v);
        let mut invalid = v.clone();
        invalid["removedCorrections"]
            .as_array_mut()
            .unwrap()
            .push(v["removedCorrections"][0].clone());
        assert_eq!(validate(&invalid), Err(INVALID));
        assert!(
            Snapshot::open(&root)
                .unwrap()
                .save(&empty(), || Err(PROFILE))
                .is_err()
        );
        assert_eq!(Snapshot::open(&root).unwrap().load().unwrap(), v);
        Snapshot::open(&root)
            .unwrap()
            .save(&empty(), || Ok(()))
            .unwrap();
        assert_eq!(stale.save(&v, || Ok(())), Err(STALE));
        assert_eq!(Snapshot::open(&root).unwrap().load().unwrap(), empty());
        std::fs::remove_dir_all(&root).unwrap();
    }
}
