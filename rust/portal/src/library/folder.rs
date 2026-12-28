//! Ticket transactions in the existing GLPI-Pilot-Shared v1 folder.
//! A local encrypted projection is rebuilt incrementally under the shared lease.
use super::*;
use crate::{
    central::Receipt,
    document::{self, Merge},
    team::{directory, exclusive, wire, write},
};
use serde_json::value::RawValue;
use std::{fs, path::PathBuf};
const DOMAIN: &str = "tickets";
const ROOT: &str = "GLPI-Pilot-Shared";
const MAX: usize = 16 * 1024 * 1024;
#[derive(Deserialize)]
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
#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Request {
    id: String,
    document: Doc,
    request_json: Option<String>,
}
fn json<T: DeserializeOwned>(p: &Path, n: usize) -> Result<T> {
    serde_json::from_slice(&team::read(p, n)?).map_err(|_| BAD)
}
fn receipt_hash(value: &Receipt) -> Result<String> {
    use std::sync::LazyLock;
    // Typed DateTimeOffset properties in legacy receipts use literal offsets.
    static DATE: LazyLock<regex::Regex> = LazyLock::new(|| {
        regex::Regex::new(r#""(lastModifiedAt|observedAt|readAt|detailModifiedAt|extractedAt|startedAt|finishedAt|resumeStartedAt)":"([0-9T:.-]+)\\u002B([0-9]{2}:[0-9]{2})""#).unwrap()
    });
    let encoded = String::from_utf8(wire(value, false)?).map_err(|_| BAD)?;
    Ok(hash(
        DATE.replace_all(&encoded, r#""$1":"$2+$3""#).as_bytes(),
    ))
}
struct Journal {
    _lock: fs::File,
    root: PathBuf,
    identity: String,
}
impl Journal {
    fn open(folder: &Path, expected: &str) -> Result<Self> {
        let data = folder.join(ROOT);
        directory(&data)?;
        let lease = exclusive(&data.join("workspace.lock"))?;
        let ident: Identity = json(&data.join("workspace.json"), 4096)?;
        if ident.format != 1
            || ident.application != ROOT
            || !team::identifier(&ident.id)
            || expected != ident.id
        {
            return Err(BAD);
        }
        let root = data.join(DOMAIN);
        if !root.try_exists().map_err(|_| IO)? {
            fs::create_dir(&root).map_err(|_| IO)?
        }
        directory(&root)?;
        Ok(Self {
            _lock: lease,
            root,
            identity: ident.id,
        })
    }
    fn checkpoint(&self, count: u64, digest: &str) -> Result<()> {
        let head = Head {
            format: 1,
            domain: DOMAIN.into(),
            count,
            hash: digest.into(),
        };
        write(&self.root.join("head.json"), &wire(&head, false)?, true)
    }
    fn refresh(&self, local: &mut Library, role: &impl Fn() -> Role) -> Result<()> {
        let p = self.root.join("head.json");
        let head: Head = if p.try_exists().map_err(|_| IO)? {
            json(&p, 4096)?
        } else {
            Head {
                format: 1,
                domain: DOMAIN.into(),
                count: 0,
                hash: String::new(),
            }
        };
        if head.format != 1 || head.domain != DOMAIN || head.count == 0 && !head.hash.is_empty() {
            return Err(BAD);
        }
        let mut count = 0;
        for file in fs::read_dir(&self.root).map_err(|_| IO)? {
            let name = file
                .map_err(|_| IO)?
                .file_name()
                .into_string()
                .map_err(|_| BAD)?;
            if name == "head.json" || name.ends_with(".tmp") {
                continue;
            }
            let seq = name.strip_suffix(".json").ok_or(BAD)?;
            if seq.len() != 20 || !seq.bytes().all(|c| c.is_ascii_digit()) {
                return Err(BAD);
            }
            count += 1;
        }
        if head.count > count || count - head.count > 1 || local.state.sequence > count {
            return Err(BAD);
        }
        let mut prev = String::new();
        for n in 1..=count {
            require(role(), false)?;
            let mut entry: Entry = json(&self.root.join(format!("{n:020}.json")), MAX)?;
            let digest = std::mem::take(&mut entry.hash);
            if entry.format != 1
                || entry.domain != DOMAIN
                || entry.kind != "ticket"
                || entry.sequence != n
                || entry.previous_hash != prev
                || hash(wire(&entry, false)?) != digest
                || n == head.count && head.hash != digest
                || n == local.state.sequence && local.state.anchor != digest
            {
                return Err(BAD);
            }
            if n > local.state.sequence {
                let request: Request =
                    serde_json::from_str(entry.request.get()).map_err(|_| BAD)?;
                self.apply(local, request, Some((&entry.receipt_hash, &digest)), role)?;
            }
            prev = digest;
        }
        if count != head.count {
            require(role(), false)?;
            self.checkpoint(count, &prev)?
        }
        Ok(())
    }
    fn apply(
        &self,
        local: &mut Library,
        request: Request,
        existing: Option<(&str, &str)>,
        role: &impl Fn() -> Role,
    ) -> Result<()> {
        let d = &request.document;
        d.validate(&local.state.site)?;
        if !team::identifier(&request.id) {
            return Err(BAD);
        }
        let id = &d.seed.ticket.id;
        let seen = format!("seen/{}", request.id);
        let digest = if let Some(raw) = &request.request_json {
            let original = Doc::parse(raw, &local.state.site)?;
            if original.encode()? != d.encode()? {
                return Err(BAD);
            }
            hash(raw)
        } else {
            hash(d.encode()?)
        };
        if let Some(known) = get::<String>(&local.db, &seen)? {
            if existing.is_some() || known != digest {
                return Err(BAD);
            }
            return Ok(());
        }
        let latest = format!("ticket/{id}");
        let old = get::<i64>(&local.db, &latest)?
            .map(|rev| {
                let (d, _): (Doc, String) =
                    get(&local.db, &format!("history/{id}/{rev:020}"))?.ok_or(IO)?;
                d.validate(&local.state.site)?;
                Ok::<_, &'static str>(d)
            })
            .transpose()?;
        let Merge(mut saved, outcome, competing) = document::merge(old.clone(), d)?;
        let mut rows = vec![(seen.clone(), encoded(&seen, &digest)?)];
        let mut conflict = false;
        if competing && let Some(a) = old.as_ref() {
            let cid = format!(
                "duplicate/{}",
                hash(format!(
                    "{}\n{outcome}\n{}\n{}",
                    d.key, a.content_hash, d.content_hash
                ))
            );
            if get::<bool>(&local.db, &cid)?.is_none() {
                rows.push((cid.clone(), encoded(&cid, &true)?));
                conflict = true;
            }
        }
        if conflict || old.as_ref().is_none_or(|a| a.changed(&saved)) {
            let rev = local.state.cursor.checked_add(1).ok_or(BAD)?;
            saved.central_revision = rev;
            saved.local_revision = 0;
            saved.pending = false;
            saved.validate(&local.state.site)?;
            let change = central::Change {
                document: saved.clone(),
                incoming: conflict.then(|| d.clone()),
                reason: outcome.into(),
            };
            let first = get::<i64>(
                &local.db,
                &format!("ticket/{}", change.document.seed.ticket.id),
            )?
            .is_none();
            rows.extend(Library::revision_rows(
                &mut local.state,
                rev,
                change,
                first,
            )?);
            local.state.cursor = rev;
        }
        let receipt = Receipt {
            revision: saved.central_revision,
            document: saved,
            conflict,
            outcome: outcome.into(),
        };
        let proof = receipt_hash(&receipt)?;
        let sequence = local.state.sequence.checked_add(1).ok_or(BAD)?;
        let anchor = if let Some((expected, digest)) = existing {
            if expected != proof {
                return Err("Le reçu de la fiche ne correspond pas au journal partagé.");
            }
            digest.into()
        } else {
            let mut entry = Entry {
                format: 1,
                domain: DOMAIN.into(),
                sequence,
                previous_hash: local.state.anchor.clone(),
                kind: "ticket".into(),
                request: serde_json::value::to_raw_value(&request).map_err(|_| BAD)?,
                receipt_hash: proof,
                hash: String::new(),
            };
            entry.hash = hash(wire(&entry, false)?);
            let bytes = wire(&entry, false)?;
            require(role(), false)?;
            write(
                &self.root.join(format!("{sequence:020}.json")),
                &bytes,
                false,
            )?;
            self.checkpoint(sequence, &entry.hash)?;
            entry.hash
        };
        local.state.anchor = anchor;
        local.state.sequence = sequence;
        local.commit(&rows, None, role)
    }
}
impl Library {
    pub fn bind_folder(
        &mut self,
        folder: PathBuf,
        identity: &str,
        role: impl Fn() -> Role,
    ) -> Result<String> {
        require(role(), false)?;
        if self.state.folder.is_some() || self.state.endpoint.is_some() {
            return Err("Une bibliothèque est déjà associée à ce site.");
        }
        let journal = Journal::open(&folder, identity)?;
        self.state.identity = journal.identity;
        self.state.folder = Some(folder);
        self.commit(&[], None, role)?;
        Ok("Registre de tickets associé. Choisissez Recevoir.".into())
    }
    pub fn sync_folder(&mut self, send: Option<&str>, role: impl Fn() -> Role) -> Result<String> {
        require(role(), false)?;
        let folder = self.state.folder.as_ref().ok_or(UNBOUND)?;
        let journal = Journal::open(folder, &self.state.identity)?;
        journal.refresh(self, &role)?;
        if let Some(id) = send {
            let p = self.pending(id)?;
            let document = Doc::parse(&p.raw, &self.state.site)?;
            if document.seed.ticket.id != id {
                return Err(BAD);
            }
            journal.apply(
                self,
                Request {
                    id: p.id,
                    document,
                    request_json: Some(p.raw),
                },
                None,
                &role,
            )?;
            self.discard(id, &role)?;
        }
        Ok(format!(
            "Journal de tickets synchronisé • R{}",
            self.state.cursor
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::read::View;
    use glpi_pilot::ticket::treatment::Section;
    #[test]
    fn ticket_folder_interop() {
        let root = std::env::temp_dir().join(format!("glpi-bridge-{}", team::guid().unwrap()));
        let share = root.join("share");
        team::make_local(&share).unwrap();
        let mut team = team::Cache::default();
        team.exchange(&share, true, false, || Role::Admin).unwrap();
        let tech = || Role::Tech;
        let site = "https://fixture.example/glpi";
        let mut a = Library::open(&root.join("A"), site, tech()).unwrap();
        let mut b = Library::open(&root.join("B"), site, tech()).unwrap();
        let bridge = std::env::var_os("GLPI_INTEROP_BRIDGE");
        if let Some(path) = &bridge {
            assert!(
                std::process::Command::new("dotnet")
                    .arg(path)
                    .arg("folder-seed")
                    .arg(&share)
                    .arg(root.join("before"))
                    .status()
                    .unwrap()
                    .success()
            )
        } else {
            let log = share.join(ROOT).join(DOMAIN);
            fs::create_dir(&log).unwrap();
            fs::write(
                log.join("00000000000000000001.json"),
                include_bytes!("../../tests/ticket-envelope.json"),
            )
            .unwrap();
        }
        for lib in [&mut a, &mut b] {
            lib.bind_folder(share.clone(), &team.identity, tech)
                .unwrap();
            lib.sync_folder(None, tech).unwrap();
            assert!(lib.show("42", false).unwrap().contains("Redémarrer"));
        }
        let view = View {
            evidence: Default::default(),
            title: "Réseau <VPN>".into(),
            rows: vec![],
            table: None,
            links: vec![],
            sections: vec![Section {
                name: "Description".into(),
                kind: "text".into(),
                headers: vec!["Contenu".into()],
                rows: vec![vec!["Équipe + réseau".into()]],
            }],
        };
        let d = Doc::capture(site, 75, &view).unwrap();
        a.stage(&d, tech).unwrap();
        let p = a.pending("75").unwrap();
        let record = Request {
            id: p.id,
            document: d,
            request_json: Some(p.raw),
        };
        {
            let journal = Journal::open(&share, &team.identity).unwrap();
            journal.apply(&mut a, record, None, &tech).unwrap();
        }
        a.sync_folder(Some("75"), tech).unwrap();
        assert_eq!(a.state.sequence, 2);
        b.sync_folder(None, tech).unwrap();
        assert!(b.show("75", true).unwrap().contains("Équipe + réseau"));
        if let Some(path) = &bridge {
            assert!(
                std::process::Command::new("dotnet")
                    .arg(path)
                    .arg("folder-verify")
                    .arg(&share)
                    .arg(root.join("after"))
                    .status()
                    .unwrap()
                    .success()
            )
        }
        let path = share
            .join(ROOT)
            .join(DOMAIN)
            .join("00000000000000000002.json");
        fs::write(path, b"{}").unwrap();
        assert!(b.sync_folder(None, tech).is_err());
        assert!(b.show("75", false).unwrap().contains("Équipe + réseau"));
        drop((a, b));
        fs::remove_dir_all(&root).unwrap()
    }
}
