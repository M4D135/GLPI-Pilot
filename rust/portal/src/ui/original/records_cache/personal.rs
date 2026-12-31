//! User-private workplace shared with the original day, ticket and queue views.
//! Only a checked ticket URL may supply an identity. Only dispatch accepts an explicit confirmation.
use super::*;
use chrono::{DateTime, FixedOffset};
use demo::personal::{clean, save};
use std::collections::BTreeSet;
mod adapters;
mod cache;
mod calls;
mod collection;
mod continuity;
mod notes;
mod review;
pub(in crate::ui::original) use collection::Selection;
mod details;
mod dispatch;
pub(in crate::ui::original) use dispatch::check_confirmations;
mod drafting;
pub(super) mod enrichment;
mod host;
pub(in crate::ui) mod inspection;
mod intelligence;
mod ledger;
pub(super) use ledger::schema as row_digest;
mod observed;
pub(in crate::ui::original) mod opening;
mod panels;
mod queue;
mod receipts;
mod recheck;
mod recurrence;
mod sections;
#[cfg(test)]
mod session;
mod tabs;
mod transfers;
mod waiting;
pub(in crate::ui::original) use host::{ReadTarget, Session};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "workplace.ticket.open",
    "workplace.ticket.read",
    "workplace.ticket.tab",
    "workplace.ticket.intelligence",
    "workplace.ticket.insights",
    "workplace.ticket.recurrence",
    "library.capture",
    "library.collection.status",
    "library.collection.control",
    "library.collection.events",
    "library.collection.reception",
    "library.collection.resumePreview",
    "library.collection.scope",
    "library.collection.preview",
    "library.collection.queues",
    "history.open",
    "history.export",
    "history.compare",
    "history.changes",
    "history.absent.references",
    "history.analyze",
    "history.analysis.page",
    "history.analysis.rows",
    "history.archive",
    "history.list",
    "history.ticket",
    "history.protect",
    "workplace.ticket.browser",
    "workplace.actions.invalidate",
    "workplace.actions.review",
    "workplace.enrichment.get",
    "workplace.enrichment.prepare",
    "workplace.enrichment.update",
    "workplace.enrichment.open",
    "workplace.enrichment.run",
    "workplace.actions.recheck",
    "workplace.actions.preview",
    "workplace.actions.confirm",
    "workplace.document.download",
    "workplace.relation.open",
    "workplace.ticket.compare",
    "workplace.ticket.links",
    "workplace.ticket.handover",
    "workplace.actions.get",
    "workplace.actions.inspect",
    "workplace.actions.adapter.save",
    "workplace.actions.adapter.remove",
    "workplace.draft.save",
    "workplace.draft.compose",
    "workplace.draft.copy",
    "workplace.ticket.section",
    "workplace.ticket.cell",
    "workplace.ticket.search",
    "workplace.ticket.list",
    "workplace.ticket.position",
    "workplace.ticket.close",
    "workplace.get",
    "workplace.preferences.save",
    "workplace.personal.save",
    "workplace.personal.remove",
    "workplace.queue.add",
    "workplace.queue.move",
    "workplace.template.save",
    "workplace.template.remove",
    "workplace.reminders.check",
    "workplace.day.get",
    "workplace.day.handover",
];
pub(in crate::ui::original) const DENIED: &str =
    "Cette opération nécessite le profil Technicien ou Administrateur.";
const BAD: &str = "La structure ou les limites de l’espace personnel ne sont pas reconnues.";
const MISSING: &str = "Ce dossier n’est plus conservé. Ouvrez-le à nouveau depuis le relevé.";
const LIMIT: &str = "Trop de rubriques favorites ou de modèles personnels.";
const NOT_READ: &str =
    "Lisez cette fiche pour consulter ses rubriques, ou conservez une copie hors connexion.";
const KEY: &str = "Champ texte invalide : ticketKey";
pub(in crate::ui::original) fn fresh() -> Value {
    json!({"version":1,"activeTicketKey":"","tickets":[],"openTicketKeys":[],
    "favoriteSections":["treatment","overview"],"defaultSection":"treatment","sectionOrder":[],
    "groupTimelineByDay":true,"desktopReminders":true,"daySearch":"","dayScope":0,
    "daySelectedKey":"","activeWorkspace":"team","dayBaseline":[],"dayBaselineAt":null,
    "dayBaselineScope":"","lastSessionStartedAt":null,"lastDayViewedAt":null,
    "checklistTemplates":{
      "Intervention":["Vérifier le contexte et le contact","Préparer le matériel","Vérifier le résultat","Préparer le compte rendu"],
      "Passation":["Résumer le contexte","Préciser la prochaine action","Identifier le relais","Vérifier les échéances connues"]
    }})
}
pub(in crate::ui::original) fn ticket(row: &Value) -> Value {
    json!({"key":row["key"],"id":row["id"],"url":row["url"],"title":row["title"],
     "pinned":false,"offline":false,"queueOrder":null,"notes":"","checklist":[],
     "reminderAt":null,"reminderContact":"","reminderZone":"","reminderAcknowledgedAt":null,
     "snoozedUntil":null,"snoozeReason":"","lastOpenedAt":null,"lastReadAt":null,
     "followupDraft":"","lastActionReceipt":"","preferredSection":"",
     "readingPosition":{"sectionKey":"","search":"","wholeTicketSearch":"","intelligenceSearch":"",
     "viewMode":0,"type":"","author":"","from":null,"to":null,"scrollOffset":0,"rowIndex":-1,"pageIndex":0},
     "waitingFor":"","waitingCorrectedAt":null,"latestAction":null})
}
pub(in crate::ui::original) fn valid(doc: &Value) -> Local<()> {
    let rows = doc["tickets"].as_array().ok_or(BAD)?;
    let tabs = doc["openTicketKeys"].as_array().ok_or(BAD)?;
    if doc["version"] != 1
        || rows.len() > 500
        || tabs.len() > 12
        || doc["dayBaseline"].as_array().is_none_or(|a| a.len() > 5000)
    {
        return Err(BAD);
    }
    if doc["favoriteSections"]
        .as_array()
        .is_none_or(|a| a.len() > 60)
        || doc["sectionOrder"].as_array().is_none_or(|a| a.len() > 200)
        || doc["checklistTemplates"]
            .as_object()
            .is_none_or(|a| a.len() > 30)
    {
        return Err(LIMIT);
    }
    let mut keys = BTreeSet::new();
    for row in rows {
        let key = row["key"].as_str().ok_or(BAD)?;
        let url = row["url"].as_str().ok_or(BAD)?;
        let id = row["id"].as_str().ok_or(BAD)?;
        let path = url.split(['?', '#']).next().ok_or(BAD)?;
        if id.is_empty()
            || id.len() > 160
            || id.chars().any(char::is_control)
            || !matches!(path.split_once("://"),Some(("https"|"http",s)) if !s.is_empty()&&!s.contains('@'))
            || crate::hash(format!("{path}\n{id}")) != key
            || !keys.insert(key)
            || row["checklist"].as_array().is_none_or(|a| a.len() > 40)
            || (!row["queueOrder"].is_null() && row["queueOrder"].as_u64().is_none_or(|n| n > 500))
        {
            return Err(BAD);
        }
    }
    if tabs
        .iter()
        .any(|k| k.as_str().is_none_or(|v| !keys.contains(v)))
        || (doc["activeTicketKey"] != ""
            && doc["activeTicketKey"]
                .as_str()
                .is_none_or(|v| !keys.contains(v)))
    {
        return Err(BAD);
    }
    Ok(())
}
fn select(row: &Value, fields: &[&str]) -> Value {
    Value::Object(
        fields
            .iter()
            .map(|k| (k.to_string(), row[*k].clone()))
            .collect(),
    )
}
fn view(row: &Value) -> Value {
    select(
        row,
        &[
            "key",
            "id",
            "url",
            "title",
            "pinned",
            "offline",
            "queueOrder",
            "notes",
            "checklist",
            "reminderAt",
            "reminderContact",
            "reminderZone",
            "reminderAcknowledgedAt",
            "snoozedUntil",
            "snoozeReason",
            "lastOpenedAt",
            "lastReadAt",
            "followupDraft",
            "lastActionReceipt",
            "preferredSection",
            "readingPosition",
        ],
    )
}
fn instant(v: &Value) -> Option<DateTime<FixedOffset>> {
    DateTime::parse_from_rfc3339(v.as_str()?).ok()
}

struct Work<'a> {
    role: Role,
    revision: u64,
    identity: &'a str,
    auto_read: bool,
    file: Option<&'a LocalFileState>,
    settings: &'a Value,
    now: DateTime<FixedOffset>,
}
impl Work<'_> {
    fn state(&self, doc: &Value) -> Local<Value> {
        let mut result = select(
            doc,
            &[
                "activeTicketKey",
                "favoriteSections",
                "defaultSection",
                "sectionOrder",
                "groupTimelineByDay",
                "checklistTemplates",
                "desktopReminders",
                "daySearch",
                "dayScope",
                "daySelectedKey",
                "activeWorkspace",
            ],
        );
        let tickets = doc["tickets"].as_array().ok_or(BAD)?;
        let mut rows = tickets.iter().collect::<Vec<_>>();
        rows.sort_by_cached_key(|r| {
            std::cmp::Reverse((r["pinned"] == true, instant(&r["lastOpenedAt"])))
        });
        result["revision"] = json!(self.revision);
        result["personalTechnician"] = json!(self.identity);
        result["autoRead"] = json!(self.auto_read);
        result["openTickets"] = Value::Array(
            doc["openTicketKeys"]
                .as_array()
                .ok_or(BAD)?
                .iter()
                .map(|k| tickets.iter().find(|r| r["key"] == *k).map(view).ok_or(BAD))
                .collect::<Local<Vec<_>>>()?,
        );
        result["tickets"] = Value::Array(
            rows.into_iter()
                .map(|r| {
                    select(
                        r,
                        &[
                            "key",
                            "id",
                            "title",
                            "pinned",
                            "queueOrder",
                            "lastReadAt",
                            "lastOpenedAt",
                            "reminderAt",
                            "snoozedUntil",
                            "offline",
                        ],
                    )
                })
                .collect(),
        );
        Ok(result)
    }
    fn due(&self, doc: &Value) -> Local<Vec<String>> {
        Ok(doc["tickets"]
            .as_array()
            .ok_or(BAD)?
            .iter()
            .filter_map(|r| {
                let at = instant(&r["reminderAt"])?;
                if at > self.now
                    || instant(&r["reminderAcknowledgedAt"]).is_some_and(|ack| ack >= at)
                    || instant(&r["snoozedUntil"]).is_some_and(|until| until > self.now)
                {
                    return None;
                }
                Some(format!("{}:{}", r["key"].as_str()?, at.timestamp_millis()))
            })
            .collect())
    }
    fn request(&self, doc: &mut Value, op: &str, a: &Value) -> Local<Value> {
        if self.role == Role::User {
            return Err(DENIED);
        }
        match op {
            "workplace.ticket.list" | "workplace.ticket.close" | "workplace.ticket.position" => {
                return tabs::request(self, doc, op, a);
            }
            "workplace.get" => {}
            "workplace.preferences.save" => preferences(doc, a)?,
            "workplace.template.save" | "workplace.template.remove" => {
                return template(doc, a, op.ends_with("save"));
            }
            "workplace.queue.add" => return queue::add(self, doc, a),
            "workplace.queue.move" => queue::move_row(doc, a)?,
            "workplace.personal.save" => return update(doc, a, self.now, false),
            "workplace.personal.remove" => remove(doc, a)?,
            "workplace.reminders.check" => {
                return Ok(json!({"count":self.due(doc)?.len(),"notified":false,"deferred":true}));
            }
            _ => return Err(BAD),
        }
        self.state(doc)
    }
}

fn field<'a>(a: &'a Value, k: &str, n: usize, error: &'static str) -> Local<&'a str> {
    a.get(k).map_or(Ok(""), |v| {
        v.as_str()
            .filter(|s| s.encode_utf16().count() <= n)
            .ok_or(error)
    })
}
fn text_list(a: &Value, n: usize, unique: bool) -> Local<Value> {
    let mut list = Vec::new();
    let mut seen = BTreeSet::new();
    for value in a.as_array().ok_or(BAD)? {
        let text = clean(value, n, false)?;
        if if unique {
            seen.insert(text.clone())
        } else {
            !text.is_empty()
        } {
            list.push(json!(text));
        }
    }
    Ok(Value::Array(list))
}
fn preferences(doc: &mut Value, a: &Value) -> Local<()> {
    for (key, n) in [("favoriteSections", 300), ("sectionOrder", 1000)] {
        if let Some(fields) = a.get(key) {
            doc[key] = text_list(fields, n, true)?;
        }
    }
    for (key, n, err) in [
        (
            "defaultSection",
            300,
            "Champ texte invalide : defaultSection",
        ),
        ("daySearch", 300, "Champ texte invalide : daySearch"),
        (
            "daySelectedKey",
            64,
            "Champ texte invalide : daySelectedKey",
        ),
        (
            "activeWorkspace",
            40,
            "Champ texte invalide : activeWorkspace",
        ),
    ] {
        if a.get(key).is_some() {
            field(a, key, n, err)?;
            doc[key] = json!(clean(&a[key], n, false)?)
        }
    }
    for (key, err) in [
        ("groupTimelineByDay", "Choix invalide : groupTimelineByDay"),
        ("desktopReminders", "Choix invalide : desktopReminders"),
    ] {
        if let Some(v) = a.get(key) {
            doc[key] = json!(v.as_bool().ok_or(err)?)
        }
    }
    if let Some(v) = a.get("dayScope") {
        doc["dayScope"] = json!(
            v.as_u64()
                .filter(|n| *n <= 6)
                .ok_or("Valeur numérique hors limites : dayScope")?
        )
    }
    valid(doc)
}
fn template(doc: &mut Value, a: &Value, add: bool) -> Local<Value> {
    let name = field(a, "name", 100, "Champ texte invalide : name")?;
    let templates = doc["checklistTemplates"].as_object_mut().ok_or(BAD)?;
    if add {
        let name = name.trim();
        if name.is_empty() {
            return Err("Donnez un nom au modèle.");
        }
        if name.chars().any(char::is_control) {
            return Err(
                "Un texte personnel dépasse 100 caractères ou contient un caractère non autorisé.",
            );
        }
        let items = a.get("items").ok_or("Champ requis : items")?;
        if items.as_array().is_none_or(|a| a.len() > 40) {
            return Err("Le modèle de liste est trop long.");
        }
        templates.insert(name.to_owned(), text_list(items, 500, false)?);
        if templates.len() > 30 {
            return Err(LIMIT);
        }
        // 6.4 returns the entered items. Subsequent reads use the cleaned copy.
        let mut reply = Value::Object(templates.clone());
        reply[name] = items.clone();
        return Ok(reply);
    } else {
        templates.remove(name);
    }
    Ok(doc["checklistTemplates"].clone())
}
fn index(doc: &Value, a: &Value) -> Local<usize> {
    let key = field(a, "ticketKey", 64, KEY)?;
    doc["tickets"]
        .as_array()
        .ok_or(BAD)?
        .iter()
        .position(|r| r["key"] == key)
        .ok_or(MISSING)
}
fn update(doc: &mut Value, a: &Value, now: DateTime<FixedOffset>, available: bool) -> Local<Value> {
    let i = index(doc, a)?;
    let order = doc["tickets"]
        .as_array()
        .ok_or(BAD)?
        .iter()
        .filter_map(|r| r["queueOrder"].as_u64())
        .max()
        .map_or(0, |n| n + 1);
    let initial = &doc["tickets"][i];
    let mut input = a.clone();
    if a["offline"] == true {
        if initial["offline"] != true && !available {
            return Err(NOT_READ);
        }
        input.as_object_mut().ok_or(BAD)?.remove("offline");
    }
    let mut next = save(initial, &input, order)?;
    if let Some(offline) = a.get("offline") {
        next["offline"] = offline.clone();
    }
    for name in ["reminderAt", "snoozedUntil"] {
        if let Some(at) = instant(&a[name]) {
            next[name] = json!(at.to_rfc3339_opts(chrono::SecondsFormat::AutoSi, false));
            if name == "reminderAt" && instant(&initial[name]) == Some(at) {
                next["reminderAcknowledgedAt"] = initial["reminderAcknowledgedAt"].clone();
                if a.get("reminderContact").is_none() {
                    for k in ["reminderContact", "reminderZone"] {
                        next[k] = initial[k].clone();
                    }
                }
            }
        }
    }
    if a["acknowledge"] == true {
        next["reminderAcknowledgedAt"] = json!(now.to_rfc3339());
    }
    let result = view(&next);
    doc["tickets"][i] = next;
    Ok(result)
}
fn remove(doc: &mut Value, a: &Value) -> Local<()> {
    let i = index(doc, a)?;
    if a.get("confirmed").is_some_and(|v| !v.is_boolean()) {
        return Err("Choix invalide : confirmed");
    }
    if a["confirmed"] != true {
        return Err("Confirmez le retrait de ce dossier et de ses notes locales.");
    }
    let row = doc["tickets"].as_array_mut().ok_or(BAD)?.remove(i);
    doc["openTicketKeys"]
        .as_array_mut()
        .ok_or(BAD)?
        .retain(|k| k != &row["key"]);
    if doc["activeTicketKey"] == row["key"] {
        doc["activeTicketKey"] = doc["openTicketKeys"]
            .as_array()
            .ok_or(BAD)?
            .last()
            .cloned()
            .unwrap_or(json!(""));
    }
    Ok(())
}
