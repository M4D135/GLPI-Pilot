//! Single-use confirmations for the original workplace. The only input from
//! the UI is the selected adapter, the new value and a confirmation handle.
use super::*;
use adapters::{reference, validation};
use glpi_pilot::ticket::actions::{Binding, Form, Preview, Refusal, Visibility};
use std::time::Instant;

mod fixture;
mod receipt;
pub(in crate::ui::original) use fixture::check_confirmations;
mod view;
pub(super) use view::observe;
#[cfg(test)]
mod tests;

const AUDIENCE: &str = "La visibilité du formulaire GLPI ne correspond pas au brouillon ou reste inconnue. Vérifiez le formulaire et relisez-le. Aucun envoi.";
const CURRENT: &str =
    "Cette action exige un relevé GLPI actuel dont la recherche et le contexte sont confirmés.";
const EXPIRED: &str = "Aperçu absent, expiré ou déjà consommé. Aucun envoi n’a été effectué.";
const CHANGED: &str = "Le formulaire mémorisé est absent, ambigu ou a changé de structure. Inspectez le formulaire affiché dans GLPI.";
const INVALID: &str = "Saisissez une valeur de 1 à 20 000 caractères sans caractère de contrôle.";
const CHOICE: &str = "Choisissez une valeur proposée par le formulaire GLPI.";
pub(super) const CLOSED: &str =
    "La fiche GLPI n’est plus ouverte. Inspectez à nouveau son formulaire.";

pub(super) struct Context<'a, 'b> {
    pub work: &'a Work<'b>,
    pub doc: &'a Value,
    pub session: &'a Value,
    pub registry: &'a Value,
}
fn draft_fingerprint(work: &Work<'_>, row: &Value) -> String {
    let source = work.file.and_then(|f| f.calendar_scope());
    crate::hash(json!([work.identity, source, row["followupDraft"]]).to_string())
}
pub(super) struct Pending {
    draft: String,
    deadline: Instant,
    pub response: Value,
    pub key: String,
    pub expires: DateTime<FixedOffset>,
    pub revision: u64,
    pub epoch: i64,
    binding: Binding,
    preview: Preview,
    snapshot: [u8; 32],
    adapter: Value,
}
fn has_unresolved(registry: &Value, key: &str) -> Local<bool> {
    let rows = validation::receipts(&registry["receipts"], key)?;
    Ok(rows.iter().any(|r| {
        matches!(r["state"].as_str(), Some("pending" | "unknown")) && r["reviewedAt"].is_null()
    }))
}
impl Context<'_, '_> {
    fn online(&self) -> Local<()> {
        if self.work.role == Role::User {
            return Err(DENIED);
        }
        let Some(file) = self.work.file else {
            return Ok(());
        };
        if file.cached {
            return Err(OFFLINE);
        }
        if !file.test_mode && file.browser.is_none() {
            return Err(FILE_DETAIL);
        }
        Ok(())
    }
    fn current(&self) -> Local<()> {
        if self.work.file.is_none() {
            return Err("Chargez un relevé ou la démonstration pour ouvrir cet espace.");
        }
        reference::can_write(self.work, self.session)
            .then_some(())
            .ok_or(CURRENT)
    }
    fn row(&self, a: &Value) -> Local<&Value> {
        if a["ticketKey"].is_null() {
            return Err(MISSING);
        }
        Ok(&self.doc["tickets"][index(self.doc, a)?])
    }
    fn adapter(&self, a: &Value, inspection: &Value, key: &str, site: &str) -> Local<Value> {
        let selected = adapters::adapter_key(a)?;
        if let Some(item) = adapters::candidates(inspection, key)?
            .and_then(|v| v.into_iter().find(|f| f["adapter"]["key"] == selected))
        {
            return validation::profile(&item["adapter"], Some(site));
        }
        let mut saved = validation::profiles(&self.registry["adapters"])?
            .into_iter()
            .filter(|v| v["key"] == selected);
        let one = saved
            .next()
            .ok_or("Adaptateur inconnu. Inspectez le formulaire affiché.")?;
        if saved.next().is_some() {
            return Err("Sequence contains more than one matching element");
        }
        validation::profile(&one, Some(site))
    }
    pub(super) fn preview(
        &self,
        a: &Value,
        inspection: &Value,
        clear: impl FnOnce(),
        read: impl FnOnce(&Value) -> Local<(Binding, Vec<Value>)>,
        token: String,
    ) -> Local<Pending> {
        self.online()?;
        self.current()?;
        let row = self.row(a)?;
        let key = row["key"].as_str().ok_or(BAD)?;
        let site = reference::installation(row, self.work.settings)?;
        if has_unresolved(self.registry, key)? {
            return Err(
                "Un reçu de ce ticket reste indéterminé. Vérifiez sa référence dans GLPI puis confirmez cette vérification avant de préparer un autre envoi.",
            );
        }
        let adapter = self.adapter(a, inspection, key, &site)?;
        clear();
        let value = if a["value"].is_null() {
            ""
        } else {
            field(a, "value", 20000, "Champ texte invalide : value")?
        };
        let raw = value.trim();
        if raw.is_empty()
            || raw
                .chars()
                .any(|c| c.is_control() && !matches!(c, '\t' | '\n' | '\r'))
        {
            return Err(INVALID);
        }
        if matches!(
            adapter["kind"].as_str(),
            Some("status" | "priority" | "assignment")
        ) && (!raw.bytes().all(|b| b.is_ascii_digit()) || raw == "0")
        {
            return Err(CHOICE);
        }
        if a.get("expectedVisibility").is_some() && super::review::incomplete(raw) {
            return Err("Complétez les champs du modèle avant de préparer l’aperçu.");
        }
        if !team::identifier(&token) {
            return Err(BAD);
        }
        let (binding, fields) = read(&adapter)?;
        if binding.role != self.work.role
            || binding.installation != site
            || row["id"].as_str() != Some(binding.ticket.to_string().as_str())
            || row["url"] != format!("{}front/ticket.form.php?id={}", site, binding.ticket)
        {
            return Err(CHANGED);
        }
        let (form, other) = view::one(&binding, &adapter, fields)?;
        // An optional editing constraint can narrow the observed permission.
        // Never set the privacy control in GLPI to satisfy a local choice.
        let mut matched = None;
        if let Some(expected) = a.get("expectedVisibility") {
            let actual = match form.visibility {
                Visibility::Private => "private",
                Visibility::Requester => "public",
                Visibility::Unknown => return Err(AUDIENCE),
            };
            if expected != actual
                || !matches!(
                    form.kind,
                    glpi_pilot::ticket::actions::Kind::Followup
                        | glpi_pilot::ticket::actions::Kind::Task
                )
            {
                return Err(AUDIENCE);
            }
            matched = Some(actual);
        }
        let start = Instant::now();
        let snapshot = form.snapshot;
        let preview = Preview::prepare(&binding, &[form], raw, &token[..12], start).map_err(
            |why| match why {
                Refusal::Unchanged => "Cette valeur est déjà appliquée à ce ticket.",
                Refusal::Value => {
                    "Cette valeur ne figure pas parmi les choix actuellement proposés par GLPI."
                }
                _ => CHANGED,
            },
        )?;
        let expires = self
            .work
            .now
            .checked_add_signed(chrono::Duration::seconds(120))
            .ok_or(BAD)?;
        let [operation, before, after, audience, effect] = preview.summary();
        let prefix = if audience.is_empty() {
            String::new()
        } else {
            format!("{audience}\n\n")
        };
        let url = row["url"].as_str().ok_or(BAD)?;
        let text = format!(
            "{prefix}{effect}\n\nTicket {}\n{url}\n\n{operation}\nValeur actuelle : {before}\n\nValeur à envoyer :\n{after}\n\nAutres champs du formulaire :\n{other}\n\nCette confirmation autorise une seule soumission du formulaire GLPI. Validité : {}.",
            binding.ticket,
            expires.format("%H:%M:%S")
        );
        let mut response = json!({"ticket":{"id":row["id"],"url":url},"token":token,"text":text,"operation":operation,"before":before,"after":after,"audience":audience,"effect":effect,"otherFields":other,"expiresAt":expires.to_utc().to_rfc3339()});
        if let Some(actual) = matched {
            response["verifiedVisibility"] = json!(actual);
        }
        Ok(Pending {
            draft: draft_fingerprint(self.work, row),
            deadline: start + std::time::Duration::from_secs(120),
            response,
            key: key.into(),
            expires,
            revision: self.work.revision,
            epoch: policy::generation(),
            binding,
            preview,
            snapshot,
            adapter,
        })
    }
    pub(super) fn consume<T>(
        &self,
        a: &Value,
        take: impl FnOnce(&str) -> Option<(String, DateTime<FixedOffset>, T)>,
    ) -> Local<T> {
        self.online()?;
        let row = self.row(a)?;
        let key = row["key"].as_str().ok_or(BAD)?;
        let token = if a["token"].is_null() {
            ""
        } else {
            field(a, "token", 64, "Champ texte invalide : token")?
        };
        match a.get("confirmed") {
            Some(Value::Bool(true)) => (),
            None | Some(Value::Bool(false)) => {
                return Err("Une confirmation explicite de cet aperçu est obligatoire.");
            }
            _ => return Err("Choix invalide : confirmed"),
        }
        let (ticket, expires, pending) = take(token).ok_or(EXPIRED)?;
        if ticket != key || expires <= self.work.now {
            return Err(EXPIRED);
        }
        self.current()?;
        reference::installation(row, self.work.settings)?;
        if has_unresolved(self.registry, key)? {
            return Err("Un précédent envoi reste à vérifier.");
        }
        if self.registry["receipts"].as_array().ok_or(BAD)?.len() >= 500 {
            return Err(
                "500 reçus sont conservés. Exportez et archivez le registre avant une nouvelle action.",
            );
        }
        Ok(pending)
    }
}
