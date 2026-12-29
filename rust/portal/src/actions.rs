//! Native action transaction. A proposal is tied to one DOM and one durable
//! journal version. Neither GLPI nor assistant text is a window command.
use crate::{browser::Browser, journal::Journal};
use glpi_pilot::ticket::actions::{Binding, Form, Kind, Preview, Refusal, Visibility};
use serde::Deserialize;
use serde_json::json;
use sha2::{Digest, Sha256};
use std::{path::PathBuf, time::Instant};
pub mod command;
const INSPECT: &str = include_str!("inspect.js");
const SUBMIT: &str = include_str!("submit.js");
pub const KINDS: [Kind; 6] = [
    Kind::Status,
    Kind::Priority,
    Kind::Assignment,
    Kind::Followup,
    Kind::Task,
    Kind::Solution,
];
pub const UNCERTAIN: &str = "Résultat incertain. Vérifiez le ticket dans GLPI puis ouvrez le journal. Aucun renvoi automatique.";
pub const VERIFIED: &str =
    "Modification retrouvée dans GLPI. Rouvrez la fiche pour actualiser les données.";
const CHANGED: &str = "La fiche, le formulaire ou le profil a changé. Aucun envoi.";
const JOURNAL: &str = "Journal indisponible ou occupé. Aucun envoi.";
const MISSING: &str =
    "Ouvrez une fiche puis affichez un seul formulaire GLPI compatible pour cette action.";
type Result<T> = std::result::Result<T, &'static str>;

#[derive(Deserialize)]
struct Choice {
    value: String,
    label: String,
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Fields {
    destination: String,
    field_name: String,
    submit_name: String,
    current: String,
    choices: Vec<Choice>,
    visibility: String,
    structure: String,
    other_fields: String,
}
struct Candidate {
    form: Form,
    raw: String,
    other: String,
}
fn key(kind: Kind) -> &'static str {
    match kind {
        Kind::Assignment => "assignment",
        Kind::Status => "status",
        Kind::Priority => "priority",
        Kind::Task => "task",
        Kind::Solution => "solution",
        Kind::Followup => "followup",
    }
}
fn args(b: &Binding) -> String {
    json!({"id":b.ticket.to_string(),"installation":b.installation,
        "url":format!("{}front/ticket.form.php?id={}",b.installation,b.ticket)})
    .to_string()
}
fn inspect(browser: &Browser, kind: Kind) -> Result<(Binding, Candidate)> {
    let b = browser.binding().ok_or(MISSING)?;
    let script = format!(
        r#"(()=>{{const rows=JSON.parse(({INSPECT})({})).filter(x=>x.kind==='{}');
        return rows.length===1 ? JSON.stringify(rows[0]) : null}})()"#,
        args(&b),
        key(kind)
    );
    let value = browser.evaluate(script).ok_or(CHANGED)?;
    let raw = value.as_str().ok_or(MISSING)?;
    let f: Fields = serde_json::from_str(raw).map_err(|_| MISSING)?;
    let visibility = match f.visibility.as_str() {
        "private" => Visibility::Private,
        "public" => Visibility::Requester,
        _ => Visibility::Unknown,
    };
    let form = Form {
        kind,
        target: f.destination,
        field: f.field_name,
        button: f.submit_name,
        current: f.current,
        choices: f.choices.into_iter().map(|x| (x.value, x.label)).collect(),
        visibility,
        structure: Sha256::digest(f.structure).into(),
        snapshot: Sha256::digest(raw).into(),
    };
    form.check(&b).map_err(|_| CHANGED)?;
    if browser.binding().as_ref() != Some(&b) {
        return Err(CHANGED);
    }
    Ok((
        b,
        Candidate {
            form,
            other: f.other_fields,
            raw: raw.to_owned(),
        },
    ))
}
pub(crate) fn log(b: &Binding, check: bool) -> Result<Journal> {
    let dir = if check {
        std::env::current_dir()
            .map_err(|_| JOURNAL)?
            .join("test-journal")
    } else {
        PathBuf::from(std::env::var_os("LOCALAPPDATA").ok_or(JOURNAL)?)
            .join("GLPI-Pilot")
            .join("intentions")
    };
    Journal::open(&dir, b).map_err(|_| JOURNAL)
}
pub fn history(
    browser: &Browser,
    check: bool,
    confirm: Option<impl FnOnce(&str) -> bool>,
) -> Result<String> {
    let b = browser.binding().ok_or(MISSING)?;
    let mut journal = log(&b, check)?;
    if let Some(ask) = confirm {
        let id = journal
            .pending()
            .ok_or("Aucune opération en attente.")?
            .to_owned();
        if ask(&format!(
            "Ticket #{} • {}\nRéférence {id}\n\nAvez-vous vérifié le résultat dans GLPI ? Le déblocage permet une nouvelle action et ne renvoie rien.",
            b.ticket, b.installation
        )) {
            if browser.binding().as_ref() != Some(&b) {
                return Err(CHANGED);
            }
            if !journal.finish(&id, "contrôlé") {
                return Err(JOURNAL);
            }
        }
    }
    let pending = journal
        .pending()
        .map(|id| format!("\r\nÀ vérifier dans GLPI • {id}\r\n"))
        .unwrap_or_default();
    Ok(format!(
        "Ticket #{}\r\n{pending}\r\n{}",
        b.ticket,
        journal.report()
    ))
}
pub fn options(browser: &Browser, kind: Kind) -> Result<String> {
    let (b, c) = inspect(browser, kind)?;
    let current = &c.form.current;
    let choices = if kind.choices() {
        format!(
            "Saisissez le numéro souhaité.\r\n\r\n{}",
            c.form
                .choices
                .iter()
                .map(|(id, name)| format!("{id}   {name}"))
                .collect::<Vec<_>>()
                .join("\r\n")
        )
    } else {
        format!(
            "{}\r\n{}\r\n\r\nSaisissez le nouveau texte ci-dessous. Rien n’est envoyé avant confirmation.",
            kind.audience(c.form.visibility),
            kind.effect(c.form.visibility)
        )
    };
    Ok(format!(
        "#{} • {}\r\nValeur actuelle • {current}\r\n\r\n{choices}",
        b.ticket,
        kind.operation()
    ))
}
pub struct Proposal {
    preview: Preview,
    b: Binding,
    c: Candidate,
    version: usize,
    reference: String,
    pub message: String,
}
pub(crate) fn safe_preview(s: &str) -> bool {
    s.chars().count() <= 1600
        && s.lines().count() <= 24
        && !s
            .chars()
            .any(|c| matches!(c,'\0'|'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}'))
}
impl Proposal {
    pub fn prepare(browser: &Browser, kind: Kind, text: &str, check: bool) -> Result<Self> {
        let (b, c) = inspect(browser, kind)?;
        let journal = log(&b, check)?;
        if journal.pending().is_some() {
            return Err(UNCERTAIN);
        }
        if matches!(kind, Kind::Task | Kind::Followup) && c.form.visibility == Visibility::Unknown {
            return Err("Visibilité non vérifiable. Utilisez le formulaire GLPI.");
        }
        if !kind.choices() && text.contains(['<', '>']) {
            return Err("Saisissez du texte brut sans balises, ou utilisez l’éditeur GLPI.");
        }
        let guid = unsafe { windows::Win32::System::Com::CoCreateGuid() }.map_err(|_| JOURNAL)?;
        let reference = format!("{:08x}{:04x}", guid.data1, guid.data2);
        let preview = Preview::prepare(
            &b,
            std::slice::from_ref(&c.form),
            text,
            &reference,
            Instant::now(),
        )
        .map_err(|e| match e {
            Refusal::Unchanged => "La valeur est déjà appliquée.",
            _ => "Valeur non proposée par GLPI ou saisie invalide.",
        })?;
        let [title, before, after, who, effect] = preview.summary();
        let message = format!(
            "{title} • Ticket #{} • {}\n{who}\n{effect}\n\nAvant\n{before}\n\nAprès\n{after}\n\nAutres champs transmis\n{}\n\nConfirmer cet envoi unique ?",
            b.ticket, b.installation, c.other
        );
        if !safe_preview(&message) {
            return Err("Aperçu trop long ou ambigu. Utilisez le formulaire GLPI.");
        }
        Ok(Self {
            preview,
            b,
            c,
            version: journal.revision(),
            reference,
            message,
        })
    }
    pub fn send(self, browser: &Browser, check: bool, yes: bool) -> Result<&'static str> {
        if !yes {
            return Ok("Envoi annulé.");
        }
        let Self {
            preview,
            b,
            c,
            version,
            reference,
            ..
        } = self;
        let mut journal = log(&b, check)?;
        if journal.pending().is_some() || journal.revision() != version {
            return Err(CHANGED);
        }
        let result = preview.confirm(
            true,
            || {
                let (now, current) = inspect(browser, c.form.kind).ok()?;
                Some((now, vec![current.form]))
            },
            Instant::now,
            |_, id| journal.start(id, version),
            |_, text| {
                if browser.binding().as_ref() != Some(&b) {
                    return "changed".to_owned();
                }
                let script = format!(
                    "({SUBMIT})({},({INSPECT}),JSON.parse({}),{},{})",
                    args(&b),
                    json!(c.raw),
                    json!(text),
                    json!(reference)
                );
                browser
                    .evaluate(script)
                    .and_then(|v| v.as_str().map(str::to_owned))
                    .unwrap_or_default()
            },
        );
        match result.as_deref() {
            Ok("verified") if journal.finish(&reference, "vérifié") => Ok(VERIFIED),
            Err(Refusal::Receipt) => Err(JOURNAL),
            Ok("changed") | Err(_) => {
                if journal.pending().is_some() && !journal.finish(&reference, "annulé") {
                    return Err(UNCERTAIN);
                }
                Err(CHANGED)
            }
            _ => Err(UNCERTAIN),
        }
    }
}
#[cfg(test)]
mod tests {
    #[test]
    fn ambiguous_previews_are_rejected() {
        assert!(!super::safe_preview("Privé\u{202e}public"));
        assert!(!super::safe_preview(&"ligne\n".repeat(40)));
        assert!(!super::safe_preview(&"x".repeat(1601)));
    }
}
