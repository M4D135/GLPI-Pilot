//! GLPI owns its session. The approved projection is the only data visible
//! to the external process. Closing stdin revokes the link without killing
//! other conversations in the independent application.
use super::*;
use glpi_pilot::console::{MAX_SELECTION, Ticket};
use glpi_pilot::relais::{Link, View};
use sha2::{Digest, Sha256};
use std::fs::File;
use std::io::{BufRead, BufReader, Read, Write};
use std::os::windows::fs::{MetadataExt, OpenOptionsExt};
use std::path::{Component, Prefix};
use std::process::{Child, Command, Stdio};
use std::sync::mpsc::{self, Receiver, SyncSender, TryRecvError};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

const MISSING: &str = "Relais Assistant est absent. Installez la version vérifiée dans le dossier Relais-Assistant à côté de GLPI Pilot.";
const BAD_APP: &str = "Version de Relais Assistant non reconnue. Aucune information transmise.";
const FAILED: &str = "Ouverture de Relais Assistant impossible.";
// Release-independent allow list. A digest covers one exact reviewed binary.
// 9cef73a5 supports snapshots, before the login and catalog extension.
// e4741ca6 implements login, paged catalogs and correlated calls.
// db8cc0fb, verified Windows desktop artifact of the shared trio.
// 34a1368e and 5e771c81 use the same scoped chat protocol.
const CHAT_TRIO: &str = "60ff0a67d15b8a686e7c3582863d60f4e7b0ade73a9b1a306b962c261ae98134";
const CHAT: &str = "97b5f84d4a0c98cb090086f787a674f6c1d7a796fc23bd0a189b7f8a7af40152";
const DESKTOP: &str = "4ec9299e4da05bec5b07ae42cbd404f85f50ca01014e2589fda344cc953972a4";
const CATALOG: &str = "6a6ccfabc767ee3fb40f410f910c601321cfa82149ec807860c319f71cad65b9";
const SNAPSHOT: &str = "73bbf61831bd8b537684fb17b510d059ef5134483b897b499041107865c41487";
fn extended_link(digest: &str) -> Local<bool> {
    match digest {
        CHAT_TRIO | CHAT | DESKTOP | CATALOG => Ok(true),
        SNAPSHOT => Ok(false),
        _ => Err(BAD_APP),
    }
}
fn clock() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(u64::MAX, |d| d.as_secs())
}

struct Binary {
    command: Command,
    _pinned: Vec<File>,
    extended: bool,
}
impl Binary {
    fn open() -> Local<Self> {
        let dir = std::env::current_exe()
            .map_err(|_| MISSING)?
            .with_file_name("Relais-Assistant");
        if !matches!(dir.components().next(),Some(Component::Prefix(p)) if matches!(p.kind(),Prefix::Disk(_)|Prefix::VerbatimDisk(_)))
        {
            return Err(BAD_APP);
        }
        let mut pinned = crate::transfer::pin(&dir).map_err(|_| MISSING)?;
        let path = dir.join("relais-assistant.exe");
        let file = File::options()
            .read(true)
            .share_mode(1)
            .custom_flags(0x00200000)
            .open(&path)
            .map_err(|_| MISSING)?;
        let m = file.metadata().map_err(|_| BAD_APP)?;
        if !m.is_file()
            || m.file_attributes() & 0x400 != 0
            || !(1..=128 * 1024 * 1024).contains(&m.len())
        {
            return Err(BAD_APP);
        }
        let mut hash = Sha256::new();
        std::io::copy(&mut &file, &mut hash).map_err(|_| BAD_APP)?;
        let extended = extended_link(&format!("{:x}", hash.finalize()))?;
        pinned.push(file);
        let mut command = Command::new(path);
        command.current_dir(&dir).env_clear().stderr(Stdio::null());
        for key in [
            "SystemRoot",
            "USERPROFILE",
            "LOCALAPPDATA",
            "APPDATA",
            "TEMP",
            "TMP",
            "WINDIR",
            "ProgramData",
        ] {
            if let Some(value) = std::env::var_os(key) {
                command.env(key, value);
            }
        }
        Ok(Self {
            command,
            _pinned: pinned,
            extended,
        })
    }
}

pub(super) fn standalone(
    win: &Window,
    web: &Original,
    id: &str,
    guard: impl Fn() -> Local<()>,
) -> Local<Value> {
    let mut app = Binary::open()?;
    if !web.confirming(id, || {
        win.confirm("Ouvrir Relais Assistant sans partager de données GLPI ?")
    }) {
        return Ok(json!({"cancelled":true}));
    }
    guard()?;
    let mut child = app
        .command
        .stdin(Stdio::null())
        .stdout(Stdio::null())
        .spawn()
        .map_err(|_| FAILED)?;
    std::thread::spawn(move || {
        let _ = child.wait();
    });
    Ok(json!({"opened":true}))
}

pub(super) struct Active {
    child: Child,
    desk: Link,
    epoch: i64,
    owner: String,
    until: Instant,
    requests: Receiver<Vec<u8>>,
    responses: SyncSender<Vec<u8>>,
}
pub(super) fn owner(file: &LocalFileState, settings: &Value) -> String {
    crate::hash(
        json!([
            file.observation_id,
            file.hidden,
            file.missing,
            file.calendar_person(settings),
            file.calendar_scope(),
            settings["activeSourceId"],
            settings["portalUrl"]
        ])
        .to_string(),
    )
}
impl Active {
    pub(super) fn tick(
        &mut self,
        revision: u64,
        role: Role,
        identity: &str,
        web: &Original,
    ) -> bool {
        let now = clock();
        if self.epoch != policy::generation()
            || self.owner != identity
            || Instant::now() >= self.until
            || !self.desk.current(revision, role, now)
            || !matches!(self.child.try_wait(), Ok(None))
        {
            return false;
        }
        match self.requests.try_recv() {
            Err(TryRecvError::Disconnected) => false,
            Err(TryRecvError::Empty) => true,
            Ok(bytes) => self
                .desk
                .respond(&bytes, now, |trace| web.audit(trace))
                .is_some_and(|answer| {
                    self.responses
                        .try_send(answer.to_string().into_bytes())
                        .is_ok()
                }),
        }
    }
    fn connect(mut app: Binary, desk: Link, epoch: i64, owner: String) -> Local<Self> {
        let frames = desk.opening(app.extended);
        let mut child = app
            .command
            .arg("--link")
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .spawn()
            .map_err(|_| FAILED)?;
        let input = child.stdout.take().ok_or(FAILED)?;
        let mut output = child.stdin.take().ok_or(FAILED)?;
        let (tx, requests) = mpsc::sync_channel(4);
        std::thread::spawn(move || {
            let mut reader = BufReader::new(input);
            loop {
                let mut bytes = Vec::new();
                if reader
                    .by_ref()
                    .take(16385)
                    .read_until(b'\n', &mut bytes)
                    .is_err()
                    || bytes.len() > 16384
                    || bytes.last() != Some(&b'\n')
                    || tx.send(bytes).is_err()
                {
                    break;
                }
            }
        });
        let (responses, rx) = mpsc::sync_channel::<Vec<u8>>(4);
        std::thread::spawn(move || {
            for bytes in frames
                .into_iter()
                .map(|f| f.to_string().into_bytes())
                .chain(rx)
            {
                if bytes.len() >= 16384
                    || output
                        .write_all(&bytes)
                        .and_then(|_| output.write_all(b"\n"))
                        .and_then(|_| output.flush())
                        .is_err()
                {
                    break;
                }
            }
        });
        Ok(Self {
            child,
            desk,
            epoch,
            owner,
            until: Instant::now() + Duration::from_secs(900),
            requests,
            responses,
        })
    }
}

pub(super) fn console(work: &Work<'_>, session: &Value, args: &Value) -> Local<Value> {
    use glpi_pilot::console::{Command, HELP};
    let text = args["line"].as_str().ok_or(HELP)?;
    if text == "help" {
        return Ok(json!(HELP));
    }
    let command = Command::parse(text).ok_or(HELP)?;
    let mut request = json!({"revision":args["revision"]});
    if let Command::Ticket(Some(id)) = command {
        request["ticket"] = json!(id)
    } else if matches!(command, Command::Search(_)) {
        request["selection"] = args
            .get("selection")
            .ok_or("Sélectionnez de 1 à 10 tickets actuels dans la grille.")?
            .clone();
    }
    projection(work, session, &request, clock())?
        .execute(command, clock())
        .ok_or(PROFILE)
}

fn projection(work: &Work<'_>, session: &Value, args: &Value, now: u64) -> Local<Link> {
    if work.role == Role::User
        || work.identity.trim().is_empty()
        || args["revision"] != work.revision
        || !adapters::reference::can_write(work, session)
    {
        return Err(PROFILE);
    }
    let file = work.file.ok_or(PROFILE)?;
    if file.hidden
        || file.missing != 0
        || file.archive.is_some()
        || file.shelf.is_some()
        || file.calendar_scope().is_none_or(|s| s.trim().is_empty())
    {
        return Err(PROFILE);
    }
    let mut tickets = Vec::new();
    let single = args.get("ticket");
    let selection = args.get("selection");
    if single.is_some() && selection.is_some() {
        return Err(PROFILE);
    }
    let ids = if let Some(batch) = selection {
        let ids = batch
            .as_array()
            .filter(|v| !v.is_empty() && v.len() <= MAX_SELECTION)
            .ok_or("La sélection doit contenir de 1 à 10 tickets distincts.")?;
        ids.as_slice()
    } else {
        single.map_or(&[] as &[Value], std::slice::from_ref)
    };
    if !ids.is_empty() {
        let positions = continuity::ticket_indices(file, work.settings)?;
        for number in ids {
            let id = number.as_u64().filter(|n| *n != 0).ok_or(PROFILE)?;
            let index = positions.get(&id).copied().flatten().ok_or(PROFILE)?;
            let row = queue::resolve(file, work.settings, index)?;
            if row["id"].as_str().and_then(|s| s.parse::<u64>().ok()) != Some(id) {
                return Err(PROFILE);
            }
            let title = row["title"]
                .as_str()
                .filter(|s| !s.trim().is_empty())
                .ok_or(PROFILE)?;
            tickets.push(Ticket {
                id,
                title: title.chars().take(90).collect(),
            });
        }
    }
    let ticket = if single.is_some() {
        tickets.pop().map(|t| (t.id, t.title))
    } else {
        None
    };
    let link = Link::new(
        View {
            revision: work.revision,
            role: work.role,
            expires: now.checked_add(900).ok_or(PROFILE)?,
            rows: file.table.rows().len(),
            ticket,
            date: file.workload_date().into(),
        },
        now,
    )
    .ok_or(PROFILE)?;
    if selection.is_some() {
        link.with_selection(tickets).ok_or(PROFILE)
    } else {
        Ok(link)
    }
}
impl Session {
    pub(super) fn open_assistant(
        &mut self,
        work: &Work<'_>,
        session: &Value,
        args: &Value,
        agree: impl FnOnce(&str) -> bool,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        guard()?;
        let epoch = policy::generation();
        let link = projection(work, session, args, clock())?;
        let app = Binary::open()?;
        if args.get("selection").is_some() && !app.extended {
            return Err(BAD_APP);
        }
        if !agree(&format!(
            "Ouvrir Relais Assistant en lecture seule pendant 15 minutes ?\n\n{}{}\n\nSeuls ces éléments seront partagés. Une liaison GLPI précédente sera fermée.",
            link.excerpt(),
            link.selection_preview()
        )) {
            return Ok(json!({"cancelled":true}));
        }
        guard()?;
        if !link.current(work.revision, work.role, clock()) || epoch != policy::generation() {
            return Err(PROFILE);
        }
        let active = Active::connect(
            app,
            link,
            epoch,
            owner(work.file.ok_or(PROFILE)?, work.settings),
        )?;
        self.external = Some(active);
        Ok(json!({"opened":true}))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_reviewed_windows_builds_can_open_a_link() {
        for digest in [CHAT_TRIO, CHAT, DESKTOP, CATALOG, SNAPSHOT] {
            assert_eq!(digest.len(), 64);
            assert_eq!(extended_link(digest), Ok(digest != SNAPSHOT));
            let other = if digest.starts_with('0') { "1" } else { "0" };
            assert_eq!(
                extended_link(&format!("{other}{}", &digest[1..])),
                Err(BAD_APP)
            );
            assert_eq!(extended_link(&digest[..63]), Err(BAD_APP));
        }
        // A package checksum is not an executable checksum.
        for archive in [
            "a5ce8453017cfda3376e74c96c4adf28f6c53e6111831c2c63edb046a2b5e630",
            "c7cdfd64b83aeb4d030522ebc8ff03e9db95738f93167d26584532a97a24b1df",
        ] {
            assert_eq!(extended_link(archive), Err(BAD_APP));
        }
    }

    #[test]
    fn only_the_approved_current_row_can_leave_glpi() {
        let mut f = LocalFileState::new(
            "Exercice".into(),
            List::from_snapshot(
                vec!["ID".into(), "Titre".into(), "Autre".into()],
                vec![
                    vec!["42".into(), "Imprimante".into(), "Confidentiel".into()],
                    vec!["7".into(), "Interne".into(), "Masqué".into()],
                    vec!["7".into(), "Copie".into(), "Masqué".into()],
                ],
            )
            .unwrap(),
            false,
        );
        f.browser = Some("https://source.invalid/glpi/".into());
        f.fingerprint = Some("alpha".into());
        f.loaded_at = "2026-10-12T12:15:00Z".into();
        let settings = json!({"portalUrl":"https://source.invalid/glpi/front/ticket.php"});
        let session = json!({"provenance":{"requestedUrl":settings["portalUrl"],"sourceKind":"browser","scopeVerified":true,"searchVerified":true}});
        let mut work = Work {
            file: Some(&f),
            revision: 7,
            role: Role::Tech,
            identity: "Opérateur",
            settings: &settings,
            auto_read: false,
            now: instant(&json!("2026-10-12T12:15:00Z")).unwrap(),
        };
        let args = json!({"revision":7,"ticket":42,"title":"Faux","url":"https://else.invalid"});
        let link = projection(&work, &session, &args, 10).unwrap();
        let text = link.excerpt();
        assert!(text.contains("#42"));
        for denied in [
            "Confidentiel",
            "Interne",
            "Masqué",
            "Faux",
            "else.invalid",
            "Opérateur",
        ] {
            assert!(!text.contains(denied))
        }
        for id in [0, 7, 999] {
            assert!(projection(&work, &session, &json!({"revision":7,"ticket":id}), 10).is_err())
        }
        let batch = json!({"revision":7,"selection":[42]});
        let link = projection(&work, &session, &batch, 10).unwrap();
        assert!(!link.excerpt().contains("Imprimante"));
        assert_eq!(link.selection_preview(), "\n#42 · Imprimante");
        for bad in [
            json!({"revision":7,"selection":[]}),
            json!({"revision":8,"selection":[42]}),
            json!({"revision":7,"selection":[42,7]}),
            json!({"revision":7,"selection":[42,42]}),
            json!({"revision":7,"selection":[42],"ticket":42}),
            json!({"revision":7,"selection":["42"]}),
        ] {
            assert!(projection(&work, &session, &bad, 10).is_err());
        }
        let query = json!({"revision":7,"line":"tickets search imprimante","selection":[42]});
        assert_eq!(
            console(&work, &session, &query).unwrap(),
            json!([{"id":42,"title":"Imprimante"}])
        );
        work.role = Role::User;
        assert!(projection(&work, &session, &batch, 10).is_err());
        assert!(projection(&work, &session, &args, 10).is_err());
    }
}
