//! Offline tools for the migration. No login, live ticket or GLPI write is needed.
#![forbid(unsafe_code)]
mod commands;
use glpi_pilot::{models, sheets, web};
use serde_json::json;
use std::error::Error;
use std::ffi::OsString;
use std::io::{self, Read};
use std::path::Path;

fn model_report(args: &[OsString]) -> Result<(), Box<dyn Error>> {
    let [total, available, loaded @ ..] = args else {
        return Err("Indiquez la mémoire totale et la mémoire libre en octets.".into());
    };
    let memory = models::Memory {
        total: total.to_str().ok_or("Mémoire totale illisible")?.parse()?,
        available: available
            .to_str()
            .ok_or("Mémoire libre illisible")?
            .parse()?,
    };
    if memory.available > memory.total {
        return Err("La mémoire libre dépasse la mémoire totale.".into());
    }
    let (loaded, local) = match loaded {
        [rest @ .., flag, directory] if flag == "--relais" => (
            rest,
            Some(models::weights::installation(Path::new(directory))?),
        ),
        _ => (loaded, None),
    };
    let adjusted = match loaded {
        [] => memory,
        [id] => memory
            .without(id.to_str().ok_or("Identifiant illisible")?)
            .ok_or("Modèle chargé inconnu")?,
        _ => return Err("Un seul modèle chargé est attendu.".into()),
    };
    let mut options = adjusted.catalogue();
    if let Some(state) = &local {
        state.apply_issues(&mut options);
    }
    let selection = models::shortlist(&options);
    let rows: Vec<_> = options
        .iter()
        .map(|model| {
            json!({
                "id":model.id, "memoryBytes":models::memory_need(&model.id),
                "fit":model.fit, "memoryShort":model.memory_short,
                "recommended":model.recommended, "trial":model.trial
            })
        })
        .collect();
    let mut output = json!({
        "totalBytes":memory.total, "availableBytes":memory.available,
        "adjustedAvailableBytes":adjusted.available, "shortlist":selection, "models":rows
    });
    if let Some(state) = local {
        output["local"] = serde_json::to_value(state)?;
    }
    serde_json::to_writer(io::stdout().lock(), &output)?;
    println!();
    Ok(())
}

fn main() -> Result<std::process::ExitCode, Box<dyn Error>> {
    let args: Vec<_> = std::env::args_os().skip(1).collect();
    match args.as_slice() {
        [cmd, model, dir, flags @ ..] if cmd == "weights" => {
            let full = match flags {
                [] => false,
                [flag] if flag == "--sha256" => true,
                _ => return Err("Option attendue : --sha256".into()),
            };
            let report = models::weights::inspect(model.to_str().ok_or("Modèle illisible")?, Path::new(dir), full)?;
            serde_json::to_writer_pretty(io::stdout().lock(), &report)?;
            println!();
            if !report.valid_structure {
                return Err("Poids incomplets ou invalides.".into());
            }
        }
        [cmd] if cmd == "engine-plan" => {
            let mut input = Vec::new();
            io::stdin().take(4097).read_to_end(&mut input)?;
            if input.len() > 4096 {
                return Err("Configuration du moteur trop longue.".into());
            }
            let plan: models::engine::Plan = serde_json::from_slice(&input)
                .map_err(|_| "Configuration du moteur invalide.")?;
            let argv = plan.arguments("modèle local.gguf", "Consigne de test", "entrée.txt")?;
            serde_json::to_writer_pretty(io::stdout().lock(), &argv)?;
            println!();
        }
        [cmd, total] if cmd == "engine-measure" => {
            let total = total.to_str().ok_or("Durée illisible")?.parse::<f64>()?;
            let numbers = models::engine::measure(io::stdin().lock(), total)?;
            serde_json::to_writer_pretty(io::stdout().lock(), &numbers)?;
            println!();
        }
        [cmd, rest @ ..] if cmd == "models" => model_report(rest)?,
        [cmd, id, mode, depth, temperature @ ..] if cmd == "profile" => {
            let temperature = match temperature {
                [] => None,
                [value] => Some(value.to_str().ok_or("Température illisible")?.parse()?),
                _ => return Err("Une seule température est attendue.".into()),
            };
            let depth = depth.to_str().ok_or("Profondeur illisible")?;
            let settings = models::generation::resolve(
                id.to_str().ok_or("Modèle illisible")?,
                mode.to_str().ok_or("Mode illisible")?, temperature, depth,
            )?;
            serde_json::to_writer_pretty(io::stdout().lock(), &settings)?;
            println!();
        }
        [cmd, dir] if cmd == "export-web" => web::export_assets(Path::new(dir), None)?,
        [cmd, client] if cmd == "config" => {
            let client = client.to_str().ok_or("Nom de client illisible")?;
            let config = glpi_pilot::mcp::descriptor(client, &std::env::current_exe()?)
                .ok_or("Choisissez opencode, opencode-v1 ou noca")?;
            serde_json::to_writer_pretty(io::stdout().lock(), &config)?;
            println!();
        }
        [cmd] if cmd == "mcp" => glpi_pilot::mcp::serve(io::stdin().lock(), io::stdout().lock())?,
        [cmd] if cmd == "search" => {
            let mut query = String::new();
            io::stdin().take(16385).read_to_string(&mut query)?;
            if query.trim().is_empty() || query.len() > 16384 {
                return Err("Question vide ou trop longue".into());
            }
            let results = sheets::suggestions(sheets::all(), query.trim(), None);
            let rows: Vec<_> = results.iter().map(|hit| hit.sheet).collect();
            serde_json::to_writer(io::stdout().lock(), &rows)?;
            println!();
        }
        [cmd] if cmd == "inventory" => {
            let sheets = sheets::all();
            let vectors = sheets::shipped_vectors();
            let loaded = sheets.iter().filter(|item| vectors.get(&item.vector_text).is_some()).count();
            println!("{} ressources WebView2, {} fiches, {loaded} fiches vectorisées, {} opérations de référence",
                web::resources().len(), sheets.len(), include_str!("../parity/operations.txt").lines().count());
            if sheets.len() != loaded {
                return Err("Vecteurs incomplets".into());
            }
        }
        _ if commands::accepts(&args) => return Ok(commands::entry(args)),
        _ => return Err("glpi-pilot inventory | models TOTAL LIBRE [MODÈLE_CHARGÉ] [--relais DOSSIER] | weights MODÈLE DOSSIER [--sha256] | profile MODÈLE MODE PROFONDEUR [TEMPÉRATURE] | engine-plan | engine-measure DURÉE_MS | mcp | config (opencode, opencode-v1, noca) | search (question sur l’entrée standard) | export-web NOUVEAU_DOSSIER".into()),
    }
    Ok(std::process::ExitCode::SUCCESS)
}
