//! Local tools only. The client never supplies the path, the profile, or the URL.
pub(super) mod piles;
mod workload;
use super::*;
use crate::ui::original::drafts;
use std::collections::BTreeMap;
use std::path::Path;

const REMOVED: &str = "Ce ticket est absent, ambigu ou hors du relevé courant. Rouvrez la liste.";
const WHO: &str =
    "Choisissez votre identité de technicien dans les réglages pour conserver des brouillons.";
pub(super) fn ticket_indices(
    file: &LocalFileState,
    settings: &Value,
) -> Local<BTreeMap<u64, Option<usize>>> {
    let col = queue::identity_column(&file.table.headers, settings)?;
    let mut ids = BTreeMap::new();
    for (index, row) in file.table.rows().iter().enumerate() {
        if let Some(number) = row
            .get(col)
            .filter(|s| s.len() <= 256)
            .and_then(|s| glpi_pilot::ticket::normalize_id(s.trim()))
            .and_then(|s| s.parse::<u64>().ok())
        {
            ids.entry(number)
                .and_modify(|previous| *previous = None)
                .or_insert(Some(index));
        }
    }
    Ok(ids)
}

fn source<'a>(work: &'a Work<'_>, a: &Value) -> Local<&'a LocalFileState> {
    if work.role == Role::User || a["revision"].as_u64() != Some(work.revision) {
        return Err(PROFILE);
    }
    let file = work.file.ok_or(PROFILE)?;
    if file.archive.is_some() || file.shelf.is_some() {
        return Err(PROFILE);
    }
    file.calendar_site(work.settings)?.ok_or(PROFILE)?;
    Ok(file)
}

pub(super) fn run(work: &Work<'_>, op: &str, a: &Value, base: &Path) -> Local<Value> {
    let file = source(work, a)?;
    if op == "pilot.calls" && a["action"] == "load" {
        return workload::measure(file, work.settings, &a["scenario"]);
    }
    if op == "pilot.calls" {
        return calls::lookup(
            &file.table.headers,
            file.table.rows(),
            a["q"].as_str().ok_or(BAD)?,
        );
    }
    if op == "pilot.review" {
        return review::review(a["text"].as_str().ok_or(BAD)?, &[]);
    }
    if op == "pilot.notes" && a["payload"]["action"] == "spell" {
        return notes::compose(&a["payload"]);
    }
    if !matches!(op, "pilot.draft" | "pilot.notes") {
        return Err(BAD);
    }
    if work.identity.trim().is_empty() {
        return Err(WHO);
    }
    let home = archives::site(work.settings)?;
    let scope = file
        .calendar_scope()
        .filter(|s| !s.trim().is_empty())
        .ok_or(PROFILE)?;
    let owner = json!([home, scope, work.identity, work.role == Role::Admin]).to_string();
    let action = if op == "pilot.notes" {
        "report"
    } else {
        a["action"].as_str().ok_or(BAD)?
    };
    let payload = &a["payload"];
    let ids = ticket_indices(file, work.settings)?;
    let allowed = |ticket: &Value| -> Local<usize> {
        let n = ticket.as_u64().ok_or(BAD)?;
        let index = ids.get(&n).copied().flatten().ok_or(REMOVED)?;
        let row = queue::resolve(file, work.settings, index)?;
        opening::verified(work.settings, &row)?;
        if row["id"].as_str().and_then(|id| id.parse::<u64>().ok()) != Some(n) {
            return Err(REMOVED);
        }
        Ok(index)
    };
    if matches!(action, "retention.preview" | "retention.apply") {
        return drafts::retention::storage(
            &base.join("brouillons"),
            &owner,
            action,
            payload,
            |id| allowed(&json!(id)).is_ok(),
        );
    }
    if action != "list" {
        allowed(&payload["ticket"])?;
    }
    if op == "pilot.notes" {
        return notes::compose(payload);
    }
    // The last text typed into an action can already have been sent. Keep
    // it separate from unsent Ctrl+K drafts, and never broaden its audience.
    if let Some(name) = action.strip_prefix("reply.") {
        let (kind, verb) = name.split_once('.').ok_or(BAD)?;
        if !matches!(kind, "followup" | "task")
            || !matches!(verb, "save" | "load")
            || !matches!(payload["visibility"].as_str(), Some("public" | "private"))
        {
            return Err(BAD);
        }
        return drafts::call(
            &base.join("saisies-actions"),
            &format!("reply:{kind}:{owner}"),
            verb,
            payload,
        );
    }
    if let Some(verb) = action.strip_prefix("marker.") {
        if !matches!(verb, "load" | "save" | "delete") || payload["visibility"] != "private" {
            return Err(BAD);
        }
        if verb == "save" {
            let item: Value =
                serde_json::from_str(payload["text"].as_str().ok_or(BAD)?).map_err(|_| BAD)?;
            let mark = item["mark"].as_str().ok_or(BAD)?;
            let section = item["section"].as_str().ok_or(BAD)?;
            let question = item["question"].as_str().ok_or(BAD)?;
            if mark.len() != 64
                || !mark.bytes().all(|b| b.is_ascii_hexdigit())
                || section.trim().is_empty()
                || section.len() > 2048
                || question.trim().is_empty()
                || question.encode_utf16().count() > 500
                || question.chars().any(char::is_control)
                || item.as_object().is_none_or(|o| o.len() != 3)
            {
                return Err(BAD);
            }
        }
        // Separate directory and purpose from text drafts. No marker in the reply picker.
        return drafts::call(
            &base.join("reperes-appel"),
            &format!("marker:{owner}"),
            verb,
            payload,
        );
    }
    let mut result = drafts::call(&base.join("brouillons"), &owner, action, payload)?;
    if action == "list" {
        result["items"]
            .as_array_mut()
            .ok_or(BAD)?
            .retain_mut(|item| {
                if let Ok(index) = allowed(&item["ticket"]) {
                    item["rowIndex"] = json!(index);
                    true
                } else {
                    false
                }
            });
    }
    Ok(result)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ui::original::preferences;
    #[test]
    fn continuity_filters_duplicates_and_rejects_other_sources_before_storage() {
        let mut settings = preferences::defaults();
        let home = "https://centre.example.invalid/glpi/";
        settings["portalUrl"] = json!(home);
        let mut file = LocalFileState::new(
            "source fictive".into(),
            List::from_snapshot(
                vec!["ID".into(), "Titre".into()],
                ["11", "22", "22", "texte", "33"]
                    .into_iter()
                    .map(|n| vec![n.into(), "fictif".into()])
                    .collect(),
            )
            .unwrap(),
            false,
        );
        file.browser = Some(home.into());
        file.fingerprint = Some("test1".into());
        let index = ticket_indices(&file, &settings).unwrap();
        assert_eq!(
            index,
            BTreeMap::from([(11, Some(0)), (22, None), (33, Some(4))])
        );
        let revision = json!({"revision":44});
        let allowed = |file: &LocalFileState, role, args: &Value| {
            let work = Work {
                file: Some(file),
                identity: "Personne fictive",
                role,
                revision: 44,
                now: "2026-12-30T12:00:00+01:00".parse().unwrap(),
                settings: &settings,
                auto_read: false,
            };
            source(&work, args).is_ok()
        };
        assert!(allowed(&file, Role::Tech, &revision));
        assert!(allowed(&file, Role::Admin, &revision));
        assert!(!allowed(&file, Role::User, &revision));
        assert!(!allowed(&file, Role::Tech, &json!({"revision":43})));
        struct Temporary(std::path::PathBuf);
        impl Drop for Temporary {
            fn drop(&mut self) {
                let _ = std::fs::remove_dir_all(&self.0);
            }
        }
        let root =
            Temporary(std::env::temp_dir().join(format!("glpi-guard-{}", team::guid().unwrap())));
        std::fs::create_dir(&root.0).unwrap();
        let request = |identity: &str, role, action: &str, payload: Value| {
            let work = Work {
                file: Some(&file),
                identity,
                role,
                revision: 44,
                now: "2026-12-30T12:00:00+01:00".parse().unwrap(),
                settings: &settings,
                auto_read: false,
            };
            run(
                &work,
                "pilot.draft",
                &json!({"revision":44,"action":action,"payload":payload}),
                &root.0,
            )
        };
        let save = |ticket| json!({"ticket":ticket,"visibility":"private","expected":0,"start":1,"end":2,"text":"Exercice"});
        assert_eq!(request("Ada", Role::Tech, "save", save(22)), Err(REMOVED));
        assert_eq!(request("Ada", Role::Tech, "save", save(99)), Err(REMOVED));
        assert_eq!(request("", Role::Tech, "save", save(11)), Err(WHO));
        assert_eq!(
            request("Ada", Role::Tech, "save", save(11)).unwrap()["version"],
            1
        );
        let answer = json!({"ticket":11,"visibility":"private"});
        let reply = "reply.followup.load";
        assert!(
            request("Ada", Role::Tech, reply, answer.clone())
                .unwrap()
                .is_null()
        );
        let mut sample = save(11);
        sample["text"] = json!("Strictement interne");
        assert_eq!(
            request("Ada", Role::Tech, "reply.followup.save", sample.clone()).unwrap()["version"],
            1
        );
        assert!(request("Ada", Role::Tech, "reply.followup.save", sample).is_err());
        assert_eq!(
            request("Ada", Role::Tech, reply, answer.clone()).unwrap()["text"],
            "Strictement interne"
        );
        assert!(
            request(
                "Ada",
                Role::Tech,
                reply,
                json!({"ticket":11,"visibility":"public"})
            )
            .unwrap()
            .is_null()
        );
        assert!(
            request(
                "Ada",
                Role::Tech,
                reply,
                json!({"ticket":33,"visibility":"private"})
            )
            .unwrap()
            .is_null()
        );
        assert!(
            request("Ada", Role::Tech, "reply.task.load", answer.clone())
                .unwrap()
                .is_null()
        );
        assert!(
            request("Ada", Role::Admin, reply, answer.clone())
                .unwrap()
                .is_null()
        );
        assert!(
            request("Alan", Role::Tech, reply, answer.clone())
                .unwrap()
                .is_null()
        );
        assert!(request("Ada", Role::User, reply, answer.clone()).is_err());
        assert!(request("Ada", Role::Tech, "reply.followup.delete", answer.clone()).is_err());
        assert!(request("Ada", Role::Tech, "reply.solution.load", answer.clone()).is_err());
        assert!(
            request(
                "Ada",
                Role::Tech,
                reply,
                json!({"ticket":11,"visibility":"new"})
            )
            .is_err()
        );
        let items = request("Ada", Role::Tech, "list", json!({})).unwrap();
        assert_eq!(items["items"][0]["ticket"], 11);
        assert_eq!(items["items"][0]["rowIndex"], 0);
        assert!(items["items"][0].get("text").is_none());
        let load = json!({"ticket":11,"visibility":"private"});
        assert_eq!(
            request("Ada", Role::Tech, "load", load.clone()).unwrap()["text"],
            "Exercice"
        );
        for (person, role) in [("Alan", Role::Tech), ("Ada", Role::Admin)] {
            assert_eq!(
                request(person, role, "load", load.clone()).unwrap(),
                Value::Null
            );
        }
        assert!(request("Ada", Role::User, "load", load).is_err());
        file.cached = true;
        assert!(!allowed(&file, Role::Tech, &revision));
        file.cached = false;
        file.test_mode = true;
        assert!(!allowed(&file, Role::Tech, &revision));
        file.test_mode = false;
        file.browser = Some("https://autre.example.invalid/".into());
        assert!(!allowed(&file, Role::Tech, &revision));
    }
}
