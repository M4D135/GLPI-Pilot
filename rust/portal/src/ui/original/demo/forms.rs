//! The exercise never accepts a remote URL, a script or a form from the web view.
use super::{BAD, Demo, List, Local, Value, json, now, team};
use chrono::{DateTime, Utc};
use std::collections::{BTreeMap, BTreeSet};
use std::time::{Duration, Instant, SystemTime};
pub(in super::super) const OPS: &[&str] = &[
    "workplace.actions.inspect",
    "workplace.actions.get",
    "workplace.actions.adapter.save",
    "workplace.actions.adapter.remove",
    "workplace.actions.preview",
    "workplace.actions.invalidate",
    "workplace.actions.confirm",
    "workplace.actions.review",
    "workplace.draft.save",
];
const FIRST: &str =
    "Inspectez les actions locales de cette fiche avant de mémoriser un adaptateur.";
const GONE: &str = "Aperçu absent, périmé ou déjà appliqué. La copie locale reste inchangée.";
const SENT: &str =
    "Modification simulée appliquée et relue dans la copie locale. Aucun échange GLPI.";
const FORM: &str = "Copie locale uniquement ; aucune soumission GLPI.";
const TTL: Duration = Duration::from_secs(300);
struct Pending {
    row: usize,
    token: String,
    revision: u64,
    start: Instant,
    spec: Form,
    before: String,
    after: String,
    clear: bool,
}
#[derive(Default)]
pub(super) struct Actions {
    inspected: Option<usize>,
    saved: BTreeSet<String>,
    pending: Option<Pending>,
    pub(super) history: BTreeMap<usize, Vec<Vec<String>>>,
    pub(super) stamps: BTreeMap<usize, String>,
    receipts: Vec<Value>,
}
impl Actions {
    pub(super) fn leave(&mut self, row: usize) {
        if self.inspected == Some(row) {
            self.inspected = None;
        }
        if self.pending.as_ref().is_some_and(|p| p.row == row) {
            self.pending = None;
        }
    }
}
#[derive(Clone, Copy)]
struct Form {
    key: &'static str,
    name: &'static str,
    kind: &'static str,
    column: Option<usize>,
}
const FORMS: [Form; 7] = [
    Form {
        key: "simulation-followup",
        name: "Ajouter un suivi (simulation)",
        kind: "followup",
        column: None,
    },
    Form {
        key: "simulation-task",
        name: "Ajouter une tâche (simulation)",
        kind: "task",
        column: None,
    },
    Form {
        key: "simulation-solution",
        name: "Documenter une solution (simulation)",
        kind: "solution",
        column: None,
    },
    Form {
        key: "simulation-assignee",
        name: "Affecter un technicien (simulation)",
        kind: "assignment",
        column: Some(7),
    },
    Form {
        key: "simulation-group",
        name: "Affecter un groupe (simulation)",
        kind: "assignment",
        column: Some(14),
    },
    Form {
        key: "simulation-priority",
        name: "Changer la priorité (simulation)",
        kind: "priority",
        column: Some(5),
    },
    Form {
        key: "simulation-status",
        name: "Changer le statut (simulation)",
        kind: "status",
        column: Some(2),
    },
];
fn choices(list: &List, col: usize) -> Vec<Value> {
    let mut labels = match col {
        2 => vec![
            "Nouveau",
            "En cours (attribué)",
            "En cours (planifié)",
            "En attente",
            "Résolu",
            "Clos",
        ],
        5 => vec![
            "Très basse",
            "Basse",
            "Moyenne",
            "Haute",
            "Très haute",
            "Majeure",
        ],
        7 | 14 => {
            let mut names = list
                .rows()
                .iter()
                .flat_map(|r| r[col].split(['\n', ';', '|']))
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .collect::<Vec<_>>();
            let mut seen = BTreeSet::new();
            names.retain(|name| seen.insert(name.to_lowercase()));
            names.sort_by_key(|s| s.to_lowercase());
            let fallback = if col == 7 {
                "Technicien exemple de simulation"
            } else {
                "Groupe exemple de simulation"
            };
            if !names.contains(&fallback) {
                names.push(fallback)
            }
            names
        }
        _ => return vec![],
    };
    let mut out = Vec::new();
    if matches!(col, 7 | 14) {
        out.push(json!({"value":"0","label":"Non attribué"}))
    }
    out.extend(
        labels
            .drain(..)
            .enumerate()
            .map(|(i, name)| json!({"value":(i+1).to_string(),"label":name})),
    );
    out
}
impl Form {
    fn info(&self) -> Value {
        json!({"key":self.key,"name":self.name,"kind":self.kind})
    }
    fn details(&self, list: &List, row: usize) -> Value {
        let mut info = self.info();
        let mut values = vec![];
        let mut current = json!("");
        if let Some(col) = self.column {
            values = choices(list, col);
            if let Some(c) = values.iter().find(|c| c["label"] == list.rows()[row][col]) {
                current = c["value"].clone()
            }
        }
        info["choices"] = json!(values);
        info["currentValue"] = current;
        info["otherFields"] = json!(FORM);
        info
    }
}
fn content(v: &Value) -> Local<String> {
    let raw = v.as_str().ok_or(BAD)?;
    if raw.encode_utf16().count() > 20000 {
        return Err("Champ texte invalide : value");
    }
    let value = raw.replace("\r\n", "\n").trim().to_owned();
    if value
        .chars()
        .any(|c| c.is_control() && !matches!(c, '\n' | '\t' | '\r'))
    {
        return Err("Saisissez un contenu local valide.");
    }
    Ok(value)
}
impl Demo {
    fn forms_state(&self, row: usize) -> Value {
        let key = self.key(row);
        let adapters = FORMS
            .iter()
            .filter(|f| self.actions.saved.contains(f.key))
            .map(Form::info)
            .collect::<Vec<_>>();
        let candidates = (self.actions.inspected == Some(row)).then(|| {
            FORMS
                .iter()
                .map(|f| f.details(&self.table, row))
                .collect::<Vec<_>>()
        });
        let receipts = self
            .actions
            .receipts
            .iter()
            .rev()
            .filter(|v| v["ticketKey"] == key)
            .collect::<Vec<_>>();
        json!({"adapters":adapters,"candidates":candidates,"receipts":receipts,"legacyReceipt":self.reader.personal[&row].get("lastActionReceipt").and_then(Value::as_str).unwrap_or(""),"canWrite":true,"simulated":true})
    }
    pub(super) fn form(&mut self, op: &str, args: &Value, revision: u64) -> Local<Value> {
        if op == "workplace.actions.invalidate" {
            self.actions.pending = None;
            return Ok(json!({"invalidated":true}));
        }
        let row = self.opened_index(args)?;
        let key = args["adapterKey"].as_str().unwrap_or("");
        let observed = self.actions.inspected == Some(row);
        match op {
            "workplace.actions.get" => {}
            "workplace.actions.inspect" => {
                self.actions.inspected = Some(row);
                self.actions.pending = None;
            }
            "workplace.actions.adapter.save" => {
                if !observed || !FORMS.iter().any(|f| f.key == key) {
                    return Err(FIRST);
                }
                self.actions.saved.insert(key.into());
            }
            "workplace.actions.adapter.remove" => {
                self.actions.saved.remove(key);
                self.actions.pending = None;
            }
            "workplace.draft.save" => {
                let value = content(&args["text"])?;
                self.reader.personal.get_mut(&row).ok_or(BAD)?["followupDraft"] = json!(value);
                return Ok(json!({"saved":true}));
            }
            "workplace.actions.preview" => {
                let spec = FORMS
                    .into_iter()
                    .find(|f| f.key == key && (observed || self.actions.saved.contains(key)))
                    .ok_or("Inspectez les actions locales avant de préparer cet essai.")?;
                let value = content(&args["value"])?;
                if value.is_empty() {
                    return Err("Saisissez un contenu local valide.");
                }
                let data = &self.table.rows()[row];
                let (before, after, clear) = if let Some(col) = spec.column {
                    let selected = choices(&self.table, col)
                        .into_iter()
                        .find(|v| v["value"] == value)
                        .ok_or("Choisissez une valeur proposée pour cette simulation.")?;
                    (
                        data[col].clone(),
                        selected["label"].as_str().ok_or(BAD)?.to_owned(),
                        value == "0",
                    )
                } else {
                    (String::new(), value, false)
                };
                let token = team::guid()?;
                let expires: DateTime<Utc> = (SystemTime::now() + TTL).into();
                let reply = json!({"simulated":true,"ticket":{"id":data[0],"url":self.calendar_ticket(row)["url"]},"token":token,"operation":spec.name,"before":before,"after":after,"expiresAt":expires.to_rfc3339(),"otherFields":"Aucun formulaire GLPI envoyé","text":format!("SIMULATION LOCALE\n{}\n{}\n\nValeur actuelle : {before}\nValeur à appliquer :\n{after}\n\nCette confirmation modifie une seule fois la copie de simulation. Le fichier original et GLPI restent intacts.",data[1],spec.name)});
                self.actions.pending = Some(Pending {
                    row,
                    revision,
                    token,
                    start: Instant::now(),
                    spec,
                    before,
                    after,
                    clear,
                });
                return Ok(reply);
            }
            "workplace.actions.confirm" => return self.confirm_local(row, args, revision),
            "workplace.actions.review" => {
                if args["confirmed"] != true {
                    return Err("Confirmez la lecture du reçu local.");
                }
                let id = self.key(row);
                let r = self
                    .actions
                    .receipts
                    .iter_mut()
                    .find(|r| r["ticketKey"] == id && r["id"] == args["receiptId"])
                    .ok_or("Reçu local introuvable.")?;
                r["reviewedAt"] = json!(team::stamp());
                return Ok(r.clone());
            }
            _ => return Err(BAD),
        }
        Ok(self.forms_state(row))
    }
    fn confirm_local(&mut self, row: usize, args: &Value, revision: u64) -> Local<Value> {
        if args["confirmed"] != true {
            return Err("Confirmez l’aperçu avant d’appliquer cette modification locale.");
        }
        if self
            .actions
            .pending
            .as_ref()
            .is_none_or(|p| args["token"] != p.token)
        {
            return Err(GONE);
        }
        let p = self.actions.pending.take().ok_or(GONE)?;
        if p.row != row || p.revision != revision || p.start.elapsed() >= TTL {
            return Err(GONE);
        }
        if self.actions.receipts.len() >= 200 {
            return Err("Limite de la simulation atteinte. Rouvrez l’exercice.");
        }
        let at = now()?;
        let stamp = at.format("%d/%m/%Y %H:%M:%S").to_string();
        let mut rows = self.table.rows().to_vec();
        let r = &mut rows[row];
        // Freeze the imported journal before changing any author or modification date.
        let [_, history] = self.sections(row)?;
        let mut journal = history.rows;
        if let Some(column) = p.spec.column {
            r[column] = if p.clear {
                String::new()
            } else {
                p.after.clone()
            };
            if column == 2 && matches!(r[column].as_str(), "Résolu" | "Clos") {
                r[20] = stamp.clone()
            }
        } else {
            let actor = "Opérateur de simulation";
            let (kind, author) = match p.spec.kind {
                "task" => ("Tâche", Some(10)),
                "followup" => ("Suivi", Some(9)),
                _ => ("Solution", None),
            };
            journal.push(vec![
                kind.into(),
                stamp.clone(),
                actor.into(),
                p.after.clone(),
            ]);
            if let Some(col) = author
                && !r[col].lines().any(|a| a == actor)
            {
                if !r[col].is_empty() {
                    r[col].push('\n')
                }
                r[col].push_str(actor)
            }
        }
        r[3] = stamp;
        let mut table = List::from_snapshot(self.table.headers.clone(), rows)?;
        table.add(&self.table.basket().iter().copied().collect::<Vec<_>>())?;
        let timestamp = team::stamp();
        let receipt = json!({"id":p.token,"ticketKey":self.key(row),"ticketId":table.rows()[row][0],"operation":p.spec.name,"before":p.before,"after":p.after,
       "otherFields":"Copie locale uniquement","requestedAt":timestamp,"finishedAt":timestamp,"message":SENT,"state":"verified","simulated":true});
        let personal = self.reader.personal.get_mut(&row).ok_or(BAD)?;
        personal["lastActionReceipt"] = json!(format!("{SENT}\n{}\n{}", p.spec.name, p.after));
        if p.spec.column.is_none() && personal["followupDraft"] == p.after {
            personal["followupDraft"] = json!("")
        }
        self.table = table;
        self.actions.history.insert(row, journal);
        self.actions.stamps.insert(row, timestamp);
        self.actions.receipts.push(receipt.clone());
        self.actions.inspected = None;
        self.selection = None;
        Ok(receipt)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn open(d: &mut Demo, n: usize) -> Value {
        d.ticket_op(
            "workplace.ticket.open",
            &json!({"revision":4,"rowIndex":n}),
            4,
        )
        .unwrap()["personal"]["key"]
            .clone()
    }
    #[test]
    fn forms_match_631_including_error_states() {
        let cases: Vec<Value> =
            serde_json::from_str(include_str!("../../../../../parity/forms.json")).unwrap();
        assert_eq!(cases.len(), 15);
        let mut d = Demo::open(Value::Null).unwrap();
        for case in cases {
            let row = case["index"].as_u64().unwrap() as usize;
            let key = open(&mut d, row);
            let args = json!({"ticketKey":key,"adapterKey":case["key"]});
            let suffix = match case["op"].as_str().unwrap() {
                "save" => "adapter.save",
                "remove" => "adapter.remove",
                name => name,
            };
            let result = d.form(&format!("workplace.actions.{suffix}"), &args, 4);
            assert_eq!(result.as_ref().err().copied().unwrap_or(""), case["error"]);
            let state = result.unwrap_or_else(|_| d.forms_state(row));
            for name in ["adapters", "candidates", "simulated"] {
                assert_eq!(state[name], case[name], "row {row} {name}")
            }
        }
    }
    #[test]
    fn preview_is_single_use_expires_and_is_bound_to_the_source() {
        let mut d = Demo::open(Value::Null).unwrap();
        let k = open(&mut d, 0);
        let other = open(&mut d, 1);
        let a = json!({"ticketKey":k,"adapterKey":"simulation-priority","value":"6"});
        assert!(d.form("workplace.actions.preview", &a, 4).is_err());
        d.form("workplace.actions.inspect", &a, 4).unwrap();
        for invalid in [
            "wrong",
            "expired",
            "revision",
            "invalidate",
            "unconfirmed",
            "choice",
        ] {
            let token = d.form("workplace.actions.preview", &a, 4).unwrap()["token"].clone();
            let mut confirm = json!({"ticketKey":k,"token":token,"confirmed":true});
            match invalid {
                "wrong" => confirm["ticketKey"] = other.clone(),
                "expired" => d.actions.pending.as_mut().unwrap().start -= TTL,
                "invalidate" => {
                    d.form("workplace.actions.invalidate", &json!({}), 4)
                        .unwrap();
                }
                "unconfirmed" => confirm["confirmed"] = json!(false),
                "choice" => {
                    let mut bad = a.clone();
                    bad["value"] = json!("8");
                    assert!(d.form("workplace.actions.preview", &bad, 4).is_err());
                    continue;
                }
                _ => {}
            }
            assert!(
                d.form(
                    "workplace.actions.confirm",
                    &confirm,
                    if invalid == "revision" { 5 } else { 4 }
                )
                .is_err()
            );
            assert_eq!(d.table.rows()[0][5], "Moyenne");
            assert!(d.actions.receipts.is_empty());
        }
    }
    #[test]
    fn all_seven_forms_preserve_prior_timeline_basket_and_siblings() {
        let mut d = Demo::open(Value::Null).unwrap();
        let key = open(&mut d, 0);
        d.table.add(&[0, 2]).unwrap();
        let second = d.table.rows()[1].clone();
        let start = d.sections(0).unwrap()[1].rows.clone();
        for (n, (spec, value)) in FORMS
            .iter()
            .zip([
                "Suivi du jour",
                "Test du jour",
                "Réparation",
                "0",
                "2",
                "6",
                "5",
            ])
            .enumerate()
        {
            let args = json!({"ticketKey":key,"adapterKey":spec.key,"value":value});
            d.form("workplace.actions.inspect", &args, 4).unwrap();
            let preview = d.form("workplace.actions.preview", &args, 4).unwrap();
            let confirm = json!({"ticketKey":key,"token":preview["token"],"confirmed":true});
            let receipt = d.form("workplace.actions.confirm", &confirm, 4).unwrap();
            assert_eq!(receipt["state"], "verified");
            assert!(d.form("workplace.actions.confirm", &confirm, 4).is_err());
            let ack = json!({"ticketKey":key,"receiptId":receipt["id"],"confirmed":true});
            assert!(d.form("workplace.actions.review", &ack, 4).unwrap()["reviewedAt"].is_string());
            assert_eq!(d.actions.receipts.len(), n + 1);
            assert_eq!(d.table.rows()[1], second);
            assert!(d.table.basket().contains(&2));
        }
        let history = &d.sections(0).unwrap()[1].rows;
        assert!(history.starts_with(&start));
        assert_eq!(history.len(), start.len() + 3);
        assert_eq!(history.last().unwrap()[3], "Réparation");
        let r = &d.table.rows()[0];
        assert_eq!(
            (&r[2][..], &r[5][..], &r[7][..], &r[14][..]),
            ("Résolu", "Majeure", "", "Groupe Support exemple")
        );
        assert_eq!(r[20], r[3]);
        assert!(super::super::time(&r[3]).is_ok());
        assert!(Demo::open(Value::Null).unwrap().actions.receipts.is_empty());
    }
}
