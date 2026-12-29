//! In-memory workplace preferences, checklist templates, and follow-up draft composition/copy.
//! Draft copy returns `_text` for the native host; `workplace.actions.recheck` is omitted from
//! `OPS` because direct GLPI re-read is impossible in simulation.
use super::{BAD, Demo, Local};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "workplace.preferences.save",
    "workplace.draft.compose",
    "workplace.draft.copy",
    "workplace.template.save",
    "workplace.template.remove",
];

const TEMPLATES: &[&str] = &[
    "Compte rendu d’intervention",
    "Diagnostic et prochaine action",
    "Demande de complément",
    "Passation technique",
];
const MAX_DRAFT_UTF16: usize = 20_000;
const ERR_NO_DOSSIER: &str =
    "Ce dossier n’est plus conservé. Ouvrez-le à nouveau depuis le relevé.";
const ERR_BAD_TEMPLATE: &str = "Modèle de brouillon inconnu.";
const ERR_CONTEXT_MAX: &str = "Sélectionnez au maximum 60 éléments de contexte.";
const ERR_CONTEXT_STALE: &str = "Le contexte sélectionné a changé ; relisez la synthèse.";
const ERR_DRAFT_TOO_LONG: &str =
    "Le brouillon dépasse 20 000 caractères. Réduisez le contexte inclus.";
const ERR_DRAFT_APPEND_LONG: &str =
    "Le brouillon et cet ajout dépassent 20 000 caractères. Rien n’a été ajouté.";
const ERR_TEMPLATE_NAME: &str = "Donnez un nom au modèle.";
const ERR_TEMPLATE_LIMIT: &str =
    "Limites des modèles de checklist dépassées (50 modèles, 40 lignes).";

#[derive(Default)]
pub(super) struct State {
    prefs: Preferences,
    templates: BTreeMap<String, Vec<String>>,
}

#[derive(Clone)]
struct Preferences {
    favorite_sections: Vec<String>,
    section_order: Vec<String>,
    default_section: String,
    group_timeline_by_day: bool,
    desktop_reminders: bool,
    day_search: String,
    day_scope: u64,
    day_selected_key: String,
    active_workspace: String,
}

impl Default for Preferences {
    fn default() -> Self {
        Self {
            favorite_sections: Vec::new(),
            section_order: Vec::new(),
            default_section: "timeline".to_owned(),
            group_timeline_by_day: false,
            desktop_reminders: false,
            day_search: String::new(),
            day_scope: 0,
            day_selected_key: String::new(),
            active_workspace: String::new(),
        }
    }
}

fn clean_text(v: Option<&Value>, max_utf16: usize, multiline: bool) -> Local<String> {
    let s = match v {
        None | Some(Value::Null) => "",
        Some(Value::String(s)) => s.as_str(),
        _ => return Err(BAD),
    };
    if s.encode_utf16().count() > max_utf16
        || s.chars()
            .any(|c| c.is_control() && !(multiline && matches!(c, '\n' | '\r' | '\t')))
    {
        return Err(BAD);
    }
    Ok(s.replace("\r\n", "\n"))
}

fn read_str_list(v: &Value, max_items: usize, max_utf16: usize) -> Local<Vec<String>> {
    let arr = v.as_array().ok_or(BAD)?;
    if arr.len() > max_items {
        return Err(BAD);
    }
    let mut out = Vec::with_capacity(arr.len());
    for item in arr {
        let s = clean_text(Some(item), max_utf16, false)?;
        let trimmed = s.trim();
        if !trimmed.is_empty() {
            out.push(trimmed.to_owned());
        }
    }
    Ok(out)
}

impl Demo {
    pub(in crate::ui::original) fn redaction(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        match op {
            "workplace.preferences.save" => self.save_preferences(a, rev),
            "workplace.draft.compose" => self.compose_draft(a),
            "workplace.draft.copy" => self.copy_draft(a),
            "workplace.template.save" => self.save_template(a),
            "workplace.template.remove" => self.remove_template(a),
            _ => Err(BAD),
        }
    }

    fn personal_row(&self, a: &Value) -> Local<usize> {
        let key = clean_text(a.get("ticketKey"), 80, false)?;
        let key = key.trim();
        self.reader
            .personal
            .keys()
            .copied()
            .find(|&i| self.key(i) == key)
            .ok_or(ERR_NO_DOSSIER)
    }

    fn save_preferences(&mut self, a: &Value, rev: u64) -> Local<Value> {
        if !a.is_object() {
            return Err(BAD);
        }
        let mut next = self.redaction.prefs.clone();
        if let Some(v) = a.get("favoriteSections") {
            next.favorite_sections = read_str_list(v, 50, 200)?;
        }
        if let Some(v) = a.get("sectionOrder") {
            next.section_order = read_str_list(v, 50, 200)?;
        }
        if a.get("defaultSection").is_some() {
            next.default_section = clean_text(a.get("defaultSection"), 300, false)?
                .trim()
                .to_owned();
        }
        if let Some(v) = a.get("groupTimelineByDay") {
            next.group_timeline_by_day = v.as_bool().ok_or(BAD)?;
        }
        if let Some(v) = a.get("desktopReminders") {
            next.desktop_reminders = v.as_bool().ok_or(BAD)?;
        }
        if a.get("daySearch").is_some() {
            next.day_search = clean_text(a.get("daySearch"), 300, false)?
                .trim()
                .to_owned();
        }
        if let Some(v) = a.get("dayScope") {
            let scope = v.as_u64().filter(|&n| n <= 6).ok_or(BAD)?;
            next.day_scope = scope;
        }
        if a.get("daySelectedKey").is_some() {
            next.day_selected_key = clean_text(a.get("daySelectedKey"), 80, false)?
                .trim()
                .to_owned();
        }
        if a.get("activeWorkspace").is_some() {
            next.active_workspace = clean_text(a.get("activeWorkspace"), 40, false)?
                .trim()
                .to_owned();
        }
        self.redaction.prefs = next;

        self.ticket_op("workplace.get", &json!({}), rev)
    }
    pub(super) fn with_preferences(&self, mut state: Value) -> Value {
        let p = &self.redaction.prefs;
        state["favoriteSections"] = json!(p.favorite_sections);
        state["sectionOrder"] = json!(p.section_order);
        state["defaultSection"] = json!(p.default_section);
        state["groupTimelineByDay"] = json!(p.group_timeline_by_day);
        state["desktopReminders"] = json!(p.desktop_reminders);
        state["daySearch"] = json!(p.day_search);
        state["dayScope"] = json!(p.day_scope);
        state["daySelectedKey"] = json!(p.day_selected_key);
        state["activeWorkspace"] = json!(p.active_workspace);
        state["checklistTemplates"] = json!(self.redaction.templates);
        state
    }

    fn compose_draft(&mut self, a: &Value) -> Local<Value> {
        let idx = self.personal_row(a)?;
        let raw_tpl = clean_text(a.get("template"), 150, false)?;
        let tpl = if raw_tpl.trim().is_empty() {
            "Compte rendu d’intervention"
        } else {
            raw_tpl.trim()
        };
        if !TEMPLATES.contains(&tpl) {
            return Err(ERR_BAD_TEMPLATE);
        }
        let findings = clean_text(a.get("findings"), 6000, true)?;
        let action = clean_text(a.get("action"), 6000, true)?;
        let next_step = clean_text(a.get("nextStep"), 6000, true)?;

        let sections = self.sections(idx)?;
        let summary = &sections[0].rows;
        let mut chosen = Vec::new();
        let mut seen = BTreeSet::new();
        if let Some(ctx_val) = a.get("contextRows")
            && !ctx_val.is_null()
        {
            let arr = ctx_val.as_array().ok_or(BAD)?;
            if arr.len() > 60 {
                return Err(ERR_CONTEXT_MAX);
            }
            for item in arr {
                let row = usize::try_from(item.as_u64().ok_or(ERR_CONTEXT_STALE)?)
                    .map_err(|_| ERR_CONTEXT_STALE)?;
                if row >= summary.len() {
                    return Err(ERR_CONTEXT_STALE);
                }
                if seen.insert(row) {
                    chosen.push(row);
                }
            }
        }

        let r = &self.table.rows()[idx];
        let mut draft = format!("{tpl}\nTicket #{} · {}", r[0], r[1]);
        if !findings.trim().is_empty() {
            draft.push_str(&format!("\n\nConstat :\n{}", findings.trim()));
        }
        if !action.trim().is_empty() {
            draft.push_str(&format!("\n\nAction réalisée :\n{}", action.trim()));
        }
        if !next_step.trim().is_empty() {
            draft.push_str(&format!("\n\nProchaine étape :\n{}", next_step.trim()));
        }
        for row in chosen {
            draft.push_str(&format!("\n\n{}\n{}", summary[row][0], summary[row][1]));
        }
        if draft.encode_utf16().count() > MAX_DRAFT_UTF16 {
            return Err(ERR_DRAFT_TOO_LONG);
        }

        let existing = self
            .reader
            .personal
            .get(&idx)
            .and_then(|p| p["followupDraft"].as_str())
            .unwrap_or("");
        let combined = if existing.trim().is_empty() {
            draft
        } else {
            format!("{}\n\n{draft}", existing.trim_end())
        };
        if combined.encode_utf16().count() > MAX_DRAFT_UTF16 {
            return Err(ERR_DRAFT_APPEND_LONG);
        }

        let entry = self.reader.personal.get_mut(&idx).ok_or(ERR_NO_DOSSIER)?;
        entry["followupDraft"] = json!(combined);
        Ok(json!({ "text": combined, "saved": true }))
    }

    fn copy_draft(&self, a: &Value) -> Local<Value> {
        let idx = self.personal_row(a)?;
        let text = self
            .reader
            .personal
            .get(&idx)
            .and_then(|p| p["followupDraft"].as_str())
            .unwrap_or("");
        Ok(json!({ "_text": text }))
    }

    fn save_template(&mut self, a: &Value) -> Local<Value> {
        let name = clean_text(a.get("name"), 100, false)?.trim().to_owned();
        if name.is_empty() {
            return Err(ERR_TEMPLATE_NAME);
        }
        let items_val = a.get("items").ok_or(BAD)?;
        let items = read_str_list(items_val, 40, 500).map_err(|_| ERR_TEMPLATE_LIMIT)?;
        if !self.redaction.templates.contains_key(&name) && self.redaction.templates.len() >= 50 {
            return Err(ERR_TEMPLATE_LIMIT);
        }
        self.redaction.templates.insert(name, items);
        Ok(json!(self.redaction.templates))
    }

    fn remove_template(&mut self, a: &Value) -> Local<Value> {
        let name = clean_text(a.get("name"), 100, false)?.trim().to_owned();
        self.redaction.templates.remove(&name);
        Ok(json!(self.redaction.templates))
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
    fn preferences_and_templates_persist_in_memory_and_validate_limits() {
        let mut d = demo();
        let saved = d
            .redaction(
                "workplace.preferences.save",
                &json!({ "dayScope": 2, "daySearch": "urgent", "groupTimelineByDay": true }),
                3,
            )
            .unwrap();
        assert_eq!(saved["dayScope"], 2);
        assert_eq!(saved["daySearch"], "urgent");
        assert_eq!(saved["groupTimelineByDay"], true);
        assert!(
            d.redaction("workplace.preferences.save", &json!({ "dayScope": 9 }), 3)
                .is_err()
        );

        assert_eq!(
            d.redaction(
                "workplace.template.save",
                &json!({ "name": " ", "items": [] }),
                3
            )
            .unwrap_err(),
            ERR_TEMPLATE_NAME
        );
        let tpls = d
            .redaction(
                "workplace.template.save",
                &json!({ "name": "Contrôle poste", "items": ["Vérifier alimentation", "Tester réseau"] }),
                3,
            )
            .unwrap();
        assert_eq!(tpls["Contrôle poste"].as_array().unwrap().len(), 2);
        let after = d
            .redaction(
                "workplace.template.remove",
                &json!({ "name": "Contrôle poste" }),
                3,
            )
            .unwrap();
        assert!(after.as_object().unwrap().is_empty());
    }

    #[test]
    fn draft_save_compose_appends_without_overwriting_and_copy_returns_text() {
        let mut d = demo();
        let key = d
            .ticket_op(
                "workplace.ticket.open",
                &json!({ "rowIndex": 0, "revision": 5 }),
                5,
            )
            .unwrap()["personal"]["key"]
            .as_str()
            .unwrap()
            .to_owned();

        d.form(
            "workplace.draft.save",
            &json!({ "ticketKey": key, "text": "Phrase existante.\r\n" }),
            5,
        )
        .unwrap();

        assert_eq!(
            d.redaction(
                "workplace.draft.compose",
                &json!({ "ticketKey": key, "template": "Inconnu" }),
                5
            )
            .unwrap_err(),
            ERR_BAD_TEMPLATE
        );

        let composed = d
            .redaction(
                "workplace.draft.compose",
                &json!({
                    "ticketKey": key,
                    "template": "Diagnostic et prochaine action",
                    "findings": "Erreur reproduite",
                    "action": "Redémarrage service",
                    "nextStep": "Confirmer avec le demandeur",
                    "contextRows": [0, 2]
                }),
                5,
            )
            .unwrap();
        assert_eq!(composed["saved"], true);
        let txt = composed["text"].as_str().unwrap();
        assert!(txt.starts_with("Phrase existante.\n\nDiagnostic et prochaine action"));
        assert!(txt.contains("Erreur reproduite"));

        let copied = d
            .redaction("workplace.draft.copy", &json!({ "ticketKey": key }), 5)
            .unwrap();
        assert_eq!(copied["_text"], txt);
        assert!(copied.get("copied").is_none());
    }
}
