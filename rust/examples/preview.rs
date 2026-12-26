//! Build an isolated test copy. Replace only the four functions being migrated.
//! The regular export, actual CSP and installed Windows resources stay unchanged.
#![forbid(unsafe_code)]
use glpi_pilot::web;
use std::error::Error;
use std::path::Path;

const MODULE: &str = "js/pages/assistant/mots.js";
const BINDINGS: &str = include_str!("../ui/bindings.js");

fn preview(wasm: &[u8]) -> Result<String, Box<dyn Error>> {
    if !wasm.starts_with(b"\0asm\x01\0\0\0") || wasm.len() > 1024 * 1024 {
        return Err("Module WebAssembly de test invalide".into());
    }
    let source = std::str::from_utf8(web::asset(MODULE).ok_or("Module d’affichage absent")?)?;
    let (start, rest) = source
        .split_once("export const seconds =")
        .ok_or("seconds absent")?;
    let (_, dates) = rest
        .split_once("export function shortDate")
        .ok_or("shortDate absent")?;
    let (dates, rest) = dates
        .split_once("/** « 9 tickets lus")
        .ok_or("workLine absent")?;
    let (_, times) = rest
        .split_once("export function timesLine")
        .ok_or("timesLine absent")?;
    let (times, end) = times
        .split_once("/** French spacing")
        .ok_or("spaced absent")?;
    if !end.contains("export function stepped(")
        || end.matches("export ").count() != 2
        || !rest.contains("export function workLine(")
    {
        return Err("Structure du module d’affichage modifiée".into());
    }
    // A module-local instance, no URL or remote code. Instantiate asynchronously on the UI thread.
    Ok(format!(
        "{start}export function shortDate{dates}export function timesLine{times}\n\
        const {{ instance: {{ exports: ui }} }} = await WebAssembly.instantiate(new Uint8Array({wasm:?}));\n{BINDINGS}"
    ))
}

fn main() -> Result<(), Box<dyn Error>> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    let [module, dir] = args.as_slice() else {
        return Err("preview MODULE_WASM DOSSIER_NEUF".into());
    };
    let candidate = preview(&std::fs::read(module)?)?;
    web::export_assets(Path::new(dir), Some((MODULE, candidate.as_bytes())))?;
    Ok(())
}
