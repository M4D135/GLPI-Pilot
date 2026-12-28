//! Detection is indicative. Do not promise anonymity or persist replacement maps.
use regex::{Captures, Regex};
use std::{net::Ipv6Addr, sync::LazyLock};
use unicode_normalization::{UnicodeNormalization, char::is_combining_mark};
static HEADER: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)(?:^|[^\p{L}\d])(?:nom|prenom|name|full\s*name|first\s*name|last\s*name|surname|identite|demandeur|requester|utilisateur|username|user|login|auteur|author|client|contact|technicien|matricule|identifiant|adresse|address|rue|ville|code postal|postal code|telephone|tel|mobile|portable|phone|fax|courriel|e[- ]?mail|mail|ip[v46]?|mac|hostname|poste|numero de serie|serial|password|mot de passe|secret|token|jeton|iban|nir|securite sociale|date de naissance|birthdate)(?:$|[^\p{L}\d])").unwrap()
});
static IPV6: LazyLock<Regex> =
    LazyLock::new(|| Regex::new(r"(?i)[0-9a-f:]{2,}(?:%[\w.-]+)?").unwrap());
static PRIVATE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(concat!(
        r"(?i)[\p{L}\p{N}._%+!'-]+@[\p{L}\p{N}._-]+",
        r"|\b[A-Z]{2}\d{2}(?:[ -]?[A-Z0-9]){11,30}\b",
        r"|(?:[\dA-F]{2}[:-]){5}[\dA-F]{2}",
        r"|(?:\d{1,3}\.){3}\d{1,3}",
        r"|(?:\+|00)?(?:\d[ \u00a0\u202f()./-]{0,3}){7,}\d",
        r"|[A-Z]:[\\/](?:Users|Utilisateurs)[\\/][^\\/\r\n]+",
        r"|\b(?:password|mot de passe|secret|token|jeton|api[_ -]?key)\s*[:=]\s*[^\s;,]+",
    ))
    .unwrap()
});
const MASK: &str = "[masqué]";
fn ip(value: &str) -> bool {
    let addr = value.split('%').next().unwrap_or("");
    addr.contains(':') && addr.parse::<Ipv6Addr>().is_ok()
}
pub(super) fn sensitive(s: &str) -> bool {
    HEADER.is_match(
        &s.nfd()
            .filter(|c| !is_combining_mark(*c))
            .collect::<String>(),
    )
}
pub(super) fn private(s: &str) -> bool {
    PRIVATE.is_match(s) || s.contains(':') && IPV6.find_iter(s).any(|m| ip(m.as_str()))
}
pub(super) fn clean(s: &str) -> String {
    if s.is_empty() {
        return String::new();
    }
    if s.contains(':') {
        let no_ip = IPV6.replace_all(s, |m: &Captures<'_>| {
            if ip(&m[0]) {
                MASK.to_owned()
            } else {
                m[0].to_owned()
            }
        });
        PRIVATE.replace_all(&no_ip, MASK).into_owned()
    } else {
        PRIVATE.replace_all(s, MASK).into_owned()
    }
}
