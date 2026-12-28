//! Public search starts only from the user's own reviewed line. No ticket, prompt or file.
use super::{Result, privacy};
use regex::Regex;
use std::{fmt::Write as _, sync::LazyLock};
use unicode_normalization::UnicodeNormalization;
const REFUSED: &str =
    "Reformulez avec des termes publics, sans nom, adresse, lien, secret ni numéro de ticket.";
pub const BING: &str = "https://www.bing.com/search?q=";
static PRIVATE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)[\p{Cc}\p{Cf}@\\]|://|%[0-9a-f]{2}|\b(?:localhost|intranet)\b|\b[\p{L}\d_-]+\.[\p{L}][\p{L}\d-]*\b|(?:\d{1,3}\.){3}\d{1,3}|::|(?:[a-f\d]{1,4}:){2}|(?:\d[ .()+-]*){9}|#\s*\d|\b(?:ticket|demande|incident|matricule|inc|req|srv|pc)\s*(?:n[°ºo]?)?[\s#:_-]*\d+|\bglpi[\s#:_-]+\d{4,}|\b\d{1,5}\s+(?:bis\s+|ter\s+)?(?:rue|avenue|boulevard|all[ée]e|impasse|route)\s+\p{L}|\b(?:nom|pr[ée]nom|utilisateur|identifiant|login|adresse|poste|serveur|t[ée]l[ée]phone|compte|domaine)\s*[:=]\s*\S|\b(?:monsieur|madame|mme|m\.|je m['’]appelle)\s+\p{L}").unwrap()
});
static PROTECTED: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(concat!(
    r"(?i)\b(?:mot[s]? de passe|mdp|password|passwd|passphrase|admin|root|login|pwd|token|secret|jeton|bearer|clé privée|api[-_ ]?key|identifiants?|credentials?|code pin|sessionid|cookie)\b",
    r"|(?:[a-z0-9_=-]{24,})|[\p{Co}\p{Zl}\p{Zp}]|[<>]|(?:^|\s)[a-z]:/|\b(?:[a-f0-9]{2}[:-]){4}"
)).unwrap()
});
pub fn escape(raw: &str) -> String {
    let mut out = String::new();
    for b in raw.bytes() {
        if b.is_ascii_alphanumeric() || b"-._~".contains(&b) {
            out.push(b as char)
        } else {
            write!(out, "%{b:02X}").unwrap()
        }
    }
    out
}
pub struct Question {
    encoded: String,
}
impl Question {
    pub fn parse(raw: &str) -> Result<Self> {
        if raw.trim() != raw || raw.is_empty() || raw.encode_utf16().count() > 300 {
            return Err(
                "Indiquez les termes exacts de la recherche publique, entre 1 et 300 caractères.",
            );
        }
        let normalized = raw.nfkc().collect::<String>();
        if PRIVATE.is_match(&normalized)
            || privacy::private(&normalized)
            || PROTECTED.is_match(&normalized)
        {
            return Err(REFUSED);
        }
        Ok(Self {
            encoded: escape(raw),
        })
    }
    pub fn browser(&self) -> String {
        format!("{BING}{}", self.encoded)
    }
    pub fn encoded(&self) -> &[u8] {
        self.encoded.as_bytes()
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn public_search_query_reference_and_protected_text() {
        let f: serde_json::Value =
            serde_json::from_str(include_str!("../../parity/public.json")).unwrap();
        for row in f["queries"].as_array().unwrap() {
            let q = row["question"].as_str().unwrap();
            assert_eq!(
                Question::parse(q).ok().map(|q| q.browser()).as_deref(),
                row["url"].as_str(),
                "{q}"
            );
        }
        for q in [
            "mot de passe",
            "secret",
            "jeton",
            "C:/Users",
            "＃１２３",
            "entre\u{202e}prise",
            "admin",
            "Serveur : test",
        ] {
            assert!(Question::parse(q).is_err())
        }
    }
}
