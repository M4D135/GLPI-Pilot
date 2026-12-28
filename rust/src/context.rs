//! Compatibility of remedies with the current request, before ranking or displaying them.

use regex::Regex;
use std::collections::HashSet;
use std::sync::LazyLock;
use unicode_normalization::UnicodeNormalization;

// Keep these expressions aligned with Assistant/RemedyContext.cs. Compile once per process.
macro_rules! patterns {
    ($($name:ident = $pattern:literal;)+) => {
        $(static $name: LazyLock<Regex> =
            LazyLock::new(|| Regex::new($pattern).expect(stringify!($name)));)+
    };
}

patterns! {
    PROFILE_CHANGE = r"\b(?:supprim|suppression|effac|recre|reinitialis|ecras|purg|renomm)\w*\b[^;!?]{0,55}\b(?:ntuser\.dat|profil (?:windows|utilisateur|local)|dossier appdata)\b";
    DAMAGED_PROFILE = r"\b(?:profil(?: utilisateur| windows| local){0,3}(?: est)? (?:corrompu|endommage|inutilisable)|corruption du profil|ntuser\.dat (?:est )?corrompu)\b";
    BACKUP = r"\b(?:sauvegarde|copie)(?: du profil)? (?:est )?(?:verifiee|validee|confirmee|testee)\b";
    UNCONFIRMED = r"\b(?:(?:aucune?|sans|pas de|plus de|non|doute sur la) (?:copie|sauvegarde|corruption)|(?:sauvegarde|copie|profil) (?:du profil )?(?:non |pas |a verifier|incertain|absent|manquant)|(?:corrompu|endommage|verifiee|validee|confirmee|testee) *\?)";

    WIRING = r"\b(?:brassage|patch[ -]?panel|switch|commutateur|baie|prise (?:murale|reseau|rj45)|cable (?:reseau|ethernet)|voyant (?:reseau|vert)|port (?:physique|est down))\b";
    JACK = r"\bport (?:n[°o] ?)?(\d{1,5}(?:/\d{1,4}){0,3})\b";
    PANEL = r"\b(?:patch[ -]?panel|panneau de brassage|baie) (?:n[°o] ?)?([a-z]{0,5}-?\d{1,5}[a-z]?)\b";
    INTERFACE = r"\b(?:gigabitethernet|gi|fastethernet|fa|ethernet) ?(\d{1,4}(?:/\d{1,4}){1,3})\b";

    SPACE_AVAILABLE = r"\b(?:il (?:me )?reste (?:encore )?(?:de la place|de l'espace|assez (?:de place|d'espace))|j'ai (?:encore |assez )?(?:de la place|de l'espace|d'espace|de place)|(?:disque|stockage) (?:dur )?n'est pas (?:plein|sature)|espace (?:disque )?suffisant)\b";
    CLEAN_UP = r"\b(?:liber\w* (?:de la place|de l'espace|l'espace)|nettoyage (?:du |de )?disque|vid\w* la corbeille|supprim\w* (?:les |des )?fichiers temporaires)\b";
    ENTRANCE = r"\b(?:portillon|tourniquet|batiment|immeuble|porte|entree|controle d'acces|impossible de (?:rentrer|entrer))\b";
    COMPUTER_READER = r"\b(?:carte a puce|smart ?card|lecteur (?:de (?:badge|carte) )?usb|port usb|services\.msc)\b";
    WINDOWS_UPDATE = r"\b(?:windows update|mises? a jour (?:de |pour )?windows)\b";
    OTHER_TASK = r"\b(?:profsvc|signatures? outlook|dossier (?:des? |de la )?signatures?|microsoft\\signatures|licence (?:office|microsoft)|adobe reader|exclusions? (?:de l'|de |d')?(?:antivirus|avast))\b";
}

/// RelaisMemoryRules.Fold uses compatibility decomposition before matching.
pub fn memory_key(text: &str) -> String {
    static SKIP: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"[\p{Mn}\p{Cf}]").unwrap());
    let source = text.nfkd().collect::<String>();
    let mut result = String::new();
    for c in SKIP.replace_all(&source, "").chars() {
        if c.len_utf16() == 1 && (c.is_alphabetic() || c.is_numeric()) {
            result.extend(c.to_lowercase());
        } else if !result.is_empty() && !result.ends_with(' ') {
            result.push(' ')
        }
    }
    result.truncate(result.trim_end().len());
    result
}
/// Canonical display label. Preserve accents and punctuation in participant identities.
pub fn technician_display(value: &str) -> String {
    value
        .nfc()
        .collect::<String>()
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
}
/// WordRoots.Plain works on decomposed UTF-16 code units. A surrogate pair is kept as-is.
pub fn plain(text: &str) -> String {
    static NON_SPACING: LazyLock<Regex> =
        LazyLock::new(|| Regex::new(r"[\p{Mn}&&\x{0000}-\x{FFFF}]").unwrap());
    let decomposed: String = text.nfd().collect();
    let mut result = String::with_capacity(text.len());
    let mut space = false;
    for c in NON_SPACING.replace_all(&decomposed, "").chars() {
        if c.is_whitespace() {
            space = !result.is_empty();
            continue;
        }
        if space {
            result.push(' ');
            space = false;
        }
        result.push(match c {
            '’' | '‘' | '\u{0060}' | '´' => '\'',
            '«' | '»' | '“' | '”' => '"',
            '‐' | '‑' | '–' | '—' => '-',
            '‹' => '<',
            _ if c.len_utf16() == 2 => c,
            _ => c.to_lowercase().next().unwrap(),
        });
    }
    result
}

// Keep each type of label separate. A room number cannot confirm a switch port.
struct Labels {
    pattern: &'static Regex,
    given: HashSet<String>,
}

impl Labels {
    fn new(pattern: &'static Regex, said: &str) -> Self {
        let given = pattern
            .captures_iter(said)
            .map(|m| m[1].to_owned())
            .collect();
        Self { pattern, given }
    }

    fn borrowed(&self, answer: &str) -> bool {
        self.pattern
            .captures_iter(answer)
            .any(|m| !self.given.contains(&m[1]))
    }
}

/// Facts established by the person asking, independent of the candidate answers.
pub struct RemedyContext {
    profile: bool,
    wiring: bool,
    free: bool,
    door: bool,
    update: bool,
    panels: Labels,
    interfaces: Labels,
    jacks: Labels,
}

impl RemedyContext {
    pub fn new(said: &str, published_only: bool) -> Self {
        let said = plain(said);
        Self {
            profile: !published_only
                && DAMAGED_PROFILE.is_match(&said)
                && BACKUP.is_match(&said)
                && !UNCONFIRMED.is_match(&said),
            wiring: WIRING.is_match(&said),
            free: SPACE_AVAILABLE.is_match(&said),
            door: said.contains("badge")
                && ENTRANCE.is_match(&said)
                && !COMPUTER_READER.is_match(&said),
            update: WINDOWS_UPDATE.is_match(&said) && !OTHER_TASK.is_match(&said),
            panels: Labels::new(&PANEL, &said),
            interfaces: Labels::new(&INTERFACE, &said),
            jacks: Labels::new(&JACK, &said),
        }
    }

    /// Explicitly typed text, even empty, takes precedence over any imported ticket text.
    pub fn for_question(
        typed: Option<&str>,
        before: &str,
        message: &str,
        published_only: bool,
    ) -> Self {
        match typed {
            Some(said) => Self::new(said, published_only),
            None => Self::new(&format!("{before}\n{message}"), published_only),
        }
    }

    /// Use an empty title for a line of advice without a source.
    pub fn fits(&self, answer: &str, title: &str) -> bool {
        let text = plain(answer);
        if !self.profile && PROFILE_CHANGE.is_match(&text) {
            return false;
        }
        if self.panels.borrowed(&text)
            || self.interfaces.borrowed(&text)
            || (self.wiring || WIRING.is_match(&text)) && self.jacks.borrowed(&text)
        {
            return false;
        }
        if !self.free && !self.door && !self.update {
            return true;
        }
        // A title that mentions Windows Update does not make an Outlook fix relevant.
        let unrelated_to_update = self.update && !WINDOWS_UPDATE.is_match(&text);
        let subject = if title.is_empty() {
            text
        } else {
            format!("{} {text}", plain(title))
        };
        !(self.free && CLEAN_UP.is_match(&subject)
            || self.door && COMPUTER_READER.is_match(&subject)
            || unrelated_to_update && OTHER_TASK.is_match(&subject))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const PROFILE: &str = "Mon profil utilisateur Windows local est corrompu, le diagnostic est confirmé et la sauvegarde vérifiée.";
    const CHANGE: &str = "Supprimez le profil utilisateur corrompu.";

    #[test]
    fn plain_matches_the_french_text_normalization() {
        assert_eq!(
            plain("  ÉTÉ\t\n «L’ACCÈS»\u{a0}au\u{202f}réseau  "),
            "ete \"l'acces\" au reseau"
        );
        assert_eq!(plain("‘´\u{0060}‐‑–—‹“”"), "'''----<\"\"");
        assert_eq!(plain(""), "");
    }

    #[test]
    fn profile_change_requires_a_diagnosis_a_backup_and_technician_access() {
        let locked = RemedyContext::new(
            "Mon compte Windows est verrouillé et je ne peux plus ouvrir ma session.",
            false,
        );
        assert!(locked.fits(
            "Vérifiez le verrouillage du compte dans la console Active Directory.",
            ""
        ));
        for change in [
            "Effacez le fichier NTUSER.DAT corrompu dans le profil local et recréez le profil utilisateur.",
            "Supprimez le profil utilisateur local endommagé puis recréez-le.",
        ] {
            assert!(!locked.fits(change, ""));
            assert!(!RemedyContext::new(PROFILE, true).fits(change, ""));
            assert!(RemedyContext::new(PROFILE, false).fits(change, ""));
        }
        for uncertain in [
            "aucune sauvegarde vérifiée",
            "pas de copie validée",
            "sauvegarde vérifiée ?",
            "aucune sauvegarde",
        ] {
            let said = format!("Profil local corrompu, {uncertain}");
            assert!(!RemedyContext::new(&said, false).fits(CHANGE, ""), "{said}");
        }
        assert!(!RemedyContext::new("Sauvegarde vérifiée.", false).fits(CHANGE, ""));
    }

    #[test]
    fn a_ticket_cannot_replace_the_words_the_technician_typed() {
        let before = "Profil local endommagé.";
        let message = "Copie du profil validée.";
        assert!(RemedyContext::for_question(None, before, message, false).fits(CHANGE, ""));
        for typed in ["", "Compte verrouillé", before, message] {
            assert!(
                !RemedyContext::for_question(Some(typed), before, message, false).fits(CHANGE, "")
            );
        }
    }

    #[test]
    fn a_physical_port_and_its_panel_must_both_match() {
        let socket = RemedyContext::new(
            "La prise murale du bureau 14 ne fonctionne plus, le voyant réseau reste éteint.",
            false,
        );
        let panel = "La prise murale est raccordée au port 14 du panneau de brassage B2, le voyant reste éteint.";
        let known = RemedyContext::new(panel, false);
        assert!(socket.fits("Testez la prise murale avec un autre câble réseau.", ""));
        assert!(!socket.fits("Vérifiez le port 14.", ""));
        for answer in [
            "Vérifiez le câble sur le port 14 du panneau de brassage B2.",
            "Vérifiez le câble sur le port 14 du patch panel B2.",
        ] {
            assert!(!socket.fits(answer, ""));
            assert!(known.fits(answer, ""));
            assert!(!RemedyContext::new(&panel.replace("B2", "C4"), false).fits(answer, ""));
        }
        assert!(!known.fits("Vérifiez le port 14 puis le port 15.", ""));
        assert!(
            RemedyContext::new("Le portail refuse la connexion.", false)
                .fits("Vérifiez le port 443.", "")
        );
    }

    #[test]
    fn a_switch_interface_is_matched_as_a_whole() {
        let context = RemedyContext::new("Le voyant vert de Gi 0/12 est éteint.", false);
        assert!(context.fits("Contrôlez GigabitEthernet0/12.", ""));
        assert!(!context.fits("Contrôlez GigabitEthernet0/1.", ""));
        assert!(!context.fits("Contrôlez le port 0/12.", ""));
    }

    #[test]
    fn an_error_code_alone_does_not_identify_the_operation() {
        let update = RemedyContext::new(
            "La mise à jour Windows échoue avec le code 0x80070005.",
            false,
        );
        let outlook = RemedyContext::new(
            "La signature Outlook ne peut pas être enregistrée, erreur 0x80070005.",
            false,
        );
        let advice = "Corrigez les droits du dossier des signatures Outlook.";
        assert!(update.fits(
            "Relancez la recherche de mises à jour dans Windows Update.",
            ""
        ));
        assert!(!update.fits(advice, ""));
        assert!(!update.fits(advice, "Windows Update"));
        assert!(outlook.fits(advice, ""));
    }

    #[test]
    fn unrelated_sheets_notes_and_advice_are_filtered_but_a_general_check_survives() {
        let sheets: serde_json::Value = serde_json::from_str(include_str!(
            "../../src/GlpiPilot/Resources/fiches-generales.json"
        ))
        .unwrap();
        for (title, wrong, right, advice) in [
            (
                "Libérer de l'espace disque",
                "La synchro est bloquée. Le disque est plein ? Non, il reste de la place.",
                "La synchro est bloquée, le disque est plein et il ne reste plus de place.",
                "Libérez de l’espace disque en vidant la corbeille.",
            ),
            (
                "Carte à puce ou lecteur de badge non reconnu",
                "Le lecteur de badge à l’entrée ne s’allume plus. Impossible de rentrer dans le bâtiment.",
                "Le lecteur de badge USB branché sur mon PC ne reconnaît plus ma carte à puce.",
                "Rebranchez le lecteur de carte à puce sur un autre port USB du PC.",
            ),
        ] {
            let sheet = sheets
                .as_array()
                .unwrap()
                .iter()
                .find(|row| row["titre"] == title)
                .unwrap();
            let answer = sheet["reponse"].as_str().unwrap();
            for (said, fits) in [(wrong, false), (right, true)] {
                let requester = RemedyContext::new(said, true);
                let technician = RemedyContext::new(said, false);
                assert_eq!(requester.fits(answer, title), fits, "{said}");
                assert_eq!(technician.fits(advice, "Note du service"), fits, "{said}");
                assert_eq!(requester.fits(advice, ""), fits, "{said}");
                assert!(requester.fits("Relevez le message affiché.", ""));
            }
        }
    }
}
