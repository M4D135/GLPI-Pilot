//! Verification for the pinned OpenCode import. Never extract a name from the ZIP.
use sha2::{Digest, Sha256};
use std::io::{Cursor, Read, Write};
pub const VERSION: &str = "2.4.2";
pub const ARCHIVE: &str = "f91dad3466d573dca1c359f1a9ba65801c4c4412a8ad619f2dc730db9f31c2db";
pub const BYTES: usize = 132_591_756;
pub const EXECUTABLE: &str = "b4b4cbf6270d5bfaac54c08933a3a7c6068f9288bdc20cbe435f7621d7d0eda6";
const INVALID: &str = "L’archive du composant ne contient pas l’exécutable attendu.";
const CHANGED: &str =
    "Cette archive n’est pas celle qui est publiée : sa taille ou son empreinte SHA-256 diffère.";
const WRITE: &str = "Écriture du composant impossible.";
pub fn extract_pinned(data: &[u8], to: impl Write) -> Result<u64, &'static str> {
    if data.len() != BYTES || format!("{:x}", Sha256::digest(data)) != ARCHIVE {
        return Err(CHANGED);
    }
    extract(data, to, EXECUTABLE)
}
fn extract(data: &[u8], mut to: impl Write, expected: &str) -> Result<u64, &'static str> {
    let mut archive = zip::ZipArchive::new(Cursor::new(data)).map_err(|_| INVALID)?;
    let mut found = None;
    for i in 0..archive.len() {
        let item = archive.by_index(i).map_err(|_| INVALID)?;
        if item
            .name()
            .map_err(|_| INVALID)?
            .to_ascii_lowercase()
            .ends_with(".exe")
            && (!item.is_file() || item.is_symlink() || found.replace(i).is_some())
        {
            return Err(INVALID);
        }
    }
    let mut file = archive
        .by_index(found.ok_or(INVALID)?)
        .map_err(|_| INVALID)?;
    let size = file.size();
    if !(2..=400 * 1024 * 1024).contains(&size) {
        return Err(INVALID);
    }
    let mut buf = vec![0; 128 * 1024];
    let mut h = Sha256::new();
    file.read_exact(&mut buf[..2]).map_err(|_| INVALID)?;
    if &buf[..2] != b"MZ" {
        return Err(INVALID);
    }
    h.update(&buf[..2]);
    to.write_all(&buf[..2]).map_err(|_| WRITE)?;
    let mut n = 2;
    loop {
        let count = file.read(&mut buf).map_err(|_| INVALID)?;
        if count == 0 {
            break;
        }
        n += count as u64;
        if n > size {
            return Err(INVALID);
        }
        h.update(&buf[..count]);
        to.write_all(&buf[..count]).map_err(|_| WRITE)?;
    }
    if n != size || format!("{:x}", h.finalize()) != expected {
        return Err(INVALID);
    }
    Ok(size)
}
#[cfg(test)]
mod tests {
    use super::*;
    fn sample(entries: &[(&str, &[u8])]) -> Vec<u8> {
        let mut z = zip::ZipWriter::new(Cursor::new(vec![]));
        for (name, data) in entries {
            z.start_file(*name, zip::write::SimpleFileOptions::default())
                .unwrap();
            z.write_all(data).unwrap();
        }
        z.finish().unwrap().into_inner()
    }
    #[test]
    fn opencode_single_stream_checks_both_pins_and_writes_only_the_file_bytes() {
        let sample_bytes = b"MZsimulation";
        let hash = format!("{:x}", Sha256::digest(sample_bytes));
        let data = sample(&[
            ("dossier/fictif.EXE", sample_bytes),
            ("autre.txt", b"ignored"),
        ]);
        let mut out = vec![];
        assert_eq!(extract_pinned(&data, &mut out), Err(CHANGED));
        assert!(out.is_empty());
        assert_eq!(extract(&data, &mut out, &hash), Ok(12));
        assert_eq!(out, sample_bytes);
        for data in [
            data,
            sample(&[("f.exe", b"ZZ")]),
            sample(&[("f.exe", b"MZ"), ("g.EXE", b"MZ")]),
            sample(&[("f.txt", b"ZZ")]),
        ] {
            assert_eq!(extract(&data, Vec::new(), EXECUTABLE), Err(INVALID))
        }
    }
}
