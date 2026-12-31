//! Save the complete intention before letting the WebView issue a request.
//! If writing the outcome fails the pending receipt remains in place.
use super::*;
use crate::{
    browser::Browser,
    workspace::{Store, personal::Personal},
};

const INTENT: &str = "Envoi demandé ; résultat à vérifier si l’application s’interrompt. Aucune relance automatique.";
const VERIFIED: &str =
    "Soumission effectuée une fois et résultat vérifié après relecture de la fiche GLPI.";
const UNKNOWN: &str = "Soumission déclenchée une fois, résultat non confirmé par la relecture. Vérifiez la fiche GLPI et la référence de l’aperçu avant toute nouvelle action. Aucune relance automatique.";
const REFUSED: &str = "Aucune soumission déclenchée. Le formulaire, la fiche ou le profil a changé. Inspectez à nouveau le formulaire.";
fn matching_draft(after: &str, draft: &str) -> bool {
    let plain = |s: &str| {
        s.replace("\r\n", "\n")
            .replace('\r', "\n")
            .trim()
            .to_owned()
    };
    let sent = plain(after);
    !draft.is_empty()
        && sent
            .rsplit_once("\n\n[Référence GLPI Pilot : ")
            .map_or(sent.as_str(), |(raw, _)| raw)
            == plain(draft)
}
fn annotate(doc: &mut Value, key: &str, text: &str, receipt: &Value) -> Local<()> {
    let i = index(doc, &json!({"ticketKey":key}))?;
    let row = &mut doc["tickets"][i];
    let message = receipt["message"].as_str().ok_or(BAD)?;
    let full = format!("{text}\n\n{message}");
    row["lastActionReceipt"] = json!(String::from_utf16_lossy(
        &full.encode_utf16().take(39000).collect::<Vec<_>>()
    ));
    if receipt["state"] == "verified"
        && matching_draft(
            receipt["after"].as_str().ok_or(BAD)?,
            row["followupDraft"].as_str().unwrap_or_default(),
        )
    {
        row["followupDraft"] = json!("")
    }
    valid(doc)
}
impl Context<'_, '_> {
    pub(in crate::ui::original::records_cache::personal) fn confirm(
        &self,
        pending: Pending,
        browser: &Browser,
        store: &Store,
        before: &Personal,
        guard: impl Fn() -> Local<()>,
        stage: impl Fn(&str, &str) -> Local<()>,
    ) -> Local<Value> {
        let Pending {
            response,
            key,
            expires,
            revision,
            epoch,
            binding,
            preview,
            adapter,
        } = pending;
        let role = self.work.role;
        let id = response["token"]
            .as_str()
            .filter(|s| team::identifier(s))
            .ok_or(EXPIRED)?;
        let text = response["text"].as_str().ok_or(BAD)?;
        let authorization = || {
            guard()?;
            if self.work.revision != revision
                || policy::generation() != epoch
                || policy::blocked()
                || policy::profile().active() != role
                || browser.binding().as_ref() != Some(&binding)
                || std::time::SystemTime::now() >= std::time::SystemTime::from(expires)
            {
                return Err(EXPIRED);
            }
            Ok(())
        };
        authorization()?;
        let mut receipt = json!({"id":id,"ticketKey":key,"ticketId":response["ticket"]["id"],
            "operation":response["operation"],"before":response["before"],"after":response["after"],
            "otherFields":response["otherFields"],"requestedAt":self.work.now.to_rfc3339(),
            "finishedAt":null,"reviewedAt":null,"state":"pending","message":INTENT});
        let mut registry = self.registry.clone();
        let rows = registry["receipts"].as_array_mut().ok_or(BAD)?;
        if rows.len() >= 500 || rows.iter().any(|r| r["id"] == id) {
            return Err(EXPIRED);
        }
        rows.push(receipt.clone());
        validation::receipts(&registry["receipts"], &key)?;
        let mut doc = self.doc.clone();
        annotate(&mut doc, &key, text, &receipt)?;
        store.commit_private(
            role,
            before,
            doc.clone(),
            None,
            Some(registry.clone()),
            authorization,
        )?;
        let stored = store.private_records(role, fresh)?;
        if stored.document != doc || stored.registry != registry {
            return Err(crate::analytics::STALE);
        }
        stage(id, "sending")?;
        let outcome = preview
            .confirm(
                true,
                || {
                    authorization().ok()?;
                    let (now, rows) = view::observe(browser).ok()?;
                    let (form, _) = view::one(&now, &adapter, rows).ok()?;
                    Some((now, vec![form]))
                },
                Instant::now,
                |bound, marker| {
                    bound == &binding
                        && marker == &id[..12]
                        && authorization().is_ok()
                        && store
                            .private_records(role, fresh)
                            .is_ok_and(|value| value == stored)
                },
                |form, value| {
                    if authorization().is_err() {
                        return "notSent";
                    }
                    view::submit(browser, &binding, form, value, &id[..12])
                },
            )
            .unwrap_or("notSent");
        let message = match outcome {
            "verified" => VERIFIED,
            "notSent" => REFUSED,
            _ => UNKNOWN,
        };
        receipt["message"] = json!(message);
        receipt["state"] = json!(outcome);
        receipt["finishedAt"] = json!(team::stamp());
        let last = registry["receipts"]
            .as_array_mut()
            .and_then(|v| v.last_mut())
            .ok_or(BAD)?;
        if last["id"] != id {
            return Err(BAD);
        }
        *last = receipt.clone();
        validation::receipts(&registry["receipts"], &key)?;
        annotate(&mut doc, &key, text, &receipt)?;
        store.commit_private(role, &stored, doc, None, Some(registry), guard)?;
        stage(id, outcome)?;
        Ok(receipt)
    }
}
#[test]
fn keep_other_drafts_or_modified_text() {
    assert!(matching_draft(
        "Bonjour\nsuite\n\n[Référence GLPI Pilot : abcd]",
        " Bonjour\r\nsuite "
    ));
    assert!(!matching_draft(
        "Bonjour\nsuite\n\n[Référence GLPI Pilot : abcd]",
        "Bonjour"
    ));
    assert!(!matching_draft("Après", ""));
}
