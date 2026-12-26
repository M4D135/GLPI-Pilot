//! Shared BGE-M3 vectors. The file is borrowed in place, including the values
//! for warning sentences that have no corresponding help sheet.

use sha2::{Digest, Sha256};
use std::collections::BTreeMap;
use std::sync::LazyLock;

pub const DIMENSION: usize = 1024;
const HEADER: &[u8] = b"bge-m3/1\n";
const DIGEST: usize = 32;
const FILE: &[u8] = include_bytes!("../../../src/GlpiPilot/Resources/vecteurs-livres.bin");

pub fn shipped_vectors() -> &'static Vectors<'static> {
    static ALL: LazyLock<Vectors<'static>> = LazyLock::new(|| Vectors::read(FILE));
    &ALL
}

#[derive(Default, Debug)]
pub struct Vectors<'a>(BTreeMap<[u8; DIGEST], &'a [u8]>);

impl<'a> Vectors<'a> {
    /// A truncated file or a different model must never yield a partial index.
    pub fn read(bytes: &'a [u8]) -> Self {
        let Some(data) = bytes.strip_prefix(HEADER) else {
            return Self::default();
        };
        let (rows, remainder) = data.as_chunks::<{ DIGEST + DIMENSION }>();
        if !remainder.is_empty() {
            return Self::default();
        }
        Self(
            rows.iter()
                .map(|row| {
                    let (digest, values) = row.split_at(DIGEST);
                    (digest.try_into().expect("fixed size digest"), values)
                })
                .collect(),
        )
    }

    pub fn get(&self, text: &str) -> Option<&'a [u8]> {
        self.get_digest(&Sha256::digest(text).into())
    }

    pub(super) fn get_digest(&self, digest: &[u8; DIGEST]) -> Option<&'a [u8]> {
        self.0.get(digest).copied()
    }

    pub fn get_all(&self, texts: &[&str]) -> Option<Vec<&'a [u8]>> {
        texts.iter().map(|text| self.get(text)).collect()
    }

    pub fn len(&self) -> usize {
        self.0.len()
    }

    pub fn is_empty(&self) -> bool {
        self.0.is_empty()
    }

    /// Keep the first occurrence of each text and emit rows sorted by digest.
    pub fn write(
        rows: impl IntoIterator<Item = (&'a str, &'a [u8])>,
    ) -> Result<Vec<u8>, &'static str> {
        let mut unique = BTreeMap::new();
        for (text, vector) in rows {
            unique.entry(Sha256::digest(text)).or_insert(vector);
        }
        let mut bytes = HEADER.to_vec();
        for (digest, vector) in unique {
            if vector.len() != DIMENSION {
                return Err("Dimension BGE invalide.");
            }
            bytes.extend_from_slice(&digest);
            bytes.extend_from_slice(vector);
        }
        Ok(bytes)
    }
}

/// Convert the output of the embedding model to the signed byte format used by RelaisVectors.
pub fn pack(values: &[f32]) -> Vec<u8> {
    let largest = values
        .iter()
        .copied()
        .filter(|v| v.is_finite())
        .map(f32::abs)
        .fold(0.0, f32::max);
    values
        .iter()
        .map(|value| {
            if largest == 0.0 || !value.is_finite() {
                0
            } else {
                (value / largest * 127.0).round_ties_even() as i8 as u8
            }
        })
        .collect()
}

pub fn cosine(first: &[u8], second: &[u8]) -> f64 {
    if first.len() != second.len() {
        return 0.0;
    }
    let (mut dot, mut left, mut right) = (0_i64, 0_i64, 0_i64);
    for (&a, &b) in first.iter().zip(second) {
        let (x, y) = (a as i8 as i64, b as i8 as i64);
        dot += x * y;
        left += x * x;
        right += y * y;
    }
    if left == 0 || right == 0 {
        0.0
    } else {
        dot as f64 / (left as f64 * right as f64).sqrt()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fixed_format_and_order() {
        let one = &[1u8; DIMENSION][..];
        let two = &[2u8; DIMENSION][..];
        let file = Vectors::write([("un", one), ("deux", two), ("un", two)]).unwrap();
        assert_eq!(file, Vectors::write([("deux", two), ("un", one)]).unwrap());
        let index = Vectors::read(&file);
        assert_eq!(index.len(), 2);
        assert_eq!(index.get_all(&["deux", "un"]), Some(vec![two, one]));
        assert!(index.get_all(&["un", "un "]).is_none());
        assert!(Vectors::write([("incomplet", &one[..96])]).is_err());
        assert!(Vectors::read(&file[..file.len() - 1]).is_empty());
        let mut other = file;
        other[0] = b'x';
        assert!(Vectors::read(&other).is_empty());
        assert!(Vectors::read(&[]).is_empty());
    }

    #[test]
    fn signed_bytes_and_invalid_values() {
        assert_eq!(
            pack(&[0., -1., 0.5, 1., f32::NAN, f32::INFINITY]),
            [0, 129, 64, 127, 0, 0]
        );
        assert_eq!(pack(&[0., f32::NAN]), [0, 0]);
        assert_eq!(cosine(&[255, 1], &[1, 255]), -1.0);
        assert_eq!(cosine(&[255, 1], &[1, 1]), 0.0);
        assert_eq!(cosine(&[0, 0], &[1, 1]), 0.0);
        assert_eq!(cosine(&[1], &[1, 2]), 0.0);
    }
}
