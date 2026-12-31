//! SharedDocumentForward / JsonForward. Unknown properties are taken from the
//! previous stored document only. They are never introduced into editor views.
use super::*;
use std::collections::VecDeque;

fn identity(v: &Value) -> Option<String> {
    let obj = v.as_object()?;
    for name in [
        "id",
        "key",
        "originalStartLocal",
        "ticketId",
        "atUtc",
        "date",
        "day",
    ] {
        let Some((_, entry)) = obj.iter().find(|(k, _)| k.eq_ignore_ascii_case(name)) else {
            continue;
        };
        match entry {
            Value::String(s) if !s.is_empty() => return Some(format!("{name}:{s}")),
            Value::Number(n) => return Some(format!("{name}:{n}")),
            _ => (),
        }
    }
    None
}

fn merge(raw: &Value, known: &Value, next: &mut Value) -> bool {
    let mut changed = false;
    match (raw, known, next) {
        (Value::Object(source), Value::Object(schema), Value::Object(target)) => {
            for (name, old) in source {
                let key = target
                    .keys()
                    .find(|k| k.eq_ignore_ascii_case(name))
                    .cloned();
                if let Some((_, field)) = schema.iter().find(|(k, _)| k.eq_ignore_ascii_case(name))
                {
                    if let Some(row) = key.and_then(|k| target.get_mut(&k)) {
                        changed |= merge(old, field, row);
                    }
                } else if key.is_none() && !old.is_null() {
                    target.insert(name.clone(), old.clone());
                    changed = true;
                }
            }
        }
        (Value::Array(source), Value::Array(schema), Value::Array(target))
            if source.len() == schema.len() && source.iter().any(Value::is_object) =>
        {
            // Match by logical key. Reordered or removed tickets, dates and
            // exceptions must not give their metadata to a neighbouring row.
            let mut indexed = BTreeMap::<String, VecDeque<usize>>::new();
            let mut anonymous = BTreeSet::<usize>::new();
            for (i, row) in target.iter().enumerate().filter(|(_, r)| r.is_object()) {
                if let Some(key) = identity(row) {
                    indexed.entry(key).or_default().push_back(i);
                } else {
                    anonymous.insert(i);
                }
            }
            for (old, field) in source.iter().zip(schema) {
                if !old.is_object() || !field.is_object() {
                    continue;
                }
                let position = match identity(field) {
                    Some(k) => indexed.get_mut(&k).and_then(VecDeque::pop_front),
                    None => anonymous.iter().copied().find(|&i| &target[i] == field),
                };
                if let Some(i) = position {
                    anonymous.remove(&i);
                    changed |= merge(old, field, &mut target[i]);
                }
            }
        }
        _ => (),
    }
    changed
}

pub(super) fn keep(previous: &team::Item, next: &mut team::Item) -> Local<()> {
    if previous.id != next.id || previous.kind != next.kind {
        return Err(INVALID);
    }
    let raw = serde_json::to_value(previous).map_err(|_| INVALID)?["payload"].take();
    let known = match previous.kind.as_str() {
        "calendar-resource" => resources::project(&raw)?,
        "calendar-intervention" => {
            let value: Intervention = serde_json::from_value(raw.clone()).map_err(|_| INVALID)?;
            serde_json::to_value(value).map_err(|_| INVALID)?
        }
        _ => return Err(INVALID),
    };
    if raw == known {
        return Ok(());
    }
    let mut outgoing = serde_json::to_value(&*next).map_err(|_| INVALID)?;
    if merge(&raw, &known, &mut outgoing["payload"]) {
        *next = serde_json::from_slice(&serde_json::to_vec(&outgoing).map_err(|_| INVALID)?)
            .map_err(|_| INVALID)?;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn calendar_editor_forward_metadata_follows_stable_keys_on_reordered_and_removed_rows() {
        let raw = json!({"Title":"ancien","future":42,"ignored":null,"tickets":[
            {"key":"A","extension":{"category":"one"}},{"key":"B","extension":{"category":"two"}},
            {"key":"C","extension":{"category":"three"}}]});
        let known = json!({"title":"ancien","tickets":[{"key":"A"},{"key":"B"},{"key":"C"}]});
        let mut next = json!({"title":"nouveau","tickets":[{"key":"C"},{"key":"A"},{"key":"D"}]});
        assert!(merge(&raw, &known, &mut next));
        assert_eq!(
            next,
            json!({"title":"nouveau","future":42,"tickets":[
            {"key":"C","extension":{"category":"three"}},{"key":"A","extension":{"category":"one"}},{"key":"D"}]})
        );
    }
    #[test]
    fn calendar_editor_forward_resource_metadata_survives_without_being_projected() {
        let previous = json!({"key":"SALLE","label":"A","active":true,"timeZoneId":"Europe/Paris",
        "capacityDays":[],"teamKeys":[],"future":1,"workPeriods":[
            {"day":1,"startMinute":480,"endMinute":540,"capacityMinutes":null,"futureHours":2}
        ]});
        let before = team::Item::calendar_resource(&previous, "Technicien", 0).unwrap();
        let mut doc = resources::project(&previous).unwrap();
        assert!(doc.get("future").is_none());
        assert!(doc["workPeriods"][0].get("futureHours").is_none());
        doc["label"] = json!("B");
        let mut next = team::Item::calendar_resource(&doc, "Technicien", 1).unwrap();
        keep(&before, &mut next).unwrap();
        let result = serde_json::to_value(next).unwrap();
        assert_eq!(result["payload"]["future"], 1);
        assert_eq!(result["payload"]["workPeriods"][0]["futureHours"], 2);
        assert_eq!(resources::project(&result["payload"]).unwrap(), doc);
    }
}
