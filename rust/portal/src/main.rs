#![cfg_attr(all(windows, not(test)), windows_subsystem = "windows")]

#[cfg(windows)]
mod browser;
#[cfg(windows)]
mod fixture;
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
