//! New ticket transaction. Ticket zero identifies only the per-site intent log.
//! The proposal is never cloned, serialized on disk or exposed to the page.
use crate::{actions, browser::Browser};
use glpi_pilot::ticket::actions::Binding;
use serde::Deserialize;
use serde_json::{Value, json};
use std::time::{Duration, Instant};
const DOM: &str = include_str!("creation.js");
const CHANGED: &str =
    "La session, le profil ou le formulaire de création a changé. Préparez un nouvel aperçu.";
const FORM: &str = "Ouvrez un formulaire GLPI vierge compatible en texte brut. Vérifiez le demandeur, les droits et les champs obligatoires.";
const LOG: &str = "Journal des créations indisponible ou occupé. Aucun envoi.";
pub const UNKNOWN: &str = "La création n’a pas pu être vérifiée. Consultez vos tickets dans GLPI avant toute nouvelle tentative.";
pub const CANCEL: &str = "Création annulée. Aucun envoi.";
pub const HELP: &str = "Saisissez le titre sur la première ligne et la description en dessous. Vérifiez d’abord vos demandes ouvertes pour éviter un doublon.\r\n\r\nL’aperçu dure deux minutes. Le journal permet de lever une incertitude après vérification dans GLPI.";
type Result<T> = std::result::Result<T, &'static str>;

fn clean(value: &str, body: bool) -> Result<String> {
    let s = value.replace("\r\n", "\n");
    let s = s.trim();
    if s.is_empty()
        || s.encode_utf16().count() > if body { 16000 } else { 250 }
        || s.chars()
            .any(|c| c.is_control() && !(body && matches!(c, '\n' | '\t')))
    {
        return Err(if body {
            "La description doit contenir de 1 à 16 000 caractères."
        } else {
            "Le titre doit contenir de 1 à 250 caractères sur une ligne."
        });
    }
    Ok(s.into())
}
fn receipt<'a>(url: &'a str, home: &str) -> Option<&'a str> {
    let id = url
        .strip_prefix(home)?
        .strip_prefix("front/ticket.form.php?id=")?;
    ((1..=19).contains(&id.len()) && !id.starts_with('0') && id.bytes().all(|c| c.is_ascii_digit()))
        .then_some(id)
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Form {
    scope: [String; 2],
    fields: Vec<[String; 3]>,
    title: String,
    body: String,
    title_max: i32,
    body_max: i32,
}
fn number(s: &str) -> bool {
    !s.is_empty() && s.len() <= 20 && s.bytes().all(|c| c.is_ascii_digit())
}
impl Form {
    fn summary(&self, title: &str, body: &str) -> Result<String> {
        let [profile, entity] = &self.scope;
        if !number(profile)
            || profile.starts_with('0')
            || !number(entity)
            || !self.title.trim().is_empty()
            || !self.body.trim().is_empty()
        {
            return Err(FORM);
        }
        for (s, m) in [(title, self.title_max), (body, self.body_max)] {
            if m >= 0 && s.encode_utf16().count() > m as usize {
                return Err(
                    "Le titre ou la description dépasse la longueur admise par ce formulaire GLPI.",
                );
            }
        }
        let mut defaults = format!("Profil GLPI {profile} • Entité {entity}");
        let mut seen = std::collections::BTreeSet::new();
        for [name, value, label] in &self.fields {
            let key = name.strip_suffix("[]").unwrap_or(name);
            if !seen.insert(key) || value.chars().chain(label.chars()).any(char::is_control) {
                return Err(FORM);
            }
            let caption = match key {
                "id" if matches!(value.as_str(), "" | "-1" | "0") => continue,
                "add" => continue,
                "entities_id" if value == entity => continue,
                "_users_id_requester" if number(value) && !value.starts_with('0') => "Demandeur",
                "itilcategories_id" if value != "0" => "Catégorie",
                "type" => "Type",
                "urgency" => "Urgence",
                "impact" => "Impact",
                "priority" => "Priorité",
                "status" => "Statut",
                "locations_id" => "Lieu",
                "requesttypes_id" => "Source",
                "_users_id_assign" => "Technicien",
                "_groups_id_assign" => "Groupe",
                "_users_id_observer" => "Observateur",
                "_users_id_recipient" => "Auteur",
                _ => return Err(FORM),
            };
            if !number(value) {
                return Err(FORM);
            }
            defaults.push_str(&format!("\n{caption} • {value} {label}"));
        }
        if !seen.contains("add") || !seen.contains("_users_id_requester") {
            return Err(FORM);
        }
        Ok(defaults)
    }
}
fn read(b: &Browser) -> Result<Value> {
    b.create_evaluate(format!("({DOM})({},null,null)", json!(b.site.create())))
        .filter(Value::is_object)
        .ok_or(FORM)
}
fn fresh(start: Instant, now: Instant) -> bool {
    now.checked_duration_since(start)
        .is_some_and(|age| age < Duration::from_secs(120))
}
pub struct Draft {
    binding: Binding,
    state: Value,
    data: Value,
    started: Instant,
    revision: usize,
    pub message: String,
}
impl Draft {
    pub fn prepare(b: &Browser, input: &str, check: bool) -> Result<Self> {
        let binding = b.create_binding().ok_or(FORM)?;
        let (a, t) = input.split_once('\n').unwrap_or((input, ""));
        let title = clean(a, false)?;
        let body = clean(t, true)?;
        if title.contains(['<', '>']) || body.contains(['<', '>']) {
            return Err("Utilisez le formulaire GLPI pour les balises.");
        }
        let state = read(b)?;
        let form: Form = serde_json::from_value(state.clone()).map_err(|_| FORM)?;
        let defaults = form.summary(&title, &body)?;
        let message = format!(
            "Créer un ticket • {}\n{defaults}\n\nTitre\n{title}\n\nDescription\n{body}\n\nLes destinataires GLPI pourront lire ce texte. Confirmez-vous cette création unique ?",
            binding.installation
        );
        if !actions::safe_preview(&message) {
            return Err("Aperçu trop long ou ambigu. Utilisez le formulaire GLPI.");
        }
        let j = actions::log(&binding, check)?;
        if j.pending().is_some() {
            return Err(UNKNOWN);
        }
        let data = json!({"state":state,"title":title,"body":body});
        Ok(Self {
            binding,
            state,
            data,
            started: Instant::now(),
            revision: j.revision(),
            message,
        })
    }
    pub fn send(self, b: &Browser, check: bool, confirmed: bool) -> Result<String> {
        if !confirmed {
            return Ok(CANCEL.into());
        }
        let current = || {
            b.create_binding().as_ref() == Some(&self.binding)
                && fresh(self.started, Instant::now())
        };
        if !current() || read(b)? != self.state || !current() {
            return Err(CHANGED);
        }
        let mut j = actions::log(&self.binding, check)?;
        let guid = unsafe { windows::Win32::System::Com::CoCreateGuid() }.map_err(|_| LOG)?;
        let id = format!("{:08x}{:04x}", guid.data1, guid.data2);
        if !j.start(&id, self.revision) {
            return Err(CHANGED);
        }
        if !current() {
            return Err(if j.finish(&id, "annulé") {
                CHANGED
            } else {
                UNKNOWN
            });
        }
        let url = json!(b.site.create());
        let data = self.data;
        let result = b
            .create_evaluate(format!("({DOM})({url},{data},null)"))
            .ok_or(UNKNOWN)?;
        let ticket =
            receipt(result.as_str().ok_or(UNKNOWN)?, &self.binding.installation).ok_or(UNKNOWN)?;
        if b.create_binding().as_ref() != Some(&self.binding)
            || b.create_evaluate(format!("({DOM})({url},{data},{})", json!(ticket)))
                != Some(json!(true))
            || !j.finish(&id, "vérifié")
        {
            return Err(UNKNOWN);
        }
        Ok(format!("Ticket #{ticket} créé et relu dans GLPI."))
    }
}
pub fn journal(b: &Browser, check: bool, ask: impl FnOnce(&str) -> bool) -> Result<String> {
    let binding = b.create_binding().ok_or(FORM)?;
    let mut j = actions::log(&binding, check)?;
    if let Some(id) = j.pending().map(str::to_owned)
        && ask(&format!(
            "Création à vérifier • {}\nAvez-vous contrôlé dans GLPI le résultat de la demande {id} ? Le déblocage autorise une nouvelle création. Aucun renvoi.",
            binding.installation
        ))
        && (b.create_binding().as_ref() != Some(&binding) || !j.finish(&id, "contrôlé"))
    {
        return Err(CHANGED);
    }
    Ok(j.report().replace("de la fiche", "des créations"))
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn creation_reference_631() {
        let r: Value = serde_json::from_str(include_str!("../../parity/creation.json")).unwrap();
        let cases = r["cases"].as_array().unwrap();
        assert_eq!(cases.len(), 16);
        for c in cases {
            let text = c["part"]
                .as_str()
                .unwrap()
                .repeat(c["times"].as_u64().unwrap() as usize)
                + c["extra"].as_str().unwrap();
            let got = clean(&text, c["body"].as_bool().unwrap());
            assert_eq!(got.as_ref().err().copied().unwrap_or(""), c["message"]);
            let s = got.unwrap_or_default();
            let len = s.encode_utf16().count();
            assert_eq!(len as u64, c["length"]);
            if len <= 30 {
                assert_eq!(s, c["shortText"]);
            }
        }
        for c in r["receipts"].as_array().unwrap() {
            assert_eq!(
                receipt(c["url"].as_str().unwrap(), "https://glpi.invalid/support/")
                    .unwrap_or_default(),
                c["id"]
            );
        }
        assert_eq!(UNKNOWN, r["unknown"]);
    }
    #[test]
    fn creation_exact_deadline() {
        let now = Instant::now();
        assert!(fresh(now, now + Duration::from_millis(119999)));
        assert!(!fresh(now, now + Duration::from_secs(120)));
        assert!(!fresh(now, now - Duration::from_secs(1)));
    }
    #[test]
    fn creation_refuses_unclear_defaults() {
        let mut f = Form {
            scope: ["2".into(), "0".into()],
            title: String::new(),
            body: String::new(),
            title_max: 3,
            body_max: 4,
            fields: vec![
                ["add".into(), "ok".into(), "".into()],
                ["_users_id_requester".into(), "7".into(), "Alice".into()],
            ],
        };
        assert!(f.summary("a😀", "test").unwrap().contains("Alice"));
        assert!(f.summary("ab😀", "test").is_err());
        assert!(f.summary("a", "tests").is_err());
        for name in [
            "_users_id_requester[]",
            "tickets_id",
            "update",
            "id",
            "entities_id",
            "_filename",
            "_custom",
        ] {
            f.fields.push([name.into(), "1".into(), "".into()]);
            assert!(f.summary("a", "b").is_err());
            f.fields.pop();
        }
        f.title = "déjà rempli".into();
        assert!(f.summary("a", "b").is_err());
    }
}
