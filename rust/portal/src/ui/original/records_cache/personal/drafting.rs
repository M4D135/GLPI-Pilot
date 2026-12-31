//! Personal GLPI follow-up drafts. No generative model, send action or
//! clipboard access. The caller persists a validated composition, or consumes
//! the private _text field in the native clipboard confirmation.
use super::*;
use opening::summary::treatment_summary;
use std::fmt::Write as _;

#[cfg(test)]
mod tests;

const TEMPLATES: [&str; 4] = [
    "Compte rendu d’intervention",
    "Diagnostic et prochaine action",
    "Demande de complément",
    "Passation technique",
];
const STALE: &str = "Le contexte sélectionné a changé ; relisez la synthèse.";
const LONG: &str = "Le brouillon dépasse 20 000 caractères. Réduisez le contexte inclus.";
const APPEND: &str = "Le brouillon et cet ajout dépassent 20 000 caractères. Rien n’a été ajouté.";
const INVALID: &str = "Données absentes ou illisibles.";
const MAX: usize = 20_000;

fn body(record: &Value, detail: &Value, a: &Value) -> Local<String> {
    let template = if a["template"].is_null() {
        TEMPLATES[0]
    } else {
        field(a, "template", 150, "Champ texte invalide : template")?
    };
    if !TEMPLATES.contains(&template) {
        return Err("Modèle de brouillon inconnu.");
    }
    let id = record["id"].as_str().ok_or(BAD)?;
    let title = record["title"].as_str().ok_or(BAD)?;
    // Windows AppendLine uses CRLF. Count both units when validating length,
    // before WorkplaceStore normalizes the persisted draft to LF.
    let mut output = format!("{template}\r\nTicket {id} · {title}\r\n\r\n");
    for (key, label, error) in [
        ("findings", "Constat", "Champ texte invalide : findings"),
        (
            "action",
            "Action réalisée / prévue",
            "Champ texte invalide : action",
        ),
        (
            "nextStep",
            "Suite attendue",
            "Champ texte invalide : nextStep",
        ),
    ] {
        if a[key].is_null() {
            continue;
        }
        let value = field(a, key, 6000, error)?.trim();
        if !value.is_empty() {
            write!(output, "{label}\r\n{value}\r\n\r\n").map_err(|_| BAD)?
        }
    }
    if !detail.is_null() {
        let ticket = &detail["ticket"];
        if ticket["id"] != record["id"] || ticket["url"] != record["url"] {
            return Err("L’identité de la fiche ne correspond pas à ce ticket.");
        }
        let at = instant(&detail["readAt"]).ok_or(BAD)?;
        let local = crate::schedule::local_time(at.timestamp()).ok_or(BAD)?;
        let url = ticket["url"].as_str().ok_or(BAD)?;
        write!(
            output,
            "Contexte lu le {} · {url}",
            local.format("%d/%m/%Y %H:%M")
        )
        .map_err(|_| BAD)?;
    }
    output.truncate(output.trim_end().len());
    Ok(output)
}

fn compose(record: &Value, detail: &Value, a: &Value) -> Local<String> {
    let mut text = body(record, detail, a)?;
    let selected = match a.get("contextRows") {
        None => &[][..],
        Some(v) => v.as_array().ok_or(INVALID)?.as_slice(),
    };
    if selected.len() > 60 {
        return Err("Sélectionnez au maximum 60 éléments de contexte.");
    }
    let mut size = text.encode_utf16().count();
    if !selected.is_empty() {
        let summary = if detail.is_null() {
            Vec::new()
        } else {
            treatment_summary(detail)?
        };
        // Check the whole selection before processing duplicates or size.
        let indices = selected
            .iter()
            .map(|v| {
                let index = v.as_i64().ok_or(INVALID)?;
                usize::try_from(index)
                    .ok()
                    .filter(|i| *i < summary.len())
                    .ok_or(STALE)
            })
            .collect::<Local<Vec<_>>>()?;
        let mut seen = BTreeSet::new();
        for index in indices.into_iter().filter(|i| seen.insert(*i)) {
            let [label, value] = &summary[index];
            size += 3 + label.encode_utf16().count() + value.encode_utf16().count();
            if size > MAX {
                return Err(LONG);
            }
            write!(text, "\n\n{label}\n{value}").map_err(|_| BAD)?;
        }
    }
    if size > MAX {
        return Err(LONG);
    }
    let existing = record["followupDraft"]
        .as_str()
        .unwrap_or_default()
        .trim_end();
    if !existing.is_empty() {
        if existing.encode_utf16().count() + 2 + size > MAX {
            return Err(APPEND);
        }
        text = format!("{existing}\n\n{text}");
    }
    clean(&Value::String(text), MAX, true).map_err(
        |_| "Un texte personnel dépasse 20 000 caractères ou contient un caractère non autorisé.",
    )
}

pub(super) fn request(
    role: Role,
    op: &str,
    a: &Value,
    doc: &mut Value,
    detail: &Value,
) -> Local<Value> {
    if role == Role::User {
        return Err(DENIED);
    }
    if a["ticketKey"].is_null() {
        return Err(MISSING);
    }
    let i = index(doc, a)?;
    let record = &doc["tickets"][i];
    match op {
        "workplace.draft.save" => {
            let text = if a["text"].is_null() {
                ""
            } else {
                field(a, "text", MAX, "Champ texte invalide : text")?
            };
            let draft = clean(&Value::String(text.to_owned()),MAX,true).map_err(|_|"Un texte personnel dépasse 20 000 caractères ou contient un caractère non autorisé.")?;
            doc["tickets"][i]["followupDraft"] = Value::String(draft);
            Ok(json!({"saved":true}))
        }
        "workplace.draft.compose" => {
            let text = compose(record, detail, a)?;
            doc["tickets"][i]["followupDraft"] = Value::String(text);
            Ok(json!({"text":doc["tickets"][i]["followupDraft"],"saved":true}))
        }
        "workplace.draft.copy" => {
            let draft = record["followupDraft"].as_str().ok_or(BAD)?;
            Ok(json!({"copied":true,"_text":draft}))
        }
        _ => Err(BAD),
    }
}
