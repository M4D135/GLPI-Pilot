//! Demonstration-only relay and trial-ticket contracts. Local state only:
//! no network, profile, file or external application is touched.
use super::{BAD, Demo, Local, Value, json, team};
use chrono::{DateTime, Utc};
use std::time::{Duration, Instant};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "library.relais.action.prepare",
    "workplace.actions.recheck",
    "relais.ticket.create.prepare",
    "relais.ticket.create.cancel",
    "relais.ticket.create.confirm",
];
const TTL: Duration = Duration::from_secs(120);
const GONE: &str = "Aperçu expiré, déjà utilisé ou révision différente. Préparez un nouvel aperçu.";
const CONTEXT: &str = "Conversation ou installation hors contexte de cet aperçu.";
const SIMULATED: &str = "Aperçu de démonstration uniquement. Aucun ticket GLPI n’est créé ; la confirmation enregistre seulement une demande d’essai en mémoire.";
#[derive(Clone)]
struct Create {
    token: String,
    rev: u64,
    conversation: String,
    installation: String,
    title: String,
    body: String,
    started: Instant,
}
#[derive(Default)]
pub(super) struct State {
    pending_create: Option<Create>,
    trials: Vec<Value>,
}

fn clean(raw: &str, max: usize, multi: bool) -> Local<String> {
    let s = raw.trim();
    if s.is_empty()
        || s.encode_utf16().count() > max
        || s.chars()
            .any(|c| c.is_control() && !(multi && matches!(c, '\n' | '\t')))
    {
        return Err(BAD);
    }
    Ok(s.to_owned())
}
fn field(a: &Value, key: &str, max: usize, multi: bool) -> Local<String> {
    clean(a.get(key).and_then(Value::as_str).ok_or(BAD)?, max, multi)
}
fn conversation(a: &Value) -> Local<String> {
    field(a, "conversationId", 100, false)
}
fn installation(a: &Value) -> Local<String> {
    match a.get("installation") {
        None | Some(Value::Null) => Ok(String::new()),
        Some(v)
            if matches!(
                v.as_str(),
                Some("" | "demo" | "simulation.glpi-pilot.invalid")
            ) =>
        {
            Ok(v.as_str().ok_or(BAD)?.to_owned())
        }
        _ => Err(CONTEXT),
    }
}
fn context(c: &str, i: &str, a: &Value) -> Local<()> {
    if a.get("conversationId").is_some_and(|v| v != c)
        || a.get("installation").is_some_and(|v| v != i)
    {
        return Err(CONTEXT);
    }
    Ok(())
}
fn fresh(rev: u64, given: u64, started: Instant) -> Local<()> {
    if rev != given || started.elapsed() >= TTL {
        Err(GONE)
    } else {
        Ok(())
    }
}
fn expires() -> Value {
    let at: DateTime<Utc> = (std::time::SystemTime::now() + TTL).into();
    json!(at.to_rfc3339())
}
fn parse_question(q: &str) -> Local<(String, String, &'static str)> {
    let hash = q.find('#').ok_or(BAD)?;
    let start = hash + 1;
    let end = q[start..]
        .find(|c: char| !c.is_ascii_digit())
        .map_or(q.len(), |o| start + o);
    if start == end {
        return Err(BAD);
    }
    let colon = q[end..].find(':').ok_or(BAD)? + end;
    if !q[end..colon].trim().is_empty() {
        return Err(BAD);
    }
    let value = clean(&q[colon + 1..], 2000, true)?;
    let prefix = q[..hash].to_lowercase();
    let kind = if prefix.contains("solution") {
        "solution"
    } else if prefix.contains("tâche") || prefix.contains("tache") {
        "task"
    } else if prefix.contains("suivi") || prefix.contains("comment") {
        "followup"
    } else {
        return Err("Action relais non reconnue en démonstration.");
    };
    Ok((q[start..end].to_owned(), value, kind))
}
impl Demo {
    pub(in crate::ui::original) fn demandes(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        match op {
            "library.relais.action.prepare" => self.prepare_action(a, rev),
            "workplace.actions.recheck" => self.recheck(a, rev),
            "relais.ticket.create.prepare" => self.prepare_create(a, rev),
            "relais.ticket.create.cancel" => self.cancel_create(a, rev),
            "relais.ticket.create.confirm" => self.confirm_create(a, rev),
            _ => Err(BAD),
        }
    }
    fn prepare_action(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let q = field(a, "question", 2000, true)?;
        let low = q.to_lowercase();
        if ![
            "ajoute un suivi au ticket #",
            "ajoute une solution au ticket #",
            "ajoute une tâche au ticket #",
        ]
        .iter()
        .any(|p| low.starts_with(p))
        {
            return Ok(json!({"state":"search"}));
        }
        conversation(a)?;
        installation(a)?;
        let (id, value, kind) = parse_question(&q)?;
        if a.get("expectedTicketId").is_some_and(|x| *x != id) {
            return Err(CONTEXT);
        }
        let row = self
            .table
            .rows()
            .iter()
            .position(|v| v[0] == id)
            .ok_or(BAD)?;
        let key = self.key(row);
        self.ticket_op(
            "workplace.ticket.open",
            &json!({"revision":rev,"rowIndex":row}),
            rev,
        )?;
        self.form("workplace.actions.inspect", &json!({"ticketKey":key}), rev)?;
        let preview = self.form(
            "workplace.actions.preview",
            &json!({"ticketKey":key,"adapterKey":format!("simulation-{kind}"),"value":value}),
            rev,
        )?;
        Ok(
            json!({"state":"preview","simulated":true,"remote":false,"ticketId":id,"ticketKey":key,"rowIndex":row,"preview":preview}),
        )
    }
    fn recheck(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let row = self.opened_index(a)?;
        let rid = field(a, "receiptId", 64, false)?;
        let state = self.form("workplace.actions.get", a, rev)?;
        let receipt = state["receipts"]
            .as_array()
            .and_then(|v| {
                v.iter()
                    .find(|r| r["id"] == rid && r["ticketKey"] == a["ticketKey"])
            })
            .ok_or("Reçu local introuvable.")?;
        let r = &self.table.rows()[row];
        Ok(
            json!({"simulated":true,"remoteChecked":false,"receipt":receipt,"revision":rev,"ticketKey":self.key(row),"ticket":{"id":r[0],"title":r[1],"status":r[2],"priority":r[5],"modified":r[3]},"message":"Reçu et fiche relus sur la copie locale. Aucune vérification distante."}),
        )
    }
    fn prepare_create(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let title = field(a, "title", 250, false)?;
        let body = field(a, "description", 16000, true)?;
        let conv = conversation(a)?;
        let inst = installation(a)?;
        let token = team::guid()?;
        self.demandes.pending_create = Some(Create {
            token: token.clone(),
            rev,
            conversation: conv,
            installation: inst,
            title: title.clone(),
            body: body.clone(),
            started: Instant::now(),
        });
        Ok(
            json!({"simulated":true,"remote":false,"state":"preview","created":false,"token":token,"title":title,"description":body,"fields":[{"label":"Mode","value":SIMULATED}],"expiresAt":expires(),"revision":rev,"message":SIMULATED}),
        )
    }
    fn cancel_create(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let token = field(a, "token", 64, false)?;
        let p = self.demandes.pending_create.as_ref().ok_or(GONE)?;
        if p.token != token {
            return Err(GONE);
        }
        fresh(p.rev, rev, p.started)?;
        context(&p.conversation, &p.installation, a)?;
        self.demandes.pending_create = None;
        Ok(json!({"cancelled":true,"simulated":true,"created":false}))
    }
    fn confirm_create(&mut self, a: &Value, rev: u64) -> Local<Value> {
        if a["confirmed"] != true {
            return Err("La confirmation explicite de la création est nécessaire.");
        }
        let token = field(a, "token", 64, false)?;
        let p = self.demandes.pending_create.as_ref().ok_or(GONE)?.clone();
        if p.token != token {
            return Err(GONE);
        }
        fresh(p.rev, rev, p.started)?;
        context(&p.conversation, &p.installation, a)?;
        if self.demandes.trials.len() >= 200 {
            return Err("Limite de la démonstration atteinte. Rouvrez l’exercice.");
        }
        let trial = json!({"id":token,"simulated":true,"created":false,"state":"simulated","title":p.title,"description":p.body,"conversationId":p.conversation,"revision":p.rev,"recordedAt":team::stamp(),"message":"Demande d’essai enregistrée en mémoire seulement. Aucun ticket GLPI créé."});
        self.demandes.pending_create = None;
        self.demandes.trials.push(trial.clone());
        Ok(trial)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn trial_is_confirmed_once_without_remote_creation() {
        let mut d = Demo::open(Value::Null).unwrap();
        let create = json!({"title":"VPN","description":"Échec","conversationId":"c"});
        let p = d.demandes(OPS[2], &create, 3).unwrap();
        let mut a = json!({"token":p["token"]});
        assert!(d.demandes(OPS[4], &a, 3).is_err());
        a["confirmed"] = json!(true);
        assert!(d.demandes(OPS[4], &a, 4).is_err());
        a["conversationId"] = json!("foreign");
        assert!(d.demandes(OPS[4], &a, 3).is_err());
        a["conversationId"] = json!("c");
        assert_eq!(d.demandes(OPS[4], &a, 3).unwrap()["created"], false);
        assert!(d.demandes(OPS[4], &a, 3).is_err());
        let next = d.demandes(OPS[2], &create, 3).unwrap();
        assert_eq!(d.demandes(OPS[3], &next, 3).unwrap()["cancelled"], true);
        assert_eq!(d.demandes.trials.len(), 1);
    }
    #[test]
    fn relay_uses_the_same_approval_and_receipt_as_the_form() {
        let mut d = Demo::open(Value::Null).unwrap();
        let id = d.table.rows()[0][0].clone();
        let question = format!("Ajoute un suivi au ticket #{id} : Problème résolu");
        let p = d
            .demandes(
                OPS[0],
                &json!({"conversationId":"c","question":question}),
                2,
            )
            .unwrap();
        let a = json!({"ticketKey":p["ticketKey"],"token":p["preview"]["token"],"confirmed":true});
        let receipt = d.form("workplace.actions.confirm", &a, 2).unwrap();
        assert!(d.form("workplace.actions.confirm", &a, 2).is_err());
        let r = d
            .demandes(
                OPS[1],
                &json!({"ticketKey":p["ticketKey"],"receiptId":receipt["id"]}),
                3,
            )
            .unwrap();
        assert_eq!(r["receipt"]["after"], "Problème résolu");
        assert_eq!(r["remoteChecked"], false);
        assert!(
            d.demandes(
                OPS[1],
                &json!({"ticketKey":p["ticketKey"],"receiptId":"other"}),
                3
            )
            .is_err()
        );
    }
}
