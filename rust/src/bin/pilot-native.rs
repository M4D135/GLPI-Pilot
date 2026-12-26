//! Windows front end for the offline assistant. Unsafe calls are confined to this binary.
#![cfg_attr(all(windows, not(test)), windows_subsystem = "windows")]
#![deny(unsafe_op_in_unsafe_fn)]

#[cfg(windows)]
#[path = "native/process.rs"]
mod process;
#[cfg(windows)]
#[path = "native/window.rs"]
mod window;

#[cfg(windows)]
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}

#[cfg(windows)]
fn main() -> std::process::ExitCode {
    if window::run().is_ok() {
        std::process::ExitCode::SUCCESS
    } else {
        std::process::ExitCode::FAILURE
    }
}

#[cfg(not(windows))]
fn main() -> std::process::ExitCode {
    eprintln!("La fenêtre Relais nécessite Windows.");
    std::process::ExitCode::FAILURE
}
