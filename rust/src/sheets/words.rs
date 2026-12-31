//! TicketLibraryResolutionService.RelaisContentWords, used on each field separately.
//! Question words ("comment", "faire", …) still count for BM25.

use crate::context::plain;
use regex::Regex;
use std::collections::{HashMap, HashSet};
use std::sync::LazyLock;

static STOP: LazyLock<HashSet<&str>> = LazyLock::new(|| {
    "le la les de des du un une et ou pour avec sans sur dans par a au aux en est sont
     ce ces cet cette mon ma mes son sa ses ne pas plus que qui se si il elle vous nous
     incident ticket demande probleme erreur bonjour merci besoin nouveau nouvelle urgent suite date description solution
     the and or for with from this that not have has was are request issue problem error please new"
        .split_whitespace().collect()
});

static FAMILIES: LazyLock<HashMap<String, &str>> = LazyLock::new(|| {
    let mut families = HashMap::new();
    for family in [
        "imprimer impression impressions imprimante imprimantes",
        "scanner scanneur numériser numérisation",
        "mail mails e-mail e-mails email emails courriel courriels messagerie",
        "écran écrans affichage moniteur",
        "wi-fi wifi",
        "téléphone téléphones téléphonie appel appels",
        "connexion connexions connecter connecte",
        "réseau réseaux",
        "fichier fichiers",
        "dossier dossiers",
        "partage partagé partagée partages partagés partagées",
        "accès accéder",
        "synchroniser synchronisation",
        "serveur serveurs",
        "clavier claviers",
        "ordinateur ordinateurs",
        "clé clés",
        "calendrier calendriers agenda",
        "licence licences license",
        "disque disques",
        "lecteur lecteurs",
        "carte cartes",
        "restaurer restauration récupérer récupération",
        "mot-de-passe mdp password",
        "audio le-son du-son plus-de-son pas-de-son aucun-son sonore sonores haut-parleur haut-parleurs",
    ] {
        let first = family.split_whitespace().next().unwrap();
        for word in family.split_whitespace() {
            families.entry(plain(word)).or_insert(first);
        }
    }
    families
});

/// Exact family membership for literal passage coverage. A query is never
/// expanded to an unrelated word merely sharing the same stem.
pub fn passage_family(word: &str, plural: bool) -> Option<&'static str> {
    FAMILIES.get(word).copied().or_else(|| {
        if plural && word.encode_utf16().count() > 4 {
            word.strip_suffix(['s', 'x'])
                .and_then(|s| FAMILIES.get(s).copied())
        } else {
            None
        }
    })
}
fn canonical(mut word: &str) -> &str {
    // At every step an exact family match takes priority over further stemming.
    let mut length = word.encode_utf16().count();
    for suffix in [&['s', 'x'][..], &['e'], &['e']] {
        if let Some(key) = FAMILIES.get(word) {
            return key;
        }
        if length > 4 && word.ends_with(suffix) {
            word = &word[..word.len() - 1];
            length -= 1;
        }
    }
    if let Some(key) = FAMILIES.get(word) {
        return key;
    }
    if length > 5 {
        for suffix in ["er", "ir", "i"] {
            if let Some(stem) = word.strip_suffix(suffix) {
                return FAMILIES.get(stem).copied().unwrap_or(stem);
            }
        }
    }
    word
}

// Rust's regex syntax has no lookbehind. Test "son" against the text on each side.
fn is_sound(before: &str, after: &str) -> bool {
    static ARTICLE: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"(?i)\b(?:le|du|un|aucun|quel|ce)\s+$").unwrap());
    static PROBLEM: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(
        r"(?i)\b(?:pas|plus|peu|sans|probl[eèé]mes?|soucis?|pannes?|coupures?|cartes?|qualit[eé]|sortie)\s+(?:de\s+)?$"
    ).unwrap()
    });
    static END: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(
        r"(?i)^\s*(?:$|[^\s\p{L}\p{N}]|(?:dans|sur|avec|en|quand|lorsqu\w*|pendant|et|ni|depuis|du|des|au|aux|[aà]|chez|pour|c[oô]t[eé]|via|apr[eè]s|mais|alors|m[eê]me|sous|merci|svp)\b)"
    ).unwrap()
    });
    static SYMPTOM: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(
        r"(?i)^\s+(?:ne|n['’]|qui|coup[eé]|absent|inexistant|inaudible|gr[eé]sill\w*|satur\w*|hach\w*|hs|ko)\b"
    ).unwrap()
    });
    ARTICLE.is_match(before)
        || PROBLEM.is_match(before) && END.is_match(after)
        || SYMPTOM.is_match(after)
}

// A dotted numeric address is a single word, as is an acronym written with periods.
fn dotted(input: &str, start: usize) -> Option<usize> {
    static LEFT: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"[\p{L}\p{N}\p{M}.]$").unwrap());
    static RIGHT: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"^[\p{L}\p{N}\p{M}]").unwrap());
    static ADDRESS: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"^\d{1,3}(?:\.\d{1,3}){3}").unwrap());
    static INITIALS: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"^(?:\p{L}\p{M}*\.)+\p{L}\p{M}*").unwrap());
    if LEFT.is_match(&input[..start]) {
        return None;
    }
    let text = &input[start..];
    if let Some(m) = ADDRESS.find(text) {
        let tail = &text[m.end()..];
        if !RIGHT.is_match(tail)
            && !tail
                .strip_prefix('.')
                .is_some_and(|s| s.starts_with(|c: char| c.is_numeric()))
        {
            return Some(start + m.end());
        }
    } else if let Some(m) = INITIALS.find(text) {
        if !RIGHT.is_match(&text[m.end()..]) {
            return Some(start + m.end());
        }
        // In "A.B.C.txt", keep "A.B.C" and read "txt" as a separate term.
        let end = m.as_str().rfind('.')?;
        if text[..end].contains('.') {
            return Some(start + end);
        }
    }
    None
}

fn visit_words(input: &str, mut visit: impl FnMut(&str)) {
    static PASSWORD: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"(?i)\bmots?\s+de\s+passe\b").unwrap());
    static SOUND: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"(?i)\bson\b").unwrap());
    static WORD: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"[\p{L}\p{N}][\p{L}\p{N}\p{M}]*(?:[-_][\p{L}\p{N}][\p{L}\p{N}\p{M}]*)*")
            .unwrap()
    });
    let text = PASSWORD.replace_all(input, "mot-de-passe");
    let text = SOUND.replace_all(&text, |captures: &regex::Captures<'_>| {
        let m = captures.get(0).unwrap();
        if is_sound(&text[..m.start()], &text[m.end()..]) {
            "le-son"
        } else {
            "son"
        }
    });
    let mut cursor = 0;
    while let Some(m) = WORD.find_at(&text, cursor) {
        let start = m.start();
        cursor = m.end();
        if text[cursor..].starts_with('.') {
            cursor = dotted(&text, start).unwrap_or(cursor);
        }
        let raw = &text[start..cursor];
        // For this token alphabet the normalization is identical to WordRoots.Plain.
        let mut word = plain(raw);
        if word.contains('.') && word.chars().any(char::is_alphabetic) {
            word.retain(|c| c != '.');
        }
        if !(2..=64).contains(&word.encode_utf16().count()) || STOP.contains(word.as_str()) {
            continue;
        }
        visit(&word);
    }
}

/// Distinct canonical words in the order of the first occurrence.
pub fn content_words(input: &str) -> Vec<String> {
    let mut words = Vec::new();
    let mut seen = HashSet::new();
    visit_words(input, |word| {
        let key = canonical(word);
        if seen.insert(key.to_owned()) {
            words.push(key.to_owned());
        }
    });
    words
}

/// RelaisMessage.Distinctive without any installation-specific vocabulary.
/// These exclusions apply when deciding whether to display a hit, not in BM25.
pub(crate) fn distinctive(text: &str) -> Vec<String> {
    static QUESTION: LazyLock<HashSet<&str>> = LazyLock::new(|| {
        "comment quel quelle quels quelles quoi pourquoi peux peut faire resoudre resolu regler trouve trouver solution precedent obtenir moi
         je ai me dois puis faut existe reparer parviens arrive manipulation fonctionne fonctionner fonctionnait
         correctif intervention tenter depanner retrouver etapes suivre lorsque lorsqu apres avant depuis chez collegue
         autre autres encore aussi alors plutot sinon ensuite pareil souci soucis marche marcher marchait voir montre cherche"
            .split_whitespace().collect()
    });
    static VAGUE: LazyLock<HashSet<&str>> = LazyLock::new(|| {
        "salut slt bonjour bjr bonsoir rebonjour hello hey coucou allo hola salutations
         merci mercii merciii thanks thx bye ciao tchao stp svp please cordialement remercie remercier
         ca cela ceci aide aider aidez help solution solutions truc trucs machin chose choses quelqu quelque quelqu-un veux voudrais voulais
         aimerais pourrais pouvez pourriez tu te toi ta ton tes votre vos es etes suis on mais donc car comme quand parce puisque
         avoir etre va vais vas dis dites sais question questions
         bug bugs bugue plante planter plantage panne pannes souci soucis casse cassee bloque bloquee vite rapidement toujours jamais
         vraiment rien tout tous personne possible maintenant matin soir midi aujourd hui hier demain semaine jour jours heure heures minute
         minutes fois moment instant souvent parfois tres trop deja beaucoup peu completement totalement meme"
            .split_whitespace().map(canonical).collect()
    });
    static INVERSION: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"^\p{L}+-(?:t-)?(?:je|tu|il|elle|on|nous|vous|ils|elles|moi|toi|lui|leur|le|la|les|y|en|ce)$").unwrap()
    });
    static DIGIT: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"\d").unwrap());
    let mut seen = HashSet::new();
    let mut terms = Vec::new();
    visit_words(text, |word| {
        if QUESTION.contains(word) {
            return;
        }
        let key = canonical(word);
        if !seen.insert(key.to_owned()) {
            return;
        }
        let code =
            DIGIT.is_match(word) && (word.contains('.') || word.chars().any(char::is_alphabetic));
        let vague = VAGUE.contains(key) || word != "rendez-vous" && INVERSION.is_match(word);
        terms.push((key.to_owned(), code, vague));
    });
    terms.sort_by_key(|(_, code, _)| !code);
    terms
        .into_iter()
        .take(12)
        .filter_map(|(key, code, vague)| (code || !vague).then_some(key))
        .collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn folds_families_once_and_preserves_codes() {
        assert_eq!(
            content_words("mot de passe, MDP, mots de passe, password"),
            ["mot-de-passe"]
        );
        assert_eq!(
            content_words("Impressions IMPRIMANTE imprimer moniteur e\u{301}crans"),
            ["imprimer", "écran"]
        );
        assert_eq!(
            content_words("wifi Wi-Fi synchroniser synchronisation rétablies rétablir"),
            ["wi-fi", "synchroniser", "retabl"]
        );
        assert_eq!(
            content_words("P.D.F. HTTP 407 ERR_CERT_DATE_INVALID 0x80070070"),
            ["pdf", "http", "407", "err_cert_date_invalid", "0x80070070"]
        );
        let version = ["999"; 4].join(".");
        assert_eq!(content_words(&version), [version]);
        assert!(content_words("le la des bonjour erreur problème").is_empty());
    }

    #[test]
    fn sound_or_possession() {
        for text in [
            "Le son ne marche plus",
            "Je n'ai plus de son dans Teams",
            "Pas de son sur mon PC",
            "PLUS DE SON !",
            "problème de son en réunion",
            "Aucun son dans le casque",
            "Son coupé pendant la visio",
            "le son grésille",
        ] {
            assert!(
                content_words(text).iter().any(|key| key == "audio"),
                "{text}"
            );
        }
        for text in [
            "Elle a perdu son badge",
            "Plus de son ordinateur portable",
            "Le mot de passe de son compte est expiré",
            "Il part sans son chargeur",
            "Son écran reste noir",
            "Un problème de son poste",
        ] {
            assert!(
                !content_words(text).iter().any(|key| key == "audio"),
                "{text}"
            );
        }
    }
}
