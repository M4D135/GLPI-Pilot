//! Original WebView handlers for the 11 remaining Relais live-agent, library-ask,
//! and public-file operations:
//! - `relais.agent.{connect,ask,recover,open}`
//! - `relais.observed.forget`
//! - `library.relais.ask`
//! - `relais.files.{assist,web,link,browse,folder}`
//!
//! Enforces strict audience boundaries (`USER_OPERATIONS`), explicit confirmation,
//! public-URL allowlists, and honest errors whenever no live GLPI session is attached.
use super::*;
use crate::files::Owner;
use glpi_pilot::copies::public::Question;
use std::collections::BTreeSet;

pub(super) const OPS: &[&str] = &[
    "relais.agent.connect",
    "relais.agent.ask",
    "relais.agent.recover",
    "relais.agent.open",
    "relais.observed.forget",
    "library.relais.ask",
    "relais.files.assist",
    "relais.files.web",
    "relais.files.link",
    "relais.files.browse",
    "relais.files.folder",
];

const ERR_NO_SOURCE: &str = "Choisissez une source GLPI dans Données.";
const ERR_NEED_LIVE: &str =
    "Ouvrez une session technique GLPI en direct et confirmez l’effacement.";
const ERR_ASK_EMPTY: &str = "Saisissez une demande.";
const ERR_NO_LIVE_SESSION: &str = "Aucune session GLPI en direct n’est ouverte dans cette fenêtre. Utilisez les outils Rust ou la bibliothèque locale.";
const ERR_CONVERSATION_EXPIRED: &str = "La conversation a expiré. Relancez la recherche.";
const ERR_NO_RECOVER: &str = "Aucune conversation interrompue à reprendre.";
const ERR_SOURCE_MISSING: &str = "Cette source ne fait plus partie de la conversation.";
const ERR_APPROVED_QUESTION: &str =
    "Confirmez le texte public exact de la recherche (300 caractères maximum).";
const ERR_LINK_EXPIRED: &str = "Relancez la recherche avant d’ouvrir cette source.";
const ERR_FILE_QUESTION: &str = "Indiquez le résultat souhaité.";
const COPY_FORMATS: &[&str] = &["xlsx", "docx", "pdf", "csv", "tsv", "md", "txt"];

#[derive(Default)]
pub(super) struct State {
    last_public_links: Option<(Owner, BTreeSet<String>)>,
}

impl State {
    pub(super) fn clear(&mut self) {
        self.last_public_links = None;
    }

    pub(super) fn record_public_links(&mut self, owner: Owner, links: BTreeSet<String>) {
        self.last_public_links = Some((owner, links));
    }

    pub(super) fn check_public_link(&self, owner: &Owner, url: &str) -> Local<()> {
        let Some((saved_owner, links)) = &self.last_public_links else {
            return Err(ERR_LINK_EXPIRED);
        };
        if saved_owner != owner || !links.contains(url) {
            return Err(ERR_LINK_EXPIRED);
        }
        Ok(())
    }
}

pub(super) fn approved_public_question(a: &Value) -> Local<Question> {
    if a["confirmed"] != true {
        return Err(ERR_APPROVED_QUESTION);
    }
    let raw = a["question"].as_str().ok_or(ERR_APPROVED_QUESTION)?;
    if raw.is_empty() || raw != raw.trim() || raw.encode_utf16().count() > 300 {
        return Err(ERR_APPROVED_QUESTION);
    }
    Question::parse(raw).map_err(|_| ERR_APPROVED_QUESTION)
}

pub(super) fn validate_agent_open(a: &Value) -> Local<(&str, &str, &str)> {
    let conv = a["conversationId"]
        .as_str()
        .map(str::trim)
        .filter(|s| !s.is_empty() && s.len() <= 64)
        .ok_or(ERR_CONVERSATION_EXPIRED)?;
    let key = a["key"]
        .as_str()
        .map(str::trim)
        .filter(|s| !s.is_empty() && s.len() <= 16)
        .ok_or(ERR_SOURCE_MISSING)?;
    let dim = a["dimension"].as_str().unwrap_or("").trim();
    if !matches!(dim, "" | "location" | "equipment" | "date") {
        return Err("Le filtre n’est pas confirmé sur cette fiche.");
    }
    Ok((conv, key, dim))
}

fn search_destination(url: &str) -> Local<()> {
    let query = url
        .strip_prefix(glpi_pilot::copies::public::BING)
        .ok_or(ERR_LINK_EXPIRED)?;
    if query.is_empty()
        || query.len() > 2700
        || !query
            .bytes()
            .all(|b| b.is_ascii_alphanumeric() || b"-_.~%".contains(&b))
    {
        return Err(ERR_LINK_EXPIRED);
    }
    Ok(())
}

impl Host {
    fn open_public_search(&self, win: &Window, url: &str) -> Local<Value> {
        use windows_sys::Win32::UI::Shell::ShellExecuteW;
        search_destination(url)?;
        if policy::blocked()
            || policy::profile() != self.profile
            || self.profile.active() == Role::User
        {
            return Err(PROFILE);
        }
        let status = unsafe {
            ShellExecuteW(
                win.hwnd,
                w!("open"),
                wide(url).as_ptr(),
                null(),
                null(),
                SW_SHOWNORMAL,
            )
        };
        if status as isize <= 32 {
            return Err("Windows n’a pas pu ouvrir le navigateur.");
        }
        Ok(json!({ "opened": true, "url": url }))
    }

    pub(super) fn relais_live_action(&mut self, win: &Window, op: &str, a: &Value) -> Local<Value> {
        let role = self.profile.active();
        if policy::blocked() {
            return Err("Déverrouillez le poste pour utiliser l’assistant.");
        }

        match op {
            "relais.agent.connect" => {
                if self.demo.is_some() {
                    return Err("Fermez la démonstration avant de connecter GLPI en direct.");
                }
                if archives::site(&self.settings.value).is_err() {
                    return Err(ERR_NO_SOURCE);
                }
                // Honest status: this window has no live authenticated GLPI browser session.
                Ok(json!({
                    "available": false,
                    "connected": false,
                    "message": ERR_NO_LIVE_SESSION,
                    "session": self.current()
                }))
            }
            "relais.agent.ask" => {
                let question = a["question"].as_str().unwrap_or("").trim();
                if question.is_empty() || question.encode_utf16().count() > 4000 {
                    return Err(ERR_ASK_EMPTY);
                }
                if !role.matches_audience(a["audience"].as_str()) {
                    return Err(PROFILE);
                }
                Err(ERR_NO_LIVE_SESSION)
            }
            "relais.agent.recover" => {
                if role == Role::User {
                    return Err(PROFILE);
                }
                let _conv = a["conversationId"].as_str().unwrap_or("").trim();
                Err(ERR_NO_RECOVER)
            }
            "relais.agent.open" => {
                if role == Role::User {
                    return Err(PROFILE);
                }
                let (_conv, _key, _dim) = validate_agent_open(a)?;
                Err(ERR_CONVERSATION_EXPIRED)
            }
            "relais.observed.forget" => {
                if role == Role::User || self.demo.is_some() || a["confirmed"] != true {
                    return Err(ERR_NEED_LIVE);
                }
                Err(ERR_NEED_LIVE)
            }
            "relais.files.assist" => {
                if role == Role::User {
                    return Err(PROFILE);
                }
                let _owner = self.copy_owner()?;
                let question = a["question"].as_str().unwrap_or("").trim();
                if question.is_empty() || question.encode_utf16().count() > 2000 {
                    return Err(ERR_FILE_QUESTION);
                }
                let file_id = a["id"].as_str().unwrap_or("").trim();
                if file_id.is_empty() || self.fichier.is_none() {
                    return Err("La sélection a changé. Rechargez le document.");
                }
                Ok(json!({
                    "formats": COPY_FORMATS,
                    "localOnly": true,
                    "message": "Préparez un aperçu avec relais.files.preview avant de créer une copie."
                }))
            }
            "relais.files.web" => {
                if role == Role::User {
                    return Err(PROFILE);
                }
                let owner = self.copy_owner()?;
                let q = approved_public_question(a)?;
                let url = q.browser();
                let mut allowed = BTreeSet::new();
                allowed.insert(url.clone());
                self.relais_live.record_public_links(owner, allowed);
                Ok(json!({
                    "available": false,
                    "offline": true,
                    "browserUrl": url,
                    "sources": [],
                    "message": "Recherche publique directe désactivée hors ligne. Ouvrez l’URL approuvée dans votre navigateur."
                }))
            }
            "relais.files.link" => {
                if role == Role::User {
                    return Err(PROFILE);
                }
                let owner = self.copy_owner()?;
                let url = a["url"].as_str().unwrap_or("").trim();
                if url.is_empty() || url.len() > 2048 {
                    return Err(ERR_LINK_EXPIRED);
                }
                self.relais_live.check_public_link(&owner, url)?;
                if self.check {
                    return Ok(json!({ "opened": false, "cancelled": true }));
                }
                if !win.confirm(&format!("Ouvrir cette source publique externe ?\n{url}")) {
                    return Ok(json!({ "opened": false, "cancelled": true }));
                }
                self.open_public_search(win, url)
            }
            "relais.files.browse" => {
                if role == Role::User {
                    return Err(PROFILE);
                }
                let _owner = self.copy_owner()?;
                let q = approved_public_question(a)?;
                let url = q.browser();
                if self.check {
                    return Ok(json!({ "opened": false, "cancelled": true, "url": url }));
                }
                if !win.confirm(&format!(
                    "Ouvrir la recherche publique dans le navigateur externe ?\n{url}"
                )) {
                    return Ok(json!({ "opened": false, "cancelled": true }));
                }
                self.open_public_search(win, &url)
            }
            "relais.files.folder" => {
                if role == Role::User {
                    return Err(PROFILE);
                }
                let _owner = self.copy_owner()?;
                if self.check {
                    return Ok(json!({ "cancelled": true }));
                }
                match folders::pick(win, false, 31) {
                    Ok(path) => Ok(json!({
                        "cancelled": false,
                        "path": path.to_string_lossy()
                    })),
                    Err("Choix annulé.") => Ok(json!({ "cancelled": true })),
                    Err(e) => Err(e),
                }
            }
            _ => Err(UNAVAILABLE),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn approved_public_question_requires_confirmation_and_exact_trim() {
        assert_eq!(
            approved_public_question(&json!({"confirmed": false, "question": "glpi"}))
                .err()
                .expect("unapproved question must fail"),
            ERR_APPROVED_QUESTION
        );
        assert_eq!(
            approved_public_question(&json!({"confirmed": true, "question": " glpi "}))
                .err()
                .expect("unapproved question must fail"),
            ERR_APPROVED_QUESTION
        );
        let q = approved_public_question(&json!({
            "confirmed": true,
            "question": "Erreur imprimante reseau"
        }))
        .unwrap();
        assert!(q.browser().starts_with("https://www.bing.com/search?q="));
    }

    #[test]
    fn public_link_check_enforces_owner_and_allowlist() {
        let mut s = State::default();
        let owner_a = Owner::new("https://a.invalid", Role::Tech, false, false).unwrap();
        let owner_b = Owner::new("https://b.invalid", Role::Tech, false, false).unwrap();
        let url = "https://learn.microsoft.com/fr-fr/windows/client-management/";
        let mut set = BTreeSet::new();
        set.insert(url.to_owned());
        s.record_public_links(owner_a.clone(), set);

        assert!(s.check_public_link(&owner_a, url).is_ok());
        assert!(s.check_public_link(&owner_b, url).is_err());
        assert!(
            s.check_public_link(&owner_a, "https://evil.example/")
                .is_err()
        );
    }

    #[test]
    fn shell_only_accepts_a_generated_search_destination() {
        let q = Question::parse("imprimante couleur").unwrap();
        assert!(search_destination(&q.browser()).is_ok());
        for url in [
            "file:///C:/test",
            "https://example.invalid/",
            "https://www.bing.com/search?q=",
            "https://www.bing.com/search?q=xx&test",
            "https://www.bing.com/search?q=x\0",
        ] {
            assert!(search_destination(url).is_err());
        }
    }

    #[test]
    fn agent_open_rejects_unknown_dimension_and_missing_conversation() {
        assert!(validate_agent_open(&json!({})).is_err());
        assert!(
            validate_agent_open(&json!({"conversationId": "c1", "key": "S1", "dimension": "bad"}))
                .is_err()
        );
        assert!(
            validate_agent_open(
                &json!({"conversationId": "c1", "key": "S1", "dimension": "location"})
            )
            .is_ok()
        );
    }
}
