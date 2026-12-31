//! Inspect the shipping cache on a worker. A package digest is an integrity
//! check, never a permission to see another entity's tickets. Only titles
//! already visible and unchanged in a verified collection can be reused here.
use super::relais::sqlite::Db;
use super::{IO, Result, Role, hash, require};
#[cfg(test)]
use crate::team;
use crate::{document::Seed, transfer::pin};
use chrono::{DateTime, Utc};
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeMap,
    fs::File,
    io::Read,
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Path, PathBuf},
};
const BAD_HASH: &str = "Empreinte de cache incorrecte.";
const NOT_SEALED: &str = "Le cache de diffusion n’est pas fermé.";
const BAD_SCHEMA: &str = "Schéma de cache de diffusion incorrect.";
const BAD_PACK: &str = "Le cache de diffusion est incohérent.";
const BAD_PASSAGES: &str = "Métadonnées des passages BGE invalides.";
const MISSING_PASSAGE_MODEL: &str = "Le modèle des passages BGE manque dans le cache.";
const BAD_PASSAGE_SCHEMA: &str = "Le schéma ou le nombre de passages BGE du cache est incohérent.";
const BAD_DATE: &str = "Date du cache invalide.";
#[derive(Clone, Debug, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase")]
struct HistoryPackInfo {
    #[serde(alias = "Format")]
    format: i64,
    #[serde(alias = "Installation")]
    installation: String,
    #[serde(alias = "Scope")]
    scope: String,
    #[serde(alias = "Titles")]
    titles: i64,
    #[serde(alias = "Bodies")]
    bodies: i64,
    #[serde(alias = "Total", default)]
    total: Option<i64>,
    #[serde(alias = "Full", default)]
    full: Option<String>,
    #[serde(alias = "Scan", default)]
    scan: Option<String>,
    #[serde(alias = "Watermark", default)]
    watermark: Option<String>,
    #[serde(alias = "PassageCount", default)]
    passage_count: i64,
    #[serde(alias = "PassageModel", default)]
    passage_model: String,
}

fn is_sha256_hex(s: &str) -> bool {
    s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit())
}
fn parse_date(s: &str) -> Result<DateTime<Utc>> {
    DateTime::parse_from_rfc3339(s)
        .map(|d| d.with_timezone(&Utc))
        .map_err(|_| BAD_DATE)
}
fn sidecar(path: &Path, suffix: &str) -> PathBuf {
    let mut s = path.as_os_str().to_owned();
    s.push(suffix);
    PathBuf::from(s)
}
fn count_query(db: &Db, sql: &str) -> Result<i64> {
    let rows = db.run(sql, &[])?;
    if rows.len() != 1 || rows[0].len() != 1 {
        return Err(BAD_PACK);
    }
    let Some(text) = rows[0][0].as_deref() else {
        return Err(BAD_PACK);
    };
    text.parse().map_err(|_| BAD_PACK)
}
fn validate_passages(db: &Db, info: &HistoryPackInfo) -> Result<()> {
    if info.passage_model.len() > 200
        || info.passage_model.chars().any(char::is_control)
        || info.passage_count < 0
        || (info.passage_count > 0 && info.bodies == 0)
    {
        return Err(BAD_PASSAGES);
    }
    if info.passage_model.is_empty() {
        if info.passage_count == 0
            && count_query(
                db,
                "SELECT COUNT(*) FROM sqlite_schema WHERE name='pack_passages' COLLATE NOCASE",
            )? == 0
        {
            return Ok(());
        }
        return Err(MISSING_PASSAGE_MODEL);
    }
    if count_query(
        db,
        "SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name='pack_passages' AND sql LIKE 'CREATE TABLE %'",
    )? != 1
        || count_query(
            db,
            "SELECT COUNT(*) FROM pragma_table_xinfo('pack_passages')",
        )? != 3
        || count_query(
            db,
            "SELECT COUNT(*) FROM pragma_table_xinfo('pack_passages') WHERE hidden=0 AND ((name='ticket_key' AND type='TEXT' AND pk=1) OR (name='hash' AND type='TEXT' AND pk=2) OR (name='vector' AND type='BLOB' AND pk=0))",
        )? != 3
        || count_query(db, "SELECT COUNT(*) FROM pack_passages")? != info.passage_count
    {
        return Err(BAD_PASSAGE_SCHEMA);
    }
    Ok(())
}
fn validate_info(
    db: &Db,
    info: &HistoryPackInfo,
    now: DateTime<Utc>,
    capture_limit: usize,
) -> Result<()> {
    if capture_limit == 0 {
        return Err(BAD_PACK);
    }
    let limit = capture_limit as i64;
    if info.format != 1
        || !is_sha256_hex(&info.scope)
        || info.titles <= 0
        || info.titles > limit
        || info.bodies < 0
        || info.bodies > info.titles
        || info.total.is_some_and(|t| t < 0 || t > limit)
    {
        return Err(BAD_PACK);
    }
    for d in [
        info.full.as_deref(),
        info.scan.as_deref(),
        info.watermark.as_deref(),
    ]
    .into_iter()
    .flatten()
    {
        if parse_date(d)? > now {
            return Err(BAD_PACK);
        }
    }
    if count_query(db, "SELECT COUNT(*) FROM pack_info")? != 1
        || count_query(db, "SELECT COUNT(*) FROM pack_titles")? != info.titles
        || count_query(db, "SELECT COUNT(*) FROM pack_bodies")? != info.bodies
    {
        return Err(BAD_PACK);
    }
    validate_passages(db, info)
}

fn sealed(path: &Path) -> Result<()> {
    for suffix in ["-wal", "-shm", "-journal"] {
        if !matches!(sidecar(path,suffix).symlink_metadata(),Err(e) if e.kind()==std::io::ErrorKind::NotFound)
        {
            return Err(NOT_SEALED);
        }
    }
    Ok(())
}
fn input(path: &Path) -> Result<File> {
    let f = File::options()
        .read(true)
        .share_mode(1)
        .custom_flags(0x00200000)
        .open(path)
        .map_err(|_| "Cache de diffusion absent ou indisponible.")?;
    let meta = f.metadata().map_err(|_| IO)?;
    if !meta.is_file() || meta.file_attributes() & 0x400 != 0 {
        return Err(NOT_SEALED);
    }
    Ok(f)
}
pub(crate) struct Offer {
    _pins: Vec<File>,
    path: PathBuf,
    titles: BTreeMap<u64, String>,
}
impl Offer {
    pub(crate) fn titles(&self) -> &BTreeMap<u64, String> {
        &self.titles
    }
    pub(crate) fn read(
        dir: &Path,
        installation: &str,
        role: Role,
        visible: &BTreeMap<u64, String>,
        check: impl Fn() -> Result<()>,
    ) -> Result<Self> {
        require(role, false)?;
        check()?;
        let path = dir.join("history.sqlite");
        let mut pins = pin(dir)?;
        sealed(&path)?;
        let mut digest = input(&dir.join("history.sha256"))?;
        if digest.metadata().map_err(|_| IO)?.len() > 80 {
            return Err(BAD_HASH);
        }
        let mut expected = String::new();
        digest.read_to_string(&mut expected).map_err(|_| BAD_HASH)?;
        let expected = expected.trim();
        if !is_sha256_hex(expected) {
            return Err(BAD_HASH);
        }
        let mut file = input(&path)?;
        let mut hasher = Sha256::new();
        let mut block = vec![0; 256 * 1024];
        loop {
            check()?;
            let n = file.read(&mut block).map_err(|_| IO)?;
            if n == 0 {
                break;
            }
            hasher.update(&block[..n]);
        }
        if !format!("{:x}", hasher.finalize()).eq_ignore_ascii_case(expected) {
            return Err(BAD_HASH);
        }
        pins.extend([digest, file]);
        sealed(&path)?;
        let db = Db::file_readonly(&path)?;
        if count_query(
            &db,
            "SELECT COUNT(*) FROM sqlite_schema WHERE type='table' AND name IN ('pack_info','pack_titles','pack_bodies') AND sql LIKE 'CREATE TABLE %'",
        )? != 3
        {
            return Err(BAD_SCHEMA);
        }
        let rows = db.run(
            "SELECT metadata FROM pack_info WHERE length(CAST(metadata AS BLOB))<16384 LIMIT 2",
            &[],
        )?;
        let [row] = rows.as_slice() else {
            return Err(BAD_PACK);
        };
        let info: HistoryPackInfo =
            serde_json::from_str(row[0].as_deref().ok_or(BAD_PACK)?).map_err(|_| BAD_PACK)?;
        if info.installation != installation {
            return Err("Le cache correspond à une autre installation GLPI.");
        }
        validate_info(&db, &info, std::time::SystemTime::now().into(), 1_000_000)?;
        let mut titles = BTreeMap::new();
        let prefix = &hash(installation)[..24];
        for (&id, title) in visible {
            check()?;
            let key = format!("{prefix}:ticket:{id}");
            let rows=db.run("SELECT seed_json FROM pack_titles WHERE ticket_key=?1 AND length(CAST(seed_json AS BLOB)) BETWEEN 1 AND 1048576 LIMIT 2",&[serde_json::Value::String(key.clone())])?;
            if rows.is_empty() {
                continue;
            }
            let [row] = rows.as_slice() else {
                return Err(BAD_PACK);
            };
            let seed: Seed =
                serde_json::from_str(row[0].as_deref().ok_or(BAD_PACK)?).map_err(|_| BAD_PACK)?;
            if crate::document::key(&seed.ticket, installation)? != key {
                return Err(BAD_PACK);
            }
            if seed.title == *title {
                titles.insert(id, seed.title);
            }
        }
        check()?;
        sealed(&path)?;
        Ok(Self {
            _pins: pins,
            path,
            titles,
        })
    }
    pub(crate) fn count(&self) -> usize {
        self.titles().len()
    }
    pub(crate) fn decide(
        self,
        accept: bool,
        check: impl FnOnce() -> Result<()>,
    ) -> Result<BTreeMap<u64, String>> {
        check()?;
        sealed(&self.path)?;
        Ok(if accept { self.titles } else { BTreeMap::new() })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    use std::fs;
    #[test]
    fn sqlite_cache_matches_631_and_never_extends_visibility() {
        let fixtures: Vec<Value> =
            serde_json::from_str(include_str!("../../../parity/history-cache.json")).unwrap();
        let dir = std::env::temp_dir().join(format!("glpi-read-{}", team::guid().unwrap()));
        fs::create_dir(&dir).unwrap();
        let path = dir.join("history.sqlite");
        for case in fixtures {
            let db = Db::memory().unwrap();
            for statement in case["statements"].as_array().unwrap() {
                db.run(statement.as_str().unwrap(), &[]).unwrap();
            }
            for _ in 0..if case["kind"] == "duplicate" { 2 } else { 1 } {
                db.run(
                    "INSERT INTO pack_info VALUES(?1)",
                    &[case["metadata"].clone()],
                )
                .unwrap();
            }
            if case["kind"] != "missing" {
                db.run(
                    "INSERT INTO pack_titles VALUES(?1,?2,'a',0,NULL)",
                    &[case["key"].clone(), case["row"].clone()],
                )
                .unwrap();
            }
            db.image(|b| {
                fs::write(&path, b).unwrap();
                fs::write(dir.join("history.sha256"), hash(b)).unwrap();
                Ok(())
            })
            .unwrap();
            let visible = BTreeMap::from([(7, "Papier coincé".into()), (8, "Autre".into())]);
            let open = |r, site: &str, items: &BTreeMap<u64, String>| {
                Offer::read(&dir, site, r, items, || Ok(()))
            };
            let site = "https://glpi.invalid";
            let load = || open(Role::Tech, site, &visible);
            let result = load();
            assert_eq!(
                json!(result.is_ok()),
                case["accepted"],
                "{} {:?}",
                case["kind"],
                result.as_ref().err()
            );
            if let Ok(offer) = result {
                assert!(fs::write(&path, "changed").is_err());
                assert_eq!(
                    offer.decide(true, || Ok(())).unwrap(),
                    BTreeMap::from([(7, "Papier coincé".into())])
                );
                assert_eq!(
                    open(Role::Tech, site, &BTreeMap::from([(7, "new".into())]))
                        .unwrap()
                        .count(),
                    0
                );
                assert!(open(Role::User, site, &visible).is_err());
                assert!(open(Role::Tech, "https://other.invalid", &visible).is_err());
                assert!(load().unwrap().decide(true, || Err(IO)).is_err());
                assert!(load().unwrap().decide(false, || Ok(())).unwrap().is_empty());
                let offer = load().unwrap();
                fs::write(sidecar(&path, "-wal"), "").unwrap();
                assert!(offer.decide(true, || Ok(())).is_err());
                assert!(load().is_err());
                fs::remove_file(sidecar(&path, "-wal")).unwrap();
                fs::write(dir.join("history.sha256"), "b".repeat(64)).unwrap();
                assert!(load().is_err());
            }
        }
        fs::remove_dir_all(dir).unwrap()
    }
}
