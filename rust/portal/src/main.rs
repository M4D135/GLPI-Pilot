#![cfg_attr(all(windows, not(test)), windows_subsystem = "windows")]

#[cfg(windows)]
mod assistant;
#[cfg(windows)]
mod atlas;
#[cfg(windows)]
mod cartography;
#[cfg(windows)]
mod central;
#[cfg(windows)]
mod desk;
#[cfg(windows)]
mod document;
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
#[cfg(windows)]
mod browser;
#[cfg(any(windows, test))]
mod conversations;
#[cfg(windows)]
mod fixture;
#[cfg(any(windows, test))]
mod harvest;
#[cfg(windows)]
mod journal;
#[cfg(windows)]
mod policy;
#[cfg(any(windows, test))]
mod read;
#[cfg(any(windows, test))]
mod site;
#[cfg(windows)]
mod transfer;
#[cfg(windows)]
mod ui;

#[cfg(windows)]
fn main() -> std::process::ExitCode {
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
