use super::*;
use glpi_pilot::{context::plain, sheets};
pub(super) fn clip(s: &str, mut left: usize) -> String {
    s.chars()
        .take_while(|c| {
            let Some(n) = left.checked_sub(c.len_utf16()) else {
                return false;
            };
            left = n;
            true
        })
        .collect()
}
pub(super) fn text<'a>(a: &'a Value, k: &str, n: usize, fallback: &'a str) -> Local<&'a str> {
    if a[k].is_null() {
        return Ok(fallback);
    }
    a[k].as_str()
        .filter(|s| s.encode_utf16().count() <= n)
        .ok_or(match k {
            "id" => "Champ texte invalide : id",
            "text" => "Champ texte invalide : text",
            "term" => "Champ texte invalide : term",
            "meaning" => "Champ texte invalide : meaning",
            "context" => "Champ texte invalide : context",
            "kind" => "Champ texte invalide : kind",
            "question" => "Champ texte invalide : question",
            "source" => "Champ texte invalide : source",
            "installation" => "Champ texte invalide : installation",
            "token" => "Champ texte invalide : token",
            "key" => "Champ texte invalide : key",
            "answer" => "Champ texte invalide : answer",
            _ => "Champ texte invalide : conversationId",
        })
}
pub(super) fn flag(a: &Value, k: &str, default: bool) -> Local<bool> {
    a.get(k).map_or(Ok(default), |v| {
        v.as_bool().ok_or(match k {
            "works" => "Choix invalide : works",
            "again" => "Choix invalide : again",
            _ => "Choix invalide : confirmed",
        })
    })
}
pub(super) fn tidy(s: &str) -> String {
    s.split_whitespace().collect::<Vec<_>>().join(" ")
}
fn bare(s: &str) -> String {
    tidy(s)
        .trim_matches(['«', '»', '"', '“', '”', '.', ' ', '\u{a0}'])
        .into()
}
pub(super) fn fold(s: &str) -> String {
    static FORMAT: LazyLock<regex::Regex> = LazyLock::new(|| regex::Regex::new(r"\p{Cf}").unwrap());
    plain(&FORMAT.replace_all(s, ""))
        .split(|c: char| !c.is_alphanumeric() || c.len_utf16() > 1)
        .filter(|s| !s.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
pub(super) fn sheet(key: &str) -> Option<&'static sheets::Sheet> {
    if !key.starts_with("fiche:") {
        return None;
    }
    sheets::all().iter().find(|x| x.key == key)
}
pub(super) fn valid_key(site: &str, key: &str) -> bool {
    key.split_once(":ticket:").is_some_and(|(prefix, no)| {
        prefix == &hash(site)[..24]
            && no
                .parse::<u64>()
                .is_ok_and(|n| n > 0 && n.to_string() == no)
    })
}
impl Scope<'_> {
    // When the page has only an installation digest, use the actual,
    // authorized portal and still require an exact current host citation.
    pub(super) fn origin(&self, a: &Value, key: &str) -> Local<String> {
        if self.role != Role::User && a["source"] == "cache" && valid_key(self.site, key) {
            let given = text(a, "installation", 3000, "")?;
            if given.is_empty() || given == &hash(self.site)[..24] {
                return Ok(self.site.into());
            }
        }
        self.installation(a)
    }
    pub(super) fn installation(&self, a: &Value) -> Local<String> {
        let given = text(a, "installation", 3000, "")?;
        if self.role == Role::User || text(a, "source", 10, "")? == "live" {
            if self.site.is_empty() {
                return Err("Choisissez une source GLPI en ligne pour retenir quelque chose.");
            }
            if !given.is_empty() && given != self.site && given != &hash(self.site)[..24] {
                return Err(
                    "Cette réponse vient d’une autre installation GLPI que celle qui est ouverte. Posez de nouveau la question.",
                );
            }
            Ok(self.site.into())
        } else if given.is_empty() || given == DESK {
            Ok(DESK.into())
        } else if given == self.site {
            Ok(given.into())
        } else {
            Err("Cette installation GLPI n’est pas disponible dans la bibliothèque du poste.")
        }
    }
}
// The native copy filter also excludes contact details, account identifiers and
// credentials. This conservative boundary is independent of page validation.
fn private(s: &str) -> bool {
    static PATTERN: LazyLock<regex::Regex> = LazyLock::new(|| {
        regex::Regex::new(concat!(
 r"(?i)\b(?:mot(?:s)? de passe|password|passwd|passphrase|mdp|pwd|passcode|digicode|pin|puk|",
 r"code (?:d acces|de securite|administrateur|wifi|wi fi|de la porte|du portail|secret)|",
 r"cle(?:s)? (?:wi fi|wifi|api|wpa|privee|secrete|de chiffrement|de recuperation|de licence)|",
 r"api key|apikey|jeton|secret|token|bearer|login|identifiant|iban|numero de securite sociale)\b")).unwrap()
    });
    static LONG: LazyLock<regex::Regex> =
        LazyLock::new(|| regex::Regex::new(r"[a-zA-Z0-9+_/.=-]{25,}").unwrap());
    // The general copy scrubber also flags "XR45 en bourrage papier"
    // as a compact account number. X-prefixed equipment references followed
    // by French prose are not bank prefixes. Separate only that boundary,
    // keeping every digit and the rest of the text in the privacy scan.
    static DEVICE: LazyLock<regex::Regex> = LazyLock::new(|| {
        regex::Regex::new(r"\b(X[A-Z][0-9]{2}) (en|avec|qui|est|sur) (\p{Ll}{3,})\b").unwrap()
    });
    let checked = DEVICE.replace_all(s, "$1, $2 $3");
    s.chars().any(|c| c.is_control())
        || glpi_pilot::copies::contains_private_value(&checked)
        || PATTERN.is_match(&fold(s))
        || LONG
            .find_iter(s)
            .any(|word| word.as_str().bytes().any(|b| b.is_ascii_digit()))
}
impl Item {
    pub(super) fn fields(&mut self, a: &Value, correct: bool, proposed: bool) -> Local<()> {
        if !correct {
            if !proposed {
                text(a, "conversationId", 64, "")?;
            }
            self.kind = text(a, "kind", 20, "")?.into();
        }
        self.text = tidy(text(a, "text", 2000, &self.text)?);
        self.context = if self.kind == "correction" && !proposed {
            tidy(text(a, "context", 2000, &self.context)?)
        } else {
            String::new()
        };
        self.term = bare(text(a, "term", 400, &self.term)?);
        self.meaning = bare(text(a, "meaning", 400, &self.meaning)?);
        if correct {
            self.works = flag(a, "works", self.works)?;
        }
        Ok(())
    }
    pub(super) fn check(&mut self) -> Local<()> {
        if self.site.is_empty() {
            return Err("Choisissez une installation GLPI.");
        }
        self.author = clip(&self.author, 80);
        match self.kind.as_str() {
            "vocabulaire" => {
                if fold(&self.term).is_empty() || fold(&self.meaning).is_empty() {
                    return Err("Indiquez le mot et ce qu’il veut dire.");
                }
                if [&self.term, &self.meaning]
                    .iter()
                    .any(|s| s.encode_utf16().count() > 80)
                {
                    return Err("Un mot et son sens tiennent chacun en 80 caractères.");
                }
                if fold(&self.term) == fold(&self.meaning) {
                    return Err("Le mot et son sens sont identiques.");
                }
                self.text = format!("« {} » veut dire « {} »", self.term, self.meaning);
            }
            "consigne" | "correction" | "solution" => {
                if fold(&self.text).is_empty() {
                    return Err("Écrivez la phrase à retenir.");
                }
                if self.text.encode_utf16().count() > 600 {
                    return Err("Une phrase à retenir tient en 600 caractères.");
                }
                self.term.clear();
                self.meaning.clear();
                if self.kind == "solution"
                    && (self.target.is_empty() || self.target.encode_utf16().count() > 400)
                {
                    return Err("La solution concernée n’est pas identifiée.");
                }
            }
            _ => return Err("Type de souvenir inconnu."),
        }
        if self.kind != "solution" {
            self.works = false;
            self.target.clear();
        }
        if !self.context.is_empty()
            && (self.context.encode_utf16().count() > 180
                || sheets::content_words(&self.context)
                    .into_iter()
                    .collect::<HashSet<_>>()
                    .len()
                    < 2)
        {
            return Err(
                "Indiquez un contexte précis : au moins deux mots utiles, 180 caractères au plus.",
            );
        }
        if [&self.text, &self.term, &self.meaning, &self.context]
            .into_iter()
            .any(|s| private(s))
        {
            return Err(
                "La mémoire ne garde aucun secret, et ce texte ressemble à un mot de passe ou un code. Retirez-le, puis recommencez.",
            );
        }
        Ok(())
    }
    pub(super) fn identity(&self) -> String {
        let key = match self.kind.as_str() {
            "vocabulaire" => format!("mot\n{}\n{}", fold(&self.term), fold(&self.meaning)),
            "solution" => format!(
                "solution\n{}\n{}\n{}",
                self.target,
                if self.works { "oui" } else { "non" },
                fold(&self.text)
            ),
            "correction" if !self.context.is_empty() => format!(
                "correction\n{}\n{}\n{}",
                self.ticket,
                fold(&self.context),
                fold(&self.text)
            ),
            _ => format!("phrase\n{}", fold(&self.text)),
        };
        let who = if self.owner.is_empty() {
            "interne".into()
        } else {
            format!("public {}", self.owner)
        };
        format!("{}\n{}\n{}", who, self.site, key)
    }
    pub(super) fn sentences(&self) -> Vec<&str> {
        match self.kind.as_str() {
            "consigne" | "correction" => [self.text.as_str(), &self.context]
                .into_iter()
                .filter(|s| !s.is_empty())
                .collect(),
            "solution" if !self.ticket.is_empty() => vec![self.text.as_str()],
            "vocabulaire" => [self.term.as_str(), &self.meaning]
                .into_iter()
                .filter(|s| fold(s).split_whitespace().count() >= 6)
                .collect(),
            _ => vec![],
        }
    }
}
pub(super) fn copies(sentence: &str, shown: &str) -> bool {
    if shown.is_empty() {
        return false;
    }
    let text = fold(sentence);
    let words = text.split_whitespace().collect::<Vec<_>>();
    if words.len() < 5 {
        return words.len() >= 3 && text == fold(shown);
    }
    let held = format!(" {} ", fold(shown));
    let found = |w: &[&str]| held.contains(&format!(" {} ", w.join(" ")));
    words.windows(5).filter(|w| found(w)).count() * 5 >= (words.len() - 4) * 3
        || words.windows(8).any(found)
}

#[cfg(test)]
#[test]
fn feedback_equipment_in_prose_keeps_contacts_and_account_filters() {
    assert!(!private("Imprimante XR45 en bourrage papier ?"));
    assert!(!private("XR45 en panne dans le bureau bleu ?"));
    assert!(private("FR45 1234 5678 9012 3456"));
    assert!(private("XR45 en panne avec agent@example.invalid"));
    assert!(private("XR45 en panne avec 0102030405"));
    assert!(private("XR45 en panne avec un mot de passe"));
}
