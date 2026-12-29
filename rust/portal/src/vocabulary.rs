//! Manual, site-specific technical vocabulary. Never infer a memory from a
//! conversation. The only consumer is the local public sheet search.
use glpi_pilot::{context::plain, permissions::Role};
use serde::{Deserialize, Serialize};
type Result<T> = std::result::Result<T, &'static str>;
pub const HELP: &str = "Vocabulaire de l’équipe technique sur ce poste et pour ce site. Saisissez un mot puis sa signification séparés par un point-virgule. Exemple • RPV;réseau privé virtuel. Pour oublier, saisissez uniquement le mot.";
const OWNER: &str = "Session GLPI à rouvrir : ce profil ne retient que pour un compte reconnu.";
const INVALID: &str = "Indiquez le mot et ce qu’il veut dire.";
const SHORT: &str = "Utilisez une expression courte sans donnée personnelle ni secret.";
fn fold(text: &str) -> String {
    plain(text)
        .split(|c: char| !c.is_alphanumeric())
        .filter(|w| !w.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
fn bare(value: &str) -> String {
    value
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
        .trim_matches(['«', '»', '"', '“', '”', '.', ' '])
        .to_string()
}
#[derive(Clone, Debug, Deserialize, Serialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct Word {
    term: String,
    meaning: String,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    versions: Vec<Version>,
}
#[derive(Clone, Debug, Deserialize, Serialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
struct Version {
    date: String,
    text: String,
}
impl Word {
    fn checked(term: &str, meaning: &str) -> Result<Self> {
        let term = bare(term);
        let meaning = bare(meaning);
        if fold(&term).is_empty() || fold(&meaning).is_empty() {
            return Err(INVALID);
        }
        if term.encode_utf16().count() > 80 || meaning.encode_utf16().count() > 80 {
            return Err("Un mot et son sens tiennent chacun en 80 caractères.");
        }
        if fold(&term) == fold(&meaning) {
            return Err("Le mot et son sens sont identiques.");
        }
        for text in [&term, &meaning] {
            if text.split_whitespace().count() >= 6
                || text.split_whitespace().any(|w| w.len() > 30)
                || !text
                    .chars()
                    .all(|c| c.is_alphabetic() || matches!(c, ' ' | '’' | '\'' | '-'))
                || [
                    "secret",
                    "mot de passe",
                    "identifiant",
                    "password",
                    "jeton",
                    "token",
                    "mdp",
                    "api key",
                    "cle privee",
                    "code pin",
                ]
                .iter()
                .any(|s| fold(text).contains(s))
            {
                return Err(SHORT);
            }
        }
        Ok(Self {
            term,
            meaning,
            versions: vec![],
        })
    }
    pub fn display(&self) -> String {
        format!("« {} » veut dire « {} »", self.term, self.meaning)
    }
    fn key(&self, site: &str) -> String {
        format!(
            "interne\n{site}\nmot\n{}\n{}",
            fold(&self.term),
            fold(&self.meaning)
        )
    }
}
#[derive(Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Vocabulary {
    site: String,
    items: Vec<Word>,
}
impl Vocabulary {
    pub(crate) fn original_list(&self, role: Role) -> Result<serde_json::Value> {
        use serde_json::json;
        self.check(role, &self.site)?;
        let items: Vec<_> = self
            .items
            .iter()
            .rev()
            .map(|word| {
                json!({"id":crate::hash(word.key(&self.site)),
      "kind":"vocabulaire","term":word.term,"meaning":word.meaning,"text":word.display(),
      "source":"Vocabulaire de ce site","author":"","versions":word.versions,"published":false})
            })
            .collect();
        Ok(
            json!({"available":true,"damaged":false,"reason":"","locked":"Définitions manuelles de ce site. Aucun message n’est mémorisé automatiquement.",
     "total":items.len(),"items":items,"pending":[],"unreadable":0,"limit":500}),
        )
    }
    pub fn new(site: &str) -> Self {
        Self {
            site: site.into(),
            items: vec![],
        }
    }
    pub fn check(&self, role: Role, site: &str) -> Result<()> {
        if role == Role::User {
            return Err(OWNER);
        }
        if site.is_empty() || self.site != site {
            return Err("Choisissez une installation GLPI.");
        }
        if self.items.len() > 500 {
            return Err("La mémoire est pleine.");
        }
        for word in &self.items {
            let checked = Word::checked(&word.term, &word.meaning)?;
            if checked.term != word.term
                || checked.meaning != word.meaning
                || word.versions.len() > 10
                || word.versions.iter().any(|v| {
                    v.text.len() > 1024
                        || v.text.contains('\0')
                        || chrono::DateTime::parse_from_rfc3339(&v.date).is_err()
                })
            {
                return Err(INVALID);
            }
        }
        Ok(())
    }
    pub fn list(&self) -> String {
        let mut lines = vec![format!("{HELP}\r\n\r\n{} mot(s)", self.items.len())];
        lines.extend(self.items.iter().map(Word::display));
        lines.join("\r\n")
    }
    pub fn edit(&mut self, line: &str, forget: bool) -> Result<String> {
        if forget {
            let key = fold(line);
            let at = self
                .items
                .iter()
                .position(|w| fold(&w.term) == key)
                .ok_or("Ce souvenir n’existe plus.")?;
            return Ok(format!(
                "Oublier ce mot ?\n{}",
                self.items.remove(at).display()
            ));
        }
        let (term, meaning) = line.split_once(';').ok_or(INVALID)?;
        let word = Word::checked(term, meaning)?;
        if let Some(old) = self
            .items
            .iter()
            .find(|w| fold(&w.term) == fold(&word.term))
        {
            if old.key(&self.site) == word.key(&self.site) {
                return Err("Déjà retenu.");
            }
            return Err("Ce mot a déjà un sens. Confirmez d’abord son oubli.");
        }
        if self.items.len() >= 500 {
            return Err("La mémoire est pleine.");
        }
        let preview = format!(
            "Retenir cette définition pour les recherches locales de ce site ?\n{}",
            word.display()
        );
        self.items.push(word);
        Ok(preview)
    }
    pub fn correct(&mut self, line: &str) -> Result<String> {
        let (term, meaning) = line.split_once(';').ok_or(INVALID)?;
        let word = Word::checked(term, meaning)?;
        let old = self
            .items
            .iter_mut()
            .find(|w| fold(&w.term) == fold(&word.term))
            .ok_or("Définition introuvable.")?;
        if fold(&old.meaning) == fold(&word.meaning) {
            return Err("Définition inchangée.");
        }
        let preview = format!(
            "Remplacer cette définition ?\n{}\nNouvelle définition\n{}",
            old.display(),
            word.display()
        );
        let mut word = word;
        word.versions = std::mem::take(&mut old.versions);
        word.versions.insert(
            0,
            Version {
                date: chrono::DateTime::<chrono::Utc>::from(std::time::SystemTime::now())
                    .to_rfc3339(),
                text: old.display(),
            },
        );
        word.versions.truncate(10);
        *old = word;
        Ok(preview)
    }
    pub fn clear_preview(&self) -> String {
        let mut lines = vec![format!(
            "Aperçu de l’oubli de {} définition(s) locales. Aucune suppression effectuée.",
            self.items.len()
        )];
        lines.extend(self.items.iter().map(Word::display));
        lines.join("\r\n")
    }
    pub fn export(&self) -> Result<Vec<u8>> {
        if self.items.is_empty() {
            return Err("Aucun souvenir à exporter.");
        }
        let mut out = String::from(
            "\u{feff}Mémoire de l’assistant GLPI-Pilot • vocabulaire technique local\r\nCe fichier n’est pas chiffré.\r\n",
        );
        for item in &self.items {
            out.push_str("\r\n[Vocabulaire] ");
            out.push_str(&item.display());
            out.push_str("\r\n");
        }
        Ok(out.into_bytes())
    }
    pub fn expand(&self, text: &str) -> String {
        let haystack = format!(" {} ", fold(text));
        let mut out = text.to_owned();
        for word in self
            .items
            .iter()
            .filter(|w| haystack.contains(&format!(" {} ", fold(&w.term))))
            .take(3)
        {
            out.push(' ');
            out.push_str(&word.meaning)
        }
        out
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_vocabulary_keeps_ids_scoped_to_the_site() {
        let listing = |site| {
            let mut words = Vocabulary::new(site);
            words.edit("Réseau;liaison filaire", false).unwrap();
            assert!(words.original_list(Role::User).is_err());
            let items = words.original_list(Role::Tech).unwrap();
            assert_eq!(items["total"], 1);
            assert_eq!(items["items"][0]["published"], false);
            assert_eq!(items, words.original_list(Role::Admin).unwrap());
            items["items"][0]["id"].as_str().unwrap().to_owned()
        };
        let id = listing("site");
        assert_eq!(id.len(), 64);
        assert_eq!(id, listing("site"));
        assert_ne!(id, listing("autre"));
    }

    #[test]
    fn pinned_manual_corrections_and_export_do_not_widen_scope() {
        let d: serde_json::Value =
            serde_json::from_str(include_str!("../../parity/conversation.json")).unwrap();
        let cases = d["corrections"].as_array().unwrap();
        assert_eq!(cases.len(), 5);
        for case in cases {
            let mut v = Vocabulary::new("site");
            assert!(v.export().is_err());
            v.edit("Réseau;liaison filaire", false).unwrap();
            let before = v.export().unwrap();
            let outcome = v.correct(&format!("Réseau;{}", case["meaning"].as_str().unwrap()));
            if let Some(display) = case["display"].as_str() {
                assert!(outcome.unwrap().contains(display));
                assert!(v.clear_preview().contains(display));
                let data = String::from_utf8(v.export().unwrap()).unwrap();
                assert!(
                    data.starts_with('\u{feff}')
                        && data.contains(display)
                        && !data.contains("liaison filaire")
                );
                assert_eq!(v.items.len(), 1);
            } else {
                assert!(outcome.is_err());
                assert_eq!(before, v.export().unwrap())
            }
            assert!(v.check(Role::User, "site").is_err());
            assert!(v.check(Role::Tech, "other").is_err());
        }
    }
    #[test]
    fn pinned_vocabulary() {
        let data: serde_json::Value =
            serde_json::from_str(include_str!("../../parity/alerts.json")).unwrap();
        let cases = data["vocabulary"].as_array().unwrap();
        assert_eq!(cases.len(), 6);
        for case in cases {
            match Word::checked(
                case["term"].as_str().unwrap(),
                case["meaning"].as_str().unwrap(),
            ) {
                Ok(w) => {
                    assert_eq!(w.display(), case["display"]);
                    assert_eq!(w.key("site"), case["identity"]);
                }
                Err(msg) => assert_eq!(msg, case["error"]),
            }
        }
        println!("C# / Rust • six définitions manuelles, identités et refus")
    }
    #[test]
    fn manual_site_scoped_preview_before_commit() {
        let mut store = Vocabulary::new("one");
        store.check(Role::Tech, "one").unwrap();
        assert!(store.check(Role::User, "one").is_err());
        assert!(store.check(Role::Admin, "two").is_err());
        let mut draft = Vocabulary::new("one");
        draft.edit("RPV;réseau privé virtuel", false).unwrap();
        assert_eq!(store.expand("RPV"), "RPV");
        store = draft;
        assert!(store.list().contains("réseau privé virtuel"));
        assert_eq!(store.expand("rpv ?"), "rpv ? réseau privé virtuel");
        assert_eq!(store.expand("ARPV"), "ARPV");
        assert!(store.edit("Rpv;reseau prive virtuel", false).is_err());
        assert!(store.edit("RPV;autre", false).is_err());
        assert!(store.edit("Secret;ne pas stocker", false).is_err());
        assert!(
            store
                .edit("utilisateur;nom@example.invalid", false)
                .is_err()
        );
        assert!(store.edit("rpv", true).unwrap().contains("Oublier"));
        assert_eq!(store.expand("RPV"), "RPV");
    }
}
