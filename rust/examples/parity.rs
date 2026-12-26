//! Compare complete results, including order and negative decisions, with a run of the
//! original code on shipped examples only. This executable is never part of a Windows pack.
#![forbid(unsafe_code)]
use chrono::NaiveDate;
use glpi_pilot::models::engine;
use glpi_pilot::{calendar, models, sheets, ticket};
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::collections::HashMap;
use std::error::Error;

#[derive(Deserialize)]
struct Sheet {
    key: String,
    hash: String,
    vector: String,
    weights: HashMap<String, usize>,
}
#[derive(Deserialize)]
struct Search {
    text: String,
    words: Vec<String>,
    ranking: Vec<String>,
    initial: Vec<String>,
    next: Option<Vec<String>>,
}
#[derive(Deserialize)]
struct Day {
    holiday: Option<String>,
    weekend: bool,
}
#[derive(Deserialize)]
struct Question {
    text: String,
    held: String,
    id: String,
}
#[derive(Deserialize)]
struct Number {
    text: String,
    id: Option<String>,
}
#[derive(Deserialize)]
struct Choice {
    total: u64,
    available: u64,
    loaded: Option<String>,
    adjusted: u64,
    needs: Vec<u64>,
    models: Vec<models::OptionRow>,
    ids: Vec<String>,
}
#[derive(Deserialize)]
struct Generation {
    id: String,
    thinking: String,
    temperature: Option<f64>,
    reasoning: String,
    #[serde(flatten)]
    expected: models::generation::Turn,
}
#[derive(Deserialize)]
struct Threads {
    processors: u32,
    shared: bool,
    expected: u32,
}
#[derive(Deserialize)]
struct Arguments {
    model: String,
    mode: String,
    temperature: Option<f64>,
    processors: u32,
    shared: bool,
    variant: String,
    draft: bool,
    expected: Vec<String>,
}
#[derive(Deserialize)]
struct Measure {
    sample: String,
    total: f64,
    #[serde(flatten)]
    expected: engine::Measurement,
}
#[derive(Deserialize)]
struct Desktop {
    request: serde_json::Value,
    allowed: bool,
    label: Option<String>,
    destination: Option<String>,
}
#[derive(Deserialize)]
struct History {
    document: glpi_pilot::history::Ticket,
    action: Option<String>,
    confirmed: bool,
    confirmation: Option<String>,
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Header {
    version: u32,
    tensors: u64,
    metadata: u64,
    bytes: u64,
    metadata_only: bool,
    expected: bool,
}
#[derive(Deserialize)]
struct Selection {
    total: u64,
    available: u64,
    installed: Vec<String>,
    damaged: Option<String>,
    choice: Option<String>,
    selected: String,
    shortlist: Vec<String>,
}
#[derive(Deserialize)]
struct Reference {
    selections: Vec<Selection>,
    weights: serde_json::Value,
    headers: Vec<Header>,
    desktop: Vec<Desktop>,
    history: Vec<History>,
    choices: Vec<Choice>,
    generation: Vec<Generation>,
    engine: Vec<Arguments>,
    threads: Vec<Threads>,
    measures: Vec<Measure>,
    sheets: Vec<Sheet>,
    searches: Vec<Search>,
    days: Vec<Day>,
    tickets: Vec<Question>,
    ids: Vec<Number>,
}

fn compare_engine(data: &Reference) -> Result<(), Box<dyn Error>> {
    assert!(data.threads.len() >= 256 && data.engine.len() >= 1710 && data.measures.len() >= 38);
    for q in &data.threads {
        assert_eq!(engine::threads_for(q.processors, q.shared), q.expected);
    }
    for (index, q) in data.engine.iter().enumerate() {
        let tuning = match q.variant.as_str() {
            "trial" => Some(engine::Overrides {
                threads: Some(4),
                batch_threads: Some(2),
                batch: Some(64),
                micro_batch: None,
            }),
            "cpu" | "graphics" => None,
            _ => return Err("Variante de moteur inconnue".into()),
        };
        let plan = engine::Plan {
            model: q.model.clone(),
            mode: q.mode.clone(),
            depth: "deep".into(),
            temperature: q.temperature,
            processors: q.processors,
            shared: q.shared,
            graphics: q.variant == "graphics",
            draft: q.draft,
            tiles: q.variant == "trial",
            tokens: 384,
            tuning,
        };
        let args = plan.arguments("modèle local.gguf", "Consigne de test", "entrée.txt")?;
        assert_eq!(args, q.expected, "Arguments du moteur {index}");
    }
    for (index, q) in data.measures.iter().enumerate() {
        let result = engine::measure(q.sample.as_bytes(), q.total)?;
        assert_eq!(result, q.expected, "Mesure du moteur {index}");
    }
    println!(
        "Moteur · {} configurations de processeur, {} jeux d’arguments et {} mesures identiques.",
        data.threads.len(),
        data.engine.len(),
        data.measures.len()
    );
    Ok(())
}

fn main() -> Result<(), Box<dyn Error>> {
    let path = std::env::args_os()
        .nth(1)
        .ok_or("Fichier de référence absent")?;
    let data: Reference = serde_json::from_slice(&std::fs::read(path)?)?;
    assert_eq!(data.desktop.len(), 12);
    assert_eq!(data.history.len(), 10);
    for d in &data.desktop {
        let task = glpi_pilot::desktop::Command::from_args(&d.request);
        assert_eq!(task.is_some(), d.allowed);
        assert_eq!(task.map(|t| t.label()), d.label.as_deref());
        assert_eq!(task.and_then(|t| t.destination()), d.destination.as_deref());
    }
    for (i, h) in data.history.iter().enumerate() {
        let case =
            glpi_pilot::history::intervention(&h.document, glpi_pilot::permissions::Role::Tech, "");
        assert_eq!(
            case.as_ref().map(|x| &x.action.text),
            h.action.as_ref(),
            "Intervention {i}"
        );
        assert_eq!(
            case.as_ref().is_some_and(|x| x.confirmed),
            h.confirmed,
            "Résultat {i}"
        );
        assert_eq!(
            case.and_then(|x| x.confirmation.map(|c| c.text)),
            h.confirmation,
            "Confirmation {i}"
        );
    }
    println!("Douze demandes Windows et dix historiques concordent.");
    assert!(data.choices.len() >= 176);
    for (index, q) in data.choices.iter().enumerate() {
        let mut memory = models::Memory {
            total: q.total,
            available: q.available,
        };
        if let Some(id) = &q.loaded {
            memory = memory.without(id).ok_or("Modèle de référence inconnu")?;
        }
        assert_eq!(memory.available, q.adjusted, "RAM corrigée {index}");
        let rows = memory.catalogue();
        let needs: Vec<_> = rows
            .iter()
            .map(|m| models::memory_need(&m.id).unwrap())
            .collect();
        assert_eq!(needs, q.needs, "Besoins mémoire {index}");
        assert_eq!(rows, q.models, "Catalogue {index}");
        assert_eq!(models::shortlist(&rows), q.ids, "Choix {index}");
    }
    println!(
        "Besoins, catalogue et sélection identiques pour {} configurations de mémoire.",
        data.choices.len()
    );
    assert!(data.generation.len() >= 19 * 5 * 3 * 4);
    for q in &data.generation {
        let turn = models::generation::resolve(&q.id, &q.thinking, q.temperature, &q.reasoning)?;
        assert_eq!(
            turn, q.expected,
            "{} {} {} {:?}",
            q.id, q.thinking, q.reasoning, q.temperature
        );
    }
    println!(
        "Réglages de génération identiques pour {} scénarios.",
        data.generation.len()
    );
    compare_engine(&data)?;
    assert!(data.selections.len() >= 76);
    for (index, q) in data.selections.iter().enumerate() {
        let state = models::weights::Installation::from_inventory(
            q.installed.clone(),
            q.damaged.iter().cloned().collect(),
            q.choice.as_deref(),
        );
        assert_eq!(state.selected_id, q.selected, "Choix local {index}");
        assert_eq!(state.selected_installed, q.installed.contains(&q.selected));
        let mut rows = models::Memory {
            total: q.total,
            available: q.available,
        }
        .catalogue();
        state.apply_issues(&mut rows);
        assert_eq!(
            models::shortlist(&rows),
            q.shortlist,
            "Suggestions locales {index}"
        );
    }
    println!(
        "Sélection locale · {} installations et choix enregistrés identiques.",
        data.selections.len()
    );
    let catalogue: serde_json::Value = serde_json::from_str(models::weights::CATALOGUE)?;
    assert_eq!(catalogue, data.weights, "Catalogue des poids");
    assert!(data.headers.len() >= 960 && data.headers.iter().any(|q| q.expected));
    for (index, q) in data.headers.iter().enumerate() {
        let mut header = [0; 24];
        header[..4].copy_from_slice(b"GGUF");
        header[4..8].copy_from_slice(&q.version.to_le_bytes());
        header[8..16].copy_from_slice(&q.tensors.to_le_bytes());
        header[16..].copy_from_slice(&q.metadata.to_le_bytes());
        assert_eq!(
            models::weights::plausible(&header, q.bytes, q.metadata_only),
            q.expected,
            "GGUF {index}"
        );
    }
    println!(
        "Poids · catalogue et {} contrôles d’en-tête GGUF identiques.",
        data.headers.len()
    );
    let corpus = sheets::all();
    assert_eq!(data.sheets.len(), corpus.len());
    assert!(data.sheets.len() >= 213 && data.searches.len() >= 507);
    assert!(data.tickets.len() >= 490 && data.ids.len() >= 10);
    let mut failures = Vec::new();
    for (sheet, reference) in corpus.iter().zip(&data.sheets) {
        let bytes = sheets::shipped_vectors()
            .get(&sheet.vector_text)
            .ok_or("Vecteur absent")?;
        if sheet.key != reference.key
            || sheet.content_hash != reference.hash
            || format!("{:x}", Sha256::digest(bytes)) != reference.vector
        {
            failures.push(format!("Identité ou vecteur de {}", reference.key));
        }
        if sheet.weights() != &reference.weights {
            let changes: Vec<_> = sheet
                .weights()
                .keys()
                .chain(reference.weights.keys())
                .filter(|w| sheet.weights().get(*w) != reference.weights.get(*w))
                .collect();
            failures.push(format!("Poids de {} pour {changes:?}", reference.key));
        }
    }
    for (i, q) in data.searches.iter().enumerate() {
        let proposed = sheets::suggestions(corpus, &q.text, None);
        let keys: Vec<_> = proposed.iter().map(|hit| hit.sheet.key.as_str()).collect();
        if keys != q.initial {
            failures.push(format!(
                "Fiches proposées {} · Rust {keys:?}, C# {:?}",
                i + 1,
                q.initial
            ));
        }
        if let Some(expected) = &q.next {
            let tried = q.initial.first().expect("Essai sans fiche initiale");
            let second = sheets::suggestions_after(corpus, &q.text, None, &[tried]);
            let next: Vec<_> = second.iter().map(|hit| hit.sheet.key.as_str()).collect();
            if next != *expected {
                failures.push(format!(
                    "Après un essai sans effet {} · Rust {next:?}, C# {expected:?}",
                    i + 1
                ));
            }
        }
        let words = sheets::content_words(&q.text);
        if words != q.words {
            failures.push(format!(
                "Recherche {} · mots Rust {words:?}, C# {:?}",
                i + 1,
                q.words
            ));
        }
        let actual: Vec<_> = sheets::by_words(corpus, &q.text)
            .into_iter()
            .map(|s| &s.key)
            .collect();
        if !actual.iter().copied().eq(q.ranking.iter()) {
            let pos = actual
                .iter()
                .copied()
                .zip(&q.ranking)
                .take_while(|(a, b)| a == b)
                .count();
            failures.push(format!(
                "Recherche {} · rang {} · Rust {:?}, C# {:?}",
                i + 1,
                pos + 1,
                actual.get(pos),
                q.ranking.get(pos)
            ));
        }
    }
    let retries = data.searches.iter().filter(|q| q.next.is_some()).count();
    assert!(retries > 0, "Aucune relance comparée");
    println!(
        "Aide publique · {} demandes initiales et {retries} relances comparées.",
        data.searches.len()
    );
    let mut date = NaiveDate::from_ymd_opt(2000, 1, 1).unwrap();
    for d in &data.days {
        if calendar::holiday(date) != d.holiday.as_deref()
            || calendar::is_weekend(date) != d.weekend
        {
            failures.push(format!("Calendrier du {date}"));
        }
        date = date.succ_opt().unwrap();
    }
    assert_eq!(date, NaiveDate::from_ymd_opt(2101, 1, 1).unwrap());
    for (i, q) in data.tickets.iter().enumerate() {
        let id = ticket::asked(&q.text, &q.held).unwrap_or_default();
        if id != q.id {
            failures.push(format!("Demande {} · Rust {id:?}, C# {:?}", i + 1, q.id));
        }
    }
    for n in &data.ids {
        if ticket::parse(&n.text) != n.id {
            failures.push(format!("Numéro {}", n.text));
        }
    }
    println!(
        "Parité C# et Rust · {} fiches et vecteurs, {} recherches, {} jours, {} demandes, {} numéros · {} écarts",
        corpus.len(),
        data.searches.len(),
        data.days.len(),
        data.tickets.len(),
        data.ids.len(),
        failures.len()
    );
    for issue in failures.iter().take(30) {
        eprintln!("{issue}");
    }
    if !failures.is_empty() {
        return Err("Différences avec le programme de référence".into());
    }
    Ok(())
}
