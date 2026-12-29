//! Single-use review of saved notes, scoped to one in-memory demonstration.
use super::{BAD, Demo, Local, Value, json, library::field, team};
use std::time::{Duration, Instant};
pub(super) const INSTALLATION: &str = "https://simulation.glpi-pilot.invalid";
const SCHEMA: &str = "glpi-pilot.business-document";
const MAX_TICKETS: usize = 500;
const NOT_SAVED: &str = "Enregistrez la note de ce ticket avant de la partager.";
const INVALID_NOTE: &str =
    "La note partagée est vide, trop longue ou contient des caractères non autorisés.";
const INVALID_DOC: &str = "Le document métier partagé est absent ou sa version n’est pas reconnue.";
const MISMATCH: &str = "La note partagée ne correspond pas à son ticket ou à son texte annoncé.";
const DUPLICATE: &str = "Ce texte partagé figure déjà dans la note locale.";
const TOO_LONG: &str = "L’ajout dépasserait la limite de la note locale. Réorganisez le texte avant de reprendre cette contribution ; aucun texte ne sera tronqué.";
const FULL: &str = "L’espace personnel est plein. Libérez un dossier avant d’ajouter cette note.";
const STALE: &str =
    "Cet aperçu a expiré ou le contexte a changé. Examinez à nouveau la contribution.";
const CHANGED: &str =
    "La contribution partagée a changé. Examinez sa nouvelle version avant de l’appliquer.";
const LOCAL_CHANGED: &str = "Le document local a changé ou ne peut plus recevoir cette contribution. Relancez la comparaison.";
const NO_KIND: &str = "Ce type de contribution ne dispose pas d’une reprise métier.";
const UNKNOWN_TICKET: &str = "Ce ticket n’est pas dans le relevé de l’exercice.";
#[derive(Default)]
pub(super) struct Notes(Option<Review>);
struct Review {
    token: String,
    id: String,
    item: Value,
    baseline: String,
    revision: u64,
    started: Instant,
}
struct Plan {
    index: usize,
    merged: String,
    changes: Value,
    warnings: Vec<&'static str>,
}
fn shared_key(id: &str) -> String {
    format!("{}:ticket:{id}", &crate::document::hash(INSTALLATION)[..24])
}
fn valid_text(s: &str, n: usize, multiline: bool) -> bool {
    s.encode_utf16().count() <= n
        && !s
            .chars()
            .any(|c| c.is_control() && !(multiline && matches!(c, '\n' | '\r' | '\t')))
}
fn document(id: &str, title: &str, notes: &str) -> Local<Value> {
    if !valid_text(title, 2000, false) || !valid_text(notes, 8000, true) || notes.trim().is_empty()
    {
        return Err(INVALID_NOTE);
    }
    let payload = json!({"ticket":{"id":id,"url":format!("{INSTALLATION}/front/ticket.form.php?id={id}")},
  "title":title,"notes":notes,"schema":SCHEMA,"format":1,"installation":INSTALLATION});
    if team::wire(&payload, false)?.len() > 65536 {
        return Err("Le document métier partagé dépasse la taille autorisée.");
    }
    Ok(payload)
}
impl Demo {
    fn publish_note(&mut self, args: &Value) -> Local<Value> {
        let key = field(args, "ticketKey", 64)?;
        let (&i, saved) = self
            .reader
            .personal
            .iter()
            .find(|(i, _)| self.key(**i) == key)
            .ok_or(NOT_SAVED)?;
        let row = &self.table.rows()[i];
        let id = &row[0];
        if saved["id"] != *id || saved["key"] != key {
            return Err(MISMATCH);
        }
        let notes = saved["notes"].as_str().ok_or(NOT_SAVED)?;
        let payload = document(id, saved["title"].as_str().ok_or(BAD)?, notes)?;
        let item = team::Item::publication(
            "personal-note",
            &format!("Note du ticket {id}"),
            notes,
            &shared_key(id),
            &payload,
        )?;
        Ok(json!(self.space.save(item, None)?))
    }
    fn baseline(&self) -> Local<String> {
        Ok(crate::document::hash(
            serde_json::to_vec(&self.reader.personal).map_err(|_| BAD)?,
        ))
    }
    fn plan(&self, item: &Value) -> Local<Plan> {
        if item["kind"] != "personal-note" {
            return Err(NO_KIND);
        }
        let doc = &item["payload"];
        let id = doc["ticket"]["id"].as_str().ok_or(INVALID_DOC)?;
        let incoming = doc["notes"].as_str().ok_or(INVALID_DOC)?;
        if item["body"] != incoming
            || item["ticketKey"] != shared_key(id)
            || doc != &document(id, doc["title"].as_str().ok_or(INVALID_DOC)?, incoming)?
        {
            return Err(MISMATCH);
        }
        let index = self
            .table
            .rows()
            .iter()
            .position(|r| r[0] == id)
            .ok_or(UNKNOWN_TICKET)?;
        let personal = self.reader.personal.get(&index);
        let current = personal.and_then(|p| p["notes"].as_str()).unwrap_or("");
        let author = item["author"].as_str().ok_or(INVALID_DOC)?;
        let block = format!("Note d’équipe — {author}\n{incoming}");
        let merged = if current.is_empty() {
            incoming.to_owned()
        } else {
            format!("{current}\n\n{block}")
        };
        let mut warnings = Vec::new();
        if current == incoming || current.contains(&block) {
            warnings.push(DUPLICATE)
        }
        if merged.encode_utf16().count() > 8000 {
            warnings.push(TOO_LONG)
        }
        if personal.is_none() && self.reader.personal.len() >= MAX_TICKETS {
            warnings.push(FULL)
        }
        let ticket = format!("Ticket {id}");
        let changes = json!([{"label":"Ticket","current":if personal.is_some(){ticket.as_str()}else{"Non conservé sur ce poste"},"incoming":ticket},
     {"label":"Note","current":current,"incoming":incoming}]);
        Ok(Plan {
            index,
            merged,
            changes,
            warnings,
        })
    }
    pub(super) fn note_op(&mut self, op: &str, args: &Value, revision: u64) -> Local<Value> {
        match op {
            "workspace.publishPersonalNote" => self.publish_note(args),
            "workspace.operation.preview" => {
                self.notes.0 = None;
                let id = field(args, "id", 64)?;
                let item = json!(self.space.get(id)?);
                let dispatch = item["kind"] == "dispatch";
                if dispatch || item["kind"] == "technicians" {
                    let token = team::guid()?;
                    let answer = if dispatch {
                        self.preview_dispatch(&item, &token)?
                    } else {
                        self.preview_people(&item, &token)?
                    };
                    self.notes.0 = Some(Review {
                        token,
                        id: id.into(),
                        item,
                        baseline: if dispatch {
                            self.scenario.baseline()?
                        } else {
                            self.people.baseline()?
                        },
                        revision,
                        started: Instant::now(),
                    });
                    return Ok(answer);
                }
                let plan = self.plan(&item)?;
                let can_apply = plan.warnings.is_empty();
                let token = if can_apply {
                    team::guid()?
                } else {
                    String::new()
                };
                if can_apply {
                    self.notes.0 = Some(Review {
                        token: token.clone(),
                        id: id.into(),
                        item,
                        baseline: self.baseline()?,
                        revision,
                        started: Instant::now(),
                    });
                }
                Ok(
                    json!({"token":token,"title":"Reprendre la note partagée","kind":"personal-note",
       "summary":"Le texte partagé sera ajouté à la note personnelle du ticket. Les autres données personnelles sont conservées.",
       "changes":plan.changes,"warnings":plan.warnings,"canApply":can_apply,"destinationLabel":"Ajouter à ma note"}),
                )
            }
            "workspace.operation.apply" => {
                let review = self.notes.0.take().ok_or(STALE)?;
                if review.token != field(args, "token", 64)?
                    || review.revision != revision
                    || review.started.elapsed() >= Duration::from_secs(600)
                {
                    return Err(STALE);
                }
                let item = json!(self.space.get(&review.id).map_err(|_| CHANGED)?);
                if item != review.item {
                    return Err(CHANGED);
                }
                if item["kind"] == "dispatch" {
                    if review.baseline != self.scenario.baseline()? {
                        return Err(LOCAL_CHANGED);
                    }
                    return self.apply_dispatch(&item);
                }
                if item["kind"] == "technicians" {
                    if review.baseline != self.people.baseline()? {
                        return Err(LOCAL_CHANGED);
                    }
                    return self.apply_people(&item);
                }
                let plan = self.plan(&item)?;
                if !plan.warnings.is_empty() || review.baseline != self.baseline()? {
                    return Err(LOCAL_CHANGED);
                }
                let i = plan.index;
                if !self.reader.personal.contains_key(&i) {
                    self.ticket_op(
                        "workplace.ticket.open",
                        &json!({"revision":revision,"rowIndex":i}),
                        revision,
                    )?;
                }
                self.reader.personal.get_mut(&i).ok_or(LOCAL_CHANGED)?["notes"] =
                    json!(plan.merged);
                Ok(
                    json!({"message":"Le travail partagé est disponible sur ce poste.","route":"tickets","params":{"ticketKey":self.key(i)},"backupName":""}),
                )
            }
            _ => Err(BAD),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn sample() -> Demo {
        let mut d = Demo::open(Value::Null).unwrap();
        let key = d.key(3);
        d.read(
            "workplace.ticket.open",
            &json!({"rowIndex":3,"revision":7}),
            &Value::Null,
            &Value::Null,
            7,
        )
        .unwrap();
        d.read(
            "workplace.personal.save",
            &json!({"ticketKey":key,"notes":"Note de simulation HP","pinned":true}),
            &Value::Null,
            &Value::Null,
            7,
        )
        .unwrap();
        d
    }
    fn call(d: &mut Demo, op: &str, args: Value) -> Local<Value> {
        d.read(op, &args, &Value::Null, &Value::Null, 7)
    }
    fn publish(d: &mut Demo) -> Value {
        let k = d.key(3);
        call(
            d,
            "workspace.publishPersonalNote",
            json!({"ticketKey":k,"notes":"brouillon refusé"}),
        )
        .unwrap()
    }
    #[test]
    fn business_document_matches_reference_and_ignores_drafts() {
        let expected: Value =
            serde_json::from_str(include_str!("../../../../../parity/contributions.json")).unwrap();
        let mut d = sample();
        let item = publish(&mut d);
        for (k, v) in expected["publication"].as_object().unwrap() {
            assert_eq!(&item[k], v, "{k}")
        }
        assert!(!item.to_string().contains("pinned"));
        d.reader.personal.get_mut(&3).unwrap()["notes"] = json!("  ");
        let key = d.key(3);
        assert_eq!(
            call(
                &mut d,
                "workspace.publishPersonalNote",
                json!({"ticketKey":key})
            )
            .unwrap_err(),
            expected["empty"]
        );
        assert!(
            call(
                &mut d,
                "workspace.publishPersonalNote",
                json!({"ticketKey":"ailleurs-3"})
            )
            .is_err()
        );
    }
    #[test]
    fn review_stale_source_expiry_duplicate_and_append() {
        let mut d = sample();
        let item = publish(&mut d);
        let review = |d: &mut Demo| {
            call(d, "workspace.operation.preview", json!({"id":item["id"]})).unwrap()
        };
        let apply = |d: &mut Demo, v: &Value| {
            call(d, "workspace.operation.apply", json!({"token":v["token"]}))
        };
        assert_eq!(review(&mut d)["canApply"], false);
        d.reader.personal.get_mut(&3).unwrap()["notes"] = json!("locale");
        let first = review(&mut d);
        assert_eq!(first["canApply"], true);
        d.reader.personal.get_mut(&3).unwrap()["notes"] = json!("nouvelle");
        assert!(apply(&mut d, &first).is_err());
        let expired = review(&mut d);
        d.notes.0.as_mut().unwrap().started -= Duration::from_secs(601);
        assert!(apply(&mut d, &expired).is_err());
        let next = review(&mut d);
        let last = review(&mut d);
        assert!(apply(&mut d, &next).is_err());
        assert!(apply(&mut d, &last).is_err());
        let ready = review(&mut d);
        assert_eq!(
            apply(&mut d, &ready).unwrap()["params"]["ticketKey"],
            d.key(3)
        );
        assert_eq!(
            d.reader.personal[&3]["notes"],
            "nouvelle\n\nNote d’équipe — Simulation\nNote de simulation HP"
        );
        assert_eq!(d.reader.personal[&3]["pinned"], true);
        assert!(apply(&mut d, &ready).is_err());
        assert_eq!(review(&mut d)["canApply"], false);
        d.reader.personal.get_mut(&3).unwrap()["notes"] = json!("🐈".repeat(4000));
        assert_eq!(review(&mut d)["canApply"], false);
        d.reader.personal.get_mut(&3).unwrap()["notes"] = json!("encore");
        let stale = review(&mut d);
        call(
            &mut d,
            "workspace.remove",
            json!({"id":item["id"],"expectedRevision":1}),
        )
        .unwrap();
        assert!(apply(&mut d, &stale).is_err());
        assert_eq!(d.reader.personal[&3]["notes"], "encore");
    }
}
