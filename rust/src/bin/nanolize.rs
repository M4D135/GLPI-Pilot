//! Development only. Nanolize indexes a committed tree outside the checkout.
#![forbid(unsafe_code)]
use rusqlite::{Connection, OpenFlags, OptionalExtension};
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::collections::BTreeMap;
use std::error::Error;
use std::fs::{self, File};
use std::io;
use std::path::{Path, PathBuf};
use std::process::Command;

type Result<T> = std::result::Result<T, Box<dyn Error>>;
const REQUIRED: &[(&str, &str, &str)] = &[
    (
        "src/GlpiPilot/Assistant/LibraryInquiry.cs",
        "csharp",
        "SearchAsync",
    ),
    (
        "src/GlpiPilot/Assistant/AssistantAnswer.cs",
        "csharp",
        "AskAsync",
    ),
    ("src/GlpiPilot/Assistant/AnswerCheck.cs", "csharp", "Read"),
    ("src/GlpiPilot/Runtime/WebBridge.cs", "csharp", "Receive"),
    (
        "tests/AssistantChecks/ContextChecks.cs",
        "csharp",
        "RunAsync",
    ),
    (
        "tests/AssistantChecks/ContextGuideChecks.cs",
        "csharp",
        "RunAsync",
    ),
    (
        "web/js/pages/assistant/page.js",
        "javascript",
        "renderAssistant",
    ),
    ("web/js/pages/assistant/carnet.js", "javascript", "takeBack"),
    (
        "tests/TicketResolutionChecks/assistant-page-ui.cjs",
        "javascript",
        "load",
    ),
    ("rust/src/context.rs", "rust", "fits"),
    ("rust/src/bridge.rs", "rust", "parse_request"),
    ("rust/src/sheets.rs", "rust", "by_words"),
    ("rust/src/web.rs", "rust", "asset"),
    ("rust/src/ticket/asked.rs", "rust", "asked"),
    ("rust/src/collection/pacing.rs", "rust", "before_navigation"),
    ("rust/src/calendar.rs", "rust", "holiday"),
    ("rust/ui/src/words.rs", "rust", "stepped"),
    ("rust/src/lanes/policy.rs", "rust", "lane_of"),
    ("rust/src/ticket/routing.rs", "rust", "assistant_reads"),
    ("rust/src/models.rs", "rust", "shortlist"),
    ("rust/src/desktop.rs", "rust", "authorize"),
    ("rust/src/history.rs", "rust", "intervention"),
    ("rust/src/mcp.rs", "rust", "serve"),
    (
        "web/js/pages/assistant-settings.js",
        "javascript",
        "drawCatalogue",
    ),
];

fn check_index(db: &Connection) -> Result<BTreeMap<String, u64>> {
    let mut files = db.prepare("SELECT language, errors FROM files WHERE path=?1")?;
    let mut nodes =
        db.prepare("SELECT EXISTS(SELECT 1 FROM nodes WHERE file_path=?1 AND name=?2)")?;
    for &(path, lang, symbol) in REQUIRED {
        let row: Option<(String, Option<String>)> = files
            .query_row([path], |row| Ok((row.get(0)?, row.get(1)?)))
            .optional()?;
        let Some((language, errors)) = row else {
            return Err(format!("Fichier non indexé {path}").into());
        };
        if language != lang || !matches!(errors.as_deref(), None | Some("" | "[]")) {
            return Err(format!("Analyse incomplète de {path}").into());
        }
        if !nodes.query_row([path, symbol], |row| row.get::<_, bool>(0))? {
            return Err(format!("Symbole {symbol} absent de {path}").into());
        }
    }
    let mut stats = db.prepare("SELECT language, COUNT(*) FROM files GROUP BY language")?;
    let counts = stats
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
        .collect::<rusqlite::Result<_>>()?;
    Ok(counts)
}

#[derive(Deserialize)]
struct Receipt {
    source: Source,
    status: String,
    db_sha256: String,
}
#[derive(Deserialize)]
struct Source {
    tree: String,
}

fn git(args: &[&str]) -> Result<String> {
    let output = Command::new("git").args(args).output()?;
    if !output.status.success() {
        return Err("Lecture de la copie Git impossible".into());
    }
    Ok(String::from_utf8(output.stdout)?.trim().to_owned())
}

fn run() -> Result<()> {
    std::env::set_current_dir(Path::new(env!("CARGO_MANIFEST_DIR")).parent().unwrap())?;
    if !git(&["status", "--porcelain", "--untracked-files=normal"])?.is_empty() {
        return Err(
            "La copie contient des changements. L’index exige une révision complète.".into(),
        );
    }
    let tree = git(&["rev-parse", "HEAD^{tree}"])?;
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let dir =
        match args.as_slice() {
            [flag, path] if flag == "--receipt" => PathBuf::from(path),
            [state] => {
                let state = std::path::absolute(state)?;
                let output = Command::new("nanolize")
                    .args(["code-index", ".", "--state-root"])
                    .arg(&state)
                    .args(["--allow-execution", "--json"])
                    .output()?;
                if !output.status.success() {
                    return Err("Échec de Nanolize code-index".into());
                }
                let result: serde_json::Value = serde_json::from_slice(&output.stdout)?;
                if result["status"] != "ready" {
                    return Err(format!("Index indisponible ({})", result["reason"]).into());
                }
                state.join("code-index").join(&tree).join("receipt.json")
            }
            _ => return Err(
                "pilot-nanolize DOSSIER_EXTERNE ou pilot-nanolize --receipt CHEMIN_RECEIPT_JSON"
                    .into(),
            ),
        };
    let receipt: Receipt = serde_json::from_slice(&fs::read(&dir)?)?;
    if receipt.status != "ready" || receipt.source.tree != tree {
        return Err("Index périmé ou incomplet".into());
    }
    let file = dir.with_file_name("codegraph.db");
    let mut hash = Sha256::new();
    io::copy(&mut File::open(&file)?, &mut hash)?;
    if format!("{:x}", hash.finalize()) != receipt.db_sha256 {
        return Err("Empreinte de l’index incorrecte".into());
    }
    let db = Connection::open_with_flags(
        file,
        OpenFlags::SQLITE_OPEN_READ_ONLY | OpenFlags::SQLITE_OPEN_NO_MUTEX,
    )?;
    db.execute_batch("PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;")?;
    let counts = check_index(&db)?;
    if git(&["rev-parse", "HEAD^{tree}"])? != tree || !git(&["status", "--porcelain"])?.is_empty() {
        return Err("La copie a changé pendant le contrôle".into());
    }
    println!(
        "Nanolize · {} symboles vérifiés · {counts:?}",
        REQUIRED.len()
    );
    Ok(())
}

fn main() -> Result<()> {
    run()
}

#[cfg(test)]
mod tests {
    use super::*;
    fn fixture() -> Connection {
        let db = Connection::open_in_memory().unwrap();
        db.execute_batch(
            "CREATE TABLE files(path TEXT PRIMARY KEY,language TEXT,errors TEXT);
            CREATE TABLE nodes(file_path TEXT,name TEXT);",
        )
        .unwrap();
        for &(path, lang, symbol) in REQUIRED {
            db.execute("INSERT INTO files VALUES (?1,?2,NULL)", [path, lang])
                .unwrap();
            db.execute("INSERT INTO nodes VALUES (?1,?2)", [path, symbol])
                .unwrap();
        }
        db
    }
    #[test]
    fn checks_all_languages() {
        let counts = check_index(&fixture()).unwrap();
        for lang in ["csharp", "rust", "javascript"] {
            assert!(counts[lang] > 0);
        }
    }
    #[test]
    fn rejects_missing_file() {
        let db = fixture();
        db.execute("DELETE FROM files WHERE path=?1", [REQUIRED[0].0])
            .unwrap();
        assert!(check_index(&db).is_err());
    }
    #[test]
    fn rejects_parse_error() {
        let db = fixture();
        db.execute(
            "UPDATE files SET errors='[1]' WHERE path=?1",
            [REQUIRED[0].0],
        )
        .unwrap();
        assert!(check_index(&db).is_err());
    }
    #[test]
    fn symbol_in_another_file_does_not_count() {
        let db = fixture();
        db.execute(
            "UPDATE nodes SET file_path=?1 WHERE file_path=?2",
            [REQUIRED[1].0, REQUIRED[0].0],
        )
        .unwrap();
        assert!(check_index(&db).is_err());
    }
}
