//! GLPI-Pilot-Shared v1. Only public contributions are serialized.
//! Unsupported formats stop the exchange before any transaction is appended.
pub(crate) mod business;
pub(crate) mod clashes;
pub(crate) mod contributions;
mod editor;
mod meetings;
pub(crate) use meetings::ticket_key;
mod server;
use chrono::{DateTime, SecondsFormat};
use glpi_pilot::permissions::Role;
use serde::{Deserialize, Serialize};
use serde_json::value::RawValue;
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeMap,
    fs::{self, File},
    io::{Read, Write},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Component, Path, PathBuf},
    time::SystemTime,
};
pub type Result<T> = std::result::Result<T, &'static str>;
pub const INVALID: &str = "Registre incomplet, altéré ou incompatible. Synchronisation suspendue.";
pub const IO: &str =
    "Dossier absent, occupé ou inaccessible. Les contributions locales sont conservées.";
const DENIED: &str = "Cette opération requiert un profil technique actif.";
const ROOT: &str = "GLPI-Pilot-Shared";
const MAX: usize = 16 * 1024 * 1024;
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Item {
    format: u8,
    pub id: String,
    pub kind: String,
    pub title: String,
    pub body: String,
    pub ticket_key: String,
    pub assignee: String,
    pub status: String,
    pub author: String,
    created_at: String,
    updated_at: String,
    pub deleted: bool,
    payload: Option<Box<RawValue>>,
    revision: u64,
    pub central_revision: u64,
    pending: bool,
    conflicts: u32,
}
#[derive(Clone, Debug, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Change {
    pub mutation_id: String,
    pub base_revision: u64,
    pub item: Item,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Identity {
    format: u8,
    application: String,
    id: String,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Head {
    format: u8,
    domain: String,
    count: u64,
    hash: String,
}
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Entry {
    format: u8,
    domain: String,
    sequence: u64,
    previous_hash: String,
    kind: String,
    request: Box<RawValue>,
    receipt_hash: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    hash: String,
}
#[derive(Serialize)]
struct Receipt<'a> {
    outcome: &'a str,
    current: &'a Item,
}
pub fn guid() -> Result<String> {
    let id = unsafe { windows::Win32::System::Com::CoCreateGuid() }.map_err(|_| IO)?;
    Ok(format!("{:032x}", id.to_u128()))
}
pub(crate) fn identifier(s: &str) -> bool {
    s.len() == 32
        && s.bytes()
            .all(|c| c.is_ascii_digit() || matches!(c, b'a'..=b'f'))
}
pub(crate) fn stamp() -> String {
    let t: DateTime<chrono::Utc> = SystemTime::now().into();
    t.to_rfc3339_opts(SecondsFormat::Secs, false)
}
impl Item {
    pub(crate) fn local_revision(&self) -> u64 {
        self.revision
    }
    pub(crate) fn private_visit(
        payload: &serde_json::Value,
        author: &str,
        deleted: bool,
        old: Option<&Self>,
    ) -> Result<Self> {
        let now = stamp();
        let id = payload["id"].as_str().ok_or(INVALID)?.to_owned();
        if old.is_some_and(|p| p.id != id || p.kind != "calendar-intervention") {
            return Err(INVALID);
        }
        let visit = Self {
            format: 1,
            id,
            kind: "calendar-intervention".into(),
            title: payload["title"].as_str().ok_or(INVALID)?.to_owned(),
            body: payload["notes"].as_str().unwrap_or_default().into(),
            ticket_key: String::new(),
            assignee: String::new(),
            status: if matches!(payload["state"].as_str(), Some("done" | "cancelled")) {
                "done"
            } else {
                "open"
            }
            .into(),
            author: author.to_owned(),
            created_at: old.map_or_else(|| now.clone(), |p| p.created_at.clone()),
            updated_at: now,
            deleted,
            payload: Some(RawValue::from_string(payload.to_string()).map_err(|_| INVALID)?),
            revision: payload["revision"].as_u64().ok_or(INVALID)?,
            central_revision: 0,
            pending: true,
            conflicts: 0,
        };
        visit.validate()?;
        Ok(visit)
    }
    pub fn new(kind: &str, title: &str, body: &str, ticket: &str, assignee: &str) -> Result<Self> {
        let now = stamp();
        let item = Self {
            format: 1,
            id: guid()?,
            kind: kind.into(),
            title: title.trim().into(),
            body: body.trim().into(),
            ticket_key: ticket.into(),
            assignee: assignee.trim().into(),
            status: "open".into(),
            author: String::new(),
            created_at: now.clone(),
            updated_at: now,
            deleted: false,
            payload: None,
            revision: 0,
            central_revision: 0,
            pending: false,
            conflicts: 0,
        };
        item.validate()?;
        Ok(item)
    }
    pub(crate) fn tour_summary(&self) -> Result<String> {
        if self.kind != "tour"
            || self.deleted
            || self.status != "published"
            || !self.ticket_key.is_empty()
        {
            return Err(INVALID);
        }
        let raw = self.payload.as_ref().ok_or(INVALID)?.get();
        if raw.len() > 2 * 1024 * 1024 {
            return Err(INVALID);
        }
        crate::harvest::tours::share::summary(&serde_json::from_str(raw).map_err(|_| INVALID)?)
    }
    pub fn writable(&self) -> bool {
        matches!(
            self.kind.as_str(),
            "assignment" | "note" | "comment" | "knowledge"
        )
    }
    fn calendar(&self) -> bool {
        matches!(
            self.kind.as_str(),
            "calendar-intervention" | "calendar-resource"
        )
    }
    pub fn appointment(&self) -> Option<String> {
        #[derive(Deserialize)]
        #[serde(rename_all = "camelCase")]
        struct Meeting {
            id: String,
            start_local: String,
            end_local: String,
            time_zone_id: String,
        }
        if self.deleted || self.kind != "calendar-intervention" {
            return None;
        }
        let m: Meeting = serde_json::from_str(self.payload.as_ref()?.get()).ok()?;
        if m.id != self.id
            || [&m.start_local, &m.end_local, &m.time_zone_id]
                .iter()
                .any(|v| v.is_empty() || v.len() > 100 || v.chars().any(char::is_control))
        {
            return None;
        }
        let value: serde_json::Value = serde_json::from_str(self.payload.as_ref()?.get()).ok()?;
        let state = value["state"].as_str()?;
        Some(format!(
            "{} → {} • {} • {} • {state}\r\n{};{}",
            m.start_local, m.end_local, m.time_zone_id, self.title, self.id, self.central_revision
        ))
    }
    pub(crate) fn validate(&self) -> Result<()> {
        if self.format != 1
            || !identifier(&self.id)
            || self.title.trim().is_empty()
            || self.kind.is_empty()
            || self.kind.len() > 60
            || !self
                .kind
                .bytes()
                .all(|c| c.is_ascii_lowercase() || c.is_ascii_digit() || c == b'-')
            || self.writable() && self.payload.is_some()
            || self.calendar()
                && self
                    .payload
                    .as_ref()
                    .is_none_or(|v| !v.get().starts_with('{'))
            || !matches!(
                self.status.as_str(),
                "open" | "done" | "draft" | "published"
            )
            || [
                (&self.title, 300),
                (&self.body, 200000),
                (&self.ticket_key, 200),
                (&self.author, 120),
                (&self.assignee, 200),
            ]
            .iter()
            .any(|(s, limit)| s.contains('\0') || s.encode_utf16().count() > *limit)
            || [&self.created_at, &self.updated_at]
                .iter()
                .any(|t| DateTime::parse_from_rfc3339(t).is_err())
        {
            return Err(INVALID);
        }
        Ok(())
    }
    pub(crate) fn fresh_from(&mut self, old: Option<&Self>) -> Result<()> {
        if !self.writable()
            || self.deleted
            || old.is_some_and(|x| x.id != self.id || x.kind != self.kind)
        {
            return Err(INVALID);
        }
        self.created_at = old.map_or_else(stamp, |x| x.created_at.clone());
        self.central_revision = old.map_or(0, |x| x.central_revision);
        self.revision = old.map_or(0, |x| x.revision);
        self.pending = false;
        self.conflicts = 0;
        self.validate()
    }
    pub(crate) fn same(&self, b: &Self) -> bool {
        self.id == b.id
            && self.kind == b.kind
            && self.title == b.title
            && self.body == b.body
            && self.ticket_key == b.ticket_key
            && self.assignee == b.assignee
            && self.status == b.status
            && self.author == b.author
            && self.deleted == b.deleted
            && self.payload.as_ref().map(|x| x.get()) == b.payload.as_ref().map(|x| x.get())
    }
    pub fn change(mut self) -> Result<Change> {
        if !self.writable() {
            return Err(INVALID);
        }
        self.validate()?;
        self.updated_at = stamp();
        Ok(Change {
            mutation_id: guid()?,
            base_revision: self.central_revision,
            item: self,
        })
    }
}
/// Default System.Text.Json escaping. DateTimeOffset has its own writer
/// in a typed receipt, but is a JSON string inside the request element.
pub(crate) fn wire<T: Serialize>(v: &T, receipt: bool) -> Result<Vec<u8>> {
    use std::fmt::Write as _;
    let raw = serde_json::to_string(v).map_err(|_| INVALID)?;
    let mut out = String::with_capacity(raw.len());
    let mut escape = false;
    for ch in raw.chars() {
        if escape {
            if ch == '"' {
                out.push_str("u0022")
            } else {
                out.push(ch)
            }
            escape = false;
        } else if ch == '\\' {
            out.push(ch);
            escape = true
        } else if !ch.is_ascii()
            || ch == '\u{7f}'
            || matches!(ch, '\'' | '&' | '+' | '<' | '>' | '\u{60}')
        {
            for unit in ch.encode_utf16(&mut [0; 2]) {
                write!(&mut out, "\\u{unit:04X}").map_err(|_| INVALID)?;
            }
        } else {
            out.push(ch)
        }
    }
    if receipt {
        for name in ["createdAt", "updatedAt"] {
            let tag = format!("\"{name}\":\"");
            let start = out.find(&tag).ok_or(INVALID)? + tag.len();
            let end = start + out[start..].find('"').ok_or(INVALID)?;
            let date = out[start..end].replace("\\u002B", "+");
            out.replace_range(start..end, &date)
        }
    }
    Ok(out.into_bytes())
}
fn digest<T: Serialize>(value: &T, typed: bool) -> Result<String> {
    Ok(format!("{:x}", Sha256::digest(wire(value, typed)?)))
}
pub fn directory(path: &Path) -> Result<()> {
    if !path.is_absolute()
        || path.components().any(|c| matches!(c, Component::ParentDir))
        || path.to_string_lossy().len() > 3000
    {
        return Err(IO);
    }
    for parent in path.ancestors() {
        let meta = parent.symlink_metadata().map_err(|_| IO)?;
        if !meta.is_dir() || meta.file_attributes() & 0x400 != 0 {
            return Err(IO);
        }
    }
    Ok(())
}
pub fn make_local(path: &Path) -> Result<()> {
    if !path.is_absolute() {
        return Err(IO);
    }
    if !path.try_exists().map_err(|_| IO)? {
        make_local(path.parent().ok_or(IO)?)?;
        if let Err(e) = fs::create_dir(path)
            && e.kind() != std::io::ErrorKind::AlreadyExists
        {
            return Err(IO);
        }
    }
    directory(path)
}
pub fn read(path: &Path, max: usize) -> Result<Vec<u8>> {
    let file = File::options()
        .read(true)
        .custom_flags(0x00200000)
        .open(path)
        .map_err(|_| IO)?;
    let meta = file.metadata().map_err(|_| IO)?;
    if !meta.is_file() || meta.file_attributes() & 0x400 != 0 || meta.len() > max as u64 {
        return Err(INVALID);
    }
    let mut bytes = Vec::new();
    file.take(max as u64 + 1)
        .read_to_end(&mut bytes)
        .map_err(|_| IO)?;
    if bytes.len() > max {
        return Err(INVALID);
    }
    Ok(bytes)
}
pub fn exclusive(path: &Path) -> Result<File> {
    let file = File::options()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .share_mode(0)
        .custom_flags(0x00200000)
        .open(path)
        .map_err(|_| IO)?;
    if file.metadata().map_err(|_| IO)?.file_attributes() & 0x400 != 0 {
        return Err(INVALID);
    }
    Ok(file)
}
pub fn write(path: &Path, data: &[u8], replace: bool) -> Result<()> {
    if data.len() > MAX {
        return Err(INVALID);
    }
    write_checked(path, data, replace, || Ok(()))
}
pub(super) fn write_checked(
    path: &Path,
    data: &[u8],
    replace: bool,
    check: impl FnOnce() -> Result<()>,
) -> Result<()> {
    if data.len() > MAX * 4 {
        return Err(INVALID);
    }
    stream_checked(
        path,
        replace,
        |file| file.write_all(data).map_err(|_| IO),
        check,
    )
}
pub(super) fn stream_checked(
    path: &Path,
    replace: bool,
    write: impl FnOnce(&mut File) -> Result<()>,
    check: impl FnOnce() -> Result<()>,
) -> Result<()> {
    use std::os::windows::ffi::OsStrExt;
    use windows_sys::Win32::Storage::FileSystem::{
        MOVEFILE_REPLACE_EXISTING, MOVEFILE_WRITE_THROUGH, MoveFileExW,
    };
    directory(path.parent().ok_or(IO)?)?;
    if let Ok(meta) = path.symlink_metadata()
        && (!replace || !meta.is_file() || meta.file_attributes() & 0x400 != 0)
    {
        return Err(IO);
    }
    // MoveFileExW also needs the staging path to fit on Windows hosts
    // without long paths. Keep the random sibling independent of the target.
    let tmp = path.with_file_name(format!("{}.tmp", guid()?));
    let mut f = File::create_new(&tmp).map_err(|_| IO)?;
    let flushed = write(&mut f).and_then(|_| f.sync_all().map_err(|_| IO));
    drop(f);
    let wide = |p: &Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
    let flags = MOVEFILE_WRITE_THROUGH
        | if replace {
            MOVEFILE_REPLACE_EXISTING
        } else {
            0
        };
    if let Err(e) = check() {
        let _ = fs::remove_file(tmp);
        return Err(e);
    }
    if let Err(e) = flushed {
        let _ = fs::remove_file(tmp);
        return Err(e);
    }
    if unsafe { MoveFileExW(wide(&tmp).as_ptr(), wide(path).as_ptr(), flags) } == 0 {
        let _ = fs::remove_file(tmp);
        return Err(IO);
    }
    Ok(())
}

#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Cache {
    pub identity: String,
    count: u64,
    hash: String,
    pub items: BTreeMap<String, Item>,
    pub pending: BTreeMap<String, Change>,
    pub conflicts: BTreeMap<String, Item>,
    #[serde(default, skip_serializing_if = "clashes::Ledger::empty")]
    pub(crate) clashes: clashes::Ledger,
    #[serde(default, skip_serializing_if = "BTreeMap::is_empty")]
    appointments: BTreeMap<String, editor::Appointment>,
}
impl Change {
    pub(crate) fn new_tour(title: &str, body: &str, payload: &serde_json::Value) -> Result<Self> {
        let mut item = Item::new("tour", title, body, "", "")?;
        item.status = "published".into();
        item.payload = Some(RawValue::from_string(payload.to_string()).map_err(|_| INVALID)?);
        item.tour_summary()?;
        Ok(Self {
            mutation_id: guid()?,
            base_revision: 0,
            item,
        })
    }
    fn tour_publication(&self) -> bool {
        self.base_revision == 0
            && self.item.central_revision == 0
            && self.item.tour_summary().is_ok()
    }
}
impl Cache {
    pub fn stage(&mut self, c: Change) -> Result<()> {
        self.require_individual(&c.item.id)?;
        if self.pending.contains_key(&c.item.id) {
            return Err("Synchronisez d’abord la version en attente.");
        }
        if !c.item.writable() && c.item.kind != "calendar-intervention" && !c.tour_publication() {
            return Err(INVALID);
        }
        c.item.validate()?;
        self.pending.insert(c.item.id.clone(), c);
        Ok(())
    }
    pub fn resolve(&mut self, id: &str, keep_mine: bool) -> Result<()> {
        self.require_individual(id)?;
        let mut item = self.conflicts.get(id).ok_or("Conflit absent.")?.clone();
        if keep_mine {
            item.central_revision = self.items.get(id).ok_or(INVALID)?.central_revision;
            self.stage(if item.calendar() {
                item.appointment_change()?
            } else {
                item.change()?
            })?;
        }
        self.conflicts.remove(id);
        Ok(())
    }
    pub fn exchange(
        &mut self,
        path: &Path,
        create: bool,
        publish: bool,
        role: impl Fn() -> Role,
    ) -> Result<String> {
        if role() == Role::User || create && role() != Role::Admin {
            return Err(DENIED);
        }
        let mut log = Replica::open(path, create, self)?;
        if role() == Role::User {
            return Err(DENIED);
        }
        if self.identity.is_empty() && !self.pending.is_empty() {
            return Err(INVALID);
        }
        let mut receipts = Vec::new();
        let (batches, grouped) = if publish {
            self.resolutions()?
        } else {
            Default::default()
        };
        if publish {
            for batch in &batches {
                if role() == Role::User {
                    return Err(DENIED);
                }
                log.append_calendar_batch(batch.clone())?;
            }
            for change in self.pending.values() {
                if grouped.contains(&change.item.id) {
                    continue;
                }
                if role() == Role::User {
                    return Err(DENIED);
                }
                let conflict = if change.item.calendar() {
                    log.append_meeting(change)?
                } else {
                    log.append(change)?
                };
                receipts.push((change.item.id.clone(), conflict))
            }
        }
        let pushed = receipts.len() + grouped.len();
        self.number_appointments(&mut log.items, publish)?;
        self.acknowledge(log.clashes, &batches);
        for (id, conflict) in receipts {
            let change = self.pending.remove(&id).ok_or(INVALID)?;
            if conflict {
                self.conflicts.insert(id, change.item);
            }
        }
        self.identity = log.id;
        self.count = log.count;
        self.hash = log.hash;
        self.items = log.items;
        Ok(format!(
            "Révision {} • {} reçu(s) • {} conflit(s)",
            self.count,
            pushed,
            self.conflicts.len()
        ))
    }
}

struct Replica {
    _lease: File,
    root: PathBuf,
    id: String,
    hash: String,
    count: u64,
    revision: u64,
    bytes: u64,
    items: BTreeMap<String, Item>,
    seen: BTreeMap<String, (String, bool)>,
    batches: BTreeMap<String, (String, bool)>,
    clashes: clashes::Ledger,
}
fn json<T: serde::de::DeserializeOwned>(path: &Path, maximum: usize) -> Result<T> {
    serde_json::from_slice(&read(path, maximum)?).map_err(|_| INVALID)
}
/// Probe the identity without obtaining a writer lease or initializing folders.
pub(crate) fn inspect_folder(folder: &Path) -> Result<String> {
    let data = folder.join(ROOT);
    directory(&data)?;
    let identity: Identity = json(&data.join("workspace.json"), 4096)?;
    if identity.format != 1 || identity.application != ROOT || !identifier(&identity.id) {
        return Err(INVALID);
    }
    Ok(identity.id)
}
impl Replica {
    fn open(folder: &Path, create: bool, cache: &Cache) -> Result<Self> {
        directory(folder)?;
        let data = folder.join(ROOT);
        if create {
            fs::create_dir(&data)
                .map_err(|_| "Le registre existe déjà ou le dossier est inaccessible.")?;
        }
        directory(&data)?;
        let lease = exclusive(&data.join("workspace.lock"))?;
        let path = data.join("workspace.json");
        if create {
            let init = Identity {
                format: 1,
                application: ROOT.into(),
                id: guid()?,
            };
            write(&path, &wire(&init, false)?, false)?;
        }
        let identity: Identity = json(&path, 4096)?;
        if identity.format != 1
            || identity.application != ROOT
            || !identifier(&identity.id)
            || !cache.identity.is_empty() && cache.identity != identity.id
        {
            return Err(INVALID);
        }
        let root = data.join("team");
        if !root.try_exists().map_err(|_| IO)? {
            fs::create_dir(&root).map_err(|_| IO)?;
        }
        directory(&root)?;
        let mut log = Self {
            _lease: lease,
            root,
            id: identity.id,
            hash: String::new(),
            count: 0,
            revision: 0,
            bytes: 0,
            items: BTreeMap::new(),
            seen: BTreeMap::new(),
            batches: Default::default(),
            clashes: Default::default(),
        };
        let head = log.root.join("head.json");
        let checkpoint: Head = if head.try_exists().map_err(|_| IO)? {
            json(&head, 4096)?
        } else {
            Head {
                format: 1,
                domain: "team".into(),
                count: 0,
                hash: String::new(),
            }
        };
        if checkpoint.format != 1
            || checkpoint.domain != "team"
            || checkpoint.count == 0 && !checkpoint.hash.is_empty()
        {
            return Err(INVALID);
        }
        let mut count = 0u64;
        let mut bytes = 0u64;
        for entry in fs::read_dir(&log.root).map_err(|_| IO)? {
            let entry = entry.map_err(|_| IO)?;
            let name = entry.file_name().into_string().map_err(|_| INVALID)?;
            if name == "head.json" || name.ends_with(".tmp") {
                continue;
            }
            let seq = name.strip_suffix(".json").ok_or(INVALID)?;
            if seq.len() != 20 || !seq.bytes().all(|c| c.is_ascii_digit()) {
                return Err(INVALID);
            }
            count += 1;
            bytes = bytes.saturating_add(entry.metadata().map_err(|_| IO)?.len());
            if count > 100_000 || bytes > 64 * 1024 * 1024 {
                return Err(INVALID);
            }
        }
        log.bytes = bytes;
        if count < cache.count || checkpoint.count > count || count - checkpoint.count > 1 {
            return Err(INVALID);
        }
        for n in 1..=count {
            let path = log.root.join(format!("{n:020}.json"));
            let mut entry: Entry = json(&path, MAX)?;
            let hash = std::mem::take(&mut entry.hash);
            if entry.format != 1
                || entry.domain != "team"
                || entry.sequence != n
                || entry.previous_hash != log.hash
                || digest(&entry, false)? != hash
                || n == cache.count && cache.hash != hash
                || n == checkpoint.count && checkpoint.hash != hash
            {
                return Err(INVALID);
            }
            let receipt = match entry.kind.as_str() {
                "single" => {
                    log.apply(&serde_json::from_str(entry.request.get()).map_err(|_| INVALID)?)?
                        .0
                }
                "batch" => log
                    .apply_batch(serde_json::from_str(entry.request.get()).map_err(|_| INVALID)?)?,
                _ => return Err(INVALID),
            };
            if receipt != entry.receipt_hash {
                return Err(INVALID);
            }
            log.hash = hash;
            log.count = n;
        }
        if log.count != checkpoint.count {
            log.checkpoint()?
        }
        Ok(log)
    }
    fn checkpoint(&self) -> Result<()> {
        let head = Head {
            format: 1,
            domain: "team".into(),
            hash: self.hash.clone(),
            count: self.count,
        };
        write(&self.root.join("head.json"), &wire(&head, false)?, true)
    }
    fn apply(&mut self, c: &Change) -> Result<(String, bool)> {
        c.item.validate()?;
        if c.item.calendar()
            || !identifier(&c.mutation_id)
            || self.seen.contains_key(&c.mutation_id)
        {
            return Err(INVALID);
        }
        let old = self.items.get(&c.item.id);
        if old.is_some_and(|x| x.kind != c.item.kind) {
            return Err(INVALID);
        }
        let same = old.is_some_and(|x| x.same(&c.item));
        let conflict = !same && old.map_or(0, |x| x.central_revision) != c.base_revision;
        let mut current = if same || conflict {
            old.ok_or(INVALID)?.clone()
        } else {
            c.item.clone()
        };
        let outcome = if same {
            "unchanged"
        } else if conflict {
            "conflict"
        } else {
            "accepted"
        };
        if !same {
            self.revision += 1;
            current.central_revision = self.revision;
            current.revision = 0;
            current.pending = false;
            current.conflicts = 0;
            self.items.insert(current.id.clone(), current.clone());
        }
        self.seen
            .insert(c.mutation_id.clone(), (digest(c, false)?, conflict));
        Ok((
            digest(
                &Receipt {
                    outcome,
                    current: &current,
                },
                true,
            )?,
            conflict,
        ))
    }
    fn append(&mut self, c: &Change) -> Result<bool> {
        if !c.item.writable() && !c.tour_publication() {
            return Err(INVALID);
        }
        if let Some((hash, conflict)) = self.seen.get(&c.mutation_id) {
            if digest(c, false)? != *hash {
                return Err(INVALID);
            }
            return Ok(*conflict);
        }
        if self.count >= 100_000 {
            return Err(INVALID);
        }
        let (receipt_hash, conflict) = self.apply(c)?;
        self.commit("single", c, receipt_hash)?;
        Ok(conflict)
    }
    fn append_meeting(&mut self, c: &Change) -> Result<bool> {
        let batch = Batch {
            mutation_id: c.mutation_id.clone(),
            mutations: vec![c.clone()],
            resolves_groups: vec![],
        };
        self.append_calendar_batch(batch)
    }
    fn append_calendar_batch(&mut self, batch: Batch) -> Result<bool> {
        if let Some((hash, conflict)) = self.batches.get(&batch.mutation_id) {
            if digest(&batch, false)? != *hash {
                return Err(INVALID);
            }
            return Ok(*conflict);
        }
        let receipt_hash = self.apply_batch(batch.clone())?;
        let conflict = self.batches.get(&batch.mutation_id).ok_or(INVALID)?.1;
        self.commit("batch", &batch, receipt_hash)?;
        Ok(conflict)
    }
    fn commit<T: Serialize>(&mut self, kind: &str, c: &T, receipt_hash: String) -> Result<()> {
        if self.count >= 100_000 {
            return Err(INVALID);
        }
        let sequence = self.count + 1;
        let mut entry = Entry {
            format: 1,
            domain: "team".into(),
            sequence,
            previous_hash: self.hash.clone(),
            kind: kind.into(),
            request: serde_json::value::to_raw_value(c).map_err(|_| INVALID)?,
            receipt_hash,
            hash: String::new(),
        };
        entry.hash = digest(&entry, false)?;
        let bytes = wire(&entry, false)?;
        self.bytes += bytes.len() as u64;
        if self.bytes > 64 * 1024 * 1024 {
            return Err(INVALID);
        }
        write(
            &self.root.join(format!("{sequence:020}.json")),
            &bytes,
            false,
        )?;
        self.hash = entry.hash;
        self.count = sequence;
        self.checkpoint()
    }
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Batch {
    mutation_id: String,
    mutations: Vec<Change>,
    resolves_groups: Vec<String>,
}
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct BatchReceipt<'a> {
    outcome: &'a str,
    receipts: Vec<Box<RawValue>>,
    resolved_groups: Vec<String>,
}
impl Replica {
    // Reproduce the reference transaction as a whole even when just one
    // appointment conflicted. No projection is exposed before hash comparison.
    fn apply_batch(&mut self, mut batch: Batch) -> Result<String> {
        use std::collections::BTreeSet;
        let mut ids = BTreeSet::new();
        if !identifier(&batch.mutation_id)
            || self.batches.contains_key(&batch.mutation_id)
            || !(1..=200).contains(&batch.mutations.len())
            || batch.resolves_groups.len() > 200
            || batch.resolves_groups.iter().any(|id| !identifier(id))
            || batch.resolves_groups.iter().collect::<BTreeSet<_>>().len()
                != batch.resolves_groups.len()
        {
            return Err(INVALID);
        }
        let fingerprint = digest(&batch, false)?;
        batch.mutations.sort_by(|a, b| a.item.id.cmp(&b.item.id));
        let mut conflict = false;
        let mut unchanged = batch.resolves_groups.is_empty();
        let mut prev = None;
        for change in &batch.mutations {
            let item = &change.item;
            item.validate()?;
            if !item.calendar()
                || !identifier(&change.mutation_id)
                || !ids.insert(&change.mutation_id)
                || prev == Some(&item.id)
            {
                return Err(INVALID);
            }
            prev = Some(&item.id);
            let current = self.items.get(&item.id);
            if current.is_some_and(|x| x.kind != item.kind) {
                return Err(INVALID);
            }
            if !current.is_some_and(|x| x.same(item)) {
                unchanged = false;
                conflict |= current.map_or(0, |x| x.central_revision) != change.base_revision
            }
        }
        let outcome = if conflict {
            "conflict"
        } else if unchanged {
            "unchanged"
        } else {
            "accepted"
        };
        self.batches
            .insert(batch.mutation_id.clone(), (fingerprint, conflict));
        let mut pairs = Vec::new();
        let mut receipts = Vec::new();
        for change in batch.mutations {
            let old = self.items.get(&change.item.id);
            let mut next = if unchanged || conflict {
                old.unwrap_or(&change.item).clone()
            } else {
                change.item.clone()
            };
            if conflict && old.is_none() {
                next.deleted = true
            }
            next.revision = 0;
            next.pending = false;
            next.conflicts = 0;
            if !unchanged {
                self.revision += 1;
                next.central_revision = self.revision;
                self.items.insert(next.id.clone(), next.clone());
            }
            if conflict {
                pairs.push((next.clone(), change.item.clone()));
            }
            let bytes = wire(
                &Receipt {
                    outcome,
                    current: &next,
                },
                true,
            )?;
            receipts.push(serde_json::from_slice::<Box<RawValue>>(&bytes).map_err(|_| INVALID)?);
        }
        let resolved_groups = if conflict {
            self.clashes.record(batch.mutation_id, pairs, stamp())?;
            vec![]
        } else {
            self.clashes.settle(&batch.resolves_groups);
            batch.resolves_groups
        };
        let raw = serde_json::to_vec(&BatchReceipt {
            outcome,
            receipts,
            resolved_groups,
        })
        .map_err(|_| INVALID)?;
        Ok(format!("{:x}", Sha256::digest(raw)))
    }
}
#[cfg(test)]
#[test]
fn shared_workspace_interop() {
    use std::process::Command;
    let root = std::env::temp_dir().join(format!("glpi-interop-{}", guid().unwrap()));
    fs::create_dir(&root).unwrap();
    let share = root.join("share");
    fs::create_dir(&share).unwrap();
    let mut c = Cache::default();
    c.exchange(&share, true, false, || Role::Admin).unwrap();
    // Generated by SharedFolderChecks' reference replica. Two appointments,
    // a newer edit and a conflicting batch including an uncommitted third slot.
    let folder = share.join(ROOT).join("team");
    for line in include_str!("../tests/calendar.ndjson").lines() {
        let entry: Entry = serde_json::from_str(line).unwrap();
        write(
            &folder.join(format!("{:020}.json", entry.sequence)),
            line.as_bytes(),
            false,
        )
        .unwrap();
        let checkpoint = Head {
            format: 1,
            domain: "team".into(),
            count: entry.sequence,
            hash: entry.hash,
        };
        write(
            &folder.join("head.json"),
            &wire(&checkpoint, false).unwrap(),
            true,
        )
        .unwrap();
    }
    c.exchange(&share, false, false, || Role::Tech)
        .expect("Calendar replay");
    assert_eq!(c.count, 3);
    assert_eq!(c.items.len(), 3);
    assert_eq!(c.items.values().filter_map(Item::appointment).count(), 2);
    assert!(
        c.items
            .values()
            .any(|v| v.title == "Visite mise à jour" && !v.deleted)
    );
    assert!(c.items.values().all(|v| v.clone().change().is_err()));
    let oracle = std::env::var_os("GLPI_SHARED_FOLDER_ORACLE");
    let writer = |phase: &str| {
        let Some(ref oracle) = oracle else { return };
        let status = Command::new("dotnet")
            .arg(oracle)
            .arg("--worker")
            .arg(&share)
            .arg(guid().unwrap())
            .arg(root.join(phase))
            .status()
            .unwrap();
        assert!(status.success())
    };
    writer("before");
    c.exchange(&share, false, false, || Role::Tech)
        .expect("C# -> Rust");
    assert_eq!(c.items.len(), 3 + usize::from(oracle.is_some()));
    let note = Item::new(
        "note",
        "Reçu partagé",
        "Réponse d’équipe : <VPN> + test & \"texte\"",
        "42",
        "",
    )
    .unwrap();
    c.stage(note.change().unwrap()).unwrap();
    c.exchange(&share, false, true, || Role::Tech).unwrap();
    c.meeting(16,"Visite réseau\n2026-10-25T02:30;2026-10-25T03:30;Europe/Paris;tech;120;;planned\nPrévoir une heure").unwrap();
    let pending = c.pending.values().next().unwrap().clone();
    let id = pending.item.id.clone();
    {
        let mut r = Replica::open(&share, false, &c).unwrap();
        assert!(!r.append_meeting(&pending).unwrap())
    }
    let before = c.count;
    c.exchange(&share, false, true, || Role::Tech).unwrap();
    assert_eq!(c.count, before + 1);
    let form = c.items[&id].meeting_form().unwrap();
    c.meeting(17, &form.replace("Visite réseau", "Maintenance réseau"))
        .unwrap();
    c.exchange(&share, false, true, || Role::Tech).unwrap();
    assert_eq!(c.items[&id].title, "Maintenance réseau");
    c.meeting(18, &c.items[&id].meeting_form().unwrap())
        .unwrap();
    c.exchange(&share, false, true, || Role::Tech).unwrap();
    assert_eq!(c.items[&id].status, "done");
    writer("after");
    c.exchange(&share, false, false, || Role::Tech)
        .expect("Rust -> C# -> Rust");
    assert_eq!(c.items.len(), 5 + 2 * usize::from(oracle.is_some()));
    fs::remove_dir_all(&root).unwrap();
}
#[cfg(test)]
mod tests {
    use super::*;
    use std::{
        sync::{Arc, Barrier},
        thread,
    };
    struct Dir(PathBuf);
    impl Dir {
        fn new() -> Self {
            let dir = std::env::temp_dir().join(format!("glpi-team-{}", guid().unwrap()));
            fs::create_dir(&dir).unwrap();
            Self(dir)
        }
    }
    impl Drop for Dir {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }
    fn tech() -> Role {
        Role::Tech
    }
    fn admin() -> Role {
        Role::Admin
    }
    fn seed(root: &Path) -> (Cache, String) {
        let mut a = Cache::default();
        a.exchange(root, true, false, admin).unwrap();
        let item = Item::new(
            "note",
            "Équipe",
            "Réponse d’équipe : <VPN> + test & \"texte\"",
            "42",
            "",
        )
        .unwrap();
        let id = item.id.clone();
        a.stage(item.change().unwrap()).unwrap();
        a.exchange(root, false, true, tech).unwrap();
        (a, id)
    }
    #[test]
    fn concurrent_clients_preserve_both_versions() {
        let d = Dir::new();
        let (a, id) = seed(&d.0);
        let mut b = Cache::default();
        b.exchange(&d.0, false, false, tech).unwrap();
        let start = Arc::new(Barrier::new(2));
        let jobs = [a, b]
            .into_iter()
            .enumerate()
            .map(|(index, mut c)| {
                let path = d.0.clone();
                let barrier = start.clone();
                let key = id.clone();
                thread::spawn(move || {
                    let mut item = c.items[&key].clone();
                    item.body = format!("édition {index}");
                    c.stage(item.change().unwrap()).unwrap();
                    barrier.wait();
                    for _ in 0..100 {
                        match c.exchange(&path, false, true, tech) {
                            Ok(_) => return c,
                            Err(IO) => thread::sleep(std::time::Duration::from_millis(10)),
                            Err(e) => panic!("{e}"),
                        }
                    }
                    panic!("lock held")
                })
            })
            .collect::<Vec<_>>();
        let clients = jobs
            .into_iter()
            .map(|j| j.join().unwrap())
            .collect::<Vec<_>>();
        assert_eq!(clients.iter().map(|c| c.conflicts.len()).sum::<usize>(), 1);
        let mut lost = clients
            .into_iter()
            .find(|c| c.conflicts.contains_key(&id))
            .unwrap();
        let mine = lost.conflicts[&id].body.clone();
        assert_ne!(lost.items[&id].body, mine);
        lost.resolve(&id, true).unwrap();
        lost.exchange(&d.0, false, true, tech).unwrap();
        assert_eq!(lost.items[&id].body, mine);
        assert_eq!(lost.items[&id].central_revision, 4)
    }
    #[test]
    fn lost_receipt_chain_damage_and_replaced_folder() {
        let d = Dir::new();
        let (mut client, id) = seed(&d.0);
        let mut item = client.items[&id].clone();
        item.body = "nouvelle version".into();
        let change = item.change().unwrap();
        client.stage(change.clone()).unwrap();
        let team = d.0.join(ROOT).join("team");
        let checkpoint = fs::read(team.join("head.json")).unwrap();
        {
            let mut r = Replica::open(&d.0, false, &client).unwrap();
            assert!(Replica::open(&d.0, false, &client).is_err());
            r.append(&change).unwrap();
        }
        fs::write(team.join("head.json"), checkpoint).unwrap();
        fs::write(team.join("interrupted.tmp"), b"{").unwrap();
        client.exchange(&d.0, false, true, tech).unwrap();
        assert_eq!(client.count, 2);
        assert!(client.pending.is_empty());
        let other = Dir::new();
        seed(&other.0);
        assert_eq!(client.exchange(&other.0, false, true, tech), Err(INVALID));
        fs::write(team.join("00000000000000000001.json"), b"{}").unwrap();
        assert_eq!(client.exchange(&d.0, false, true, tech), Err(INVALID));
        assert_eq!(client.items[&id].body, "nouvelle version")
    }
    #[test]
    fn authorization_is_rechecked_before_writing() {
        let d = Dir::new();
        let mut c = Cache::default();
        assert_eq!(c.exchange(&d.0, true, false, tech), Err(DENIED));
        assert!(!d.0.join(ROOT).exists());
        c.exchange(&d.0, true, false, admin).unwrap();
        c.stage(
            Item::new("comment", "Titre", "texte", "#42", "")
                .unwrap()
                .change()
                .unwrap(),
        )
        .unwrap();
        let n = std::cell::Cell::new(0);
        assert_eq!(
            c.exchange(&d.0, false, true, || {
                n.set(n.get() + 1);
                if n.get() <= 2 { Role::Tech } else { Role::User }
            }),
            Err(DENIED)
        );
        assert_eq!(c.pending.len(), 1);
        assert_eq!(c.count, 0);
    }
    #[test]
    fn mutation_ids_cannot_be_reused_for_another_body() {
        let d = Dir::new();
        let (cache, id) = seed(&d.0);
        let mut log = Replica::open(&d.0, false, &cache).unwrap();
        let mut change = cache.items[&id].clone().change().unwrap();
        assert!(!log.append(&change).unwrap());
        change.item.body = "changed".into();
        assert_eq!(log.append(&change), Err(INVALID))
    }
}
