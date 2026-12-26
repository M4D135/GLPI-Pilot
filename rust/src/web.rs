//! The native host and verification tools read the very files served by WebView2.
use std::{
    fs,
    io::{self, Write},
    path::Path,
};

static WEB: &[(&str, &[u8])] = include!(concat!(env!("OUT_DIR"), "/web.rs"));

pub fn resources() -> impl ExactSizeIterator<Item = &'static str> {
    WEB.iter().map(|(name, _)| *name)
}

/// Only canonical, embedded paths resolve. There is no filesystem or network fallback.
pub fn asset(relative: &str) -> Option<&'static [u8]> {
    WEB.binary_search_by_key(&relative, |(name, _)| *name)
        .ok()
        .map(|index| WEB[index].1)
}

pub fn export_assets(destination: &Path, preview: Option<(&str, &[u8])>) -> io::Result<()> {
    // Refuse to replace an installation, even when it contains only one old file.
    fs::create_dir(destination)?;
    for name in resources() {
        let path = destination.join(name);
        fs::create_dir_all(path.parent().unwrap())?;
        let bytes = match preview {
            Some((key, bytes)) if name == key => bytes,
            _ => asset(name).unwrap(),
        };
        fs::File::create_new(path)?.write_all(bytes)?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use sha2::{Digest, Sha256};

    #[test]
    fn exact_resources_of_reference_build() {
        let reference = include_str!("../parity/web.sha256");
        // Keep the original hashes for every file. Features requested after the baseline
        // update the two affected modules only. Any further change must still fail.
        let additions: std::collections::BTreeMap<_, _> = include_str!("../parity/features.sha256")
            .lines()
            .map(|line| line.split_once("  ").unwrap())
            .map(|(hash, name)| (name, hash))
            .collect();
        assert_eq!(
            additions.keys().copied().collect::<Vec<_>>(),
            [
                "js/pages/assistant-settings.js",
                "js/pages/assistant/page.js"
            ]
        );
        let expected = reference
            .lines()
            .map(|line| line.split_once("  ").unwrap())
            .collect::<Vec<_>>();
        assert_eq!(
            resources().collect::<Vec<_>>(),
            expected.iter().map(|pair| pair.1).collect::<Vec<_>>()
        );
        for (hash, name) in expected {
            let hash = additions.get(name).copied().unwrap_or(hash);
            let bytes = asset(name).unwrap();
            let raw = format!("{:x}", Sha256::digest(bytes));
            if raw != hash && !name.starts_with("vendor/") && !name.ends_with(".png") {
                // A Windows checkout may translate line endings in non-vendored text.
                let normalized = std::str::from_utf8(bytes).unwrap().replace("\r\n", "\n");
                assert_eq!(
                    format!("{:x}", Sha256::digest(normalized.as_bytes())),
                    hash,
                    "{name}"
                );
            } else {
                assert_eq!(raw, hash, "{name}");
            }
        }
    }

    #[test]
    fn no_external_fallback() {
        assert!(asset("index.html").is_some());
        for path in [
            "../index.html",
            "/index.html",
            "file:///index.html",
            "https://example.test",
            "js/../index.html",
            "%2e%2e/index.html",
        ] {
            assert!(asset(path).is_none());
        }
    }
}
