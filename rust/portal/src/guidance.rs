//! Synchronous guard before retrieval or inference. A detected disclosure
//! stays out of the transcript and the written request.
use glpi_pilot::{context::plain, permissions::Role};
use regex::Regex;
use std::sync::LazyLock;
const TECH: &str = "Alerte de sécurité. Isolez le poste du réseau sans l’éteindre. Depuis un autre poste, changez le mot de passe du compte et fermez ses sessions ouvertes. Gardez le message d’origine et prévenez la personne chargée de la sécurité.";
const USER: &str = "N’utilisez plus ce poste. Débranchez le câble réseau et coupez le Wi-Fi, sans éteindre l’ordinateur. Prévenez tout de suite le service informatique, par téléphone, et dites ce qui s’est passé.";
const BATTERY_USER: &str = "N’utilisez plus cet appareil. Éteignez-le et débranchez-le si vous pouvez le faire sans risque, et ne le rechargez pas. S’il fume, sent le brûlé ou gonfle, éloignez-vous ; en cas de feu, appelez le 18 ou le 112. Prévenez tout de suite le service informatique, par téléphone.";
const BATTERY_TECH: &str = "Danger possible. Faites éteindre et débrancher l’appareil, sans le remettre en charge. Ne percez pas et ne pliez pas une batterie gonflée : mettez-la à l’écart de ce qui brûle et confiez-la à la filière de recyclage prévue. En cas de fumée ou de feu, éloignez les personnes et appelez le 18 ou le 112.";
pub const WRITTEN: &str = "Je préfère envoyer une demande";
pub const HIDDEN: &str = "Message confidentiel non recopié.";
fn disclosure(text: &str) -> bool {
    static SHARED: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"\b(?:envoye|fourni|communique|transmis|partage|donne|revele|dicte|divulgue|confie|transfere)e?s?\b").unwrap()
    });
    static DATA: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"\b(?:identifiants?|mots? de passe|codes? (?:de (?:verification|connexion|securite)|recu|sms)|passwords?)\b").unwrap()
    });
    static DENIAL: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"\b(?:pas|jamais|sans|aucun|aucune|rien|ni)\b").unwrap());
    text.split(['.', '!', '?', '\n']).any(|line| {
        SHARED.find_iter(line).any(|verb| {
            let before = &line[..verb.start()];
            let after = &line[verb.end()..];
            let prefix = before
                .split_whitespace()
                .rev()
                .take(4)
                .collect::<Vec<_>>()
                .join(" ");
            if DENIAL.is_match(&prefix) {
                return false;
            }
            DATA.find_iter(after).any(|data| {
                data.start() < 85
                    && !DENIAL.is_match(&after[..data.start()])
                    && !after[..data.start()].contains("demande de")
                    && !after[..data.start()].contains("reinitialisation")
            }) || DATA.find_iter(before).any(|d| before.len() - d.end() <= 36)
        })
    })
}
fn warning(text: &str, role: Role) -> Option<&'static str> {
    static BATTERY: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"\bbatt?eries?\b[^.!?]{0,40}\b(?:gonfl\w*|bombees?|deformees?)\b").unwrap()
    });
    static DENY: LazyLock<Regex> = LazyLock::new(|| {
        Regex::new(r"\b(?:pas|ni|sans|non)\b(?: \w+){0,2} (?:gonfl|bombe|deform)").unwrap()
    });
    let v = plain(text);
    if BATTERY.find_iter(&v).any(|m| !DENY.is_match(m.as_str())) {
        return Some(if role == Role::User {
            BATTERY_USER
        } else {
            BATTERY_TECH
        });
    }
    if disclosure(&v) {
        return Some(if role == Role::User { USER } else { TECH });
    }
    None
}
pub fn instruction(answer: &str, role: Role) -> &str {
    if role != Role::User {
        return answer;
    }
    let mut line = answer
        .lines()
        .map(str::trim)
        .find(|s| !s.is_empty())
        .unwrap_or_default();
    if let Some((number, rest)) = line.split_once(['.', ')'])
        && !number.is_empty()
        && number.bytes().all(|c| c.is_ascii_digit())
        && rest.starts_with(char::is_whitespace)
        && !rest.trim().is_empty()
    {
        line = rest.trim_start()
    }
    for (i, c) in line.char_indices() {
        if matches!(c, '.' | '!' | '?') && line[i + 1..].starts_with(char::is_whitespace) {
            return &line[..=i];
        }
    }
    line
}
#[derive(Default)]
pub struct Dialogue {
    alarm: Option<&'static str>,
}
impl Dialogue {
    pub fn private(&self) -> bool {
        self.alarm.is_some()
    }
    pub fn first(&mut self, text: &str, role: Role, written: bool) -> Option<String> {
        let v = plain(text);
        let write = written
            || v == plain(WRITTEN)
            || [
                "cree un ticket",
                "creer un ticket",
                "ouvre un ticket",
                "ouvrir une demande",
            ]
            .iter()
            .any(|s| v.starts_with(s));
        let current = warning(text, role);
        if !write {
            self.alarm = current;
            return current.map(str::to_owned);
        }
        self.alarm = current.or(self.alarm);
        let subject = if self.private()
            || [
                "mot de passe",
                "identifiant",
                "code sms",
                "password",
                "secret",
                "jeton",
            ]
            .iter()
            .any(|k| v.contains(k))
        {
            "Je souhaite signaler un incident. Merci de me contacter par téléphone."
        } else if matches!(
            v.trim_matches(['.', '!', ' ']),
            "" | "bonjour" | "salut" | "ca marche"
        ) || v == plain(WRITTEN)
        {
            "[Décrivez le problème et ce que vous avez déjà essayé.]"
        } else {
            text.trim()
        };
        let alarm = self.alarm.map_or(String::new(), |a| format!("{a}\n\n"));
        Some(format!(
            "{alarm}Demande écrite • brouillon local, aucun envoi\n\nBonjour,\n\n{subject}\n\nMerci.\n\nModifiez votre texte dans le champ de saisie puis choisissez Préparer. N’inscrivez aucun mot de passe."
        ))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use glpi_pilot::sheets;
    use serde_json::Value;
    fn fixture() -> Value {
        serde_json::from_str::<Value>(include_str!("../../parity/alerts.json")).unwrap()["cold"]
            .take()
    }
    #[test]
    fn cold_first_reply() {
        let data = fixture();
        for (i, role) in [Role::Tech, Role::User].into_iter().enumerate() {
            let q = data["question"].as_str().unwrap();
            let mut d = Dialogue::default();
            let alert = d.first(q, role, false).unwrap();
            assert_eq!(alert, data["warnings"][i]);
            let written = d.first(q, role, true).unwrap();
            assert!(written.starts_with(&alert) && !written.contains(q));
            assert!(d.first("", role, true).unwrap().starts_with(&alert));
            assert!(d.private());
        }
        let vectors = sheets::shipped_vectors();
        let all = sheets::all();
        assert_eq!(all.len(), 213);
        assert!(all.iter().all(|s| {
            vectors
                .get(&s.vector_text)
                .is_some_and(|v| v.iter().any(|&b| b != 0))
        }));
        println!(
            "C# / Rust • avertissement initial, deux profils. Catalogue courant • 213 fiches préindexées"
        );
    }
    #[test]
    fn do_not_trigger_on_denial_or_password_reset() {
        for text in [
            "Je n’ai jamais envoyé mes identifiants",
            "Mon mot de passe est expiré",
            "J’ai envoyé une demande de réinitialisation du mot de passe",
            "La batterie n'est pas gonflée",
        ] {
            assert!(warning(text, Role::User).is_none(), "{text}")
        }
        for text in [
            "J'ai donné mon mot de passe au faux support.",
            "J’ai communiqué mes identifiants par téléphone.",
        ] {
            assert_eq!(warning(text, Role::Admin), Some(TECH))
        }
        let mut d = Dialogue::default();
        assert!(
            d.first(
                "Crée un ticket : ma batterie est gonflée",
                Role::User,
                false
            )
            .unwrap()
            .starts_with(BATTERY_USER)
        );
        assert!(d.first("Bonjour", Role::User, false).is_none());
        assert!(!d.private());
    }
    #[test]
    fn written_request_without_previous_question_and_single_step() {
        for msg in [
            "",
            "Bonjour !",
            "Ça marche",
            WRITTEN,
            "Recherche arrêtée",
            "Question reprise",
        ] {
            assert!(
                Dialogue::default()
                    .first(msg, Role::User, true)
                    .unwrap()
                    .contains("brouillon local")
            );
        }
        let mut d = Dialogue::default();
        assert!(d.first(WRITTEN, Role::User, false).is_some());
        assert!(
            d.first("Crée un ticket pour mon écran", Role::User, false)
                .is_some()
        );
        assert!(
            !d.first("mot de passe • exemple", Role::User, true)
                .unwrap()
                .contains("exemple")
        );
        assert!(
            d.first("Mon écran est noir", Role::User, true)
                .unwrap()
                .contains("Mon écran est noir")
        );
        assert_eq!(
            instruction("Appuyez sur Windows + Espace.", Role::User),
            "Appuyez sur Windows + Espace."
        );
        assert_eq!(
            instruction("1. Appuyez sur Windows + Espace. 2. Vérifiez.", Role::User),
            "Appuyez sur Windows + Espace."
        );
        assert_eq!(
            instruction("Redémarrez. Recommencez.", Role::User),
            "Redémarrez."
        );
        assert_eq!(
            instruction("Redémarrez. Recommencez.", Role::Tech),
            "Redémarrez. Recommencez."
        );
        assert!(!HIDDEN.contains("exemple"));
    }
    #[test]
    #[ignore = "requires the original Git object for the 6.3.1 release"]
    fn released_vectors_on_cold_profile() {
        let read = |file: &str| {
            if let Some(dir) = std::env::var_os("GLPI_REFERENCE_631") {
                use sha2::{Digest, Sha256};
                let raw = std::fs::read(std::path::PathBuf::from(dir).join(file)).unwrap();
                let expected = match file {
                    "fiches-generales.json" => {
                        "26a48fad3e233a20b69651357499c822ac07beeb004eb194b33844ada4de0760"
                    }
                    "vecteurs-livres.bin" => {
                        "be5dff0ad2941ba6aec13895839a195ab370a5d73e42a4a0fd50fe3aedd95cae"
                    }
                    _ => panic!("unexpected resource"),
                };
                assert_eq!(format!("{:x}", Sha256::digest(&raw)), expected);
                return raw;
            }
            let result = std::process::Command::new("git")
                .args([
                    "show",
                    &format!(
                        "b8b521dc998dc695e1e393f50fa58309617747ce:src/GlpiPilot/Resources/{file}"
                    ),
                ])
                .output()
                .unwrap();
            assert!(result.status.success());
            result.stdout
        };
        let json = read("fiches-generales.json");
        let binary = read("vecteurs-livres.bin");
        let all = sheets::parse(std::str::from_utf8(&json).unwrap()).unwrap();
        let vectors = sheets::Vectors::read(&binary);
        let data = fixture();
        assert_eq!(all.len(), data["indexed"]);
        assert!(all.iter().all(|s| {
            vectors
                .get(&s.vector_text)
                .is_some_and(|v| v.iter().any(|&x| x != 0))
        }));
        let phrases: Vec<_> = data["sentences"]
            .as_array()
            .unwrap()
            .iter()
            .map(|t| t.as_str().unwrap())
            .collect();
        let senses = vectors.get_all(&phrases).unwrap();
        let similarities: Vec<_> = senses
            .iter()
            .map(|v| sheets::cosine(senses[0], v))
            .collect();
        let max = |v: &[f64]| v.iter().copied().fold(f64::NEG_INFINITY, f64::max);
        let leaning = max(&similarities[..12]) - max(&similarities[12..]);
        assert!((leaning - data["leaning"].as_f64().unwrap()).abs() < 1e-6);
        println!(
            "C# / Rust • 6.3.1 • 213 fiches et {} phrases vérifiées • écart de similarité {leaning}",
            senses.len()
        );
    }
}
