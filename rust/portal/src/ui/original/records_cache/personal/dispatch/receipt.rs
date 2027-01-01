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
            .replace(['\r', '\u{0085}', '\u{000c}', '\u{2028}', '\u{2029}'], "\n")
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
fn annotate(
    doc: &mut Value,
    key: &str,
    text: &str,
    receipt: &Value,
    legacy_draft: bool,
) -> Local<()> {
    let i = index(doc, &json!({"ticketKey":key}))?;
    let row = &mut doc["tickets"][i];
    let message = receipt["message"].as_str().ok_or(BAD)?;
    row["lastActionReceipt"] = Value::String(sections::clip([text, "\n\n", message], 39000).0);
    if legacy_draft
        && receipt["state"] == "verified"
        && matching_draft(
            receipt["after"].as_str().ok_or(BAD)?,
            row["followupDraft"].as_str().unwrap_or_default(),
        )
    {
        row["followupDraft"] = json!("")
    }
    valid(doc)
}
pub(super) fn refusal(reason: &str) -> &'static str {
    match Outcome::observed(reason) {
        Outcome::Refused(message) => message,
        _ => "Impossible de vérifier la fiche. Rouvrez ce ticket. Aucun envoi.",
    }
}

// A missing browser handle is proof that no request can be issued. Keep it
// distinct from the loss of a response after the native POST permit was used.
enum Outcome {
    Verified,
    Unknown,
    Refused(&'static str),
}
const LOST: &str = "Aucune soumission déclenchée. Cet aperçu est absent ou a déjà été consommé. Aucun nouvel envoi n’a été effectué.";
impl Outcome {
    fn attached(view: Option<&Browser>, action: impl FnOnce(&Browser) -> Self) -> Self {
        match view {
            Some(browser) => action(browser),
            None => Self::Refused(LOST),
        }
    }
    fn observed(reply: &str) -> Self {
        match reply {
            "verified" => Self::Verified,
            "changed" => Self::Refused(REFUSED),
            "history" => Self::Refused(
                "Aucune soumission déclenchée. Le traitement du ticket a changé. Relisez les nouveaux échanges et reconstruisez l’aperçu.",
            ),
            "scope" => Self::Refused(
                "Aucune soumission déclenchée. La fiche, l’entité ou le profil GLPI a changé. Rouvrez ce ticket.",
            ),
            "actors" => Self::Refused(
                "Aucune soumission déclenchée. Les personnes du ticket ont changé. Vérifiez les destinataires.",
            ),
            "visibility" => Self::Refused(
                "Aucune soumission déclenchée. La visibilité du message ne peut plus être confirmée. Vérifiez le formulaire GLPI.",
            ),
            "target" => Self::Refused(
                "Aucune soumission déclenchée. Le formulaire de la fiche relue ne correspond plus à la demande. Rechargez la fiche.",
            ),
            "unreadable" => Self::Refused(
                "Aucune soumission déclenchée. La dernière lecture de la fiche est incomplète. Vérifiez le traitement dans GLPI.",
            ),
            _ => Self::Unknown,
        }
    }
}

struct Transaction<'a> {
    key: &'a str,
    response: &'a Value,
    store: &'a Store,
    before: &'a Personal,
}

impl Context<'_, '_> {
    pub(in crate::ui::original::records_cache::personal) fn confirm<'a>(
        &self,
        pending: Pending,
        browser: impl Into<Option<&'a Browser>>,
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
            deadline,
            snapshot: _,
            draft,
        } = pending;
        let browser = browser.into();
        let role = self.work.role;
        let authorization = || {
            guard()?;
            if self.work.revision != revision
                || policy::generation() != epoch
                || policy::blocked()
                || policy::profile().active() != role
                || binding.role != role
                || browser.is_some_and(|b| b.binding().as_ref() != Some(&binding))
                || std::time::SystemTime::now() >= std::time::SystemTime::from(expires)
                || Instant::now() >= deadline
            {
                return Err(EXPIRED);
            }
            Ok(())
        };
        let row = self.row(&json!({"ticketKey":key}))?;
        if draft_fingerprint(self.work, row) != draft {
            return Err(
                "Le brouillon a changé depuis l’aperçu. Vérifiez le texte avant de confirmer.",
            );
        }
        let tx = Transaction {
            key: &key,
            response: &response,
            store,
            before,
        };
        self.transact(tx, &authorization, &guard, stage, |stored, id| {
            Outcome::attached(browser, |browser| {
                let unchanged = || {
                    authorization().is_ok()
                        && store
                            .private_records(role, fresh)
                            .is_ok_and(|value| &value == stored)
                };
                preview
                    .confirm(
                        true,
                        || {
                            authorization().ok()?;
                            let (now, rows) = view::observe(browser).ok()?;
                            let (form, _) = view::one(&now, &adapter, rows).ok()?;
                            Some((now, vec![form]))
                        },
                        Instant::now,
                        |bound, marker| bound == &binding && marker == &id[..12] && unchanged(),
                        |form, value| {
                            if !unchanged() {
                                return Outcome::Refused(REFUSED);
                            }
                            Outcome::observed(view::submit(
                                browser,
                                &binding,
                                form,
                                value,
                                &id[..12],
                                expires.into(),
                                deadline,
                            ))
                        },
                    )
                    .unwrap_or(Outcome::Refused(REFUSED))
            })
        })
    }

    fn transact(
        &self,
        tx: Transaction<'_>,
        authorize: &impl Fn() -> Local<()>,
        guard: &impl Fn() -> Local<()>,
        stage: impl Fn(&str, &str) -> Local<()>,
        send: impl FnOnce(&Personal, &str) -> Outcome,
    ) -> Local<Value> {
        let Transaction {
            key,
            response,
            store,
            before,
        } = tx;
        self.online()?;
        self.current()?;
        let role = self.work.role;
        let row = self.row(&json!({"ticketKey":key}))?;
        let site = reference::installation(row, self.work.settings)?;
        if before.scope() != crate::hash(&site)
            || &before.document != self.doc
            || (!before.registry.is_null() && &before.registry != self.registry)
            || row["id"] != response["ticket"]["id"]
            || row["url"] != response["ticket"]["url"]
        {
            return Err(crate::analytics::STALE);
        }
        if has_unresolved(self.registry, key)? {
            return Err("Un précédent envoi reste à vérifier.");
        }
        let id = response["token"]
            .as_str()
            .filter(|s| team::identifier(s))
            .ok_or(EXPIRED)?;
        let text = response["text"].as_str().ok_or(BAD)?;
        let mut receipt = json!({"id":id,"ticketKey":key,"ticketId":response["ticket"]["id"],
            "operation":response["operation"],"before":response["before"],"after":response["after"],
            "otherFields":response["otherFields"],"requestedAt":self.work.now.to_rfc3339(),
            "finishedAt":null,"reviewedAt":null,"state":"pending","message":INTENT});
        let mut registry = self.registry.clone();
        let rows = registry["receipts"].as_array_mut().ok_or(BAD)?;
        if rows.len() >= 500
            || rows.iter().any(|r| {
                r["id"] == id
                    || (r["ticketKey"] == key
                        && r["id"].as_str().is_some_and(|s| s.starts_with(&id[..12])))
            })
        {
            return Err(EXPIRED);
        }
        rows.push(receipt.clone());
        validation::receipts(&registry["receipts"], key)?;
        let mut doc = self.doc.clone();
        // A confirmed scoped reply never consumes a different editor's draft,
        // even when the words happen to be identical.
        let legacy_draft = response.get("verifiedVisibility").is_none();
        annotate(&mut doc, key, text, &receipt, legacy_draft)?;
        store.commit_private(
            role,
            before,
            doc.clone(),
            None,
            Some(registry.clone()),
            authorize,
        )?;
        let stored = store.private_records(role, fresh)?;
        if stored.document != doc || stored.registry != registry {
            return Err(crate::analytics::STALE);
        }
        stage(id, "sending")?;
        let (outcome, message) = match send(&stored, id) {
            Outcome::Verified => ("verified", VERIFIED),
            Outcome::Refused(message) => ("notSent", message),
            Outcome::Unknown => ("unknown", UNKNOWN),
        };
        receipt["message"] = json!(message);
        receipt["state"] = json!(outcome);
        // Keep subsecond precision so an immediate refusal cannot predate its intention.
        receipt["finishedAt"] = json!(host::local_now()?.max(self.work.now).to_rfc3339());
        let last = registry["receipts"]
            .as_array_mut()
            .and_then(|v| v.last_mut())
            .ok_or(BAD)?;
        if last["id"] != id {
            return Err(BAD);
        }
        *last = receipt.clone();
        validation::receipts(&registry["receipts"], key)?;
        annotate(&mut doc, key, text, &receipt, legacy_draft)?;
        store.commit_private(role, &stored, doc, None, Some(registry), guard)?;
        stage(id, outcome)?;
        Ok(receipt)
    }
}
#[cfg(test)]
mod recovery;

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
