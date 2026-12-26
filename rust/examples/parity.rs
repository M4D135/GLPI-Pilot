//! Compare complete results, including order and negative decisions, with a run of the
//! original code on shipped examples only. This executable is never part of a Windows pack.
#![forbid(unsafe_code)]
use chrono::NaiveDate;
use glpi_pilot::{calendar, sheets, ticket};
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
    models: Vec<glpi_pilot::models::OptionRow>,
    ids: Vec<String>,
}
#[derive(Deserialize)]
struct Reference {
    choices: Vec<Choice>,
    sheets: Vec<Sheet>,
    searches: Vec<Search>,
    days: Vec<Day>,
    tickets: Vec<Question>,
    ids: Vec<Number>,
}

fn main() -> Result<(), Box<dyn Error>> {
    let path = std::env::args_os()
        .nth(1)
        .ok_or("Fichier de référence absent")?;
    let data: Reference = serde_json::from_slice(&std::fs::read(path)?)?;
    assert_eq!(data.choices.len(), 7);
    for q in &data.choices {
        assert_eq!(glpi_pilot::models::shortlist(&q.models), q.ids);
    }
    println!("Sélection des modèles identique pour les sept configurations de mémoire.");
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
