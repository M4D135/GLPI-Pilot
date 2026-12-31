//! Keep the PDF reader and the OCR chooser on the same one-based page tree.
//! Parsing never resolves URLs, external files, actions or embedded programs.
use super::{Reading, Result, split_at};
use lopdf::{Document, LoadOptions};
use std::time::{Duration, Instant};

const BAD: &str = "Le PDF est illisible ou protégé. Fournissez un PDF lisible sans mot de passe.";
const SIZE: &str =
    "Cette page PDF dépasse les limites de lecture. Réexportez le document en PDF texte simplifié.";
const EMPTY: &str = "Ce PDF ne contient aucun texte lisible. Utilisez « Lire un PDF scanné » pour reconnaître et relire le texte page par page.";
const PER_STREAM: usize = 16 * 1024 * 1024;
const EXPANDED: usize = 128 * 1024 * 1024;

fn pages(bytes: &[u8], collect: bool) -> Result<(Reading, Vec<u32>)> {
    if bytes.is_empty() || bytes.len() > super::super::MAX_FILE {
        return Err("PDF vide ou trop volumineux.");
    }
    let started = Instant::now();
    let options = LoadOptions {
        strict: true,
        max_decompressed_size: Some(PER_STREAM),
        ..Default::default()
    };
    let pdf = Document::load_mem_with_options(bytes, options).map_err(|_| BAD)?;
    if pdf.is_encrypted() || pdf.objects.len() > 500_000 {
        return Err(BAD);
    }
    let count = pdf.page_iter().take(1001).count();
    if count == 0 {
        return Err(BAD);
    }
    if count > 1000 {
        return Err("Le PDF dépasse mille pages. Répartissez-le en plusieurs fichiers.");
    }
    let mut reading = Reading {
        pages: count,
        parts: Vec::new(),
        warning: false,
        warnings: Vec::new(),
    };
    let mut scanned = vec![];
    let mut left = EXPANDED;
    let mut chars = 0;
    for (n, id) in pdf.page_iter().enumerate() {
        if n >= count || started.elapsed() > Duration::from_secs(30) {
            return Err(SIZE);
        }
        let page = n as u32 + 1;
        // Count each stream reference against the document budget, even when
        // several pages point to the same compressed object.
        let contents = pdf.get_page_contents(id);
        if contents.len() > 10_000 {
            return Err(SIZE);
        }
        for content in contents {
            let stream = pdf
                .get_object(content)
                .and_then(|v| v.as_stream())
                .map_err(|_| BAD)?;
            if stream.dict.has(b"F") {
                return Err(BAD);
            }
            let plain = stream
                .get_plain_content_with_limit(left.min(PER_STREAM))
                .map_err(|_| BAD)?;
            left = left.checked_sub(plain.len()).ok_or(SIZE)?;
        }
        let text = pdf
            .extract_text_with_limit(&[page], PER_STREAM)
            .map_err(|_| BAD)?;
        let text = text.trim();
        let size = text.encode_utf16().count();
        if size > 200_000 {
            return Err(
                "Une page du PDF contient trop de texte ou d’objets. Réexportez le document en PDF texte simplifié.",
            );
        }
        if text.contains('\0') {
            return Err(BAD);
        }
        if text.is_empty() {
            scanned.push(page);
        } else if collect {
            chars += size;
            if chars > 4_000_000 {
                return Err(SIZE);
            }
            split_at(&mut reading.parts, format!("Page {page}"), text)?;
            if reading.parts.len() > 10_000 {
                return Err(SIZE);
            }
        }
    }
    if !scanned.is_empty() {
        reading.warnings.push(format!("{} page(s) ne contiennent pas de texte extractible. Utilisez « Lire un PDF scanné » pour les relire séparément.",scanned.len()));
    }
    Ok((reading, scanned))
}
pub(super) fn read(bytes: &[u8]) -> Result<Reading> {
    let (reading, _) = pages(bytes, true)?;
    if reading.parts.is_empty() {
        return Err(EMPTY);
    }
    Ok(reading)
}
pub(in crate::guides) fn scanned(bytes: &[u8]) -> Result<(usize, Vec<u32>)> {
    let (reading, scanned) = pages(bytes, false)?;
    Ok((reading.pages, scanned))
}
