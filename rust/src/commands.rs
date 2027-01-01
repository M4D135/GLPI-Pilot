//! Unix filter over an explicit projection. No profile, filesystem or network access.
use glpi_pilot::console::{COMMANDS, Command, HELP, Origin, Snapshot, Status, Trace};
use serde_json::json;
use std::io::{self, BufRead, IsTerminal, Read, Write};
use std::process::ExitCode;

const USAGE: &str = "glpi-pilot [--log] COMMAND\nglpi-pilot [--log] session\nglpi-pilot commands\nglpi-pilot desk (une action JSON par ligne, hors connexion)\nEnvoyez un relevé JSON sur la première ligne de l’entrée standard. En session, continuez avec une commande par ligne. Quittez avec exit ou la fin du flux.";
pub fn accepts(args: &[std::ffi::OsString]) -> bool {
    args.is_empty()
        || args.first().and_then(|a| a.to_str()).is_some_and(|s| {
            matches!(
                s,
                "desk"
                    | "help"
                    | "--help"
                    | "-h"
                    | "commands"
                    | "--log"
                    | "session"
                    | "ticket"
                    | "tickets"
                    | "inventory"
                    | "workspace"
            ) || s.contains('.')
        })
}
fn line(input: &mut impl BufRead, limit: u64) -> Result<Option<String>, u8> {
    let mut buffer = String::new();
    let n = input
        .take(limit + 1)
        .read_line(&mut buffer)
        .map_err(|_| 2u8)?;
    if n == 0 {
        return Ok(None);
    }
    if n as u64 > limit {
        return Err(2);
    }
    Ok(Some(buffer.trim_end_matches(['\n', '\r']).to_owned()))
}
fn run(argv: Vec<std::ffi::OsString>) -> Result<(), u8> {
    let Some(mut args) = argv
        .into_iter()
        .map(|a| a.into_string().ok())
        .collect::<Option<Vec<_>>>()
    else {
        return Err(2);
    };
    let logging = args.first().is_some_and(|s| s == "--log");
    if logging {
        args.remove(0);
    }
    let command = args.join(" ");
    let mut out = io::stdout().lock();
    let mut emit = |s: &str| {
        writeln!(out, "{s}")
            .and_then(|_| out.flush())
            .map_err(|_| 1u8)
    };
    let mut input = io::stdin().lock();
    if command == "desk" {
        let mut desk = glpi_pilot::desk::Desk::default();
        let mut id = 0;
        while let Some(text) = line(&mut input, 1024)? {
            id += 1;
            let trace = Trace::new(1, id, "pilot.desktop", Origin::Cli);
            if logging {
                eprintln!("{}", trace.line());
            }
            let next = serde_json::from_str(&text)
                .ok()
                .and_then(|v| desk.execute(1, v).ok());
            if logging {
                eprintln!(
                    "{}",
                    trace
                        .finish(if next.is_some() {
                            Status::Ok
                        } else {
                            Status::Denied
                        })
                        .line()
                )
            }
            emit(&next.ok_or(2u8)?.to_string())?
        }
        return Ok(());
    }
    let session = command == "session";
    match command.as_str(){
        "help"|"--help"|"-h"|""=>return emit(&format!("{USAGE}\n{HELP}")),
        "commands"=>return emit(&json!(COMMANDS.iter().map(|(name,description)|json!({"name":name,"description":description,"effect":"read","params":Command::params(name)})).collect::<Vec<_>>()).to_string()),
        _ if !session&&Command::parse(&command).is_none()=>{
            if logging{eprintln!("{}",Trace::new(0,0,"unknown",Origin::Cli).finish(Status::Denied).line());}
            return Err(2)
        }
        _=>()
    }
    if input.is_terminal() {
        eprintln!("Relevé JSON attendu sur une ligne. Aucun accès à votre session GLPI.")
    }
    let raw = line(&mut input, 16384)?.ok_or(2u8)?;
    let snapshot: Snapshot = serde_json::from_str(&raw).map_err(|_| 2u8)?;
    if !snapshot.valid() {
        return Err(2);
    }
    let mut denied = false;
    for id in 1u64.. {
        let text = if session {
            let Some(line) = line(&mut input, 130)? else {
                break;
            };
            if line == "exit" {
                break;
            }
            if line == "help" {
                emit(&json!(HELP).to_string())?;
                continue;
            }
            line
        } else {
            command.clone()
        };
        let cmd = Command::parse(&text);
        let trace = Trace::new(
            snapshot.revision,
            id,
            cmd.as_ref().map_or("unknown", Command::name),
            Origin::Cli,
        );
        if logging {
            eprintln!("{}", trace.line());
        }
        let result = cmd.and_then(|c| snapshot.execute(c));
        if logging {
            eprintln!(
                "{}",
                trace
                    .finish(if result.is_some() {
                        Status::Ok
                    } else {
                        Status::Denied
                    })
                    .line()
            )
        }
        match result {
            Some(data) => emit(&data.to_string())?,
            None if session => {
                denied = true;
                emit(r#"{"error":"denied"}"#)?
            }
            None => return Err(3),
        }
        if !session {
            break;
        }
    }
    if denied { Err(3) } else { Ok(()) }
}
pub fn entry(args: Vec<std::ffi::OsString>) -> ExitCode {
    match run(args) {
        Ok(()) => ExitCode::SUCCESS,
        Err(n) => {
            eprintln!(
                "{}",
                match n {
                    2 => "Commande ou relevé invalide. Consultez glpi-pilot help.",
                    3 => "Lecture refusée pour ce relevé.",
                    _ => "Flux interrompu.",
                }
            );
            ExitCode::from(n)
        }
    }
}
