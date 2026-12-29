//! Independent, offline verifier for the original UI and native desktop checks.
//! Takes a report directory, a run name and the cargo --nocapture transcript.
//! Emit operation names and counters only. Never copy a message or input text.
use std::{collections::BTreeMap, fs, path::Path};
const OPS: &str = include_str!("../../rust/parity/operations.txt");
const REQUIRED: [&str; 5] = [
    "relais.agent.status",
    "relais.generation.status",
    "relais.documents.status",
    "relais.memory.list",
    "relais.kbza.status",
];
type Check<T> = Result<T, String>;
#[derive(Default, Debug)]
struct Seen {
    visible: [bool; 5],
    ok: [u32; 2],
    failed: [u32; 2],
}
type Table = BTreeMap<String, Seen>;
fn read(file: &Path) -> Check<String> {
    let b = fs::read(file).map_err(|_| {
        format!(
            "missing {}",
            file.file_name().unwrap_or_default().to_string_lossy()
        )
    })?;
    String::from_utf8(b)
        .map(|s| s.trim_start_matches('\u{feff}').to_owned())
        .map_err(|_| "not UTF-8".into())
}
fn routes(data: &str) -> Check<Table> {
    let mut out = Table::new();
    for line in data.lines().filter_map(|s| s.strip_prefix("ROUTE\t")) {
        let mut row = line.split('\t');
        let name = row.next().ok_or("no operation")?;
        let mut flags = [false; 5];
        for flag in &mut flags {
            *flag = match row.next() {
                Some("0") => false,
                Some("1") => true,
                _ => return Err("invalid registration flag".into()),
            };
        }
        if row.next().is_some()
            || !flags[0] && flags[1..].contains(&true)
            || flags[1] && flags[2..].contains(&true)
            || out
                .insert(
                    name.into(),
                    Seen {
                        visible: flags,
                        ..Seen::default()
                    },
                )
                .is_some()
        {
            return Err("invalid or duplicate registration".into());
        }
    }
    if out.len() != 537 || OPS.lines().count() != 537 || OPS.lines().any(|op| !out.contains_key(op))
    {
        return Err("incomplete registry".into());
    }
    Ok(out)
}
fn children(data: &str, ai: bool) -> Check<()> {
    let names: Vec<_> = data
        .lines()
        .map(|s| s.trim().to_ascii_lowercase())
        .collect();
    if !names.iter().any(|s| s == "msedgewebview2.exe")
        || names.iter().any(|s| s == "llama-completion.exe") != ai
        || names
            .iter()
            .any(|s| matches!(s.as_str(), "node.exe" | "playwright.exe" | "dotnet.exe"))
    {
        return Err("unexpected observed process list".into());
    }
    Ok(())
}
fn require(data: &str, line: &str) -> Check<()> {
    if data.lines().any(|s| s == line) {
        Ok(())
    } else {
        Err(format!("missing evidence: {line}"))
    }
}
fn gui(log: &str, rows: &mut Table, ai: bool) -> Check<()> {
    for marker in [
        "original home navigation counters icon CSS ready ok",
        "original model catalogue 13 cards ok",
        "original requester single instruction ok",
        "original new conversation cleared requester warning no previous question ok",
        "original requester fallback preserves warning no send ok",
        "original exercise exit restored empty source ok",
    ] {
        require(log, marker)?
    }
    require(
        log,
        &format!("original assistant local response displayed model {ai} ok"),
    )?;
    let index = usize::from(ai);
    for message in log.lines().filter_map(|s| s.strip_prefix("gui ")) {
        let (name, result) = message.split_once(' ').ok_or("bad event format")?;
        let row = rows.get_mut(name).ok_or("unknown operation")?;
        if result == "ok" {
            if !row.visible[0] {
                return Err(format!("unregistered success: {name}"));
            }
            row.ok[index] += 1
        } else {
            row.failed[index] += 1
        }
    }
    for op in REQUIRED {
        if rows[op].ok[index] == 0 || rows[op].failed[index] != 0 {
            return Err(format!("missing or failed assistant status: {op}"));
        }
    }
    Ok(())
}
fn verify(root: &Path, run: &str, trace: &Path) -> Check<()> {
    if run.is_empty() || !run.bytes().all(|c| c.is_ascii_alphanumeric() || c == b'-') {
        return Err("invalid run name".into());
    }
    let mut rows = routes(&read(trace)?)?;
    for ai in [false, true] {
        for original in [true, false] {
            let name = format!(
                "window-{run}{}{}",
                if original { "-gui" } else { "" },
                if ai { "-ai" } else { "" }
            );
            let dir = root.join(&name);
            let log = read(&dir.join("portal-check.txt"))?;
            if log.lines().last() != Some("PASS")
                || read(&dir.join("desktop-cleanup.txt"))?.trim() != "Temporary check removed"
            {
                return Err(format!("unfinished check: {name}"));
            }
            children(&read(&dir.join("children.txt"))?, ai)?;
            if original {
                gui(&log, &mut rows, ai)?;
                for picture in ["accueil.png", "modeles.png", "assistant.png"] {
                    if !fs::metadata(dir.join(picture)).is_ok_and(|m| m.is_file() && m.len() > 0) {
                        return Err("missing UI capture".into());
                    }
                }
            } else {
                require(&log, "power warm verified demo refused resume no POST ok")?;
                if ai {
                    require(&log, "local generation and source ok")?;
                    require(
                        &log,
                        "local guide generation and verified original no POST ok",
                    )?
                }
            }
        }
    }
    println!(
        "operation\tregistered\tinternal\trequester\ttech\tadmin\tok\tok_ai\terrors\terrors_ai"
    );
    for name in OPS.lines() {
        let r = &rows[name];
        let flags = r.visible.map(|v| if v { "1" } else { "0" }).join("\t");
        println!(
            "{name}\t{flags}\t{}\t{}\t{}\t{}",
            r.ok[0], r.ok[1], r.failed[0], r.failed[1]
        );
    }
    Ok(())
}
fn main() -> Result<(), String> {
    let args = std::env::args().skip(1).collect::<Vec<_>>();
    let [base, name, trace] = args.as_slice() else {
        return Err("expected directory, run and route log".into());
    };
    verify(Path::new(base), name, Path::new(trace))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn registration_is_exact() {
        let rows = OPS
            .lines()
            .map(|op| format!("ROUTE\t{op}\t1\t0\t0\t1\t1\n"))
            .collect::<String>();
        assert!(routes(&rows).is_ok());
        assert!(routes(&rows.replacen("\t1\t0", "\t0\t0", 1)).is_err());
        assert!(routes(&rows.replacen("ROUTE", "OTHER", 1)).is_err());
        assert!(routes(&format!("{rows}{rows}")).is_err());
    }
    #[test]
    fn observed_processes_match_the_requested_run() {
        let names = "msedgewebview2.exe\r\nllama-completion.exe\r\n";
        assert!(children(names, true).is_ok());
        assert!(children(names, false).is_err());
        for bad in ["DoTNet.exe", "NODE.EXE", "playwright.exe"] {
            assert!(children(&format!("{names}{bad}"), true).is_err())
        }
    }
}
