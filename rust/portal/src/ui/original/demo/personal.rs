//! Validate an entire change before replacing the exercise's in-memory dossier.
use super::{BAD, Local, Value, json};
use chrono::{DateTime, NaiveDateTime};

const INVALID: &str = "La position de lecture est invalide.";
const LIMIT: &str = "Les limites d’un ticket personnel sont dépassées.";

pub(in crate::ui::original) fn clean(raw: &Value, n: usize, multiline: bool) -> Local<String> {
    let s = if raw.is_null() {
        ""
    } else {
        raw.as_str().ok_or(BAD)?
    };
    if s.encode_utf16().count() > n
        || s.chars()
            .any(|c| c.is_control() && !(multiline && matches!(c, '\n' | '\t' | '\r')))
    {
        return Err(match n {
            100 => {
                "Un texte personnel dépasse 100 caractères ou contient un caractère non autorisé."
            }
            150 => {
                "Un texte personnel dépasse 150 caractères ou contient un caractère non autorisé."
            }
            200 => {
                "Un texte personnel dépasse 200 caractères ou contient un caractère non autorisé."
            }
            300 => {
                "Un texte personnel dépasse 300 caractères ou contient un caractère non autorisé."
            }
            500 => {
                "Un texte personnel dépasse 500 caractères ou contient un caractère non autorisé."
            }
            1000 => {
                "Un texte personnel dépasse 1 000 caractères ou contient un caractère non autorisé."
            }
            1200 => {
                "Un texte personnel dépasse 1 200 caractères ou contient un caractère non autorisé."
            }
            _ => {
                "Un texte personnel dépasse 8 000 caractères ou contient un caractère non autorisé."
            }
        });
    }
    Ok(s.trim().replace("\r\n", "\n"))
}
fn read_text(raw: &Value, max: usize, invalid: &'static str) -> Local<String> {
    if !raw.is_null() && raw.as_str().is_none_or(|v| v.encode_utf16().count() > max) {
        return Err(invalid);
    }
    clean(raw, max, matches!(max, 8000 | 1200))
}
pub(in crate::ui::original) fn position(input: &Value) -> Local<Value> {
    if !input.is_object() {
        return Err(INVALID);
    }
    let mut out = json!({});
    for (key, n) in [
        ("sectionKey", 1000),
        ("search", 500),
        ("wholeTicketSearch", 500),
        ("intelligenceSearch", 300),
        ("type", 100),
        ("author", 200),
    ] {
        out[key] = json!(clean(&input[key], n, false)?)
    }
    for (key, min, max) in [
        ("rowIndex", -1, 100000),
        ("pageIndex", 0, 20),
        ("viewMode", 0, 1),
    ] {
        out[key] = json!(
            input
                .get(key)
                .map_or(Some(min), Value::as_i64)
                .filter(|v| (min..=max).contains(v))
                .ok_or(INVALID)?
        )
    }
    let offset = input
        .get("scrollOffset")
        .map_or(Some(0.), Value::as_f64)
        .filter(|x| x.is_finite() && *x >= 0.)
        .ok_or(INVALID)?;
    out["scrollOffset"] = json!(offset);
    for k in ["from", "to"] {
        let v = &input[k];
        if !v.is_null() {
            NaiveDateTime::parse_from_str(v.as_str().ok_or(INVALID)?, "%Y-%m-%dT%H:%M:%S")
                .map_err(|_| INVALID)?;
        }
        out[k] = v.clone()
    }
    Ok(out)
}
fn date(raw: &Value, err: &'static str) -> Local<Value> {
    if raw.is_null() || raw == "" {
        return Ok(Value::Null);
    }
    let dt = DateTime::parse_from_rfc3339(raw.as_str().ok_or(err)?).map_err(|_| err)?;
    Ok(json!(dt.to_utc().to_rfc3339()))
}

pub(in crate::ui::original) fn save(
    personal: &Value,
    args: &Value,
    next_order: u64,
) -> Local<Value> {
    let mut next = personal.clone();
    for (k, err) in [
        ("pinned", "Choix invalide : pinned"),
        ("queued", "Choix invalide : queued"),
        ("offline", "Choix invalide : offline"),
        ("acknowledge", "Choix invalide : acknowledge"),
    ] {
        if args.get(k).is_some_and(|v| !v.is_boolean()) {
            return Err(err);
        }
    }
    if args["offline"] == true {
        return Err("Les copies hors connexion sont indisponibles dans cette démonstration.");
    }
    if let Some(v) = args.get("pinned") {
        next["pinned"] = v.clone()
    }
    if let Some(v) = args.get("queued") {
        if v == false {
            next["queueOrder"] = Value::Null
        } else if next["queueOrder"].is_null() {
            next["queueOrder"] = json!(next_order.min(499))
        }
    }
    for (k, n, err) in [
        ("notes", 8000, "Champ texte invalide : notes"),
        ("snoozeReason", 1200, "Champ texte invalide : snoozeReason"),
    ] {
        if !args[k].is_null() {
            next[k] = json!(read_text(&args[k], n, err)?)
        }
    }
    if let Some(v) = args.get("checklist") {
        let mut items = Vec::new();
        for item in v.as_array().filter(|a| a.len() <= 40).ok_or(LIMIT)? {
            if !item.is_object() {
                return Err(LIMIT);
            }
            let text = clean(&item["text"], 500, false)?;
            let done = item
                .get("done")
                .map_or(Some(false), Value::as_bool)
                .ok_or(BAD)?;
            items.push(json!({"text":text,"done":done}));
        }
        next["checklist"] = Value::Array(items);
    }
    if let Some(v) = args.get("reminderAt") {
        let at = date(v, "Date invalide : reminderAt")?;
        if at != next["reminderAt"] {
            next["reminderAcknowledgedAt"] = Value::Null;
            next["reminderContact"] = json!("");
            next["reminderZone"] = json!("");
        }
        if !at.is_null() && args.get("reminderContact").is_some() {
            next["reminderContact"] = json!(read_text(
                &args["reminderContact"],
                150,
                "Champ texte invalide : reminderContact"
            )?);
            next["reminderZone"] = json!(read_text(
                &args["reminderZone"],
                100,
                "Champ texte invalide : reminderZone"
            )?);
        }
        next["reminderAt"] = at;
    }
    if let Some(v) = args.get("snoozedUntil") {
        next["snoozedUntil"] = date(v, "Date invalide : snoozedUntil")?
    }
    if args["acknowledge"] == true {
        next["reminderAcknowledgedAt"] = json!(crate::team::stamp())
    }
    Ok(next)
}
#[cfg(test)]
mod tests {
    use super::super::Demo;
    use super::*;
    fn epoch(t: &Value) -> Option<i64> {
        t.as_str()
            .map(|s| DateTime::parse_from_rfc3339(s).unwrap().timestamp())
    }
    #[test]
    fn personal_changes_and_rejected_updates_match_631() {
        let cases: Vec<Value> =
            serde_json::from_str(include_str!("../../../../../parity/personal.json")).unwrap();
        assert_eq!(cases.len(), 18);
        let mut d = Demo::open(Value::Null).unwrap();
        let open = json!({"rowIndex":3,"revision":9});
        let key =
            d.ticket_op("workplace.ticket.open", &open, 9).unwrap()["personal"]["key"].clone();
        for case in cases {
            let mut input = case["input"].clone();
            input["ticketKey"] = key.clone();
            let op = if input.get("position").is_some() {
                "workplace.ticket.position"
            } else {
                "workplace.personal.save"
            };
            let result = d.ticket_op(op, &input, 9);
            assert_eq!(result.err().unwrap_or(""), case["error"], "{input}");
            let state = &case["state"];
            let current = &d.ticket_op("workplace.ticket.open", &open, 9).unwrap()["personal"];
            for field in [
                "notes",
                "pinned",
                "queueOrder",
                "checklist",
                "reminderContact",
                "reminderZone",
                "snoozeReason",
            ] {
                assert_eq!(current[field], state[field], "{field} at {input}")
            }
            assert_eq!(
                !current["reminderAcknowledgedAt"].is_null(),
                state["acknowledged"]
            );
            assert_eq!(json!(epoch(&current["reminderAt"])), state["reminder"]);
            assert_eq!(json!(epoch(&current["snoozedUntil"])), state["snooze"]);
            for (k, v) in state["readingPosition"].as_object().unwrap() {
                let actual = &current["readingPosition"][k];
                if k == "scrollOffset" {
                    assert_eq!(actual.as_f64(), v.as_f64())
                } else {
                    assert_eq!(actual, v, "{k} at {input}")
                }
            }
        }
    }
    #[test]
    fn personal_note_limit_is_utf16_and_private_offline_copy_is_refused() {
        let notes = "📝".repeat(4000);
        let saved = save(&json!({}), &json!({"notes":notes}), 0).unwrap();
        assert_eq!(saved["notes"], notes);
        assert!(save(&saved, &json!({"notes":format!("{notes}a")}), 0).is_err());
        assert!(save(&saved, &json!({"offline":true}), 0).is_err());
    }
}
