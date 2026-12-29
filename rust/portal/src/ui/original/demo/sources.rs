//! In-memory saved GLPI sources for Demo, isolated from user profiles and real URLs.
//! Rejects foreign hosts, non-HTTPS schemes, credentials, fragments and sensitive parameters.
use super::{BAD, Demo, Local, team};
use serde_json::{Value, json};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "sources.capture",
    "sources.save",
    "sources.select",
    "sources.remove",
];

const SIM_URL: &str = "https://simulation.glpi-pilot.invalid/front/ticket.php";
const SIM_PREFIX: &str = "https://simulation.glpi-pilot.invalid/";
const MAX_SOURCES: usize = 100;

const STALE_REV: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const ERR_MAX: &str = "Cent sources au maximum.";
const ERR_MISSING: &str = "Source introuvable ; aucun profil n’a été remplacé.";
const ERR_NAME_URL: &str = "Renseignez le nom et l’adresse de la source.";
const ERR_NAME: &str = "Renseignez le nom de la source.";
const ERR_FOREIGN_URL: &str = "Adresse refusée en simulation : seule une URL simulation.glpi-pilot.invalid sans secret est autorisée.";
const ERR_SENSITIVE_URL: &str =
    "Adresse refusée : retirez tout identifiant, jeton ou paramètre sensible de l’URL.";
const ERR_BAD_OPTION: &str = "Navigateur ou méthode de collecte non pris en charge.";

const SENSITIVE_KEYS: &[&str] = &[
    "token",
    "app_token",
    "user_token",
    "apikey",
    "api_key",
    "password",
    "passwd",
    "pwd",
    "secret",
    "auth",
    "session",
    "cookie",
    "key",
];

#[derive(Default)]
pub(super) struct State {
    initialized: bool,
    active_id: String,
    items: Vec<SourceProfile>,
}

#[derive(Clone)]
struct SourceProfile {
    id: String,
    name: String,
    url: String,
    included_in_campaign: bool,
    restore_workspace: bool,
    browser: String,
    mode: String,
}

fn check_revision(a: &Value, rev: u64) -> Local<()> {
    match a.get("revision").and_then(Value::as_u64) {
        Some(r) if r == rev => Ok(()),
        _ => Err(STALE_REV),
    }
}

fn opt_str<'a>(v: &'a Value, key: &str, max_utf16: usize) -> Local<&'a str> {
    match v.get(key) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= max_utf16 && !s.contains('\0') => {
            Ok(s.trim())
        }
        _ => Err(BAD),
    }
}

fn opt_bool(v: &Value, key: &str, default: bool) -> Local<bool> {
    match v.get(key) {
        None | Some(Value::Null) => Ok(default),
        Some(Value::Bool(b)) => Ok(*b),
        _ => Err(BAD),
    }
}

fn validate_sim_url(raw: &str) -> Local<String> {
    let s = raw.trim();
    if s.is_empty() || s.encode_utf16().count() > 2048 || s.chars().any(char::is_control) {
        return Err(ERR_FOREIGN_URL);
    }
    if s.contains('#') || s.contains('@') {
        return Err(ERR_SENSITIVE_URL);
    }
    let Some(rest) = s.strip_prefix(SIM_PREFIX) else {
        return Err(ERR_FOREIGN_URL);
    };
    let (path, query) = rest.split_once('?').map_or((rest, ""), |(p, q)| (p, q));
    if !matches!(path, "front/ticket.php" | "front/ticket.form.php")
        || query.contains('%')
        || path.is_empty()
        || path.contains("..")
        || path.contains('\\')
    {
        return Err(ERR_FOREIGN_URL);
    }
    for pair in query.split('&').filter(|p| !p.is_empty()) {
        let k = pair
            .split_once('=')
            .map_or(pair, |(k, _)| k)
            .to_ascii_lowercase();
        if SENSITIVE_KEYS
            .iter()
            .any(|bad| k == *bad || k.ends_with("_token") || k.ends_with("_secret"))
        {
            return Err(ERR_SENSITIVE_URL);
        }
    }
    Ok(s.to_owned())
}

fn source_json(p: &SourceProfile) -> Value {
    json!({
        "id": p.id,
        "name": p.name,
        "url": p.url,
        "includedInCampaign": p.included_in_campaign,
        "restoreWorkspace": p.restore_workspace,
        "browser": p.browser,
        "mode": p.mode
    })
}

impl Demo {
    pub(in crate::ui::original) fn sources(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        self.ensure_sources();
        match op {
            "sources.capture" => self.sources_capture(a, rev),
            "sources.save" => self.sources_save(a, rev),
            "sources.select" => self.sources_select(a, rev),
            "sources.remove" => self.sources_remove(a, rev),
            _ => Err(BAD),
        }
    }

    pub(in crate::ui::original) fn update_source(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
        settings: &mut Value,
    ) -> Local<Value> {
        self.ensure_sources();
        if let Some(sources) = settings["sources"].as_array() {
            for p in &mut self.sources.items {
                if let Some(value) = sources
                    .iter()
                    .find(|v| v["id"] == p.id)
                    .and_then(|v| v["includedInCampaign"].as_bool())
                {
                    p.included_in_campaign = value;
                }
            }
        }
        let result = self.sources(op, a, rev)?;
        settings["activeSourceId"] = json!(self.sources.active_id);
        settings["sources"] = Value::Array(self.sources.items.iter().map(source_json).collect());
        if let Some(item) = self
            .sources
            .items
            .iter()
            .find(|s| s.id == self.sources.active_id)
        {
            settings["portalUrl"] = json!(item.url);
        } else {
            settings["portalUrl"] = json!(SIM_URL);
        }
        Ok(result)
    }
    fn ensure_sources(&mut self) {
        if self.sources.initialized {
            return;
        }
        self.sources.initialized = true;
        self.sources.active_id = self.instance.clone();
        self.sources.items.push(SourceProfile {
            id: self.instance.clone(),
            name: "Tickets fictifs".to_owned(),
            url: SIM_URL.to_owned(),
            included_in_campaign: true,
            restore_workspace: false,
            browser: "msedge".to_owned(),
            mode: "native".to_owned(),
        });
    }

    fn sources_capture(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let id = opt_str(a, "id", 80)?;
        let given_name = opt_str(a, "name", 120)?;

        if !id.is_empty() {
            let pos = self
                .sources
                .items
                .iter()
                .position(|s| s.id == id)
                .ok_or(ERR_MISSING)?;
            if a.get("name").is_some() {
                if given_name.is_empty() {
                    return Err(ERR_NAME);
                }
                self.sources.items[pos].name = given_name.to_owned();
            }
            self.sources.items[pos].url = SIM_URL.to_owned();
            self.sources.active_id = self.sources.items[pos].id.clone();
            return Ok(source_json(&self.sources.items[pos]));
        }

        if self.sources.items.len() >= MAX_SOURCES {
            return Err(ERR_MAX);
        }
        let name = if a.get("name").is_some() {
            if given_name.is_empty() {
                return Err(ERR_NAME);
            }
            given_name.to_owned()
        } else {
            "Source GLPI (simulation)".to_owned()
        };
        let created = SourceProfile {
            id: team::guid()?,
            name,
            url: SIM_URL.to_owned(),
            included_in_campaign: false,
            restore_workspace: false,
            browser: "msedge".to_owned(),
            mode: "native".to_owned(),
        };
        self.sources.active_id = created.id.clone();
        self.sources.items.push(created.clone());
        Ok(source_json(&created))
    }

    fn sources_save(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let raw = a.get("source").filter(|v| v.is_object()).ok_or(BAD)?;
        let name = opt_str(raw, "name", 120)?;
        let raw_url = opt_str(raw, "url", 2048)?;
        if name.is_empty() || raw_url.is_empty() {
            return Err(ERR_NAME_URL);
        }
        let url = validate_sim_url(raw_url)?;
        let browser = {
            let b = opt_str(raw, "browser", 20)?;
            if b.is_empty() { "msedge" } else { b }
        };
        let mode = {
            let m = opt_str(raw, "mode", 20)?;
            if m.is_empty() { "native" } else { m }
        };
        if !matches!(browser, "msedge" | "chrome" | "firefox")
            || !matches!(mode, "native" | "pagination")
        {
            return Err(ERR_BAD_OPTION);
        }
        let included = opt_bool(raw, "includedInCampaign", false)?;
        let restore = opt_bool(raw, "restoreWorkspace", false)?;
        let raw_id = opt_str(raw, "id", 80)?;
        let id = if raw_id.is_empty() {
            team::guid()?
        } else {
            raw_id.to_owned()
        };

        let profile = SourceProfile {
            id: id.clone(),
            name: name.to_owned(),
            url,
            included_in_campaign: included,
            restore_workspace: restore,
            browser: browser.to_owned(),
            mode: mode.to_owned(),
        };

        if let Some(existing) = self.sources.items.iter_mut().find(|s| s.id == id) {
            *existing = profile.clone();
        } else {
            if self.sources.items.len() >= MAX_SOURCES {
                return Err(ERR_MAX);
            }
            self.sources.items.push(profile.clone());
        }
        Ok(source_json(&profile))
    }

    fn sources_select(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let id = opt_str(a, "id", 80)?;
        let chosen = self
            .sources
            .items
            .iter()
            .find(|s| s.id == id)
            .cloned()
            .ok_or(ERR_MISSING)?;
        self.sources.active_id = chosen.id.clone();
        Ok(json!({
            "portalUrl": chosen.url,
            "activeSourceId": self.sources.active_id,
            "browserChannel": chosen.browser,
            "autoMode": chosen.mode,
            "sources": self.sources.items.iter().map(source_json).collect::<Vec<_>>()
        }))
    }

    fn sources_remove(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let id = opt_str(a, "id", 80)?;
        self.sources.items.retain(|s| s.id != id);
        if self.sources.active_id == id {
            self.sources.active_id.clear();
        }
        Ok(Value::Array(
            self.sources.items.iter().map(source_json).collect(),
        ))
    }
}

#[cfg(test)]
mod tests {
    use super::super::time;
    use super::*;

    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    #[test]
    fn sources_capture_save_select_remove_stay_isolated_and_reject_foreign_or_sensitive_urls() {
        let mut d = demo();

        // Stale revision rejected.
        assert_eq!(
            d.sources(
                "sources.capture",
                &json!({ "name": "Nord", "revision": 2 }),
                3
            )
            .unwrap_err(),
            STALE_REV
        );

        // Capture creates isolated simulation source.
        let cap = d
            .sources(
                "sources.capture",
                &json!({ "name": "Territoire Nord", "revision": 3 }),
                3,
            )
            .unwrap();
        let new_id = cap["id"].as_str().unwrap().to_owned();
        assert_eq!(cap["url"], SIM_URL);

        // Reject foreign host, http scheme, credentials and token query params.
        for bad_url in [
            "https://glpi.entreprise.fr/front/ticket.php",
            "http://simulation.glpi-pilot.invalid/front/ticket.php",
            "https://user:pass@simulation.glpi-pilot.invalid/front/ticket.php",
            "https://simulation.glpi-pilot.invalid/front/ticket.php?app_token=secret",
            "https://simulation.glpi-pilot.invalid/front/ticket.php#frag",
        ] {
            assert!(
                d.sources(
                    "sources.save",
                    &json!({
                        "revision": 3,
                        "source": { "id": new_id, "name": "Test", "url": bad_url }
                    }),
                    3
                )
                .is_err(),
                "{bad_url}"
            );
        }

        // Save valid simulation URL with benign filter parameter and campaign inclusion.
        let saved = d
            .sources(
                "sources.save",
                &json!({
                    "revision": 3,
                    "source": {
                        "id": new_id,
                        "name": "Territoire Nord",
                        "url": "https://simulation.glpi-pilot.invalid/front/ticket.php?is_deleted=0",
                        "includedInCampaign": true,
                        "browser": "chrome",
                        "mode": "pagination"
                    }
                }),
                3,
            )
            .unwrap();
        assert_eq!(saved["includedInCampaign"], true);
        assert_eq!(saved["browser"], "chrome");

        // Select activates the saved source; unknown id fails.
        assert_eq!(
            d.sources(
                "sources.select",
                &json!({ "id": "absent", "revision": 3 }),
                3
            )
            .unwrap_err(),
            ERR_MISSING
        );
        let selected = d
            .sources("sources.select", &json!({ "id": new_id, "revision": 3 }), 3)
            .unwrap();
        assert_eq!(selected["activeSourceId"], new_id);
        assert_eq!(selected["browserChannel"], "chrome");

        // Remove deletes the source and clears activeSourceId.
        let remaining = d
            .sources("sources.remove", &json!({ "id": new_id, "revision": 3 }), 3)
            .unwrap();
        assert_eq!(remaining.as_array().unwrap().len(), 1);
        assert!(d.sources.active_id.is_empty());
    }
}
