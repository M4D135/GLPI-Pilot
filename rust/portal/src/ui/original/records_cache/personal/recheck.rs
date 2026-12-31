//! Manual cross-check of a receipt against a fresh, private read. A match is
//! only a hint to the operator. No receipt, ticket or draft is ever modified.
use super::*;

#[cfg(test)]
mod tests;

const CURRENT: &str =
    "Cette action exige un relevé GLPI actuel dont la recherche et le contexte sont confirmés.";
const UNCERTAIN: &str = "Reçu incertain introuvable.";
const WRONG: &str = "La fiche relue ne correspond pas au reçu.";
const MANUAL: &str = "Cette action ne porte pas de référence textuelle. Comparez les valeurs du reçu à la fiche dans GLPI.";
const EXACT: &str = "Référence et texte retrouvés ensemble dans le traitement. Vérifiez le suivi avant de décider. Aucun renvoi.";
const AMBIGUOUS: &str =
    "Référence repérée, contenu différent ou plusieurs occurrences. Statut incertain.";
const ABSENT: &str =
    "Référence absente des suivis lisibles. L’envoi reste incertain, sans nouvelle tentative.";

pub(super) enum Check {
    Local(Value),
    Read(Comparison),
}

// Keep these fields private to the pending read, out of the web response,
// disk, logs and Debug. No endpoint, selector or form is accepted from UI.
pub(super) struct Comparison {
    number: String,
    url: String,
    marker: String,
    intention: String,
}

pub(super) fn prepare(
    work: &Work<'_>,
    a: &Value,
    doc: &Value,
    registry: &Value,
    session: &Value,
) -> Local<Check> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    let file = work
        .file
        .ok_or("Chargez un relevé ou la démonstration pour ouvrir cet espace.")?;
    if file.cached {
        return Err(OFFLINE);
    }
    if file.test_mode {
        return Err("Une relecture directe de GLPI est nécessaire.");
    }
    if file.browser.is_none() {
        return Err(FILE_DETAIL);
    }
    if !adapters::reference::can_write(work, session) {
        return Err(CURRENT);
    }
    if a["ticketKey"].is_null() {
        return Err(MISSING);
    }
    let row = &doc["tickets"][index(doc, a)?];
    let key = row["key"].as_str().ok_or(BAD)?;
    // Unlike review, recheck reads receiptId before opening the journal.
    let id = if a["receiptId"].is_null() {
        ""
    } else {
        field(a, "receiptId", 64, "Champ texte invalide : receiptId")?
    };
    let receipts = adapters::validation::receipts(&registry["receipts"], key)?;
    let mut matching = receipts
        .iter()
        .filter(|r| r["id"] == id && matches!(r["state"].as_str(), Some("pending" | "unknown")));
    let receipt = matching.next().ok_or(UNCERTAIN)?;
    if matching.next().is_some() {
        return Err("Sequence contains more than one matching element");
    }
    let prefix = id.get(..12).ok_or("Référence incomplète.")?;
    let marker = format!("[Référence GLPI Pilot : {prefix}]");
    let intention = receipt["after"].as_str().ok_or(BAD)?;
    // Only the *exact* suffix of the saved text can request a private read.
    if !intention.ends_with(&marker) {
        return Ok(Check::Local(json!({"message":MANUAL})));
    }
    adapters::reference::installation(row, work.settings)?;
    opening::verified(work.settings, row)?;
    Ok(Check::Read(Comparison {
        number: row["id"].as_str().ok_or(BAD)?.to_owned(),
        url: row["url"].as_str().ok_or(BAD)?.to_owned(),
        marker,
        intention: intention.to_owned(),
    }))
}

impl Comparison {
    // The host must first revalidate the session, source and registry and
    // supply a fresh read with AutoReadTreatment, never the saved ticket.
    pub(super) fn finish(&self, body: &Value) -> Local<Value> {
        if body["ticket"]["id"] != self.number || body["ticket"]["url"] != self.url {
            return Err(WRONG);
        }
        let mut found = None;
        let mut normalized = String::new();
        for section in body["sections"].as_array().ok_or(BAD)? {
            if section["kind"] != "timeline" {
                continue;
            }
            for row in section["data"]["rows"].as_array().ok_or(BAD)? {
                let Some(cell) = row.as_array().ok_or(BAD)?.get(3) else {
                    continue;
                };
                let text = cell.as_str().ok_or(BAD)?;
                if !text.contains("[Référence") {
                    continue;
                }
                // .NET Regex.Replace(@"\s+", " ").Trim() also operates on
                // whitespace *inside* the bracketed reference.
                normalized.clear();
                for word in text.split_whitespace() {
                    if !normalized.is_empty() {
                        normalized.push(' ');
                    }
                    normalized.push_str(word);
                }
                if normalized.contains(&self.marker) {
                    if found.is_some() {
                        return Ok(json!({"message":AMBIGUOUS}));
                    }
                    found = Some(
                        normalized
                            .split_whitespace()
                            .eq(self.intention.split_whitespace()),
                    );
                }
            }
        }
        Ok(
            json!({"message":match found { Some(true)=>EXACT, Some(false)=>AMBIGUOUS, None=>ABSENT }}),
        )
    }
}
