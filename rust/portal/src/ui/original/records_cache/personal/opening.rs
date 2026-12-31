//! A ticket number has precedence over a stale row. The Host, never the web
//! view, supplies the current source, verified installation and private bodies.
use super::*;
use glpi_pilot::ticket::{parse, same};
#[cfg(test)]
mod session;
pub(super) mod summary;

const INVALID: &str = "Ce numéro de ticket n’est pas valide.";
const REQUIRED: &str = "Indiquez le ticket à ouvrir.";
const WRONG: &str = "Ce dossier conservé ne correspond pas au numéro demandé.";
const SEVERAL: &str =
    "Plusieurs GLPI ont ce numéro de ticket. Ouvrez-le depuis « Dossiers conservés ».";
const ABSENT: &str = "Ce ticket n’est pas dans cette liste.";
const FULL: &str = "L’espace personnel contient déjà 500 tickets conservés. Retirez un dossier avant d’en ajouter un.";
const STALE: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const SCOPE: &str = "Le ticket n’appartient pas à l’installation de cette copie locale.";

/// The only dynamic part admitted into a displayed error is a canonical number.
pub(in crate::ui::original) fn numbered_error(a: &Value, err: &str) -> Option<String> {
    let id = parse(a["ticketId"].as_str()?)?;
    match err {
        WRONG => Some(format!(
            "Ce dossier conservé n’est pas celui du ticket {id}."
        )),
        SEVERAL => Some(format!(
            "Plusieurs GLPI ont un ticket {id}. Ouvrez-le depuis « Dossiers conservés »."
        )),
        ABSENT => Some(format!("Le ticket {id} n’est pas dans cette liste.")),
        _ => None,
    }
}
pub(super) fn verified(settings: &Value, row: &Value) -> Local<()> {
    let id = row["id"].as_str().ok_or(SCOPE)?;
    let address = row["url"].as_str().ok_or(SCOPE)?;
    let home = archives::site(settings)?;
    let site = Site::parse(&home).ok_or(SCOPE)?;
    let expected = team::ticket_key(&site, id.parse().map_err(|_| SCOPE)?)?;
    let path = format!("{}front/ticket.form.php?", site.home());
    let query = address.strip_prefix(&path).ok_or(SCOPE)?;
    let pairs = glpi_pilot::ticket::parse_query(query).ok_or(SCOPE)?;
    let mut ids = pairs.iter().filter(|(k, _)| k == "id");
    if row["key"] != expected
        || ids.next().is_none_or(|(_, v)| v != id)
        || ids.next().is_some()
        || address.contains(['#', '\\'])
        || address.chars().any(char::is_control)
    {
        return Err(SCOPE);
    }
    Ok(())
}
fn locate(
    file: &LocalFileState,
    settings: &Value,
    number: &str,
    hint: Option<u64>,
) -> (bool, Option<usize>) {
    let label = settings["ticketDetails"]["idColumn"]
        .as_str()
        .unwrap_or_default();
    let column = if label.is_empty() {
        file.mapping.indices(&file.table.headers).get("id").copied()
    } else {
        file.table.headers.iter().position(|v| v == label)
    };
    let Some(c) = column else {
        return (false, None);
    };
    let data = file.table.rows();
    let holds = |i: usize| {
        data.get(i)
            .and_then(|r| r.get(c))
            .is_some_and(|s| same(s, number))
    };
    (
        true,
        hint.and_then(|v| usize::try_from(v).ok())
            .filter(|&i| holds(i))
            .or_else(|| (0..data.len()).find(|&i| holds(i))),
    )
}
fn absent(
    work: &Work<'_>,
    historical: bool,
    doc: &Value,
    id: &str,
    has_column: bool,
) -> Local<Value> {
    let reference = if let Some(file) = work
        .file
        .filter(|f| has_column && f.browser.is_some() && !f.cached && !f.test_mode)
    {
        Some(queue::address(file, work.settings, id)?)
    } else {
        None
    };
    let mut found = doc["tickets"]
        .as_array()
        .ok_or(BAD)?
        .iter()
        .filter(|r| match &reference {
            Some((k, _)) => r["key"] == *k,
            None => r["id"] == id,
        });
    if let Some(row) = found.next() {
        if found.next().is_some() {
            return Err(SEVERAL);
        }
        return Ok(row.clone());
    }
    let (key, url) = reference.filter(|_| !historical).ok_or(ABSENT)?;
    Ok(json!({"key":key,"id":id,"url":url,"title":format!("Ticket {id}")}))
}
pub(super) struct Target {
    pub key: String,
    pub row: Option<usize>,
    pub number: String,
}
pub(super) fn remember(
    work: &Work<'_>,
    historical: bool,
    doc: &mut Value,
    a: &Value,
) -> Local<Target> {
    if work.role == Role::User {
        return Err(DENIED);
    }
    let wanted = field(a, "ticketId", 40, "Champ texte invalide : ticketId")?;
    let number = if wanted.is_empty() {
        String::new()
    } else {
        parse(wanted).ok_or(INVALID)?
    };
    let mut row = None;
    let item = if a.get("ticketKey").is_some() {
        let known = &doc["tickets"][index(doc, a)?];
        if !number.is_empty() && known["id"] != number {
            return Err(WRONG);
        }
        known.clone()
    } else {
        let (has_column, found) = if let Some(file) = work.file.filter(|_| !number.is_empty()) {
            locate(file, work.settings, &number, a["rowIndex"].as_u64())
        } else {
            (false, None)
        };
        if has_column {
            row = found
        } else if let Some(hint) = a.get("rowIndex") {
            if a["revision"] != work.revision {
                return Err(STALE);
            }
            let data = work
                .file
                .ok_or("Chargez un relevé ou la démonstration pour ouvrir cet espace.")?
                .table
                .rows();
            if data.is_empty() {
                return Err("Le relevé ne contient aucune ligne.");
            }
            row = Some(
                hint.as_u64()
                    .filter(|n| *n < data.len() as u64)
                    .ok_or("Valeur numérique hors limites : rowIndex")? as usize,
            );
        } else if number.is_empty() {
            return Err(REQUIRED);
        }
        if let Some(i) = row {
            let file = work.file.ok_or(STALE)?;
            let found = queue::resolve(file, work.settings, i)?;
            if !number.is_empty() && found["id"] != number {
                return Err(WRONG);
            }
            found
        } else {
            absent(work, historical, doc, &number, has_column)?
        }
    };
    verified(work.settings, &item)?;
    let key = item["key"].as_str().ok_or(BAD)?.to_owned();
    let mut open = doc["openTicketKeys"].as_array().ok_or(BAD)?.clone();
    let tickets = doc["tickets"].as_array_mut().ok_or(BAD)?;
    let i = if let Some(i) = tickets.iter().position(|r| r["key"] == key) {
        i
    } else {
        if tickets.len() >= 500 {
            let (i, _) = tickets
                .iter()
                .enumerate()
                .filter(|(_, r)| queue::disposable(r, &open))
                .min_by_key(|(_, r)| instant(&r["lastOpenedAt"]))
                .ok_or(FULL)?;
            tickets.remove(i);
        }
        tickets.push(ticket(&item));
        tickets.len() - 1
    };
    tickets[i]["title"] = item["title"].clone();
    tickets[i]["lastOpenedAt"] = json!(work.now.to_rfc3339());
    if !open.contains(&item["key"]) {
        while open.len() >= 12 {
            let oldest = tickets
                .iter()
                .filter(|r| open.contains(&r["key"]))
                .min_by_key(|r| instant(&r["lastOpenedAt"]))
                .ok_or(BAD)?;
            open.retain(|v| *v != oldest["key"]);
        }
        open.push(json!(key));
    }
    doc["openTicketKeys"] = Value::Array(open);
    doc["activeTicketKey"] = json!(key);
    Ok(Target { key, number, row })
}

#[derive(Default)]
pub(super) struct Bodies {
    scope: String,
    epoch: i64,
    pub details: Value,
    pub changes: Value,
    pub(super) library: Value,
}
impl Bodies {
    pub fn bind(&mut self, site: &str, epoch: i64) {
        if self.scope != site || self.epoch != epoch {
            *self = Self {
                scope: site.to_owned(),
                epoch,
                ..Default::default()
            };
        }
    }
    pub fn forget(&mut self, key: &str) {
        for map in [&mut self.details, &mut self.changes, &mut self.library] {
            if let Some(values) = map.as_object_mut() {
                values.remove(key);
            }
        }
    }
    pub fn insert(&mut self, key: &str, body: Value, library: Value) {
        self.details[key] = body;
        self.library[key] = library;
        self.changes[key] = Value::Null;
        if let Some(map) = self.details.as_object().filter(|m| m.len() > 12)
            && let Some((id, _)) = map
                .iter()
                .filter(|(id, _)| id.as_str() != key)
                .min_by_key(|(_, v)| instant(&v["readAt"]))
        {
            self.forget(&id.clone());
        }
    }
    pub fn present(
        &self,
        work: &Work<'_>,
        historical: bool,
        doc: &Value,
        target: &Target,
        unavailable: bool,
    ) -> Local<Value> {
        let id = &target.key;
        let personal = doc["tickets"]
            .as_array()
            .and_then(|a| a.iter().find(|r| r["key"] == *id))
            .ok_or(MISSING)?;
        verified(work.settings, personal)?;
        let detail = &self.details[id];
        let loaded = !detail.is_null();
        if loaded
            && (detail["ticket"]["id"] != personal["id"]
                || detail["ticket"]["url"] != personal["url"])
        {
            return Err("L’identité de la fiche ne correspond pas à ce ticket.");
        }
        let cached = work.file.is_some_and(|f| f.cached);
        let reason = if !cached {
            ""
        } else if loaded {
            "Consultation hors connexion : les contenus déjà enregistrés restent accessibles. Leur état actuel dans GLPI n’est pas vérifié."
        } else {
            "Aucun contenu détaillé conservé pour ce ticket dans cette installation. Les valeurs du relevé restent consultables."
        };
        let cache = cache::describe(
            work,
            historical,
            personal,
            detail,
            &self.library[id],
            unavailable,
        )?;
        let mut result = json!({"revision":work.revision,"rowIndex":target.row,"listedNumber":target.number,
             "outsideList":!target.number.is_empty()&&target.row.is_none(),"personal":view(personal),
             "canRead":!cached,"readReason":reason,"loaded":loaded,"cache":cache,"readAt":detail["readAt"],
             "title":personal["title"],"unread":null,"changes":null,"sections":null,"tabs":null,"summary":[],"warnings":[]});
        if loaded {
            summary::populate(&mut result, detail, &self.changes[id])?;
        }
        Ok(result)
    }
}

impl Bodies {
    pub fn restore(
        &mut self,
        work: &Work<'_>,
        row: &Value,
        store: &crate::workspace::Store,
        before: &crate::workspace::personal::Personal,
    ) -> Local<bool> {
        let id = row["key"].as_str().ok_or(MISSING)?;
        if row["offline"] != true || !self.details[id].is_null() {
            return Ok(false);
        }
        verified(work.settings, row)?;
        match store.read_personal_copy(work.role, before, id) {
            Ok(Some(body)) => {
                self.insert(id, body, Value::Null);
                Ok(false)
            }
            _ => Ok(true),
        }
    }
    pub fn offer(
        &mut self,
        work: &Work<'_>,
        row: &Value,
        detail: Value,
        receipt: Value,
    ) -> Local<()> {
        let id = row["key"].as_str().ok_or(MISSING)?;
        let cached = if self.library[id]["hasContent"] == true {
            &self.library[id]
        } else {
            &self.details[id]
        };
        if cache::prefer_library(work, row, cached, &receipt)? {
            self.insert(id, detail, receipt)
        }
        Ok(())
    }
}
