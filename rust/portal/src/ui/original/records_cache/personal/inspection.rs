//! Inspect visible controls in an already-bound WebView2 ticket. No reveal,
//! navigation, form submission, clipboard, browser storage or remote port.
//! The caller owns the verified session and invalidates it on scope changes.
use super::*;
use crate::browser::Browser;
use glpi_pilot::ticket::actions::{Binding, Form, Kind, Visibility};
use serde::Deserialize;
use sha2::{Digest, Sha256};

#[cfg(test)]
mod tests;

const INSPECT: &str = include_str!("../../../../inspect.js");
const FILTER: &str = include_str!("inspection/project.js");
const CHANGED: &str =
    "Le formulaire a changé pendant l’inspection. Ouvrez-le à nouveau et relancez l’inspection.";
const CLOSED: &str =
    "Ouvrez la fiche dans GLPI puis affichez le formulaire correspondant à l’action à inspecter.";
const WRONG: &str =
    "La fiche affichée ne correspond plus au ticket sélectionné. La lecture a été arrêtée.";

#[derive(Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub(super) struct Observed {
    selector: String,
    kind: String,
    action_path: String,
    destination: String,
    field_name: String,
    submit_name: String,
    submit_value: String,
    structure: String,
    current: String,
    other_fields: String,
    choices: Vec<Choice>,
}

#[derive(Deserialize, serde::Serialize)]
#[serde(deny_unknown_fields)]
struct Choice {
    value: String,
    label: String,
}

fn plain(s: &str, limit: usize) -> bool {
    s.encode_utf16().count() <= limit && !s.chars().any(char::is_control)
}
fn digits(s: &str) -> bool {
    !s.is_empty() && s.bytes().all(|c| c.is_ascii_digit())
}

impl Observed {
    pub(super) fn kind(&self) -> Local<Kind> {
        match self.kind.as_str() {
            "assignment" => Ok(Kind::Assignment),
            "status" => Ok(Kind::Status),
            "priority" => Ok(Kind::Priority),
            "followup" => Ok(Kind::Followup),
            "task" => Ok(Kind::Task),
            "solution" => Ok(Kind::Solution),
            _ => Err(CHANGED),
        }
    }

    pub(super) fn validate(&self, binding: &Binding, kind: Kind) -> Local<()> {
        if self.selector.is_empty()
            || !plain(&self.selector, 2000)
            || !plain(&self.submit_value, 2000)
            || !plain(&self.current, 20000)
            || self.other_fields.encode_utf16().count() > 18000
            || self
                .other_fields
                .chars()
                .any(|c| c.is_control() && !matches!(c, '\n' | '\r' | '\t'))
            || self.choices.len() > 2000
            || self.structure.len() > 524288
        {
            return Err(CHANGED);
        }
        let mut values = BTreeSet::new();
        if self.choices.iter().any(|item| {
            !digits(&item.value)
                || item.value == "0"
                || !values.insert(&item.value)
                || !plain(&item.label, 20000)
        }) {
            return Err(CHANGED);
        }
        if kind.choices() {
            if !self.current.is_empty() && !digits(&self.current) {
                return Err(CHANGED);
            }
        } else if !self.choices.is_empty()
            || !matches!(self.current.as_str(), "" | "Texte déjà présent.")
        {
            return Err(CHANGED);
        }
        let url = url::Url::parse(&self.destination).map_err(|_| CHANGED)?;
        let structure: Value = serde_json::from_str(&self.structure).map_err(|_| CHANGED)?;
        let fields = structure["fields"].as_array().ok_or(CHANGED)?;
        if url.path() != self.action_path
            || structure["path"] != self.action_path
            || structure["kind"] != self.kind
            || fields.len() > 500
            || fields
                .iter()
                .filter(|row| row[0] == self.field_name)
                .count()
                != 1
            || fields
                .iter()
                .any(|v| v.as_array().is_none_or(|a| a.len() != 5))
            || structure["submit"] != json!([self.submit_name, self.submit_value])
            || (url.query().is_some() && structure["query"] != "ticket-id")
            || (url.query().is_none() && !structure["query"].is_null())
        {
            return Err(CHANGED);
        }
        // Reuse the native action gate for origin, target, ticket number,
        // primary field, submit button and role. This is not a preview.
        let guard = Form {
            kind,
            target: self.destination.clone(),
            field: self.field_name.clone(),
            button: self.submit_name.clone(),
            current: String::new(),
            choices: Vec::new(),
            visibility: Visibility::Unknown,
            structure: Sha256::digest(self.structure.as_bytes()).into(),
            snapshot: [0; 32],
        };
        guard.check(binding).map_err(|_| CHANGED)
    }

    fn candidate(self, binding: &Binding) -> Local<Value> {
        let kind = self.kind()?;
        self.validate(binding, kind)?;
        let adapter = json!({
            "key":team::guid()?,"name":format!("{} · {}",kind.operation(),self.field_name),
            "kind":self.kind,"installation":binding.installation,"formSelector":self.selector,
            "actionPath":self.action_path,"fieldName":self.field_name,"submitName":self.submit_name,
            "submitValue":self.submit_value,"structureHash":crate::hash(&self.structure).to_ascii_uppercase()
        });
        Ok(
            json!({"adapter":adapter,"choices":self.choices,"currentValue":self.current,"otherFields":self.other_fields}),
        )
    }
}

fn authorize(binding: &Binding, ticket_key: &str, role: Role) -> Local<()> {
    if role == Role::User || role != binding.role {
        return Err(DENIED);
    }
    let site = Site::parse(&binding.installation).ok_or(WRONG)?;
    if !binding.live
        || binding.locked
        || binding.unresolved
        || binding.ticket == 0
        || site.home() != binding.installation
        || team::ticket_key(&site, binding.ticket)? != ticket_key
    {
        return Err(WRONG);
    }
    Ok(())
}

fn project(binding: &Binding, ticket_key: &str, role: Role, rows: Value) -> Local<Value> {
    authorize(binding, ticket_key, role)?;
    if rows.as_array().is_none_or(|rows| rows.len() > 100) {
        return Err(CHANGED);
    }
    let observed: Vec<Observed> = serde_json::from_value(rows).map_err(|_| CHANGED)?;
    let candidates = observed
        .into_iter()
        .map(|row| row.candidate(binding))
        .collect::<Local<Vec<_>>>()?;
    Ok(json!({"ticketKey":ticket_key,"candidates":candidates}))
}

fn expression(binding: &Binding) -> String {
    let args = json!({"id":binding.ticket.to_string(),"installation":binding.installation,
        "url":format!("{}front/ticket.form.php?id={}",binding.installation,binding.ticket)});
    format!("({FILTER})({args},\n{INSPECT}\n)")
}

pub(in crate::ui::original) fn inspect(
    browser: &Browser,
    ticket_key: &str,
    role: Role,
) -> Local<Value> {
    if role == Role::User {
        return Err(DENIED);
    }
    let binding = browser.binding().ok_or(CLOSED)?;
    authorize(&binding, ticket_key, role)?;
    let rows = browser.evaluate(expression(&binding)).ok_or(CHANGED)?;
    if browser.binding().as_ref() != Some(&binding) {
        return Err(CHANGED);
    }
    project(&binding, ticket_key, role, rows)
}

// IDs are newly assigned by the host at each inspection, as in 6.4. Compare
// all remaining data, including candidate order and duplicate form selectors.
fn unchanged(prior: &Value, mut observed: Value) -> Local<()> {
    let old = prior["candidates"].as_array().ok_or(CHANGED)?;
    let new = observed["candidates"].as_array_mut().ok_or(CHANGED)?;
    if old.len() != new.len() {
        return Err(CHANGED);
    }
    let mut keys = BTreeSet::new();
    for (before, after) in old.iter().zip(new) {
        let key = before["adapter"]["key"].as_str().ok_or(CHANGED)?;
        if !team::identifier(key) || !keys.insert(key) {
            return Err(CHANGED);
        }
        after["adapter"]["key"] = json!(key);
    }
    if prior != &observed {
        return Err(CHANGED);
    }
    Ok(())
}

pub(in crate::ui::original) fn recheck(browser: &Browser, prior: &Value, role: Role) -> Local<()> {
    let key = prior["ticketKey"].as_str().ok_or(CLOSED)?;
    unchanged(prior, inspect(browser, key, role)?)
}

// Invoke on the already-displayed #42 of the network-intercepted Windows
// smoke test. Never navigate, modify a control or persist the inspection.
pub(in crate::ui) fn check_on_fixture(browser: &Browser) -> Local<()> {
    use crate::fixture;
    if browser.site.home() != fixture::HOME
        || !browser.at(&browser.site.ticket(42))
        || fixture::posts() != 0
    {
        return Err(WRONG);
    }
    let key = team::ticket_key(&browser.site, 42)?;
    let binding = browser.binding().ok_or(CLOSED)?;
    let observed = inspect(browser, &key, binding.role)?;
    let choices = observed["candidates"].as_array().ok_or(CHANGED)?;
    if choices.len() != 6
        || choices
            .iter()
            .zip([
                "status",
                "priority",
                "assignment",
                "followup",
                "task",
                "solution",
            ])
            .any(|(row, kind)| {
                row["adapter"]["kind"] != kind
                    || row["adapter"]["structureHash"]
                        .as_str()
                        .is_none_or(|s| s.len() != 64)
            })
        || choices[0]["choices"][1]["label"] != "En cours"
        || choices[3]["otherFields"] != "is_private : 1"
        || observed.to_string().contains("NE_PAS_LIRE")
    {
        return Err(CHANGED);
    }
    recheck(browser, &observed, binding.role)?;
    if inspect(browser, &team::ticket_key(&browser.site, 75)?, binding.role).is_ok()
        || inspect(browser, &key, Role::User).is_ok()
        || browser.binding().as_ref() != Some(&binding)
        || fixture::posts() != 0
    {
        return Err(CHANGED);
    }
    Ok(())
}
