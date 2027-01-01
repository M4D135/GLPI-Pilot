//! Local drafts only. Visibility is an editing context, never a sharing grant.
//! The caller supplies the authorized site/profile/role/source scope and root.
//! No request can choose either of them, open a ticket or submit a follow-up.
use crate::{policy, team, transfer, ui::folders, workspace};
pub(super) mod retention;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use std::{
    collections::BTreeMap,
    fs::File,
    path::{Component, Path, PathBuf, Prefix},
    time::{SystemTime, UNIX_EPOCH},
};

type Result<T> = std::result::Result<T, &'static str>;
const FAILED: &str = "Brouillons locaux indisponibles, occupés ou illisibles.";
const STALE: &str = "Ce brouillon a été modifié ailleurs. Rechargez-le avant d’enregistrer.";
const INVALID: &str = "Paramètres de brouillon invalides.";
const TOO_LARGE: &str = "Brouillons trop volumineux pour une conservation locale.";
const MAX_TEXT_UTF16: usize = 20_000;
const MAX_VERSIONS: usize = 5;
const MAX_FILE: usize = 16 * 1024 * 1024;
const MAX_SAFE: u64 = 9_007_199_254_740_991;
const VISIBILITIES: [&str; 4] = ["private", "public", "call", "new"];
// Keep the capacity of old stores. The fourth bucket is an independent
// draft for a new ticket, indexed by the ticket that started the call.
const MAX_LIVE: usize = (glpi_pilot::bridge::MAX_RESULT_CHARACTERS - 4096) / 600;
fn active_limit(kind: &str) -> usize {
    // At most 160 bytes per list item including the index and separator.
    if kind == "new" {
        MAX_LIVE * 3 / 4
    } else {
        MAX_LIVE
    }
}

#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Draft {
    version: u64,
    text: String,
    start: usize,
    end: usize,
    #[serde(default, skip_serializing_if = "std::ops::Not::not")]
    backward: bool,
    modified: u64,
}

#[derive(Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct History {
    // Keep only the upper bound after deletion. An earlier editor must never
    // be able to overwrite a recreated draft with its old version number.
    last: u64,
    versions: Vec<Draft>,
}
#[derive(PartialEq, Eq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct StoreFile {
    format: u8,
    scope_hash: String,
    visibility: String,
    entries: BTreeMap<u64, History>,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct LoadPayload {
    ticket: u64,
    visibility: String,
    version: Option<u64>,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct DeletePayload {
    ticket: u64,
    visibility: String,
    expected: u64,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct SavePayload {
    ticket: u64,
    visibility: String,
    text: String,
    start: u64,
    end: u64,
    #[serde(default)]
    backward: bool,
    expected: u64,
}
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct EmptyPayload {}

fn now() -> Result<u64> {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .map_err(|_| FAILED)
}
fn positive(n: u64) -> bool {
    (1..=MAX_SAFE).contains(&n)
}
fn valid_ticket(ticket: u64) -> Result<()> {
    if positive(ticket) {
        Ok(())
    } else {
        Err("Ticket invalide.")
    }
}
fn visibility(value: &str) -> Result<()> {
    if VISIBILITIES.contains(&value) {
        Ok(())
    } else {
        Err("Visibilité de brouillon invalide.")
    }
}
fn check(epoch: i64) -> Result<()> {
    if policy::blocked() || policy::generation() != epoch {
        Err(FAILED)
    } else {
        Ok(())
    }
}
// Textarea offsets are UTF-16. Map each endpoint across CRLF normalization,
// snap an interior surrogate position to the preceding scalar boundary, and
// clamp past-the-end offsets. Never trim, replace or slice a user's content.
fn clean(raw: &str, start: u64, end: u64) -> Result<(String, usize, usize)> {
    if start > MAX_SAFE || end > MAX_SAFE {
        return Err(INVALID);
    }
    let mut source = raw.chars().peekable();
    let mut text = String::new();
    let (mut original, mut normalized) = (0u64, 0usize);
    let mut offsets = [0usize; 2];
    while let Some(c) = source.next() {
        if c.is_control() && !matches!(c, '\n' | '\r' | '\t') {
            return Err(
                "Brouillon invalide. Caractères de contrôle interdits hors retours et tabulations.",
            );
        }
        let ch = if c == '\r' { '\n' } else { c };
        original += c.len_utf16() as u64;
        normalized += ch.len_utf16();
        if normalized > MAX_TEXT_UTF16 {
            return Err("Brouillon invalide. Maximum 20 000 caractères UTF-16.");
        }
        text.push(ch);
        for (i, p) in [start, end].into_iter().enumerate() {
            if p >= original {
                offsets[i] = normalized
            }
        }
        if c == '\r' && source.next_if_eq(&'\n').is_some() {
            original += 1
        }
    }
    Ok((text, offsets[0], offsets[1].max(offsets[0])))
}
impl StoreFile {
    fn validate(&self, hash: &str, kind: &str) -> Result<()> {
        if self.format != 1 || self.scope_hash != hash || self.visibility != kind {
            return Err(FAILED);
        }
        let mut active = 0;
        for (&ticket, history) in &self.entries {
            if !positive(ticket) || !positive(history.last) || history.versions.len() > MAX_VERSIONS
            {
                return Err(FAILED);
            }
            active += usize::from(!history.versions.is_empty());
            for (index, d) in history.versions.iter().rev().enumerate() {
                if !positive(d.version)
                    || d.version.checked_add(index as u64) != Some(history.last)
                    || !positive(d.modified)
                    || d.start > d.end
                    || d.end > MAX_TEXT_UTF16
                {
                    return Err(FAILED);
                }
                let (text, start, end) =
                    clean(&d.text, d.start as u64, d.end as u64).map_err(|_| FAILED)?;
                if text != d.text || start != d.start || end != d.end {
                    return Err(FAILED);
                }
            }
        }
        if active > active_limit(kind) {
            return Err(TOO_LARGE);
        }
        Ok(())
    }
    fn current(&self, ticket: u64) -> Option<&Draft> {
        self.entries.get(&ticket)?.versions.last()
    }
}

// The native window owns the directory. Reject UNC, devices, traversal,
// mapped drives and reparse points before creating any descendant. Keep the
// ancestors and one per-scope lease alive until read-back has completed.
struct Locked {
    _pinned: Vec<File>,
    _lease: File,
    root: PathBuf,
    hash: String,
    epoch: i64,
}
fn local(root: &Path) -> Result<PathBuf> {
    if !root.is_absolute()
        || root.parent().is_none()
        || root.components().any(|c| matches!(c, Component::ParentDir))
        || !matches!(root.components().next(),Some(Component::Prefix(p)) if matches!(p.kind(),Prefix::Disk(_)|Prefix::VerbatimDisk(_)))
    {
        return Err(FAILED);
    }
    let raw = root.to_str().ok_or(FAILED)?;
    let normal = raw.strip_prefix(r"\\?\").unwrap_or(raw);
    let path = Path::new(normal);
    if normal.encode_utf16().count() > 3000
        || normal
            .chars()
            .any(|c| c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
        || path
            .components()
            .any(|c| matches!(c,Component::Normal(n) if n.to_string_lossy().contains(':')))
    {
        return Err(FAILED);
    }
    let volume = path
        .ancestors()
        .last()
        .and_then(Path::to_str)
        .ok_or(FAILED)?;
    folders::checked(volume, false).map_err(|_| FAILED)?;
    team::make_local(path).map_err(|_| FAILED)?;
    folders::checked(normal, false).map_err(|_| FAILED)
}
impl Locked {
    fn open(root: &Path, scope: &str) -> Result<Self> {
        if scope.trim().is_empty() || scope.contains('\0') || scope.len() > 8192 {
            return Err(INVALID);
        }
        let epoch = policy::generation();
        check(epoch)?;
        let root = local(root)?;
        let pinned = transfer::pin(&root).map_err(|_| FAILED)?;
        let hash = crate::hash(scope);
        // team::exclusive uses share_mode(0). A second open, including by
        // ourselves, is rejected while this handle is alive.
        let lease = team::exclusive(&root.join(format!("{hash}.lock"))).map_err(|_| FAILED)?;
        Ok(Self {
            _pinned: pinned,
            _lease: lease,
            root,
            hash,
            epoch,
        })
    }
    fn read(&self, kind: &str) -> Result<Bucket> {
        visibility(kind)?;
        check(self.epoch)?;
        let dir = self.root.join(kind);
        team::make_local(&dir).map_err(|_| FAILED)?;
        let pinned = transfer::pin(&dir).map_err(|_| FAILED)?;
        let path = dir.join(format!("{}.v1", self.hash));
        let raw = bytes(&path)?;
        let data = if let Some(source) = &raw {
            let record: StoreFile = workspace::unseal(source).map_err(|_| FAILED)?;
            record.validate(&self.hash, kind)?;
            record
        } else {
            StoreFile {
                format: 1,
                scope_hash: self.hash.clone(),
                visibility: kind.to_owned(),
                entries: BTreeMap::new(),
            }
        };
        Ok(Bucket {
            _pinned: pinned,
            path,
            source: raw.map(crate::hash),
            data,
        })
    }
}
fn bytes(path: &Path) -> Result<Option<Vec<u8>>> {
    if path.try_exists().map_err(|_| FAILED)? {
        Ok(Some(team::read(path, MAX_FILE).map_err(|_| FAILED)?))
    } else {
        Ok(None)
    }
}
struct Bucket {
    _pinned: Vec<File>,
    path: PathBuf,
    source: Option<String>,
    data: StoreFile,
}
impl Bucket {
    fn persist(&self, lock: &Locked, kind: &str) -> Result<StoreFile> {
        self.data.validate(&lock.hash, kind)?;
        check(lock.epoch)?;
        let sealed = workspace::sealed(&self.data).map_err(|_| FAILED)?;
        if sealed.len() > MAX_FILE {
            return Err(TOO_LARGE);
        }
        team::write_checked(&self.path, &sealed, self.source.is_some(), || {
            check(lock.epoch)?;
            if bytes(&self.path)?.map(crate::hash) != self.source {
                return Err(STALE);
            }
            Ok(())
        })?;
        let written = bytes(&self.path)?.ok_or(FAILED)?;
        if written != sealed {
            return Err(FAILED);
        }
        let verified: StoreFile = workspace::unseal(&written).map_err(|_| FAILED)?;
        if verified != self.data {
            return Err(FAILED);
        }
        Ok(verified)
    }
}
fn meta(d: &Draft) -> Value {
    json!({"version":d.version,"start":d.start,"end":d.end,"modified":d.modified})
}
fn full(d: &Draft) -> Value {
    let mut value = meta(d);
    value["text"] = json!(d.text);
    if d.backward {
        value["backward"] = json!(true);
    }
    value
}
fn decode<T: serde::de::DeserializeOwned>(v: &Value) -> Result<T> {
    if !v.is_object() {
        return Err(INVALID);
    }
    serde_json::from_value(v.clone()).map_err(|_| INVALID)
}
pub(super) fn call(root: &Path, scope: &str, action: &str, payload: &Value) -> Result<Value> {
    let lock = || Locked::open(root, scope);
    let (guard, result) = match action {
        "list" => {
            let _: EmptyPayload = decode(payload)?;
            let guard = lock()?;
            let mut rows = Vec::new();
            for kind in VISIBILITIES {
                let bucket = guard.read(kind)?;
                for (&ticket, history) in &bucket.data.entries {
                    if let Some(d) = history.versions.last() {
                        let mut row = meta(d);
                        row["ticket"] = json!(ticket);
                        row["visibility"] = json!(kind);
                        rows.push((ticket, kind, row));
                    }
                }
            }
            rows.sort_unstable_by_key(|(ticket, kind, _)| (*ticket, *kind));
            let items = rows.into_iter().map(|(_, _, row)| row).collect::<Vec<_>>();
            (guard, json!({"items":items}))
        }
        "load" | "versions" => {
            let p: LoadPayload = decode(payload)?;
            valid_ticket(p.ticket)?;
            visibility(&p.visibility)?;
            if payload.get("version").is_some()
                && (action != "load" || p.version.is_none_or(|v| !positive(v)))
            {
                return Err(INVALID);
            }
            let guard = lock()?;
            let bucket = guard.read(&p.visibility)?;
            let history = bucket
                .data
                .entries
                .get(&p.ticket)
                .map(|h| h.versions.as_slice())
                .unwrap_or_default();
            let result = if action == "versions" {
                let versions = history.iter().rev().map(meta).collect::<Vec<_>>();
                json!({"versions":versions})
            } else {
                let found = match p.version {
                    Some(version) => history.iter().find(|d| d.version == version),
                    None => history.last(),
                };
                found.map_or(Value::Null, full)
            };
            (guard, result)
        }
        "save" => {
            let p: SavePayload = decode(payload)?;
            valid_ticket(p.ticket)?;
            visibility(&p.visibility)?;
            if p.expected > MAX_SAFE {
                return Err(INVALID);
            }
            let (text, start, end) = clean(&p.text, p.start, p.end)?;
            let guard = lock()?;
            let mut bucket = guard.read(&p.visibility)?;
            let history = bucket.data.entries.entry(p.ticket).or_default();
            let current = history.versions.last().map_or(0, |d| d.version);
            if current != p.expected {
                return Err(STALE);
            }
            history.last = history
                .last
                .checked_add(1)
                .filter(|n| positive(*n))
                .ok_or(FAILED)?;
            history.versions.push(Draft {
                version: history.last,
                text,
                start,
                end,
                backward: p.backward && start < end,
                modified: now()?,
            });
            if history.versions.len() > MAX_VERSIONS {
                history.versions.remove(0);
            }
            let verified = bucket.persist(&guard, &p.visibility)?;
            let saved = verified.current(p.ticket).ok_or(FAILED)?;
            (guard, full(saved))
        }
        "delete" => {
            let p: DeletePayload = decode(payload)?;
            valid_ticket(p.ticket)?;
            visibility(&p.visibility)?;
            if !positive(p.expected) {
                return Err(INVALID);
            }
            let guard = lock()?;
            let mut bucket = guard.read(&p.visibility)?;
            let history = bucket.data.entries.get_mut(&p.ticket).ok_or(STALE)?;
            if history.versions.is_empty() || history.last != p.expected {
                return Err(STALE);
            }
            history.versions.clear();
            bucket.persist(&guard, &p.visibility)?;
            (guard, json!({}))
        }
        _ => return Err("Action de brouillon inconnue."),
    };
    check(guard.epoch)?;
    Ok(result)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::PathBuf;

    fn root() -> PathBuf {
        let dir = std::env::temp_dir().join(format!("glpi-drafts-{}", team::guid().unwrap()));
        std::fs::create_dir(&dir).unwrap();
        dir
    }

    fn cleanup(dir: &Path) {
        let _ = std::fs::remove_dir_all(dir);
    }

    #[allow(clippy::too_many_arguments)]
    fn save(
        dir: &Path,
        scope: &str,
        ticket: u64,
        visibility: &str,
        text: &str,
        start: usize,
        end: usize,
        expected: u64,
    ) -> Result<Value> {
        call(
            dir,
            scope,
            "save",
            &json!({
                "ticket": ticket, "visibility": visibility, "text": text,
                "start": start, "end": end, "expected": expected,
            }),
        )
    }

    fn load(dir: &Path, scope: &str, ticket: u64, visibility: &str) -> Result<Value> {
        call(
            dir,
            scope,
            "load",
            &json!({ "ticket": ticket, "visibility": visibility }),
        )
    }

    #[test]
    fn save_load_roundtrip_and_absent_is_null() {
        let dir = root();
        assert_eq!(load(&dir, "scope-a", 42, "private").unwrap(), Value::Null);
        let saved = save(&dir, "scope-a", 42, "private", "Bonjour 😀", 0, 8, 0).unwrap();
        assert_eq!(saved["version"], 1);
        assert_eq!(saved["text"], "Bonjour 😀");
        assert_eq!(saved["end"], 8); // offset immediately before the two-unit emoji
        let loaded = load(&dir, "scope-a", 42, "private").unwrap();
        assert_eq!(loaded, saved);
        cleanup(&dir);
    }

    #[test]
    fn atelier_rc02_reopen_after_writer_exit_preserves_caret_and_owner() {
        // The helper exits after the acknowledgement without a UI close or cleanup.
        const CHILD: &str = "GLPI_TEST_DRAFT_WRITER";
        if let Some(dir) = std::env::var_os(CHILD) {
            let saved = call(
                Path::new(&dir),
                "profile-a",
                "save",
                &json!({
                    "ticket":42,"visibility":"private","expected":0,
                    "text":"En attente 😀","start":3,"end":13,"backward":true
                }),
            )
            .unwrap();
            assert_eq!(saved["version"], 1);
            std::process::exit(42);
        }
        let dir = root();
        let status = std::process::Command::new(std::env::current_exe().unwrap())
            .args(["--exact", std::thread::current().name().unwrap()])
            .env(CHILD, &dir)
            .status()
            .unwrap();
        assert_eq!(status.code(), Some(42));
        let saved = load(&dir, "profile-a", 42, "private").unwrap();
        assert_eq!(saved["version"], 1);
        assert_eq!(saved["text"], "En attente 😀");
        assert_eq!(saved["start"], 3);
        assert_eq!(saved["end"], 13);
        assert_eq!(saved["backward"], true);
        assert!(load(&dir, "profile-b", 42, "private").unwrap().is_null());
        assert!(load(&dir, "profile-a", 42, "public").unwrap().is_null());
        assert!(load(&dir, "profile-a", 43, "private").unwrap().is_null());
        cleanup(&dir);
    }
    #[test]
    fn stale_expected_is_rejected_and_versions_are_capped_at_five() {
        let dir = root();
        save(&dir, "s", 1, "private", "v1", 0, 0, 0).unwrap();
        assert!(save(&dir, "s", 1, "private", "v2", 0, 0, 0).is_err());
        for expected in 1..=6u64 {
            save(
                &dir,
                "s",
                1,
                "private",
                &format!("v{expected}"),
                0,
                0,
                expected,
            )
            .unwrap();
        }
        let versions = call(
            &dir,
            "s",
            "versions",
            &json!({ "ticket": 1, "visibility": "private" }),
        )
        .unwrap();
        assert_eq!(versions["versions"].as_array().unwrap().len(), 5);
        assert_eq!(versions["versions"][0]["version"], 7);
        assert_eq!(versions["versions"][4]["version"], 3);
        assert_eq!(load(&dir, "s", 1, "private").unwrap()["text"], "v6");
        assert!(
            versions["versions"]
                .as_array()
                .unwrap()
                .iter()
                .all(|r| r.get("text").is_none())
        );
        let historic = |version| {
            call(
                &dir,
                "s",
                "load",
                &json!({"ticket":1,"visibility":"private","version":version}),
            )
            .unwrap()
        };
        assert_eq!(historic(2), Value::Null);
        assert_eq!(historic(3)["text"], "v2");
        assert_eq!(historic(7)["text"], "v6");
        assert_eq!(load(&dir, "s", 1, "private").unwrap()["version"], 7);
        cleanup(&dir);
    }

    #[test]
    fn visibilities_and_scopes_are_strictly_separated() {
        let dir = root();
        save(&dir, "alice", 7, "private", "privé", 0, 0, 0).unwrap();
        save(&dir, "alice", 7, "public", "public", 0, 0, 0).unwrap();
        assert_eq!(load(&dir, "alice", 7, "call").unwrap(), Value::Null);
        assert_eq!(load(&dir, "bob", 7, "private").unwrap(), Value::Null);
        assert_eq!(
            load(&dir, "alice", 7, "private").unwrap()["text"],
            json!("privé")
        );
        let list = call(&dir, "alice", "list", &json!({})).unwrap();
        let items = list["items"].as_array().unwrap();
        assert_eq!(items.len(), 2);
        assert!(
            items
                .iter()
                .all(|i| !i.as_object().unwrap().contains_key("text"))
        );
        cleanup(&dir);
    }

    #[test]
    fn delete_removes_all_versions() {
        let dir = root();
        save(&dir, "s", 3, "private", "a", 0, 0, 0).unwrap();
        save(&dir, "s", 3, "private", "b", 0, 0, 1).unwrap();
        call(
            &dir,
            "s",
            "delete",
            &json!({ "ticket": 3, "visibility": "private", "expected": 2 }),
        )
        .unwrap();
        assert_eq!(load(&dir, "s", 3, "private").unwrap(), Value::Null);
        let versions = call(
            &dir,
            "s",
            "versions",
            &json!({ "ticket": 3, "visibility": "private" }),
        )
        .unwrap();
        assert_eq!(versions["versions"].as_array().unwrap().len(), 0);
        let reopened = save(&dir, "s", 3, "private", "", 0, 0, 0).unwrap();
        assert_eq!(reopened["version"], 3);
        assert_eq!(save(&dir, "s", 3, "private", "stale", 0, 0, 1), Err(STALE));
        assert_eq!(
            call(
                &dir,
                "s",
                "delete",
                &json!({"ticket":3,"visibility":"private","expected":2})
            ),
            Err(STALE)
        );
        assert!(
            call(
                &dir,
                "s",
                "delete",
                &json!({"ticket":3,"visibility":"private"})
            )
            .is_err()
        );
        assert_eq!(load(&dir, "s", 3, "private").unwrap(), reopened);
        cleanup(&dir);
    }

    #[test]
    fn atelier_ap02_new_ticket_is_local_and_isolated_from_replies() {
        let dir = root();
        let body = "Perte de connexion\nReproduction après redémarrage";
        let saved = save(&dir, "a", 42, "new", body, 0, 0, 0).unwrap();
        assert_eq!(load(&dir, "a", 42, "new").unwrap(), saved);
        for kind in ["private", "public", "call"] {
            assert!(load(&dir, "a", 42, kind).unwrap().is_null());
        }
        assert!(load(&dir, "b", 42, "new").unwrap().is_null());
        let list = call(&dir, "a", "list", &json!({})).unwrap();
        assert_eq!(list["items"][0]["visibility"], "new");
        assert!(!list.to_string().contains("connexion"));
        // Upper bound of the bridge response, including the row index the
        // profile filter adds. Data fields are unsigned and labels are ASCII.
        let row = json!({"version":MAX_SAFE,"start":MAX_TEXT_UTF16,"end":MAX_TEXT_UTF16,"modified":MAX_SAFE,"ticket":MAX_SAFE,"visibility":"private","rowIndex":u32::MAX});
        let limit = VISIBILITIES.into_iter().map(active_limit).sum::<usize>();
        assert!(
            (row.to_string().len() + 1) * limit + 32 < glpi_pilot::bridge::MAX_RESULT_CHARACTERS
        );
        cleanup(&dir);
    }
    #[test]
    fn invalid_inputs_are_rejected_without_persistence() {
        let dir = root();
        assert!(save(&dir, "s", 0, "private", "x", 0, 0, 0).is_err());
        assert!(save(&dir, "s", 1, "secret", "x", 0, 0, 0).is_err());
        assert!(save(&dir, "s", 1, "private", "x", 0, 0, 0).is_ok());
        assert!(save(&dir, "s", 2, "private", &"x".repeat(20_001), 0, 0, 0).is_err());
        assert!(save(&dir, "s", 3, "private", "a\u{1}b", 0, 0, 0).is_err());
        assert!(call(&dir, "s", "send", &json!({})).is_err());
        assert_eq!(load(&dir, "s", 2, "private").unwrap(), Value::Null);
        cleanup(&dir);
    }

    fn file(dir: &Path, scope: &str, kind: &str) -> PathBuf {
        dir.join(kind).join(format!("{}.v1", crate::hash(scope)))
    }

    #[test]
    fn stored_bytes_are_private_and_bound_to_scope_and_visibility() {
        let dir = root();
        let marker = "Texte confidentiel fictif 6815";
        save(&dir, "site/profile-a", 9, "private", marker, 0, 0, 0).unwrap();
        let src = file(&dir, "site/profile-a", "private");
        let body = std::fs::read(&src).unwrap();
        assert!(!body.windows(marker.len()).any(|w| w == marker.as_bytes()));
        let dst = file(&dir, "site/profile-b", "private");
        std::fs::copy(&src, &dst).unwrap();
        assert_eq!(load(&dir, "site/profile-b", 9, "private"), Err(FAILED));
        let other = file(&dir, "site/profile-a", "public");
        std::fs::create_dir(other.parent().unwrap()).unwrap();
        std::fs::copy(&src, &other).unwrap();
        assert_eq!(load(&dir, "site/profile-a", 9, "public"), Err(FAILED));
        assert!(save(&dir, "site/profile-a", 9, "public", "refus", 0, 0, 0).is_err());
        assert_eq!(std::fs::read(other).unwrap(), body);
        assert_eq!(
            load(&dir, "site/profile-a", 9, "private").unwrap()["text"],
            marker
        );
        cleanup(&dir);
    }
    #[test]
    fn concurrent_lock_blocks_second_open_and_list_then_releases() {
        let dir = root();
        let lock = Locked::open(&dir, "s").unwrap();
        assert_eq!(call(&dir, "s", "list", &json!({})), Err(FAILED));
        assert_eq!(save(&dir, "s", 1, "call", "local", 0, 0, 0), Err(FAILED));
        assert!(save(&dir, "another", 1, "call", "local", 0, 0, 0).is_ok());
        drop(lock);
        assert_eq!(
            call(&dir, "s", "list", &json!({})).unwrap(),
            json!({"items":[]})
        );
        cleanup(&dir);
    }
    #[test]
    fn unknown_fields_bad_scope_and_unsafe_numbers_never_reach_disk() {
        let dir = root();
        for bad in [
            json!({"ticket":1,"visibility":"private","scope":"bad"}),
            json!({"ticket":1,"visibility":"public","path":"bad"}),
            json!({"ticket":1,"visibility":"private","version":null}),
            json!({"ticket":1,"visibility":"call","version":0}),
            json!({"ticket":-1,"visibility":"call"}),
            json!({"ticket":1.5,"visibility":"call"}),
            json!({"ticket":"1","visibility":"call"}),
            json!({"ticket":MAX_SAFE+1,"visibility":"private"}),
            json!({"ticket":1,"visibility":".."}),
            json!([1, "private"]),
        ] {
            assert!(call(&dir, "s", "load", &bad).is_err());
        }
        assert!(call(&dir, " ", "list", &json!({})).is_err());
        assert!(call(&dir, "s", "list", &json!({"root":"bad"})).is_err());
        assert!(call(Path::new("relative"), "s", "list", &json!({})).is_err());
        assert!(call(&dir.join("..").join("ignored"), "s", "list", &json!({})).is_err());
        assert_eq!(std::fs::read_dir(&dir).unwrap().count(), 0);
        let saved = save(&dir, "s", MAX_SAFE, "call", "", 0, 0, 0).unwrap();
        assert_eq!(load(&dir, "s", MAX_SAFE, "call").unwrap(), saved);
        cleanup(&dir);
    }
    #[test]
    fn strict_deserialization_rejects_corruption_version_gaps_and_managed_bounds() {
        let dir = root();
        save(&dir, "s", 5, "private", "v1", 0, 0, 0).unwrap();
        save(&dir, "s", 5, "private", "v2", 1, 1, 1).unwrap();
        let path = file(&dir, "s", "private");
        let bytes = team::read(&path, MAX_FILE).unwrap();
        let mut damaged = bytes.clone();
        damaged[40] ^= 1;
        std::fs::write(&path, &damaged).unwrap();
        assert_eq!(load(&dir, "s", 5, "private"), Err(FAILED));
        assert!(save(&dir, "s", 5, "private", "new", 0, 0, 0).is_err());
        assert_eq!(std::fs::read(&path).unwrap(), damaged);
        let doc: Value = workspace::unseal(&bytes).unwrap();
        let mut malformed = doc.clone();
        malformed["extra"] = json!(true);
        let mut gap = doc.clone();
        gap["entries"]["5"]["last"] = json!(3);
        let mut cursor = doc.clone();
        cursor["entries"]["5"]["versions"][0]["end"] = json!(3);
        let mut bad_format = doc;
        bad_format["format"] = json!(2);
        for bad in [malformed, gap, cursor, bad_format] {
            std::fs::write(&path, workspace::sealed(&bad).unwrap()).unwrap();
            assert_eq!(load(&dir, "s", 5, "private"), Err(FAILED));
        }
        cleanup(&dir);
    }
    #[test]
    fn offsets_follow_crlf_surrogates_empty_edits_and_reversed_selections() {
        let dir = root();
        let raw = "  A\r\n😀B\rC\t  ";
        let saved = save(&dir, "s", 3, "call", raw, 6, 8, 0).unwrap();
        assert_eq!(saved["text"], "  A\n😀B\nC\t  ");
        assert_eq!(saved["start"], 4);
        assert_eq!(saved["end"], 7);
        let changed = save(&dir, "s", 3, "call", "😀X", 99, 0, 1).unwrap();
        assert_eq!(changed["start"], 3);
        assert_eq!(changed["end"], 3);
        let empty = save(&dir, "s", 3, "call", "", 4, 9, 2).unwrap();
        assert_eq!(empty["start"], 0);
        assert_eq!(empty["end"], 0);
        let max = "😀".repeat(10_000);
        assert_eq!(
            save(&dir, "s", 3, "call", &max, 0, 30000, 3).unwrap()["end"],
            20_000
        );
        assert!(save(&dir, "s", 3, "call", &format!("{max}x"), 0, 0, 4).is_err());
        assert_eq!(load(&dir, "s", 3, "call").unwrap()["version"], 4);
        cleanup(&dir);
    }
    #[test]
    fn stale_snapshot_and_session_switch_do_not_replace_the_file() {
        let dir = root();
        save(&dir, "s", 5, "private", "before", 0, 0, 0).unwrap();
        let guard = Locked::open(&dir, "s").unwrap();
        let mut stale = guard.read("private").unwrap();
        let path = file(&dir, "s", "private");
        let mut other = guard.read("private").unwrap();
        other
            .data
            .entries
            .get_mut(&5)
            .unwrap()
            .versions
            .last_mut()
            .unwrap()
            .modified += 1;
        let changed = workspace::sealed(&other.data).unwrap();
        drop(other);
        team::write(&path, &changed, true).unwrap();
        stale.data.entries.get_mut(&5).unwrap().versions.clear();
        assert!(matches!(stale.persist(&guard, "private"), Err(STALE)));
        assert_eq!(team::read(&path, MAX_FILE).unwrap(), changed);
        let mut old = guard;
        old.epoch = old.epoch.wrapping_add(1);
        assert!(matches!(old.read("private"), Err(FAILED)));
        drop(old);
        drop(stale);
        assert_eq!(load(&dir, "s", 5, "private").unwrap()["text"], "before");
        cleanup(&dir);
    }
}
