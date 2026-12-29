//! Explicit archive of the documents observed on one authenticated form.
//! Keep handles open to the directories until publication, even on cancellation.
use super::*;
use crate::{policy, read::View, team};
use glpi_pilot::permissions::Role;
use sha2::{Digest, Sha256};
use std::{
    collections::VecDeque,
    io::Read,
    os::windows::{fs::MetadataExt, io::AsRawHandle},
};
use windows_sys::Win32::Storage::FileSystem::*;

pub(crate) fn pin(path: &Path) -> Result<Vec<File>> {
    team::directory(path)?;
    let mut handles = vec![];
    for path in path
        .ancestors()
        .filter(|p| p.parent().is_some())
        .collect::<Vec<_>>()
        .into_iter()
        .rev()
    {
        let dir = File::options()
            .access_mode(FILE_READ_ATTRIBUTES)
            .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE)
            .custom_flags(FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT)
            .open(path)
            .map_err(|_| FILE)?;
        let m = dir.metadata().map_err(|_| FILE)?;
        if !m.is_dir() || m.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
            return Err(FILE);
        }
        handles.push(dir);
    }
    Ok(handles)
}

fn intact(path: &Path, expected: &str) -> Result<bool> {
    let f = File::options()
        .read(true)
        .share_mode(FILE_SHARE_READ)
        .custom_flags(FILE_FLAG_OPEN_REPARSE_POINT)
        .open(path)
        .map_err(|_| FILE)?;
    let m = f.metadata().map_err(|_| FILE)?;
    let mut info = BY_HANDLE_FILE_INFORMATION::default();
    // SAFETY: the owned file remains open, info is writable.
    if !m.is_file()
        || m.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0
        || unsafe { GetFileInformationByHandle(f.as_raw_handle(), &mut info) } == 0
        || info.nNumberOfLinks != 1
    {
        return Err(FILE);
    }
    if m.len() == 0 || m.len() > MAX_DOCUMENT as u64 {
        return Ok(false);
    }
    let mut hash = Sha256::new();
    std::io::copy(&mut f.take(MAX_DOCUMENT as u64 + 1), &mut hash).map_err(|_| FILE)?;
    Ok(format!("{:X}", hash.finalize()).eq_ignore_ascii_case(expected))
}

pub(super) struct Destination {
    dir: PathBuf,
    prefix: String,
    suffix: String,
    _pins: Vec<File>,
}
impl Destination {
    fn new(root: &Path, item: &Reference, version: &str) -> Result<Self> {
        if !item.document
            || item.ticket == 0
            || !(1..=20).contains(&item.identity.len())
            || !item.identity.bytes().all(|c| c.is_ascii_digit())
            || version.len() != 64
            || !version.bytes().all(|c| c.is_ascii_hexdigit())
        {
            return Err(FILE);
        }
        let _hold = pin(root)?;
        let dir = root.join(format!("Ticket-{}", item.ticket));
        match fs::create_dir(&dir) {
            Err(e) if e.kind() != std::io::ErrorKind::AlreadyExists => return Err(FILE),
            _ => {}
        }
        let pins = pin(&dir)?;
        let prefix = format!("{}-{version}-", item.identity);
        Ok(Self {
            dir,
            prefix,
            suffix: item.extension(),
            _pins: pins,
        })
    }
    fn begin(self) -> Result<Option<Staging>> {
        let mut candidates = 0;
        for (i, e) in fs::read_dir(&self.dir).map_err(|_| FILE)?.enumerate() {
            if i >= 10000 {
                return Err(FILE);
            }
            let path = e.map_err(|_| FILE)?.path();
            let Some(name) = path
                .file_name()
                .and_then(|v| v.to_str())
                .and_then(|v| v.strip_prefix(&self.prefix))
                .and_then(|v| v.strip_suffix(&self.suffix))
            else {
                continue;
            };
            let hash = name.rsplit('-').next().unwrap_or("");
            if hash.len() != 64 || !hash.bytes().all(|b| b.is_ascii_hexdigit()) {
                continue;
            }
            candidates += 1;
            if candidates > 8 {
                return Err(FILE);
            }
            if intact(&path, hash)? {
                return Ok(None);
            }
        }
        let mut stage = Staging::new(
            self.dir.join(format!("{}{}", team::guid()?, self.suffix)),
            &self.suffix,
        )?;
        stage.archive = Some(self);
        Ok(Some(stage))
    }
    pub(super) fn path(&self, hash: &str) -> Result<PathBuf> {
        let target = |middle: &str| {
            self.dir
                .join(format!("{}{middle}{hash}{}", self.prefix, self.suffix))
        };
        let p = target("");
        if p.try_exists().map_err(|_| FILE)? {
            Ok(target(&format!("{}-", team::guid()?)))
        } else {
            Ok(p)
        }
    }
}

// Use the handle that received the bytes. A temporary name cannot be swapped
// between hashing and publication. Never replace an unrelated file.
pub(super) fn publish(f: &File, target: &Path) -> Result<()> {
    let name = wide(target);
    let bytes = (name.len() - 1) * 2;
    let size = std::mem::size_of::<FILE_RENAME_INFO>() + bytes;
    let mut data = vec![0u64; size.div_ceil(8)];
    let info = data.as_mut_ptr().cast::<FILE_RENAME_INFO>();
    // SAFETY: u64 alignment suffices for FILE_RENAME_INFO on Windows x64.
    // The zeroed header prohibits replacement. FileName includes one WCHAR.
    unsafe {
        (*info).FileNameLength = bytes as u32;
        std::ptr::copy_nonoverlapping(
            name.as_ptr(),
            std::ptr::addr_of_mut!((*info).FileName).cast(),
            name.len(),
        );
        if SetFileInformationByHandle(f.as_raw_handle(), FileRenameInfo, info.cast(), size as u32)
            == 0
        {
            return Err(FILE);
        }
    }
    Ok(())
}
pub(super) fn discard(f: &File) {
    let info = FILE_DISPOSITION_INFO { DeleteFile: true };
    // SAFETY: only the unpublished file created by this transfer is marked.
    unsafe {
        SetFileInformationByHandle(
            f.as_raw_handle(),
            FileDispositionInfo,
            std::ptr::from_ref(&info).cast(),
            std::mem::size_of_val(&info) as u32,
        );
    }
}

pub struct Batch {
    role: Role,
    site: Site,
    root: PathBuf,
    version: String,
    queue: VecDeque<Reference>,
    generation: u64,
    saved: usize,
    reused: usize,
}
impl Batch {
    pub fn new(site: &Site, root: PathBuf, view: &View, generation: u64) -> Result<Self> {
        let queue: VecDeque<_> = view.links.iter().filter(|e| e.document).cloned().collect();
        let first = queue.front().ok_or(FAILED)?;
        if queue
            .iter()
            .any(|e| e.ticket != first.ticket || site.classify(&e.target).is_none())
        {
            return Err(FAILED);
        }
        let version = format!(
            "{:X}",
            Sha256::digest(
                serde_json::to_vec(&(
                    site.ticket(first.ticket),
                    &view.title,
                    &view.rows,
                    &view.evidence.items
                ))
                .map_err(|_| FAILED)?
            )
        );
        Ok(Self {
            role: policy::profile().active(),
            site: site.clone(),
            root,
            version,
            queue,
            generation,
            saved: 0,
            reused: 0,
        })
    }
    fn valid(&self, generation: u64) -> bool {
        generation == self.generation
            && !policy::blocked()
            && self.role != Role::User
            && policy::profile().active() == self.role
    }
    pub fn next(mut self, web: &ICoreWebView2, current: Option<u64>) -> Result<Step> {
        if current != Some(self.generation) || !self.valid(self.generation) {
            return Err(FAILED);
        }
        while let Some(item) = self.queue.pop_front() {
            if let Some(stage) = Destination::new(&self.root, &item, &self.version)?.begin()? {
                let mut t = Transfer::begin(web, &self.site, self.generation, &item, stage)?;
                t.batch = Some(self);
                return Ok(Step::More(Box::new(t)));
            }
            self.reused += 1;
        }
        Ok(Step::Done(format!(
            "Pièces enregistrées • {}  ·  Déjà vérifiées • {}",
            self.saved, self.reused
        )))
    }
}
pub enum Step {
    More(Box<Transfer>),
    Done(String),
}
impl Transfer {
    pub fn advance(&mut self, current: Option<u64>) -> Result<Option<Step>> {
        if self
            .batch
            .as_ref()
            .is_some_and(|b| !b.valid(self.generation))
        {
            return Err(FAILED);
        }
        if !self.poll(current)? {
            return Ok(None);
        }
        if let Some(mut b) = self.batch.take() {
            b.saved += 1;
            return b.next(&self.web, current).map(Some);
        }
        Ok(Some(Step::Done(SAVED.to_string())))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn published_attachment_copy_repair_cancel() {
        let root = super::super::tests::dir("archive");
        let mut item = Reference {
            ticket: 42,
            target: String::new(),
            label: String::new(),
            document: true,
            identity: "7".into(),
            filename: "Note.PDF".into(),
        };
        let version = "A".repeat(64);
        let create = || {
            Destination::new(&root, &item, &version)
                .unwrap()
                .begin()
                .unwrap()
        };
        let data = json!({"data":STANDARD.encode(b"fiction"),"done":true,"total":7});
        let mut calls = 0;
        let mut save = || {
            let mut s = create()?;
            calls += 1;
            s.append(&data).unwrap();
            s.publish().unwrap();
            Some(s.target.clone())
        };
        let file = save().unwrap();
        let reused = save().is_none();
        fs::write(&file, b"changed").unwrap();
        let repaired = save().is_some();
        let again = save().is_none();
        let dir = file.parent().unwrap();
        let count = || fs::read_dir(dir).unwrap().count();
        let distinct = count();
        {
            let mut s = Destination::new(&root, &item, &"B".repeat(64))
                .unwrap()
                .begin()
                .unwrap()
                .unwrap();
            s.append(&data).unwrap();
            assert!(fs::write(&s.temporary, "replace").is_err());
            assert!(fs::rename(dir, root.join("moved")).is_err());
        }
        let name = file
            .strip_prefix(&root)
            .unwrap()
            .to_string_lossy()
            .replace('\\', "/");
        let actual = json!({"created":file.is_file(),"name":name,"reused":reused,"repaired":repaired,"again":again,"calls":calls,
          "distinct":distinct,"before":fs::read_to_string(&file).unwrap(),"cancelled":count()==distinct,"remaining":count()});
        let reference: Value =
            serde_json::from_str(include_str!("../../../parity/attachment.json")).unwrap();
        assert_eq!(actual, reference);
        let link = root.join("other");
        fs::hard_link(&file, link).unwrap();
        assert!(intact(&file, "").is_err());
        item.identity = "7:ads".into();
        assert!(Destination::new(&root, &item, &version).is_err());
        fs::remove_dir_all(root).unwrap();
    }
}
