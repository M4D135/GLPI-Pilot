//! TicketActionService.Validate and the two local profile and receipt limits.
//! Only known adapter fields are written. No form values or browser state.
use super::*;

pub(super) const INVALID: &str = "L’adaptateur de formulaire est incomplet ou invalide. Inspectez à nouveau le formulaire GLPI ouvert.";
pub(super) const TOO_MANY: &str = "Au maximum 100 adaptateurs peuvent être conservés.";
pub(super) const PROFILE_SIZE: &str = "Le fichier des adaptateurs dépasse 512 Ko.";
pub(super) const RECEIPT: &str =
    "Le registre des reçus contient des données invalides ; il est conservé sans modification.";
const FIELDS: &[&str] = &[
    "key",
    "name",
    "kind",
    "installation",
    "formSelector",
    "fieldName",
    "submitName",
    "submitValue",
    "actionPath",
    "structureHash",
];
const RECEIPT_TEXT: &[&str] = &[
    "id",
    "ticketKey",
    "ticketId",
    "operation",
    "before",
    "after",
    "otherFields",
    "state",
    "message",
];
const RECEIPT_DATES: &[&str] = &["requestedAt", "finishedAt", "reviewedAt"];

fn hex(value: &Value, n: usize) -> bool {
    value
        .as_str()
        .is_some_and(|s| s.len() == n && s.bytes().all(|c| c.is_ascii_hexdigit()))
}

pub(in crate::ui::original::records_cache::personal) fn profile(
    adapter: &Value,
    installation: Option<&str>,
) -> Local<Value> {
    let kind = adapter["kind"].as_str().ok_or(INVALID)?;
    if !matches!(
        kind,
        "assignment" | "followup" | "task" | "status" | "priority" | "solution"
    ) || FIELDS.iter().any(|k| {
        adapter[*k]
            .as_str()
            .is_none_or(|s| s.encode_utf16().count() > 2000 || s.chars().any(char::is_control))
    }) || ["formSelector", "fieldName", "submitName"]
        .iter()
        .any(|k| adapter[*k] == "")
        || !hex(&adapter["structureHash"], 64)
    {
        return Err(INVALID);
    }
    let base = reference::http(adapter["installation"].as_str().ok_or(INVALID)?)
        .filter(|url| {
            url.query().is_none() && url.fragment().is_none() && url.path().ends_with('/')
        })
        .ok_or("L’installation de l’adaptateur est invalide.")?;
    let target = adapter["actionPath"]
        .as_str()
        .and_then(|path| path.strip_prefix(base.path()))
        .and_then(|s| s.strip_prefix("front/"));
    if !matches!(
        (kind, target),
        (
            "assignment",
            Some("ticket_user.form.php" | "ticket_group.form.php" | "ticket.form.php")
        ) | ("followup", Some("itilfollowup.form.php"))
            | ("task", Some("tickettask.form.php"))
            | ("solution", Some("itilsolution.form.php"))
            | ("status" | "priority", Some("ticket.form.php"))
    ) {
        return Err("La destination de ce formulaire n’est pas autorisée pour cette opération.");
    }
    if matches!(kind, "status" | "priority")
        && (adapter["fieldName"] != kind || adapter["submitName"] != "update")
        || kind == "solution"
            && (adapter["fieldName"] != "content" || adapter["submitName"] != "add")
    {
        return Err("Le champ ou le bouton ne correspond pas à cette opération GLPI.");
    }
    if installation.is_some_and(|site| adapter["installation"] != site) {
        return Err("Cet adaptateur appartient à une autre installation GLPI.");
    }
    Ok(select(adapter, FIELDS))
}

pub(in crate::ui::original::records_cache::personal) fn profiles(
    rows: &Value,
) -> Local<Vec<Value>> {
    let values = rows
        .as_array()
        .ok_or("Le fichier des adaptateurs est vide.")?;
    if values.len() > 100 {
        return Err(TOO_MANY);
    }
    let result = values
        .iter()
        .map(|row| profile(row, None))
        .collect::<Local<Vec<_>>>()?;
    budget(&result)?;
    Ok(result)
}

pub(super) fn budget(profiles: &[Value]) -> Local<()> {
    if profiles.len() > 100 {
        return Err(TOO_MANY);
    }
    // Default .NET escaping, ten fields, Windows WriteIndented with CRLF.
    let indent = profiles.len() * (8 + 7 * FIELDS.len()) + 2;
    if !profiles.is_empty() && team::wire(&profiles, false)?.len() + indent > 512 * 1024 {
        return Err(PROFILE_SIZE);
    }
    Ok(())
}

pub(in crate::ui::original::records_cache::personal) fn receipts(
    rows: &Value,
    key: &str,
) -> Local<Vec<Value>> {
    let values = rows
        .as_array()
        .ok_or("Le registre des reçus est illisible.")?;
    if values.len() > 500 {
        return Err(RECEIPT);
    }
    let mut matched = Vec::new();
    let mut size = 2usize;
    for row in values {
        let when = instant(&row["requestedAt"]).ok_or(RECEIPT)?;
        if !hex(&row["id"], 32)
            || !hex(&row["ticketKey"], 64)
            || RECEIPT_TEXT.iter().any(|k| !row[*k].is_string())
            || !matches!(
                row["state"].as_str(),
                Some("pending" | "verified" | "unknown" | "notSent")
            )
            || [("after", 24000), ("before", 24000), ("otherFields", 20000)]
                .iter()
                .any(|(k, max)| {
                    row[*k]
                        .as_str()
                        .is_none_or(|v| v.encode_utf16().count() > *max)
                })
            || RECEIPT_DATES
                .iter()
                .any(|k| !row[*k].is_null() && instant(&row[*k]).is_none())
        {
            return Err(RECEIPT);
        }
        let mut clean = select(row, RECEIPT_TEXT);
        let mut offsets = 0;
        for &name in RECEIPT_DATES {
            clean[name] = row[name].clone();
            offsets += usize::from(row[name].as_str().is_some_and(|s| s.contains('+')));
        }
        // Typed DateTimeOffset writes '+' verbatim in serialized receipts.
        size += team::wire(&clean, false)?.len() - 5 * offsets + 1;
        if size > 16 * 1024 * 1024 + 1 {
            return Err(
                "Le registre des reçus dépasse 16 Mio ; conservez-le avant toute autre action.",
            );
        }
        if row["ticketKey"] == key {
            matched.push((when, clean));
        }
    }
    matched.sort_by_key(|(at, _)| std::cmp::Reverse(*at));
    Ok(matched.into_iter().map(|(_, row)| row).collect())
}
