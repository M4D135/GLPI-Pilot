//! Explicit, per-Windows-user local copies. Never persist live browser state,
//! authentication material, action capabilities or executable content.
use crate::{policy, read::View, team, workspace};
use glpi_pilot::{day::DayFacts, permissions::Role};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeMap,
    fs::File,
    path::{Path, PathBuf},
    ptr::{null, null_mut},
    time::{SystemTime, UNIX_EPOCH},
};
use windows_sys::Win32::{Foundation::LocalFree, Security::Cryptography::*};
type Result<T> = std::result::Result<T, &'static str>;
const FAILED: &str = "Dossiers locaux indisponibles, occupés ou illisibles.";
const MAX: usize = 16 * 1024 * 1024;
#[derive(PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Copy {
    title: String,
    text: String,
    note: String,
    pinned: bool,
    #[serde(default)]
    queue: Option<u64>,
    #[serde(default)]
    draft: String,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    tasks: Vec<templates::Task>,
    reminder: Option<i64>,
    modified: i64,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    tab: Option<workplace::Tab>,
}
impl Copy {
    fn reference(id: u64) -> Self {
        Copy {
            title: format!("Ticket #{id}"),
            text: String::new(),
            note: String::new(),
            pinned: false,
            queue: None,
            draft: String::new(),
            tasks: vec![],
            reminder: None,
            modified: now(),
            tab: None,
        }
    }
}
pub(crate) mod templates;
pub(crate) mod workplace;
type Library = BTreeMap<u64, Copy>;
fn now() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs() as i64
}
pub(crate) fn protect(input: &[u8], encrypt: bool) -> Result<Vec<u8>> {
    if input.is_empty() || input.len() > MAX {
        return Err(FAILED);
    }
    let src = CRYPT_INTEGER_BLOB {
        cbData: input.len() as u32,
        pbData: input.as_ptr().cast_mut(),
    };
    let mut dst = CRYPT_INTEGER_BLOB::default();
    // DPAPI allocates a single LocalFree-owned output buffer. No machine-wide scope.
    unsafe {
        let ok = if encrypt {
            CryptProtectData(
                &src,
                null(),
                null(),
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut dst,
            )
        } else {
            CryptUnprotectData(
                &src,
                null_mut(),
                null(),
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut dst,
            )
        };
        if ok == 0 || dst.pbData.is_null() {
            return Err(FAILED);
        }
        let data = std::slice::from_raw_parts(dst.pbData, dst.cbData as usize).to_vec();
        LocalFree(dst.pbData.cast());
        if data.len() > MAX {
            return Err(FAILED);
        }
        Ok(data)
    }
}

fn location(check: bool) -> Result<PathBuf> {
    let dir = if check {
        std::env::current_dir()
            .map_err(|_| FAILED)?
            .join("test-cases")
    } else {
        std::path::PathBuf::from(std::env::var_os("LOCALAPPDATA").ok_or(FAILED)?)
            .join("GLPI-Pilot")
            .join("dossiers")
    };

    Ok(dir)
}
struct Locked {
    _lease: File,
    path: PathBuf,
    db: Library,
}
fn open(dir: &Path, site: &str) -> Result<Locked> {
    team::make_local(dir)?;
    let path = dir.join(format!("{:x}.v1", Sha256::digest(site)));
    let lock = team::exclusive(&path.with_extension("lock"))?;
    lock.try_lock()
        .map_err(|_| "Un autre client utilise ces dossiers.")?;
    let db = if path.try_exists().map_err(|_| FAILED)? {
        serde_json::from_slice(&protect(&team::read(&path, MAX)?, false)?).map_err(|_| FAILED)?
    } else {
        Library::new()
    };
    Ok(Locked {
        _lease: lock,
        path,
        db,
    })
}
fn persist(path: &Path, db: &Library) -> Result<()> {
    let bytes = protect(&serde_json::to_vec(db).map_err(|_| FAILED)?, true)?;
    team::write(path, &bytes, true)
}
#[derive(PartialEq, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Archive {
    version: u32,
    site: String,
    rows: Library,
}
pub enum Maintenance<'a> {
    Inspect,
    Save,
    Restore(&'a str),
    Reset,
}
pub fn maintain(
    site: &str,
    action: Maintenance,
    confirm: impl FnOnce(&str) -> Result<()>,
) -> Result<String> {
    workspace::require(policy::profile().active(), true)?;
    administer(
        &location(false)?,
        site,
        action,
        || policy::profile().active(),
        confirm,
    )
}
fn administer(
    dir: &Path,
    site: &str,
    action: Maintenance,
    role: impl Fn() -> Role,
    confirm: impl FnOnce(&str) -> Result<()>,
) -> Result<String> {
    workspace::require(role(), true)?;
    let Locked { _lease, path, db } = open(dir, site)?;
    let folder = path.with_extension("archives");
    let summary = format!(
        "{} dossiers • {} notes privées • {} brouillons • {} rappels",
        db.len(),
        db.values().filter(|v| !v.note.is_empty()).count(),
        db.values().filter(|v| !v.draft.is_empty()).count(),
        db.values().filter(|v| v.reminder.is_some()).count()
    );
    let valid = |name: &str| {
        name.strip_prefix("dossiers-")
            .and_then(|v| v.strip_suffix(".bak"))
            .is_some_and(|id| id.len() == 32 && id.bytes().all(|v| v.is_ascii_hexdigit()))
    };
    let exists = folder.try_exists().map_err(|_| FAILED)?;
    if exists {
        team::directory(&folder)?;
    }
    let (intent,next)=match action{
        Maintenance::Inspect=>{
            let mut list=Vec::new();
            if exists{
                for entry in std::fs::read_dir(&folder).map_err(|_|FAILED)?{
                    let entry=entry.map_err(|_|FAILED)?;
                    if let Some(name)=entry.file_name().to_str()&&valid(name)&&entry.file_type().map_err(|_|FAILED)?.is_file(){list.push(name.to_owned())}
                }
            }
            list.sort();
            workspace::require(role(),true)?;
            return Ok(format!("{summary}\r\nArchives personnelles sur ce poste\r\n{}",list.join("\r\n")))
        }
        Maintenance::Save=>("Sauvegarder les dossiers de ce site sur ce poste ?".to_owned(),None),
        Maintenance::Restore(name)=>{
            if !valid(name)||!exists{return Err(FAILED)}
            let data:Archive=workspace::decode(&folder.join(name))?;
            if data.version!=1||data.site!=site{return Err(FAILED)}
            (format!("Sauvegarder puis remplacer les dossiers par les {} copies de {name} ?",data.rows.len()),Some(data.rows))
        }
        Maintenance::Reset=>("Sauvegarder puis effacer les dossiers, les notes et les brouillons locaux de ce site ?".to_owned(),Some(Library::new()))
    };
    confirm(&format!(
        "{site}\n{summary}\n{intent}\nLe GLPI distant et les contributions partagées resteront inchangés."
    ))?;
    workspace::require(role(), true)?;
    team::make_local(&folder)?;
    let name = format!("dossiers-{}.bak", team::guid()?);
    let backup = folder.join(&name);
    let before = Archive {
        version: 1,
        site: site.into(),
        rows: db,
    };
    team::write(&backup, &workspace::sealed(&before)?, false)?;
    let verified: Archive = workspace::decode(&backup)?;
    if verified != before {
        return Err(FAILED);
    }
    if let Some(rows) = next {
        workspace::require(role(), true)?;
        persist(&path, &rows)?;
    }
    Ok(format!(
        "Opération locale terminée. Copie précédente vérifiée • {name}"
    ))
}
pub enum Edit<'a> {
    Save(&'a View),
    Remember,
    Note(&'a str),
    Pin,
    Remind,
    Schedule(i64),
    Queue,
    First,
    Draft(&'a str),
    ClearReminder,
    Remove,
}
pub fn library(
    site: &str,
    check: bool,
    change: Option<(u64, Edit<'_>)>,
    render: impl FnOnce(&[Row]) -> String,
) -> Result<String> {
    if policy::profile().active() == Role::User {
        return Err(FAILED);
    }
    let Locked {
        _lease,
        path,
        mut db,
    } = open(&location(check)?, site)?;
    if let Some((id, op)) = change {
        match op {
            Edit::Remember => {
                if id == 0 {
                    return Err(FAILED);
                }
                db.entry(id).or_insert_with(|| Copy::reference(id));
            }
            Edit::Save(view) => {
                let text = view.render("", 0);
                if text.len() > 512 * 1024 {
                    return Err("Fiche trop volumineuse pour une copie locale.");
                }
                let row = db.entry(id).or_insert_with(|| Copy::reference(id));
                row.title = view.title.clone();
                row.text = text;
                row.modified = now();
            }
            Edit::Remove => {
                if !db.contains_key(&id) {
                    return Err(
                        "Ce dossier n’est plus conservé. Ouvrez-le à nouveau depuis le relevé.",
                    );
                }
                workplace::close(&mut db, id);
                db.remove(&id);
            }
            op => {
                let next = db
                    .values()
                    .filter_map(|c| c.queue)
                    .max()
                    .unwrap_or(0)
                    .saturating_add(1);
                if matches!(op, Edit::First) {
                    for c in db.values_mut() {
                        c.queue = c.queue.map(|i| i.saturating_add(1))
                    }
                }
                let row = db.get_mut(&id).ok_or("Enregistrez d’abord la fiche.")?;
                match op {
                    Edit::Note(s) if !s.trim().is_empty() && s.len() <= 8000 => {
                        if row.note.len() + s.len() > 32_000 {
                            return Err("Limite des notes atteinte.");
                        }
                        row.note.push_str("\r\n");
                        row.note.push_str(s.trim())
                    }
                    Edit::Pin => row.pinned = !row.pinned,
                    Edit::Queue => {
                        row.queue = if row.queue.is_some() {
                            None
                        } else {
                            Some(next)
                        }
                    }
                    Edit::First => row.queue = Some(0),
                    Edit::Draft(s) => row.draft = draft_text(s)?,
                    Edit::Schedule(at) if at > now() => row.reminder = Some(at),
                    Edit::Schedule(_) => return Err("Choisissez une date future."),
                    Edit::Remind => row.reminder = Some(now() + 3600),
                    Edit::ClearReminder => row.reminder = None,
                    _ => return Err("Note vide ou trop longue."),
                }
            }
        }
        workspace::require(policy::profile().active(), false)?;
        persist(&path, &db)?;
    }
    let rows = db.iter().map(|(id, r)| Row(*id, r)).collect::<Vec<_>>();
    Ok(render(&rows))
}
#[derive(Default, Debug)]
pub(crate) struct DayItem {
    pub order: Option<u64>,
    pub pinned: bool,
    pub reminder: Option<i64>,
}
pub(crate) fn day_items(site: &str, check: bool) -> Result<BTreeMap<u64, DayItem>> {
    workspace::require(policy::profile().active(), false)?;
    let records = open(&location(check)?, site)?;
    Ok(records
        .db
        .iter()
        .map(|(&id, c)| {
            (
                id,
                DayItem {
                    order: c.queue,
                    pinned: c.pinned,
                    reminder: c.reminder,
                },
            )
        })
        .collect())
}
pub(crate) fn draft_text(input: &str) -> Result<String> {
    if input.encode_utf16().count() > 20_000
        || input
            .chars()
            .any(|c| c.is_control() && !matches!(c, '\n' | '\r' | '\t'))
    {
        return Err(
            "Brouillon invalide. Maximum 20 000 caractères UTF-16, sans caractères de contrôle hors retours et tabulations.",
        );
    }
    Ok(input.replace("\r\n", "\n").trim().to_owned())
}
fn passation(id: u64, url: &str, c: &Copy) -> String {
    let actions = templates::lines(&c.tasks);
    let notes = if c.note.is_empty() {
        "À compléter"
    } else {
        &c.note
    };
    let reminder = c
        .reminder
        .map(|t| {
            format!(
                "Rappel personnel : {}\r\n",
                crate::schedule::show(t).trim_end()
            )
        })
        .unwrap_or_default();
    format!(
        "PASSATION · Ticket {id}\r\n{}\r\n{url}\r\n\r\nNotes personnelles\r\n{notes}\r\n\r\nProchaines actions personnelles\r\n{actions}\r\n{reminder}\r\nResponsable de la prochaine action : à préciser\r\nLes notes, rappels et listes personnels ne sont pas publiés dans GLPI.\r\n",
        c.title
    )
}
pub(crate) fn personal_text(
    site: &crate::site::Site,
    check: bool,
    id: u64,
    draft: bool,
) -> Result<String> {
    workspace::require(policy::profile().active(), false)?;
    let records = open(&location(check)?, site.home())?;
    let c = records
        .db
        .get(&id)
        .ok_or("Copie locale introuvable pour ce site.")?;
    Ok(if draft {
        c.draft.clone()
    } else {
        passation(id, &site.ticket(id), c)
    })
}

pub struct Row<'a>(u64, &'a Copy);
impl Row<'_> {
    pub(crate) fn calendar_reference(&self) -> (u64, &str) {
        (self.0, &self.1.title)
    }
}
pub fn display(rows: &[Row], today: bool, id: Option<u64>) -> String {
    let mut lines = vec![
        if today {
            "Ma journée • épingles et rappels arrivés à échéance"
        } else {
            "Dossiers locaux • copies hors ligne"
        }
        .to_owned(),
    ];
    let stamp = now();
    for Row(n, c) in rows {
        if id.is_some_and(|id| id != *n) {
            continue;
        }
        let facts = DayFacts {
            queued: c.queue.is_some(),
            pinned: c.pinned,
            saved: true,
            reminder: c.reminder,
            ..Default::default()
        };
        let Some(d) = facts
            .decide(if today { 0 } else { 6 }, stamp)
            .filter(|d| d.visible)
        else {
            continue;
        };
        let reminder = match c.reminder {
            Some(_) if d.due => " • rappel échu".into(),
            Some(t) => format!(" • rappel dans {} min", (t - stamp + 59) / 60),
            None => String::new(),
        };
        let pin = if c.pinned { "★ " } else { "" };
        let reminder = if c.queue.is_some() {
            format!("{reminder} • en file")
        } else {
            reminder
        };
        lines.push(format!(
            "{pin}{} • copie de {} min{reminder}",
            c.title,
            (stamp - c.modified).max(0) / 60
        ));
        if id.is_some() {
            lines.push(format!(
                "Notes privées{}\r\n\r\nBrouillon privé\r\n{}\r\n\r\n{}",
                c.note, c.draft, c.text
            ));
            if !c.tasks.is_empty() {
                lines.push(format!(
                    "Tâches personnelles\r\n{}",
                    templates::lines(&c.tasks)
                ))
            }
        }
    }
    if lines.len() == 1 {
        lines.push("Aucun dossier correspondant.".into())
    }
    lines.join("\r\n\r\n")
}
pub fn agenda(rows: &[Row], queue: bool) -> String {
    let mut list = rows
        .iter()
        .filter_map(|Row(_, c)| {
            if queue {
                c.queue.map(|i| (i as i64, c))
            } else {
                c.reminder.map(|t| (t, c))
            }
        })
        .collect::<Vec<_>>();
    list.sort_by_key(|(k, _)| *k);
    let mut lines = vec![
        if queue {
            "File de travail • ordre de traitement"
        } else {
            "Agenda local • heure de ce poste"
        }
        .to_owned(),
    ];
    let stamp = now();
    for (index, (k, c)) in list.into_iter().enumerate() {
        let prefix = if queue {
            format!("{}.", index + 1)
        } else {
            format!(
                "{}{}",
                if k <= stamp { "Échu • " } else { "" },
                crate::schedule::show(k)
            )
        };
        lines.push(format!("{prefix}   {}", c.title));
    }
    if lines.len() == 1 {
        lines.push("Aucune entrée. Utilisez Dossiers locaux pour en ajouter.".into())
    }
    lines.join("\r\n\r\n")
}
pub fn compare(rows: &[Row], id: u64, view: &View) -> String {
    let Some(Row(_, saved)) = rows.iter().find(|r| r.0 == id) else {
        return "Aucune copie pour cette fiche.".into();
    };
    let live = view.render("", 0);
    let mut delta = BTreeMap::new();
    for line in saved.text.lines() {
        *delta.entry(line).or_insert(0i32) -= 1
    }
    for line in live.lines() {
        *delta.entry(line).or_insert(0i32) += 1
    }
    let mut out = vec![format!(
        "#{} • lignes visibles uniquement. Une absence peut venir d’un onglet masqué.",
        id
    )];
    for (line, n) in delta {
        if n != 0 && !line.trim().is_empty() {
            out.push(format!(
                "{} ×{}   {line}",
                if n > 0 { "Actuelle" } else { "Copie" },
                n.abs()
            ));
        }
    }
    if out.len() == 1 {
        out.push("Aucun écart entre les lignes visibles.".into())
    }
    out.join("\r\n\r\n")
}
pub fn dashboard(view: &View) -> String {
    let mut counts = BTreeMap::new();
    for row in &view.rows {
        if !row.first().is_some_and(|s| s.starts_with('#')) {
            continue;
        }
        let label = row
            .iter()
            .find_map(|s| {
                s.split_once(" • ")
                    .filter(|(k, _)| {
                        matches!(k.to_lowercase().as_str(), "statut" | "status" | "état")
                    })
                    .map(|(_, v)| v)
            })
            .unwrap_or("Non renseigné");
        *counts.entry(label).or_insert(0usize) += 1;
    }
    let mut text = format!(
        "Répartition par statut • page courante\r\n{} tickets\r\n",
        counts.values().sum::<usize>()
    );
    for (name, n) in counts {
        text.push_str(&format!("\r\n{n:>4}   {name}"))
    }
    text
}
#[cfg(test)]
mod tests {
    #[test]
    fn handover_reference_631_excludes_drafts_and_saved_content() {
        use super::{Copy, passation};
        let j: serde_json::Value =
            serde_json::from_str(include_str!("../../parity/handover.json")).unwrap();
        for row in j["rows"].as_array().unwrap() {
            let value = |k: &str| row[k].as_str().unwrap();
            let id = value("Id").parse().unwrap();
            let c = Copy {
                title: value("Title").into(),
                text: "COPIE_FICTIVE".into(),
                note: value("Notes").into(),
                pinned: true,
                queue: Some(1),
                draft: value("FollowupDraft").into(),
                tasks: vec![],
                reminder: (id == 44).then(|| crate::schedule::parse("2026-10-26 10:30").unwrap()),
                modified: 0,
                tab: None,
            };
            assert_eq!(passation(id, value("Url"), &c), value("expected"));
        }
    }
    #[test]
    fn draft_reference_631_limits_line_breaks_and_erasure() {
        let j: serde_json::Value =
            serde_json::from_str(include_str!("../../parity/handover.json")).unwrap();
        for row in j["drafts"].as_array().unwrap() {
            let i = row["i"].as_u64().unwrap() as usize;
            let input = match i {
                6 => "x".repeat(20000),
                7 => "x".repeat(20001),
                8 => "😀".repeat(10000),
                9 => "😀".repeat(10001),
                _ => j["samples"][i].as_str().unwrap().to_string(),
            };
            let actual = super::draft_text(&input).ok();
            assert_eq!(actual.is_some(), row["accepted"], "{i}");
            assert_eq!(
                serde_json::json!(actual.as_ref().map(|s| s.encode_utf16().count())),
                row["size"]
            );
            if i < 6 {
                assert_eq!(serde_json::json!(actual), row["content"])
            }
        }
    }
    #[test]
    fn dpapi_corruption_is_not_a_blank_workspace() {
        let plain = b"synthetic note under windows";
        let mut cipher = super::protect(plain, true).unwrap();
        assert!(!cipher.windows(plain.len()).any(|x| x == plain));
        assert_eq!(super::protect(&cipher, false).unwrap(), plain);
        let mid = cipher.len() / 2;
        cipher[mid] ^= 1;
        assert!(super::protect(&cipher, false).is_err());
    }
}

#[cfg(test)]
mod maintenance_tests {
    use super::*;
    use Maintenance::*;
    #[test]
    fn private_restore_requires_current_rights_and_verified_snapshot() {
        let dir = std::env::temp_dir().join(format!("glpi-local-{}", team::guid().unwrap()));
        let site = "https://a.invalid/";
        let locked = open(&dir, site).unwrap();
        let db = BTreeMap::from([(
            42,
            Copy {
                title: "titre".into(),
                note: "note privée".into(),
                text: "synthétique".into(),
                draft: "brouillon".into(),
                tasks: vec![],
                pinned: true,
                queue: Some(3),
                reminder: Some(12),
                modified: 1,
                tab: None,
            },
        )]);
        persist(&locked.path, &db).unwrap();
        let folder = locked.path.with_extension("archives");
        assert!(open(&dir, site).is_err());
        drop(locked);
        let admin = || Role::Admin;
        let ok = |_: &str| Ok(());
        assert!(administer(&dir, site, Reset, || Role::Tech, ok).is_err());
        assert!(administer(&dir, site, Reset, admin, |_| Err("annulé")).is_err());
        let allowed = std::cell::Cell::new(true);
        assert!(
            administer(
                &dir,
                site,
                Reset,
                || if allowed.get() { admin() } else { Role::Tech },
                |_| {
                    allowed.set(false);
                    Ok(())
                }
            )
            .is_err()
        );
        assert!(!folder.exists());
        assert!(open(&dir, site).unwrap().db == db);
        let result = administer(&dir, site, Reset, admin, ok).unwrap();
        let name = result.split_whitespace().last().unwrap();
        assert!(open(&dir, site).unwrap().db.is_empty());
        assert!(
            administer(&dir, site, Inspect, admin, ok)
                .unwrap()
                .contains(name)
        );
        let other = "https://b.invalid/";
        let snapshot = folder.join(name);
        let dest = open(&dir, other).unwrap().path.with_extension("archives");
        team::make_local(&dest).unwrap();
        std::fs::copy(&snapshot, dest.join(name)).unwrap();
        assert!(administer(&dir, other, Restore(name), admin, ok).is_err());
        assert!(administer(&dir, site, Restore("../bad.bak"), admin, ok).is_err());
        administer(&dir, site, Restore(name), admin, ok).unwrap();
        assert!(open(&dir, site).unwrap().db == db);
        let mut bytes = std::fs::read(&snapshot).unwrap();
        assert!(!String::from_utf8_lossy(&bytes).contains("brouillon"));
        bytes[40] ^= 1;
        std::fs::write(&snapshot, bytes).unwrap();
        assert!(administer(&dir, site, Restore(name), admin, ok).is_err());
        assert!(open(&dir, site).unwrap().db == db);
        std::fs::remove_dir_all(dir).unwrap()
    }
}
