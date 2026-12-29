//! In-memory team workspace conflicts and tour publication over Demo's sharing space.
//! Exports return `_text` + `name` for the native host; never fakes disk writes.
use super::{BAD, Demo, Local, team};
use serde_json::{Value, json};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "workspace.conflicts",
    "workspace.conflict.compare",
    "workspace.conflict.export",
];

const ERR_NOT_FOUND: &str = "Versions concurrentes introuvables.";
const MAX_DIFFS: usize = 500;
const MAX_PREVIEW_CHARS: usize = 2000;

#[derive(Default)]
pub(super) struct State {
    seeded: bool,
    conflicts: Vec<ConflictEntry>,
}

#[derive(Clone)]
struct ConflictEntry {
    id: String,
    item_id: String,
    reason: &'static str,
    recorded_at: String,
    current: Value,
    incoming: Value,
}

fn opt_text<'a>(a: &'a Value, key: &str, max_utf16: usize) -> Local<&'a str> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= max_utf16 && !s.contains('\0') => {
            Ok(s.trim())
        }
        _ => Err(BAD),
    }
}

fn opt_usize(a: &Value, key: &str, default: usize, min: usize, max: usize) -> Local<usize> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(default),
        Some(v) => {
            let n = usize::try_from(v.as_u64().ok_or(BAD)?).map_err(|_| BAD)?;
            (min..=max).contains(&n).then_some(n).ok_or(BAD)
        }
    }
}

fn escape_ptr(seg: &str) -> String {
    seg.replace('~', "~0").replace('/', "~1")
}

fn val_repr(v: &Value) -> (&'static str, String, bool) {
    match v {
        Value::Null => ("null", String::new(), false),
        Value::Bool(b) => ("boolean", b.to_string(), false),
        Value::Number(n) => ("number", n.to_string(), false),
        Value::String(s) => {
            if s.chars().count() > MAX_PREVIEW_CHARS {
                ("text", s.chars().take(MAX_PREVIEW_CHARS).collect(), true)
            } else {
                ("text", s.clone(), false)
            }
        }
        _ => {
            let s = v.to_string();
            if s.chars().count() > MAX_PREVIEW_CHARS {
                ("json", s.chars().take(MAX_PREVIEW_CHARS).collect(), true)
            } else {
                ("json", s, false)
            }
        }
    }
}

fn diff_json(
    path: &str,
    cur: Option<&Value>,
    inc: Option<&Value>,
    out: &mut Vec<Value>,
    trunc: &mut bool,
) {
    if out.len() >= MAX_DIFFS {
        *trunc = true;
        return;
    }
    match (cur, inc) {
        (Some(a), Some(b)) if a == b => {}
        (Some(Value::Object(ma)), Some(Value::Object(mb))) => {
            let mut keys: Vec<&String> = ma.keys().chain(mb.keys()).collect();
            keys.sort_unstable();
            keys.dedup();
            for k in keys {
                let next = format!("{path}/{}", escape_ptr(k));
                diff_json(&next, ma.get(k), mb.get(k), out, trunc);
            }
        }
        (Some(Value::Array(la)), Some(Value::Array(lb))) => {
            for i in 0..la.len().max(lb.len()) {
                let next = format!("{path}/{i}");
                diff_json(&next, la.get(i), lb.get(i), out, trunc);
            }
        }
        (Some(a), Some(b)) => {
            let (ct, cs, t1) = val_repr(a);
            let (it, is, t2) = val_repr(b);
            if t1 || t2 {
                *trunc = true;
            }
            out.push(json!({
                "path": path,
                "change": "changed",
                "current": cs,
                "currentType": ct,
                "incoming": is,
                "incomingType": it,
                "truncated": t1 || t2
            }));
        }
        (Some(a), None) => {
            let (ct, cs, t1) = val_repr(a);
            if t1 {
                *trunc = true;
            }
            out.push(json!({
                "path": path,
                "change": "removed",
                "current": cs,
                "currentType": ct,
                "incoming": "",
                "incomingType": "",
                "truncated": t1
            }));
        }
        (None, Some(b)) => {
            let (it, is, t2) = val_repr(b);
            if t2 {
                *trunc = true;
            }
            out.push(json!({
                "path": path,
                "change": "added",
                "current": "",
                "currentType": "",
                "incoming": is,
                "incomingType": it,
                "truncated": t2
            }));
        }
        (None, None) => {}
    }
}

fn summary_side(v: &Value) -> Value {
    json!({
        "kind": v["kind"],
        "author": v["author"],
        "updatedAt": v["updatedAt"],
        "title": v["title"],
        "body": v["body"],
        "deleted": v["deleted"] == true
    })
}

impl Demo {
    pub(in crate::ui::original) fn echanges(
        &mut self,
        op: &str,
        a: &Value,
        _rev: u64,
    ) -> Local<Value> {
        match op {
            "workspace.conflicts" => self.ws_conflicts(a),
            "workspace.conflict.compare" => self.ws_conflict_compare(a),
            "workspace.conflict.export" => self.ws_conflict_export(a),

            _ => Err(BAD),
        }
    }

    fn ensure_seed_conflict(&mut self) -> Local<()> {
        if self.echanges.seeded {
            return Ok(());
        }
        self.echanges.seeded = true;
        let listed = self.space.list("", "", "", 0, 1)?;
        let current = if let Some(first) = listed["items"].as_array().and_then(|a| a.first()) {
            first.clone()
        } else {
            let mut item = team::Item::new(
                "note",
                "Consigne d’équipe (simulation)",
                "Vérifier la liste des tickets prioritaires avant la relève.",
                "",
                "",
            )?;
            item.author = "Simulation".into();
            json!(self.space.save(item, None)?)
        };
        let item_id = current["id"].as_str().ok_or(BAD)?.to_owned();
        let mut incoming = current.clone();
        incoming["author"] = json!("Autre poste (simulation)");
        incoming["body"] =
            json!("Vérifier la liste des tickets prioritaires et les échéances avant la relève.");
        incoming["updatedAt"] = json!(team::stamp());
        self.echanges.conflicts.push(ConflictEntry {
            id: team::guid()?,
            item_id,
            reason: "concurrent-edit",
            recorded_at: team::stamp(),
            current,
            incoming,
        });
        Ok(())
    }

    fn find_conflict(&self, item_id: &str, conflict_id: &str) -> Local<&ConflictEntry> {
        self.echanges
            .conflicts
            .iter()
            .find(|c| c.item_id == item_id && c.id == conflict_id)
            .ok_or(ERR_NOT_FOUND)
    }

    fn ws_conflicts(&mut self, a: &Value) -> Local<Value> {
        self.ensure_seed_conflict()?;
        let id = opt_text(a, "id", 80)?;
        let offset = opt_usize(a, "offset", 0, 0, 1_000_000)?;
        let limit = opt_usize(a, "limit", 5, 1, 20)?;
        let filtered: Vec<&ConflictEntry> = self
            .echanges
            .conflicts
            .iter()
            .filter(|c| id.is_empty() || c.item_id == id)
            .collect();
        let total = filtered.len();
        let items: Vec<Value> = filtered
            .into_iter()
            .skip(offset)
            .take(limit)
            .map(|c| {
                json!({
                    "id": c.id,
                    "itemId": c.item_id,
                    "reason": c.reason,
                    "recordedAt": c.recorded_at,
                    "current": summary_side(&c.current),
                    "incoming": summary_side(&c.incoming)
                })
            })
            .collect();
        Ok(json!({ "items": items, "total": total, "offset": offset, "limit": limit }))
    }

    fn ws_conflict_compare(&mut self, a: &Value) -> Local<Value> {
        self.ensure_seed_conflict()?;
        let id = opt_text(a, "id", 80)?;
        let conflict_id = opt_text(a, "conflictId", 80)?;
        let entry = self.find_conflict(id, conflict_id)?;
        let mut diffs = Vec::new();
        let mut truncated = false;
        diff_json(
            "",
            Some(&entry.current),
            Some(&entry.incoming),
            &mut diffs,
            &mut truncated,
        );
        let total = diffs.len();
        Ok(json!({
            "id": entry.item_id,
            "conflictId": entry.id,
            "reason": entry.reason,
            "recordedAt": entry.recorded_at,
            "comparison": {
                "scanComplete": !truncated || total < MAX_DIFFS,
                "truncated": truncated,
                "differencesTotal": total,
                "differences": diffs
            }
        }))
    }

    fn ws_conflict_export(&mut self, a: &Value) -> Local<Value> {
        self.ensure_seed_conflict()?;
        let id = opt_text(a, "id", 80)?;
        let conflict_id = opt_text(a, "conflictId", 80)?;
        let entry = self.find_conflict(id, conflict_id)?;
        let payload = json!({
            "schema": "glpi-pilot.workspace-conflict",
            "format": 1,
            "exportedAt": team::stamp(),
            "itemId": entry.item_id,
            "conflictId": entry.id,
            "reason": entry.reason,
            "recordedAt": entry.recorded_at,
            "current": entry.current,
            "incoming": entry.incoming
        });
        let text = serde_json::to_string_pretty(&payload).map_err(|_| BAD)?;
        Ok(json!({
            "_text": text,
            "name": format!("GLPI-Pilot-conflit-{}.json", entry.id)
        }))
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
    fn conflicts_list_compare_and_export_return_prepared_text_without_fake_save() {
        let mut d = demo();
        let list = d.echanges("workspace.conflicts", &json!({}), 1).unwrap();
        assert_eq!(list["total"], 1);
        let entry = &list["items"][0];
        let item_id = entry["itemId"].as_str().unwrap().to_owned();
        let conflict_id = entry["id"].as_str().unwrap().to_owned();

        let cmp = d
            .echanges(
                "workspace.conflict.compare",
                &json!({ "id": item_id, "conflictId": conflict_id }),
                1,
            )
            .unwrap();
        assert!(cmp["comparison"]["differencesTotal"].as_u64().unwrap() >= 2);
        let diffs = cmp["comparison"]["differences"].as_array().unwrap();
        assert!(
            diffs
                .iter()
                .any(|x| x["path"] == "/body" && x["change"] == "changed")
        );

        let exp = d
            .echanges(
                "workspace.conflict.export",
                &json!({ "id": item_id, "conflictId": conflict_id }),
                1,
            )
            .unwrap();
        assert!(
            exp["_text"]
                .as_str()
                .unwrap()
                .contains("glpi-pilot.workspace-conflict")
        );
        assert!(exp.get("cancelled").is_none());
        assert!(exp.get("path").is_none());

        assert_eq!(
            d.echanges(
                "workspace.conflict.compare",
                &json!({ "id": item_id, "conflictId": "absent" }),
                1
            )
            .unwrap_err(),
            ERR_NOT_FOUND
        );
    }
}
