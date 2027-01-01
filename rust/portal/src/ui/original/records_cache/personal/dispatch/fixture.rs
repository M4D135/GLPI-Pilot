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
            ("followup", "Relecture de contrôle"),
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
            // The first preview observes an older fixture. The fresh GET sees
            // an extra follow-up. Neither a new form nor a POST is permitted.
            let expected_posts = i.saturating_sub(1) as u32;
            if i==0 && browser.evaluate(r#"(() => {
                const item=document.querySelector('.timeline_history .h_content.ITILFollowup .rich_text_container');
                if(!item || item.textContent!=='Diagnostic initial')return false;
                item.textContent='Extrait antérieur';
                return true;
            })()"#.into())!=Some(json!(true)){return Err(CHANGED);}
            let candidate = forms["candidates"]
                .as_array()
                .and_then(|list| list.iter().find(|f| f["adapter"]["kind"] == kind))
                .ok_or(CHANGED)?;
            let mut a =
                json!({"ticketKey":key,"adapterKey":candidate["adapter"]["key"],"value":value});
            if kind == "followup" {
                a["expectedVisibility"] = json!("private");
            }
            if kind == "task" {
                a["expectedVisibility"] = json!("public");
            }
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
            if i == 0 {
                changed_after_preview(&ctx, &a, &forms, browser)?;
            }
            let mut preview = ctx.preview(&a, &forms, || {}, |_| observe(browser), id.clone())?;
            if i == 0 {
                // Refuse the stale timeline before showing the dialog. Exercise
                // the later check independently, with the original preview.
                if !preview
                    .reread(browser)
                    .is_err_and(|e| e.contains("Le traitement du ticket a changé"))
                    || preview.response.get("verifiedReadAt").is_some()
                    || posts() != 0
                {
                    return Err("Historique périmé accepté avant confirmation.");
                }
            } else if a["expectedVisibility"].is_string() {
                preview.reread(browser)?;
                if !preview.response["verifiedReadAt"].is_string() {
                    return Err("Date de relecture absente de l’aperçu.");
                }
            }
            if !a["expectedVisibility"].is_null()
                && preview.response["verifiedVisibility"] != a["expectedVisibility"]
            {
                return Err("Visibilité non vérifiée sur le formulaire fictif.");
            }
            if posts() != expected_posts || preview.response["token"] != id {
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
                        || (stage == "sending" && posts() != expected_posts)
                    {
                        return Err("Intention non enregistrée avant la soumission.");
                    }
                    stages.borrow_mut().push(stage.to_owned());
                    Ok(())
                },
            )?;
            let after = store.private_records(role, fresh)?;
            if i == 0 {
                let restored=browser.evaluate(r#"(() => {
                    const item=document.querySelector('.timeline_history .h_content.ITILFollowup .rich_text_container');
                    if(!item || item.textContent!=='Extrait antérieur')return false;
                    item.textContent='Diagnostic initial';
                    return true;
                })()"#.into());
                if restored != Some(json!(true))
                    || posts() != 0
                    || receipt["state"] != "notSent"
                    || !receipt["message"]
                        .as_str()
                        .is_some_and(|s| s.contains("Le traitement du ticket a changé"))
                    || stages.into_inner() != ["sending", "notSent"]
                    || after.registry["receipts"][0] != receipt
                    || after.document["tickets"][0]["followupDraft"] != "Contrôle isolé"
                {
                    return Err("Nouvel échange ignoré avant confirmation.");
                }
                continue;
            }
            if posts() != expected_posts + 1 {
                return Err("Nombre de soumissions incorrect.");
            }
            let expected = if i <= 6 { "verified" } else { "unknown" };
            if receipt["state"] != expected
                || stages.into_inner() != ["sending", expected]
                || after.registry["receipts"][i] != receipt
                || after.document["tickets"][0]["followupDraft"]
                    != if i <= 5 { "Contrôle isolé" } else { "" }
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

// Only the intercepted fixture reaches this probe. No submit callback is
// installed. Prove the pre-flight check rejects each change before the intent.
fn changed_after_preview(
    ctx: &Context<'_, '_>,
    args: &Value,
    forms: &Value,
    browser: &Browser,
) -> Local<()> {
    if !browser.is_fixture_view() {
        return Err(PROFILE);
    }
    let mut wrong = args.clone();
    wrong["expectedVisibility"] = json!("public");
    if ctx
        .preview(&wrong, forms, || {}, |_| observe(browser), team::guid()?)
        .err()
        != Some(AUDIENCE)
    {
        return Err("Un brouillon public a été accepté sur le formulaire interne.");
    }
    for (mutation, reset) in [
        (
            "privacy.value='0';return true;",
            "privacy.value='1';return true;",
        ),
        (
            "privacy.form.querySelector('button').disabled=true;return true;",
            "privacy.form.querySelector('button').disabled=false;return true;",
        ),
        (
            r#"const file=document.createElement('input');
        file.type='file';file.name='upload';file.id='pilot-test-attachment';
        const bag=new DataTransfer();
        bag.items.add(new File(['fixture'],'exemple.txt',{type:'text/plain'}));
        file.files=bag.files;privacy.form.append(file);return file.files.length===1;"#,
            "document.getElementById('pilot-test-attachment').remove();return true;",
        ),
    ] {
        let pending = ctx.preview(args, forms, || {}, |_| observe(browser), team::guid()?)?;
        let alter = |script: &str| {
            browser.evaluate(format!("(()=>{{const privacy=document.getElementById('privacy');if(!privacy?.form)return false;{script}}})()"))==Some(json!(true))
        };
        if !alter(mutation) {
            return Err("Échec du changement de formulaire fictif.");
        }
        let result = pending.preview.confirm(
            true,
            || {
                let (now, rows) = observe(browser).ok()?;
                let (form, _) = view::one(&now, &pending.adapter, rows).ok()?;
                Some((now, vec![form]))
            },
            Instant::now,
            |_, _| false,
            |_, _| (),
        );
        if !alter(reset)
            || !matches!(result, Err(Refusal::Changed | Refusal::Unavailable))
            || posts() != 0
        {
            return Err("Un changement après aperçu n’a pas bloqué la confirmation.");
        }
    }
    Ok(())
}
