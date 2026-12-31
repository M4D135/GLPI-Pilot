//! Windows reference guides. The encrypted catalog and original bytes are committed together.
//! No content, names or queries are written to the shared GLPI ticket library.
pub(crate) mod original;
pub mod scan;
pub(crate) mod text;
use crate::{
    desk,
    team::{self, Result},
    workspace::{require, sealed, unseal},
};
use glpi_pilot::{permissions::Role, sheets::content_words};
use redb::{Database, ReadableDatabase, TableDefinition};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::{BTreeMap, BTreeSet, VecDeque},
    os::windows::fs::MetadataExt,
    path::{Component, Path, PathBuf, Prefix},
    time::{Duration, Instant},
};
const BAD: &str = "Guide absent, illisible ou incompatible.";
const IO: &str = "Le fonds de guides local est occupé, inaccessible ou endommagé.";
pub const STALE: &str = "La sélection, le profil ou le fonds a changé. Renouvelez l’aperçu.";
const LIMIT: &str = "Capacité des guides dépassée (400 guides, 1 Gio ou 32 768 passages).";
const TABLE: TableDefinition<&str, &[u8]> = TableDefinition::new("guides_v1");
const BLOCK: usize = 4 * 1024 * 1024;
const MAX_FILE: usize = 50 * 1024 * 1024;
fn hash(b: &[u8]) -> String {
    format!("{:x}", Sha256::digest(b))
}
fn valid(s: &str, n: usize) -> bool {
    s.encode_utf16().count() <= n
        && !s
            .chars()
            .any(|c| c.is_control() || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
}
fn check_scope(actual: Role, expected: Role) -> Result<()> {
    require(actual, false)?;
    if actual != expected {
        return Err(STALE);
    }
    Ok(())
}
pub fn local_read(path: &Path, limit: usize) -> Result<Vec<u8>> {
    validate(path)?;
    let meta = path.symlink_metadata().map_err(|_| BAD)?;
    if !meta.is_file()
        || meta.len() == 0
        || meta.len() > limit as u64
        || meta.file_attributes() & (0x400 | 0x1000 | 0x40000 | 0x400000) != 0
    {
        return Err(BAD);
    }
    team::read(path, limit)
}
pub(super) fn validate(path: &Path) -> Result<()> {
    use windows_sys::Win32::Storage::FileSystem::GetDriveTypeW;
    let Some(Component::Prefix(prefix)) = path.components().next() else {
        return Err(BAD);
    };
    let Prefix::Disk(letter) = prefix.kind() else {
        return Err(BAD);
    };
    let root = [letter as u16, 58, 92, 0];
    if !path.is_absolute() || unsafe { GetDriveTypeW(root.as_ptr()) } != 3 {
        return Err("Choisissez une source sur disque local fixe.");
    }
    for component in path.components() {
        if let Component::Normal(value) = component {
            let value = value.to_str().ok_or(BAD)?;
            let stem = value
                .split('.')
                .next()
                .unwrap_or("")
                .trim_end()
                .to_uppercase();
            if !valid(value, 255)
                || value.ends_with(['.', ' '])
                || value.contains(':')
                || matches!(
                    stem.as_str(),
                    "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$"
                )
                || stem
                    .strip_prefix("COM")
                    .or_else(|| stem.strip_prefix("LPT"))
                    .is_some_and(|s| s.chars().count() == 1 && "0123456789¹²³".contains(s))
            {
                return Err(BAD);
            }
        }
        if component == Component::ParentDir {
            return Err(BAD);
        }
    }
    for dir in path
        .ancestors()
        .skip(1)
        .collect::<Vec<_>>()
        .into_iter()
        .rev()
    {
        let meta = dir.symlink_metadata().map_err(|_| BAD)?;
        if !meta.is_dir() || meta.file_attributes() & (0x400 | 0x1000 | 0x40000 | 0x400000) != 0 {
            return Err(BAD);
        }
    }
    Ok(())
}
#[derive(Clone, Debug)]
pub struct Part {
    pub source: String,
    pub text: String,
    hash: String,
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Guide {
    pub id: String,
    pub name: String,
    format: String,
    pub hash: String,
    size: usize,
    imported: String,
    pub count: usize,
    pub enabled: bool,
    pub successor: String,
    authority: String,
    owner: String,
    edition: String,
    reviewed: String,
    legacy: bool,
    #[serde(default)]
    images: bool,
    index: Option<(String, usize)>,
    #[serde(default)]
    preparation: Option<original::preparation::Record>,
    #[serde(default)]
    frequencies: bool,
    #[serde(default)]
    pages: usize,
    #[serde(default)]
    warnings: Vec<String>,
}
impl Guide {
    pub fn provenance(&self) -> String {
        [&self.authority, &self.owner, &self.edition, &self.reviewed]
            .into_iter()
            .filter(|x| !x.is_empty())
            .map(String::as_str)
            .collect::<Vec<_>>()
            .join(" · ")
    }
    pub fn label(&self) -> String {
        format!(
            "{} • {} • {} passages • {}{}{}\r\n{} • {} octets • {} • {}",
            self.name,
            self.id,
            self.count,
            if self.enabled { "actif" } else { "inactif" },
            if self.index.is_some() {
                " • index prêt"
            } else {
                " • lecture directe"
            },
            if self.successor.is_empty() {
                String::new()
            } else {
                format!(" • remplacé par {}", self.successor)
            },
            self.imported,
            self.size,
            if self.images {
                "DOCX • images non reconnues"
            } else if self.legacy {
                "Windows-1252"
            } else {
                &self.format
            },
            self.provenance()
        )
    }
}
#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Catalog {
    site: String,
    revision: u64,
    items: Vec<Guide>,
    #[serde(default)]
    counts: Vec<original::usage::Counter>,
}
impl Catalog {
    fn usage(&self) -> (usize, usize, usize) {
        (
            self.items.len(),
            self.items.iter().map(|g| g.size).sum(),
            self.items.iter().map(|g| g.count).sum(),
        )
    }
    fn fits(&self, proposal: &Guide) -> Result<()> {
        if self
            .items
            .iter()
            .any(|i| i.hash == proposal.hash && i.format == proposal.format)
        {
            return Err("Doublon.");
        }
        let (n, b, p) = self.usage();
        if n >= 400 || b + proposal.size > 1024 * 1024 * 1024 || p + proposal.count > 32768 {
            return Err(LIMIT);
        }
        Ok(())
    }
    fn item(&mut self, id: &str) -> Result<&mut Guide> {
        self.items.iter_mut().find(|g| g.id == id).ok_or(BAD)
    }
}
pub struct Hub {
    db: Database,
    catalog: Catalog,
    engine: Option<std::sync::Arc<dyn original::preparation::Engine>>,
    role: Role,
}
fn get(db: &Database, key: &str) -> Result<Option<Vec<u8>>> {
    let tx = db.begin_read().map_err(|_| IO)?;
    let table = tx.open_table(TABLE).map_err(|_| IO)?;
    Ok(table.get(key).map_err(|_| IO)?.map(|v| v.value().to_vec()))
}
fn keys(id: &str, typ: &str, n: usize) -> impl Iterator<Item = String> {
    (0..n.div_ceil(BLOCK)).map(move |i| format!("{id}/{typ}/{i}"))
}
struct Blob<'a> {
    id: &'a str,
    kind: &'a str,
    data: &'a [u8],
}
impl Hub {
    pub fn open(base: &Path, site: &str, role: Role) -> Result<Self> {
        if role == Role::User {
            return Err("Cette opération nécessite le profil Technicien ou Administrateur.");
        }
        require(role, false)?;
        if site.is_empty() {
            return Err(BAD);
        }
        let site = hash(site.as_bytes());
        let dir = base.join(&site);
        team::make_local(&dir)?;
        team::directory(&dir)?;
        let path = dir.join("guides.redb");
        if let Ok(m) = path.symlink_metadata()
            && (!m.is_file() || m.file_attributes() & 0x400 != 0)
        {
            return Err(IO);
        }
        let db = Database::create(path).map_err(|_| IO)?;
        let tx = db.begin_write().map_err(|_| IO)?;
        {
            tx.open_table(TABLE).map_err(|_| IO)?;
        }
        tx.commit().map_err(|_| IO)?;
        let catalog: Catalog = match get(&db, "catalog")? {
            Some(bytes) => unseal(&bytes)?,
            None => Catalog {
                site: site.clone(),
                revision: 0,
                items: vec![],
                counts: vec![],
            },
        };
        if catalog.site != site {
            return Err(IO);
        }
        Ok(Self {
            db,
            catalog,
            role,
            engine: None,
        })
    }
    pub(crate) fn any_enabled(&self) -> bool {
        self.catalog.items.iter().any(|g| g.enabled)
    }
    pub fn revision(&self) -> u64 {
        self.catalog.revision
    }
    pub fn bound(&self) -> (String, u64, Role) {
        (self.catalog.site.clone(), self.revision(), self.role)
    }
    pub fn guide(&self, id: &str) -> Result<&Guide> {
        self.catalog.items.iter().find(|g| g.id == id).ok_or(BAD)
    }
    pub fn status(&self) -> String {
        let (n, b, p) = self.catalog.usage();
        format!(
            "Guides du poste • révision {}\r\n{n}/400 guides • {b} octets sur 1 Gio • {p}/32 768 passages\r\nTXT, Markdown, DOCX, XLSX et transcriptions OCR relues. Aucune synchronisation.\r\n\r\n{}",
            self.revision(),
            self.catalog
                .items
                .iter()
                .rev()
                .map(Guide::label)
                .collect::<Vec<_>>()
                .join("\r\n\r\n")
        )
    }
    fn blob(&self, id: &str, kind: &str, size: usize, digest: &str) -> Result<Vec<u8>> {
        let mut b = Vec::new();
        for key in keys(id, kind, size) {
            let data = desk::protect(&get(&self.db, &key)?.ok_or(IO)?, false)?;
            b.extend(data);
        }
        if b.len() != size || hash(&b) != digest {
            return Err(IO);
        }
        Ok(b)
    }
    pub fn parts(&self, id: &str) -> Result<Vec<Part>> {
        let g = self.guide(id)?;
        let reading = text::read(&self.blob(id, "src", g.size, &g.hash)?, &g.format)?;
        if reading.pages != g.pages || reading.warnings != g.warnings {
            return Err(IO);
        }
        let parts = reading.parts;
        if parts.len() != g.count {
            return Err(IO);
        }
        Ok(parts)
    }
    fn save(
        &mut self,
        mut catalog: Catalog,
        add: &[Blob<'_>],
        remove: &[String],
        role: impl Fn() -> Role,
    ) -> Result<()> {
        check_scope(role(), self.role)?;
        catalog.revision = self.revision().checked_add(1).ok_or(IO)?;
        let tx = self.db.begin_write().map_err(|_| IO)?;
        {
            let mut table = tx.open_table(TABLE).map_err(|_| IO)?;
            for k in remove {
                table.remove(k.as_str()).map_err(|_| IO)?.ok_or(IO)?;
            }
            for blob in add {
                for (key, chunk) in
                    keys(blob.id, blob.kind, blob.data.len()).zip(blob.data.chunks(BLOCK))
                {
                    check_scope(role(), self.role)?;
                    let bytes = desk::protect(chunk, true)?;
                    table
                        .insert(key.as_str(), bytes.as_slice())
                        .map_err(|_| IO)?;
                }
            }
            table
                .insert("catalog", sealed(&catalog)?.as_slice())
                .map_err(|_| IO)?;
        }
        check_scope(role(), self.role)?;
        tx.commit().map_err(|_| IO)?;
        self.catalog = catalog;
        Ok(())
    }
    pub fn change(&mut self, action: Change<'_>, role: impl Fn() -> Role) -> Result<()> {
        let mut next = self.catalog.clone();
        let mut remove = vec![];
        match action {
            Change::Describe(id, fields) => {
                let [authority, owner, edition, reviewed] = fields;
                if !matches!(
                    authority,
                    "" | "Procédure officielle" | "Pratique locale" | "Brouillon"
                ) || !valid(owner, 80)
                    || !valid(edition, 40)
                    || !reviewed.is_empty()
                        && (reviewed.len() != 10
                            || !reviewed.as_bytes().iter().enumerate().all(|(i, b)| {
                                if matches!(i, 4 | 7) {
                                    *b == b'-'
                                } else {
                                    b.is_ascii_digit()
                                }
                            })
                            || reviewed.starts_with("0000")
                            || chrono::NaiveDate::parse_from_str(reviewed, "%Y-%m-%d").is_err())
                {
                    return Err("Origine, propriétaire, édition ou date invalide.");
                }
                let g = next.item(id)?;
                (g.authority, g.owner, g.edition, g.reviewed) = (
                    authority.into(),
                    owner.into(),
                    edition.into(),
                    reviewed.into(),
                );
            }
            Change::Enable(id, value) => {
                let g = next.item(id)?;
                g.enabled = value;
                if value {
                    g.successor.clear()
                }
            }
            Change::Replace(old, new) => {
                if old == new || !self.guide(old)?.enabled || self.guide(new)?.count == 0 {
                    return Err(STALE);
                }
                let newer = next.item(new)?;
                newer.enabled = true;
                newer.successor.clear();
                let previous = next.item(old)?;
                previous.enabled = false;
                previous.successor = new.into();
            }
            Change::Remove(id) => {
                let g = self.guide(id)?;
                remove.extend(keys(id, "src", g.size));
                if let Some(record) = &g.preparation {
                    record.remove(id, &mut remove);
                }
                if let Some((_, n)) = &g.index {
                    remove.extend(keys(id, "idx", *n))
                }
                next.items.retain(|d| d.id != id);
                next.counts.retain(|c| c.document_id != id);
            }
        }
        self.save(next, &[], &remove, role)
    }
    pub fn compare(&self, old: &str, new: &str) -> Result<String> {
        if old == new || !self.guide(old)?.enabled {
            return Err(STALE);
        }
        let previous = self.parts(old)?;
        let next = self.parts(new)?;
        let a: BTreeSet<_> = previous.iter().map(|p| &p.hash).collect();
        let b: BTreeSet<_> = next.iter().map(|p| &p.hash).collect();
        let mut shown = BTreeSet::new();
        let preview = next
            .iter()
            .filter(|p| !a.contains(&p.hash) && shown.insert(&p.hash))
            .take(3)
            .map(|p| {
                format!(
                    "{} · {}",
                    p.source,
                    p.text.chars().take(240).collect::<String>()
                )
            })
            .collect::<Vec<_>>()
            .join("\r\n");
        Ok(format!(
            "{} → {}\r\n{} ajout(s) • {} retrait(s)\r\n{preview}",
            self.guide(old)?.label(),
            self.guide(new)?.label(),
            b.difference(&a).count(),
            a.difference(&b).count()
        ))
    }
}
pub enum Change<'a> {
    Describe(&'a str, [&'a str; 4]),
    Enable(&'a str, bool),
    Replace(&'a str, &'a str),
    Remove(&'a str),
}
struct Candidate {
    path: PathBuf,
    guide: Guide,
}
fn inspect(name: &str, bytes: &[u8]) -> Result<Guide> {
    let format = text::format(name)?;
    let text::Reading {
        parts,
        warning,
        pages,
        warnings,
    } = text::read(bytes, &format)?;
    let legacy = format != "docx" && warning;
    let images = format == "docx" && warning;
    Ok(Guide {
        id: team::guid()?,
        name: name.into(),
        format,
        hash: hash(bytes),
        size: bytes.len(),
        count: parts.len(),
        legacy,
        images,
        imported: team::stamp(),
        enabled: true,
        successor: String::new(),
        authority: String::new(),
        owner: String::new(),
        edition: String::new(),
        reviewed: String::new(),
        index: None,
        preparation: None,
        frequencies: false,
        pages,
        warnings,
    })
}
pub struct Selection {
    bind: (String, u64, Role),
    created: Instant,
    files: Vec<Candidate>,
    rejected: Vec<String>,
    usage: (usize, usize, usize),
    pub code: String,
    pub report: String,
}
impl Selection {
    pub fn preview(hub: &Hub, paths: &str) -> Result<Self> {
        let mut next = hub.catalog.clone();
        let mut files = vec![];
        let mut rejected = vec![];
        let mut lines = vec![];
        let mut seen = BTreeSet::new();
        for s in paths.lines().map(str::trim).filter(|s| !s.is_empty()) {
            if !seen.insert(s.to_lowercase()) {
                continue;
            }
            if seen.len() > 400 {
                return Err(LIMIT);
            }
            let path = Path::new(s);
            let name = path
                .file_name()
                .and_then(|n| n.to_str())
                .unwrap_or("Fichier");
            let probe = || -> Result<Guide> {
                let format = text::format(name)?;
                validate(path)?;
                let meta = path.symlink_metadata().map_err(|_| BAD)?;
                if meta.is_file() && (meta.len() == 0 || meta.len() > MAX_FILE as u64) {
                    return Err("Le document est vide ou dépasse 50 Mio.");
                }
                let bytes = local_read(path, MAX_FILE)?;
                let digest = hash(&bytes);
                if next
                    .items
                    .iter()
                    .any(|g| g.hash == digest && g.format == format)
                {
                    return Err("doublon");
                }
                let (count, total, passages) = next.usage();
                if count >= 400 || total + bytes.len() > 1024 * 1024 * 1024 {
                    return Err("capacité insuffisante");
                }
                let guide = inspect(name, &bytes)?;
                if passages + guide.count > 32768 {
                    return Err("quota de passages dépassé");
                }
                Ok(guide)
            };
            match probe() {
                Ok(guide) => {
                    lines.push(format!(
                        "Lot {} • {name} • {} octets • {} passages{}",
                        1 + files.len() / 40,
                        guide.size,
                        guide.count,
                        if guide.images {
                            " • images non reconnues"
                        } else if guide.legacy {
                            " • Windows-1252"
                        } else {
                            ""
                        }
                    ));
                    next.items.push(guide.clone());
                    files.push(Candidate {
                        path: path.to_owned(),
                        guide,
                    });
                }
                Err(e) => {
                    rejected.push(format!("{name} · {e}"));
                    lines.push(format!("Refus • {name} • {e}"))
                }
            }
        }
        if lines.is_empty() {
            return Err("Un chemin absolu par ligne.");
        }
        let code = team::guid()?[..12].to_string();
        let report = format!(
            "Code de sélection • {code} • 5 minutes\r\n{} admis • {} refusés\r\n{}",
            files.len(),
            lines.len() - files.len(),
            lines.join("\r\n")
        );
        Ok(Self {
            bind: hub.bound(),
            created: Instant::now(),
            rejected,
            usage: next.usage(),
            files,
            code,
            report,
        })
    }
    pub fn count(&self) -> usize {
        self.files.len()
    }
    pub fn commit(self, hub: &mut Hub, code: &str, role: impl Fn() -> Role) -> Result<usize> {
        if self.files.is_empty()
            || code != self.code
            || self.created.elapsed() > Duration::from_secs(300)
            || self.bind != hub.bound()
        {
            return Err(STALE);
        }
        check_scope(role(), hub.role)?;
        let mut next = hub.catalog.clone();
        let tx = hub.db.begin_write().map_err(|_| IO)?;
        {
            let mut table = tx.open_table(TABLE).map_err(|_| IO)?;
            for c in &self.files {
                check_scope(role(), hub.role)?;
                let bytes = local_read(&c.path, MAX_FILE)?;
                if bytes.len() != c.guide.size || hash(&bytes) != c.guide.hash {
                    return Err(STALE);
                }
                next.fits(&c.guide)?;
                for (key, chunk) in keys(&c.guide.id, "src", bytes.len()).zip(bytes.chunks(BLOCK)) {
                    let data = desk::protect(chunk, true)?;
                    table
                        .insert(key.as_str(), data.as_slice())
                        .map_err(|_| IO)?;
                }
                next.items.push(c.guide.clone());
            }
            next.revision = next.revision.checked_add(1).ok_or(IO)?;
            table
                .insert("catalog", sealed(&next)?.as_slice())
                .map_err(|_| IO)?;
        }
        check_scope(role(), hub.role)?;
        tx.commit().map_err(|_| IO)?;
        hub.catalog = next;
        Ok(self.files.len())
    }
}

type Index = Vec<Vec<String>>;
fn index(parts: &[Part]) -> Index {
    parts
        .iter()
        .map(|p| original::rank::tokens(&p.text))
        .collect()
}
pub struct Hit {
    pub document: String,
    document_hash: String,
    pub ordinal: usize,
    pub title: String,
    pub location: String,
    pub text: String,
    pub provenance: String,
}
impl Hit {
    pub fn display(&self) -> String {
        format!(
            "{} • {} • {}:{:05}\r\n{}\r\n{}",
            self.title, self.location, self.document, self.ordinal, self.provenance, self.text
        )
    }
}
impl Hub {
    fn prepare(&mut self, id: &str, role: impl Fn() -> Role) -> Result<()> {
        if !self.guide(id)?.enabled {
            return Err(STALE);
        }
        let parts = self.parts(id)?;
        let data = serde_json::to_vec(&index(&parts)).map_err(|_| IO)?;
        let mut next = self.catalog.clone();
        let g = next.item(id)?;
        let remove = g
            .index
            .as_ref()
            .map(|(_, n)| keys(id, "idx", *n).collect::<Vec<_>>())
            .unwrap_or_default();
        g.index = Some((hash(&data), data.len()));
        g.frequencies = true;
        self.save(
            next,
            &[Blob {
                id,
                kind: "idx",
                data: &data,
            }],
            &remove,
            role,
        )
    }
    pub fn search(&self, question: &str, role: impl Fn() -> Role) -> Result<Vec<Hit>> {
        check_scope(role(), self.role)?;
        let q = question.trim();
        if q.is_empty() || q.encode_utf16().count() > 2000 {
            return Err("Indiquez quelques mots, 2 000 caractères au maximum.");
        }
        let ranked = original::rank::order(self, q, &role)?;
        let mut counts = BTreeMap::new();
        let mut result = vec![];
        for (id, i) in ranked.into_iter().take(36) {
            let seen = counts.entry(id).or_insert(0usize);
            if *seen >= 2 {
                continue;
            }
            let g = self.guide(id)?;
            let parts = self.parts(id)?;
            let p = parts.get(i).ok_or(IO)?;
            result.push(Hit {
                document: id.clone(),
                document_hash: g.hash.clone(),
                ordinal: i + 1,
                title: g.name.clone(),
                provenance: g.provenance(),
                location: p.source.clone(),
                text: p.text.clone(),
            });
            *seen += 1;
            if result.len() == 3 {
                break;
            }
        }
        check_scope(role(), self.role)?;
        Ok(result)
    }
    pub fn read(&self, key: &str) -> Result<String> {
        let (id, number) = key
            .split_once(':')
            .map_or((key, None), |(id, n)| (id, Some(n)));
        let g = self.guide(id)?;
        let parts = self.parts(id)?;
        let (offset, n) = match number {
            None => (0, 40),
            Some(s) if s.starts_with('+') => (s[1..].parse::<usize>().map_err(|_| BAD)?, 40),
            Some(s) => (
                s.parse::<usize>()
                    .ok()
                    .and_then(|n| n.checked_sub(1))
                    .ok_or(BAD)?,
                1,
            ),
        };
        if offset >= parts.len() {
            return Err("Position de passage hors document.");
        }
        let mut output = vec![g.label()];
        for (i, p) in parts.iter().enumerate().skip(offset).take(n) {
            output.push(format!(
                "{}:{:05} • {}\r\n{}",
                g.id,
                i + 1,
                p.source,
                p.text
            ));
        }
        if n == 40 && offset + n < parts.len() {
            output.push(format!("Suite • {id}:+{}", offset + n))
        }
        Ok(output.join("\r\n\r\n"))
    }
}
pub struct Queue {
    bind: (String, u64, Role),
    waiting: VecDeque<String>,
    total: usize,
}
impl Queue {
    pub fn start(hub: &Hub, id: &str) -> Result<Self> {
        let waiting: VecDeque<_> = hub
            .catalog
            .items
            .iter()
            .filter(|g| g.enabled && (id.is_empty() || g.id == id))
            .map(|g| g.id.clone())
            .collect();
        if waiting.is_empty() {
            return Err("Choisissez au moins un guide actif.");
        }
        Ok(Self {
            bind: hub.bound(),
            total: waiting.len(),
            waiting,
        })
    }
    pub fn prioritize(&mut self, hub: &Hub, id: &str) -> Result<()> {
        if self.bind != hub.bound() {
            return Err(STALE);
        }
        let i = self
            .waiting
            .iter()
            .position(|v| v == id)
            .ok_or("Ce guide n’est plus en attente.")?;
        let key = self.waiting.remove(i).ok_or(BAD)?;
        self.waiting.push_front(key);
        Ok(())
    }
    pub fn state(&self) -> String {
        format!(
            "Indexation lexicale • {}/{} • prochain guide {}",
            self.total - self.waiting.len(),
            self.total,
            self.waiting.front().map_or("aucun", String::as_str)
        )
    }
    pub fn step(&mut self, hub: &mut Hub, role: impl Fn() -> Role) -> Result<bool> {
        if self.bind != hub.bound() {
            return Err(STALE);
        }
        let id = self.waiting.front().ok_or(STALE)?;
        hub.prepare(id, role)?;
        self.bind = hub.bound();
        self.waiting.pop_front();
        Ok(self.waiting.is_empty())
    }
}

#[cfg(test)]
mod tests;
