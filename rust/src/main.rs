//! Offline tools for the migration. No login, live ticket or GLPI write is needed.
#![forbid(unsafe_code)]
use glpi_pilot::{sheets, web};
use std::error::Error;
use std::fs;
use std::io::{self, Read, Write};
use std::path::Path;

fn export_assets(destination: &Path) -> io::Result<()> {
    // Refuse to replace an installation, even when it contains only one old file.
    fs::create_dir(destination)?;
    for name in web::resources() {
        let path = destination.join(name);
        fs::create_dir_all(path.parent().unwrap())?;
        fs::File::create_new(path)?.write_all(web::asset(name).unwrap())?;
    }
    Ok(())
}

fn main() -> Result<(), Box<dyn Error>> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    match args.as_slice() {
        [cmd, dir] if cmd == "export-web" => export_assets(Path::new(dir))?,
        [cmd] if cmd == "search" => {
            let mut query = String::new();
            io::stdin().take(16385).read_to_string(&mut query)?;
            if query.trim().is_empty() || query.len() > 16384 {
                return Err("Question vide ou trop longue".into());
            }
            let results = sheets::suggestions(sheets::all(), query.trim(), None);
            let rows: Vec<_> = results.iter().map(|hit|hit.sheet).collect();
            serde_json::to_writer(io::stdout().lock(), &rows)?;
            println!();
        }
        [cmd] if cmd == "inventory" => {
            let sheets = sheets::all();
            let vectors = sheets::shipped_vectors();
            let loaded = sheets.iter().filter(|item| vectors.get(&item.vector_text).is_some()).count();
            println!("{} ressources WebView2, {} fiches, {loaded} fiches vectorisées, {} opérations de référence",
                web::resources().len(), sheets.len(), include_str!("../parity/operations.txt").lines().count());
            if sheets.len()!=loaded {return Err("Vecteurs incomplets".into());}
        }
        _ => return Err("glpi-pilot inventory | search (question sur l’entrée standard) | export-web NOUVEAU_DOSSIER".into()),
    }
    Ok(())
}
