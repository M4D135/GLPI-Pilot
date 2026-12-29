//! Parse only explicit, operator-entered commands. No model-selected mutations.
use super::*;
use regex::Regex;
use std::sync::LazyLock;
const TARGET: &str = r"(?:(?:le\s+|du\s+|au\s+|sur\s+le\s+)?(?:ticket\s*)?(?:n[°º]\s*)?#?(?<id>[1-9][0-9]{0,15})|(?:(?:de|sur|à)\s+)?(?<current>ce ticket))";
const CLARIFY: &str = "Précisez une action et un ticket. Par exemple « Ferme le ticket #42 », « Commente le ticket #42 : diagnostic terminé » ou « Mets la priorité du ticket #42 à haute ».";
const REVIEW: &str = "Ouvrez une seule fiche puis indiquez son numéro et l’action. Exemples • Commente le ticket #42 : diagnostic terminé • Mets le statut du ticket #42 à résolu.\r\nL’aperçu reprend la fiche et le formulaire ouverts. Aucun envoi sans confirmation.";
static COMMANDS: LazyLock<Vec<(&str, Regex)>> = LazyLock::new(|| {
    [
        (
            "close",
            r"(?:ferme[rz]?|cl[oô]ture[rz]?|clos|clore)\s+",
            r"",
        ),
        (
            "followup",
            r"(?:commente[rz]?|(?:ajoute[rz]?|publie[rz]?)\s+(?:un\s+)?(?:suivi|commentaire))\s+",
            r"\s*(?::|avec\s+(?:le\s+message\s+)?)\s*(?<value>[\s\S]+)",
        ),
        (
            "task",
            r"(?:ajoute[rz]?|cr[ée]e[rz]?)\s+(?:une\s+)?t[âa]che\s+",
            r"\s*:\s*(?<value>[\s\S]+)",
        ),
        (
            "solution",
            r"(?:ajoute[rz]?|documente[rz]?|propose[rz]?)\s+(?:une\s+|la\s+)?solution\s+",
            r"\s*:\s*(?<value>[\s\S]+)",
        ),
        (
            "priority",
            r"(?:change[rz]?|modifie[rz]?|mets?|mettre)\s+(?:la\s+)?priorit[ée]\s+",
            r"\s+(?:[aà]|en|sur)\s+(?<value>.+?)",
        ),
        (
            "status",
            r"(?:change[rz]?|modifie[rz]?|mets?|mettre)\s+(?:le\s+)?statut\s+",
            r"\s+(?:[aà]|en|sur)\s+(?<value>.+?)",
        ),
        (
            "status",
            r"(?:passe[rz]?|mets?|mettre)\s+",
            r"\s+(?:en|au statut)\s+(?<value>.+?)",
        ),
        (
            "assignment",
            r"(?:affecte[rz]?|assigne[rz]?|attribue[rz]?)\s+",
            r"\s+[aà]\s+(?<value>.+?)",
        ),
    ]
    .into_iter()
    .map(|(kind, start, end)| {
        (
            kind,
            Regex::new(&format!("(?i)^{start}{TARGET}{end}$")).unwrap(),
        )
    })
    .collect()
});
static PLEASE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)^(?:merci de|peux[- ]tu|pourrais[- ]tu|veuillez)\s+").unwrap()
});
static WRITE: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"(?i)^(?:ferm|cl[oô]tur|clos\b|clore|comment(?:e|é)|ajout|publi|affect|assign|attribu|chang|modifi|met\b|mets\b|mettr|pass|cr[ée][ée]|document|propos|supprim|purg|effac|r[ée]ouvr|r[ée]sou)[\w-]*\b").unwrap()
});

fn normalized(text: &str) -> String {
    glpi_pilot::context::plain(text)
        .split(|c: char| !c.is_alphanumeric())
        .filter(|w| !w.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
#[derive(serde::Serialize)]
#[serde(rename_all = "camelCase")]
struct Command<'a> {
    kind: &'static str,
    id: &'a str,
    from_conversation: bool,
    value: &'a str,
    message: &'static str,
}

fn parse(input: &str) -> Command<'_> {
    let s = input.trim();
    let text = PLEASE.find(s).map_or(s, |m| &s[m.end()..]);
    for &(kind, ref pattern) in &*COMMANDS {
        let q = if kind == "close" {
            text.trim_end_matches(['?', '.', '!']).trim_end()
        } else {
            text
        };
        let Some(m) = pattern.captures(q) else {
            continue;
        };
        let mut value = m.name("value").map_or("", |v| v.as_str().trim());
        if matches!(kind, "priority" | "status" | "assignment") {
            value = value
                .trim_end_matches(['?', '.'])
                .trim()
                .trim_matches(['«', '»', '"'])
                .trim()
        }
        if kind == "close" {
            value = "6"
        }
        if kind == "status" {
            value = match normalized(value).as_str() {
                "attribue" | "cours attribue" | "en cours attribue" => "2",
                "planifie" | "cours planifie" | "en cours planifie" => "3",
                "attente" | "en attente" => "4",
                "resolu" => "5",
                "clos" | "cloture" => "6",
                "nouveau" => "1",
                _ => value,
            }
        }
        return Command {
            kind: if kind == "close" { "status" } else { kind },
            id: m.name("id").map_or("", |v| v.as_str()),
            from_conversation: m.name("current").is_some(),
            value,
            message: "",
        };
    }
    let write = WRITE.is_match(text);
    Command {
        kind: if write { "clarify" } else { "search" },
        id: "",
        from_conversation: false,
        value: "",
        message: if write { CLARIFY } else { "" },
    }
}
fn choice<'a>(choices: &'a [(String, String)], value: &str) -> Result<&'a str> {
    let label = normalized(value);
    let mut matching = choices
        .iter()
        .filter(|(id, name)| id == value || !label.is_empty() && normalized(name) == label);
    match (matching.next(), matching.next()) {
        (Some((id, _)), None) => Ok(id),
        _ => Err("Précisez un choix unique proposé par GLPI pour ce ticket."),
    }
}
pub fn help() -> &'static str {
    REVIEW
}
pub fn prepare(browser: &Browser, text: &str, check: bool) -> Result<Proposal> {
    if text.encode_utf16().count() > 2000 || !safe_preview(text) {
        return Err(CLARIFY);
    }
    let cmd = parse(text);
    let kind = KINDS
        .into_iter()
        .find(|k| key(*k) == cmd.kind)
        .ok_or(CLARIFY)?;
    let b = browser.binding().ok_or(MISSING)?;
    if cmd.from_conversation || cmd.id != b.ticket.to_string() || cmd.value.is_empty() {
        return Err(CHANGED);
    }
    let (observed, c) = inspect(browser, kind)?;
    if observed != b {
        return Err(CHANGED);
    }
    let value = if kind.choices() {
        choice(&c.form.choices, cmd.value)?
    } else {
        cmd.value
    };
    let p = Proposal::prepare(browser, kind, value, check)?;
    if p.b != b || p.c.form.snapshot != c.form.snapshot || browser.binding().as_ref() != Some(&b) {
        return Err(CHANGED);
    }
    Ok(p)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn exact_reference_commands_and_choice_ambiguity() {
        let rows: serde_json::Value =
            serde_json::from_str(include_str!("../../../parity/relais-actions.json")).unwrap();
        for row in rows.as_array().unwrap() {
            let q = row["question"].as_str().unwrap();
            assert_eq!(json!(parse(q)), row["result"], "{q}")
        }
        let choices = vec![
            ("1".into(), "Très haute".into()),
            ("2".into(), "TRES HAUTE".into()),
        ];
        assert!(choice(&choices, "très haute").is_err());
        assert_eq!(choice(&choices, "2"), Ok("2"));
        assert!(choice(&choices, "3").is_err());
        assert_eq!(choice(&choices[..1], "tres haute"), Ok("1"));
    }
}
