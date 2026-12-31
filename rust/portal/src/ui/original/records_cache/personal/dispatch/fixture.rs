//! Windows only, the intercepted synthetic site and a new encrypted store.
//! No calls to the user's configured portal or to the regular workspace.
use super::*;
use crate::{
    browser::Browser,
    fixture::{HOME, posts},
    workspace::Store,
};
use std::cell::RefCell;

pub(in crate::ui::original) fn check_confirmations(browser: &Browser) -> Local<()> {
    let b = browser.binding().ok_or(CLOSED)?;
    if b.ticket != 42 || b.installation != HOME || posts() != 0 || !browser.is_fixture_view() {
        return Err(PROFILE);
    }
    let root = std::env::temp_dir().join(format!("glpi-confirm-{}", team::guid()?));
    std::fs::create_dir(&root).map_err(|_| BAD)?;
    let result = (|| {
        let role = policy::profile().active();
        let store = Store::open(&root, HOME, role)?;
        let key = team::ticket_key(&browser.site, 42)?;
        let mut file = LocalFileState::new(
            "Exercice".into(),
            List::from_snapshot(
                vec!["ID".into(), "Titre".into()],
                vec![vec!["42".into(), "Test".into()]],
            )?,
            false,
        );
        file.browser = Some(HOME.into());
        let settings = json!({"portalUrl":HOME});
        let source = json!({"provenance":{"sourceKind":"browser","scopeVerified":true,"searchVerified":true,"requestedUrl":HOME}});
        let mut doc = fresh();
        let mut row =
            ticket(&json!({"key":key,"id":"42","url":browser.site.ticket(42),"title":"Contrôle"}));
        row["followupDraft"] = json!("Contrôle isolé");
        doc["tickets"] = json!([row]);
        doc["openTicketKeys"] = json!([key]);
        doc["activeTicketKey"] = json!(key);
        valid(&doc)?;
        let registry = json!({"adapters":[],"receipts":[]});
        store.commit_private(
            role,
            &store.private_records(role, fresh)?,
            doc,
            None,
            Some(registry),
            || Ok(()),
        )?;
        let forms = inspection::inspect(browser, &key, role)?;
        for (i, (kind, value)) in [
            ("status", "2"),
            ("priority", "2"),
            ("assignment", "2"),
            ("followup", "Contrôle isolé"),
            ("task", "Contrôle isolé"),
            ("solution", "Contrôle isolé"),
            ("followup", "Sans relecture"),
        ]
        .into_iter()
        .enumerate()
        {
            let candidate = forms["candidates"]
                .as_array()
                .and_then(|list| list.iter().find(|f| f["adapter"]["kind"] == kind))
                .ok_or(CHANGED)?;
            let a = json!({"ticketKey":key,"adapterKey":candidate["adapter"]["key"],"value":value});
            let work = Work {
                role,
                revision: 7,
                file: Some(&file),
                settings: &settings,
                auto_read: false,
                identity: "",
                now: host::local_now()?,
            };
            let before = store.private_records(role, fresh)?;
            let ctx = Context {
                work: &work,
                doc: &before.document,
                session: &source,
                registry: &before.registry,
            };
            let id = team::guid()?;
            let preview = ctx.preview(&a, &forms, || {}, |_| observe(browser), id.clone())?;
            if posts() != i as u32 || preview.response["token"] != id {
                return Err("Aperçu avec effet de bord.");
            }
            let mut slot = Some(preview);
            let mut take = |s: &str| {
                if s != id {
                    return None;
                }
                let p = slot.take()?;
                Some((p.key.clone(), p.expires, p))
            };
            let mut confirm = json!({"ticketKey":key,"token":id,"confirmed":false});
            if ctx.consume(&confirm, &mut take).is_ok() {
                return Err("Confirmation implicite.");
            }
            confirm["confirmed"] = json!(true);
            let once = ctx.consume(&confirm, &mut take)?;
            if ctx.consume(&confirm, take).is_ok() {
                return Err("Aperçu réutilisable.");
            }
            let stages = RefCell::new(Vec::new());
            let receipt = ctx.confirm(
                once,
                browser,
                &store,
                &before,
                || Ok(()),
                |handle, stage| {
                    let now = store.private_records(role, fresh)?;
                    let saved = &now.registry["receipts"][i];
                    let state = if stage == "sending" { "pending" } else { stage };
                    if saved["id"] != handle
                        || saved["state"] != state
                        || (stage == "sending" && posts() != i as u32)
                    {
                        return Err("Intention non enregistrée avant la soumission.");
                    }
                    stages.borrow_mut().push(stage.to_owned());
                    Ok(())
                },
            )?;
            let after = store.private_records(role, fresh)?;
            if posts() != i as u32 + 1 {
                return Err("Nombre de soumissions incorrect.");
            }
            let expected = if i < 6 { "verified" } else { "unknown" };
            if receipt["state"] != expected
                || stages.into_inner() != ["sending", expected]
                || after.registry["receipts"][i] != receipt
                || after.document["tickets"][0]["followupDraft"]
                    != if i < 3 { "Contrôle isolé" } else { "" }
            {
                return Err("Relecture ou journal incorrect après la soumission fictive.");
            }
            if expected == "unknown" {
                let next = Context {
                    doc: &after.document,
                    registry: &after.registry,
                    ..ctx
                };
                let id = team::guid()?;
                if next
                    .preview(&a, &forms, || {}, |_| observe(browser), id)
                    .is_ok()
                    || posts() != 7
                {
                    return Err("L’intention incertaine n’a pas bloqué le nouvel envoi.");
                }
            }
        }
        Ok(())
    })();
    std::fs::remove_dir_all(&root).map_err(|_| BAD)?;
    result
}
