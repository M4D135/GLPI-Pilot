#![cfg_attr(all(windows, not(test)), windows_subsystem = "windows")]

#[cfg(any(windows, test))]
mod assistant;
#[cfg(windows)]
mod atlas;
#[cfg(windows)]
mod cartography;
#[cfg(windows)]
mod central;
#[cfg(windows)]
mod codec;
#[cfg(windows)]
mod desk;
#[cfg(windows)]
mod document;
#[cfg(windows)]
mod files;
#[cfg(windows)]
mod guides;
#[cfg(windows)]
mod ical;
#[cfg(windows)]
mod library;
#[cfg(windows)]
mod ocr;
#[cfg(windows)]
#[path = "../../src/bin/native/process.rs"]
mod process;
#[cfg(windows)]
mod schedule;
#[cfg(windows)]
mod team;
#[cfg(windows)]
mod workspace;
#[cfg(windows)]
use ui::wide;
#[cfg(windows)]
mod actions;
#[cfg(any(windows, test))]
mod analysis;
#[cfg(any(windows, test))]
mod analytics;
#[cfg(any(windows, test))]
mod boards;
#[cfg(windows)]
mod browser;
#[cfg(any(windows, test))]
mod conversations;
#[cfg(windows)]
mod creation;
#[cfg(windows)]
mod fixture;
#[cfg(any(windows, test))]
mod guidance;
#[cfg(any(windows, test))]
mod harness;
#[cfg(any(windows, test))]
mod harvest;
#[cfg(any(windows, test))]
mod history;
#[cfg(windows)]
mod journal;
#[cfg(windows)]
mod policy;
#[cfg(any(windows, test))]
mod queries;
#[cfg(any(windows, test))]
mod read;
#[cfg(any(windows, test))]
mod signals;
#[cfg(any(windows, test))]
mod site;
#[cfg(windows)]
mod transfer;
#[cfg(windows)]
mod ui;
#[cfg(any(windows, test))]
mod update;
#[cfg(any(windows, test))]
mod vocabulary;

#[cfg(any(windows, test))]
fn hash(s: impl AsRef<[u8]>) -> String {
    use sha2::{Digest, Sha256};
    format!("{:x}", Sha256::digest(s.as_ref()))
}

#[cfg(windows)]
fn main() -> std::process::ExitCode {
    if std::env::args_os()
        .nth(1)
        .is_some_and(|a| a == ui::bge::FLAG)
    {
        return if ui::bge::child().is_ok() {
            std::process::ExitCode::SUCCESS
        } else {
            std::process::ExitCode::FAILURE
        };
    }
    match ui::run() {
        Ok(()) => std::process::ExitCode::SUCCESS,
        Err(_) => std::process::ExitCode::FAILURE,
    }
}
#[cfg(not(windows))]
fn main() -> std::process::ExitCode {
    eprintln!("Ce client nécessite Windows avec WebView2.");
    std::process::ExitCode::FAILURE
}
