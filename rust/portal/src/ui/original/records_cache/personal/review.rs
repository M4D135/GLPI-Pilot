//! Explicit, offline proofreading, without a model, file access or submission.
use regex::Regex;
use serde_json::{Value, json};
use std::sync::LazyLock;

// Patterns are compiled once, not once per line. A citation or a path should
// not cause the writer to fill in someone else's template.
static IGNORE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(
    r#"(?m)^[ \t]*>[^\n]*|«[^»]*»|\b[\w.+-]+@[\w-]+\.[\w.-]+\b|(?:[A-Za-z]:\\|\\\\|https?://|/[\w.-]+/)[^\s"']*"#
).unwrap()
});
static FIELDS: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(
    r"(?im)\{\{[ \t]*([^{}\r\n]{1,60}?)[ \t]*\}\}|<<[ \t]*([^<>\r\n]{1,60}?)[ \t]*>>|\[[ \t]*(date prévue|à compléter|à renseigner|todo|tbd|\?+)[ \t]*\]|^[ \t]*(?:[^\n:]{1,40}:[ \t]*)?(à compléter|à remplir|en cours de rédaction|xxx+)[ \t]*$|^[ \t]*(date prévue)[ \t]*:[ \t]*$"
).unwrap()
});
static NEGATIVE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(
    r"(?i)\b(?:aucune?s?|sans|pas de|ni)\s+(?:pi[èe]ces?\s+jointes?|(?:fichiers?|documents?|captures?)\s+joint(?:e)?s?|p\.?j\.?)\b"
).unwrap()
});
static ATTACHMENT: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(
    r"(?i)\b(?:pi[èe]ces?\s+jointes?|ci[- ]joint(?:e)?s?|(?:documents?|fichiers?|captures?|photos?|images?)\s+joint(?:e)?s?|en p\.?j\.?)\b"
).unwrap()
});
static PROMISE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(
    r"(?i)\b(?:(?:re)?enverr|renverr|reviendr|r?appeller|relancer|interviendr|livrer|transmettr|contact(er)|fer|répondr)(?:ai|ons)\b|\b(?:je|nous|on)\s+(?:vous\s+)?(?:rappelle|recontacte|reviens|revenons|recontactons|prévois|prévu|repasse|interviens|passe)\b"
).unwrap()
});
static WHEN: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(
    r"(?i)\b(?:aujourd’hui|aujourd'hui|après-demain|demain|lundi|mardi|mercredi|jeudi|vendredi|samedi|dimanche|dans\s+\d+\s*(?:jours?|heures?|semaines?)|\d{1,2}/\d{1,2}(?:/\d{2,4})?|\d{4}-\d{2}-\d{2}|\d{1,2}\s+(?:janvier|février|mars|avril|mai|juin|juillet|août|septembre|octobre|novembre|décembre))\b"
).unwrap()
});

static INITIALS: LazyLock<Regex> = LazyLock::new(|| Regex::new(r"\b[A-Z]{3,8}\b").unwrap());

// Mask quoted text without shifting the UTF-16 offsets consumed by textarea.
// The UI only receives ranges for the exact revision it asked to review.
fn mask(text: &str) -> std::borrow::Cow<'_, str> {
    IGNORE.replace_all(text, |c: &regex::Captures<'_>| {
        " ".repeat(c[0].encode_utf16().count())
    })
}

pub(super) fn incomplete(text: &str) -> bool {
    FIELDS.is_match(&mask(text))
}

pub(super) fn review(text: &str, attachments: &[String]) -> Result<Value, &'static str> {
    if text.encode_utf16().count() > 20_000 {
        return Err("Le brouillon dépasse 20 000 caractères.");
    }
    let masked = mask(text);
    let mut fields = Vec::new();
    let (mut prev, mut offset) = (0, 0);
    let mut unfilled = Vec::new();
    for cap in FIELDS.captures_iter(&masked) {
        let term = cap
            .iter()
            .skip(1)
            .flatten()
            .next()
            .map_or("", |v| v.as_str().trim());
        let term = if term.is_empty() { "Champ vide" } else { term };
        let found = cap.get(0).unwrap();
        offset += masked[prev..found.start()].encode_utf16().count();
        let start = offset;
        offset += found.as_str().encode_utf16().count();
        prev = found.end();
        fields.push(
            json!({"label":term,"start":if cap.get(5).is_some(){offset}else{start},"end":offset}),
        );
        if !unfilled.contains(&term) {
            unfilled.push(term);
        }
    }
    let missing = attachments.iter().all(|v| v.trim().is_empty())
        && ATTACHMENT.is_match(&NEGATIVE.replace_all(&masked, " "));
    let mut promises = Vec::new();
    for phrase in masked.split(['.', '!', '?', '\n', ';']) {
        if PROMISE.is_match(phrase) {
            for date in WHEN.find_iter(phrase) {
                if !promises.contains(&date.as_str()) {
                    promises.push(date.as_str());
                }
            }
        }
    }
    let mut tips = Vec::new();
    let lower = masked.to_lowercase();
    if masked.chars().count() >= 40
        && ![
            "prochaine étape",
            "suite attendue",
            "en attente",
            "à suivre",
            "je reviendrai",
            "nous reviendrons",
            "reprise",
        ]
        .iter()
        .any(|k| lower.contains(k))
    {
        tips.push("Précisez la prochaine étape, la personne concernée et le délai.".to_owned());
    }
    if [
        "déboguer",
        "debug",
        "push",
        "hotfix",
        "workaround",
        "rollback",
    ]
    .iter()
    .any(|k| lower.contains(k))
    {
        tips.push("Expliquez les termes techniques au demandeur.".to_owned());
    }
    if masked
        .split(['.', '!', '?', '\n'])
        .any(|s| s.split_whitespace().count() > 30)
    {
        tips.push("Scindez les phrases de plus de trente mots.".to_owned());
    }
    if tips.len() < 3
        && let Some(sigle) = INITIALS.find_iter(&masked).find(|m| {
            !matches!(
                m.as_str(),
                "GLPI" | "PDF" | "USB" | "URL" | "TODO" | "TBD" | "XXX"
            ) && !masked[..m.start()].ends_with('(')
                && !masked[m.end()..].trim_start().starts_with('(')
        })
    {
        tips.push(format!(
            "Expliquez le sigle « {} » à la première occurrence.",
            sigle.as_str()
        ));
    }
    let impact = if !unfilled.is_empty() {
        Some("Complétez les champs du modèle.")
    } else if missing {
        Some("Vérifiez la pièce annoncée.")
    } else {
        None
    };
    Ok(
        json!({"fields":fields,"unfilled":unfilled,"missingAttachment":missing,"promises":promises,"tips":tips,"impact":impact}),
    )
}
#[cfg(test)]
mod tests_review {
    use super::*;

    fn r(text: &str, att: &[String]) -> serde_json::Value {
        review(text, att).unwrap()
    }

    #[test]
    fn champ_vide_detecte() {
        let v = r(
            "Bonjour, intervention le {{date}} au poste <<poste>>. [À compléter]",
            &[],
        );
        assert_eq!(v["unfilled"].as_array().unwrap().len(), 3);
        assert_ne!(v["impact"], serde_json::Value::Null);
    }

    #[test]
    fn aucune_piece_jointe_nest_pas_un_manquant() {
        let v = r(
            "Bonjour, aucune pièce jointe. Prochaine étape : contrôle demain.",
            &[],
        );
        assert_eq!(v["missingAttachment"], false);
    }

    #[test]
    fn piece_jointe_annoncee_sans_fichier() {
        let v = r("Bonjour, voir la pièce jointe ci-jointe.", &[]);
        assert_eq!(v["missingAttachment"], true);
        let v2 = r(
            "Bonjour, voir la pièce jointe ci-jointe.",
            &["rapport.pdf".into()],
        );
        assert_eq!(v2["missingAttachment"], false);
    }

    #[test]
    fn promesse_relative_non_resolue() {
        let v = r(
            "Je renverrai la capture demain. Prochaine étape : vérification.",
            &[],
        );
        let p = v["promises"].as_array().unwrap();
        assert_eq!(p.len(), 1);
        assert!(p[0].as_str().unwrap().contains("demain"));
    }

    #[test]
    fn citation_et_email_ignores() {
        let v = r(
            "> {{date}} cité par prestataire@exemple.fr\nBonjour, tout est fait. Prochaine étape : clôture.",
            &[],
        );
        assert_eq!(v["unfilled"].as_array().unwrap().len(), 0);
    }

    #[test]
    fn texte_trop_long_rejete() {
        let long = "a".repeat(60_001);
        assert!(review(&long, &[]).is_err());
    }

    #[test]
    fn max_trois_suggestions() {
        let v = r("Déboguer le push et faire un hotfix!!! ... ... ...", &[]);
        assert!(v["tips"].as_array().unwrap().len() <= 3);
    }

    #[test]
    fn exact_template_positions_after_quoted_supplementary_characters() {
        let text = "> {{ignoré}} 😀\n🛠 « {{non}} » {{date prévue}} et <<poste>>\nDate prévue : ";
        let result = r(text, &[]);
        let encoded = text.encode_utf16().collect::<Vec<_>>();
        let fields = result["fields"].as_array().unwrap();
        assert_eq!(fields.len(), 3);
        for (f, want) in fields.iter().zip(["{{date prévue}}", "<<poste>>", ""]) {
            let at = |k: &str| f[k].as_u64().unwrap() as usize;
            assert_eq!(
                String::from_utf16(&encoded[at("start")..at("end")]).unwrap(),
                want
            );
        }
        assert!(incomplete("🗓 [date prévue]"));
        assert!(!incomplete("Date prévue : jeudi\n> {{poste}}"));
    }

    #[test]
    fn local_review_is_bounded_and_distinguishes_acronyms_and_files() {
        let report = r("Voir la capture jointe. Contrôler le DHCP.", &[]);
        assert_eq!(report["missingAttachment"], true);
        assert!(report["tips"].to_string().contains("DHCP"));
        assert_eq!(
            r("DHCP (adressage automatique)", &[])["tips"],
            serde_json::json!([])
        );
        assert_eq!(r("Sans capture jointe.", &[])["missingAttachment"], false);
        let long = format!("DHCP et hotfix {}", "texte ".repeat(35));
        assert_eq!(r(&long, &[])["tips"].as_array().unwrap().len(), 3);
    }
}
