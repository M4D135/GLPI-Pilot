//! Read-only projection for a separate, explicitly linked Relais window.
//! Only values approved by the operator are carried across the process boundary.
use crate::permissions::Role;
use serde::Deserialize;
use serde_json::{Value, json};

use crate::console::{COMMANDS, Command, Origin, Snapshot, Status, Ticket, Trace};
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Call {
    op: String,
    v: u8,
    id: u64,
    revision: u64,
    name: String,
    args: Value,
}
pub struct View {
    pub revision: u64,
    pub role: Role,
    pub expires: u64,
    pub date: String,
    pub rows: usize,
    pub ticket: Option<(u64, String)>,
}
pub struct Link {
    view: Snapshot,
    role: Role,
    expires: u64,
    last: u64,
}
impl Link {
    pub fn new(view: View, now: u64) -> Option<Self> {
        let View {
            revision,
            role,
            expires,
            rows,
            date,
            ticket,
        } = view;
        let view = Snapshot {
            revision,
            rows,
            read_at: date,
            ticket: ticket.map(|(id, title)| Ticket { id, title }),
        };
        if role == Role::User || expires <= now || expires - now > 900 || !view.valid() {
            return None;
        }
        Some(Self {
            view,
            role,
            expires,
            last: 0,
        })
    }
    pub fn execute(&self, command: Command, now: u64) -> Option<Value> {
        if now >= self.expires {
            return None;
        }
        self.view.execute(command)
    }
    pub fn current(&self, revision: u64, role: Role, now: u64) -> bool {
        self.view.revision == revision && self.role == role && now < self.expires
    }
    pub fn excerpt(&self) -> String {
        let v = &self.view;
        let mut text = format!("Relevé de {} ligne(s) du {}.", v.rows, v.read_at);
        if let Some(Ticket { id, title }) = &v.ticket {
            text.push_str(&format!(" Ticket #{id} · {title}"))
        }
        text
    }
    pub fn opening(&self, extended: bool) -> Vec<Value> {
        let v = &self.view;
        let reference = v
            .ticket
            .as_ref()
            .map_or_else(|| "Relevé".into(), |t| format!("#{}", t.id));
        let mut frames = vec![json!({"v":1,"op":"link","source":{"app":"GLPI-Pilot",
            "reference":reference,"revision":v.revision,"title":"Relevé GLPI","excerpt":self.excerpt(),"draft":false}})];
        if !extended {
            return frames;
        }
        frames.push(
            json!({"v":1,"op":"login","revision":v.revision,"account":"Session locale GLPI Pilot",
            "role":self.role,"expires":self.expires}),
        );
        // Describe the legacy inventory for coverage. A listed operation does
        // not become callable until its own role and output policy exist.
        let mut commands=COMMANDS.iter().filter(|(name,_)|*name!="ticket.summary"||v.ticket.is_some())
            .map(|(name,description)|json!({"name":name,"description":description,"effect":"read","params":{}})).collect::<Vec<_>>();
        commands.extend(include_str!("../parity/operations.txt").lines().map(|name|json!({
            "name":name,"description":"Fonction interne de GLPI Pilot","effect":"unavailable","params":{}
        })));
        let pages = commands.chunks(64);
        let count = pages.len();
        for (page, commands) in pages.enumerate() {
            frames.push(json!({"v":1,"op":"catalog","revision":v.revision,"page":page,"last":page+1==count,"commands":commands}));
        }
        frames
    }
    pub fn respond(&mut self, bytes: &[u8], now: u64, mut log: impl FnMut(Trace)) -> Option<Value> {
        let mut invalid = || {
            log(Trace::new(self.view.revision, 0, "unknown", Origin::Relais).finish(Status::Denied))
        };
        if bytes.len() > 16384 || now >= self.expires {
            invalid();
            return None;
        }
        let Ok(call) = serde_json::from_slice::<Call>(bytes) else {
            invalid();
            return None;
        };
        let v = &self.view;
        if call.op != "call" || call.v != 1 || call.revision != v.revision || call.id <= self.last {
            invalid();
            return None;
        }
        self.last = call.id;
        let cmd = Command::named(&call.name);
        let trace = Trace::new(
            v.revision,
            call.id,
            cmd.map_or("unknown", Command::name),
            Origin::Relais,
        );
        log(trace);
        let value = cmd
            .filter(|_| call.args == json!({}))
            .and_then(|c| self.execute(c, now));
        log(trace.finish(if value.is_some() {
            Status::Ok
        } else {
            Status::Denied
        }));
        Some(
            json!({"op":"result","v":1,"id":call.id,"revision":v.revision,"ok":value.is_some(),"value":value}),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn view() -> View {
        View {
            revision: 8,
            role: Role::Tech,
            expires: 200,
            date: "2026-10-12T12:15:00Z".into(),
            rows: 17,
            ticket: Some((42, "Imprimante".into())),
        }
    }
    fn query(id: u64, code: &str) -> Vec<u8> {
        serde_json::to_vec(&json!({"v":1,"id":id,"revision":8,"op":"call","name":code,"args":{}}))
            .unwrap()
    }
    #[test]
    fn list_every_internal_name_without_granting_its_execution() {
        let mut link = Link::new(view(), 100).unwrap();
        assert_eq!(link.opening(false).len(), 1);
        let frames = link.opening(true);
        assert!(frames.iter().all(|v| v.to_string().len() < 16384));
        let mut names = std::collections::BTreeSet::new();
        for (i, page) in frames[2..].iter().enumerate() {
            assert_eq!(page["page"], i);
            assert_eq!(page["last"], i == frames.len() - 3);
            for item in page["commands"].as_array().unwrap() {
                let name = item["name"].as_str().unwrap();
                assert!(names.insert(name), "{name}");
                let r = link
                    .respond(&query(names.len() as u64, name), 100, |_| {})
                    .unwrap();
                assert_eq!(r["ok"], item["effect"] == "read");
            }
        }
        assert_eq!(names.len(), 541);
    }
    #[test]
    fn stale_personal_or_forged_queries_fail_closed() {
        assert!(
            Link::new(
                View {
                    role: Role::User,
                    ..view()
                },
                100
            )
            .is_none()
        );
        assert!(
            Link::new(
                View {
                    ticket: Some((42, "a\nb".into())),
                    ..view()
                },
                100
            )
            .is_none()
        );
        let mut link = Link::new(
            View {
                ticket: None,
                ..view()
            },
            100,
        )
        .unwrap();
        assert!(!link.current(9, Role::Tech, 100));
        assert!(!link.current(8, Role::Admin, 100));
        assert!(!link.current(8, Role::Tech, 200));
        assert_eq!(
            link.respond(&query(1, "ticket.summary"), 100, |_| {})
                .unwrap()["ok"],
            false
        );
        assert!(
            link.respond(&query(1, "inventory.count"), 100, |_| {})
                .is_none()
        );
        let mut arg: Value = serde_json::from_slice(&query(2, "inventory.count")).unwrap();
        arg["args"] = json!({"ticket":345});
        assert_eq!(
            link.respond(arg.to_string().as_bytes(), 100, |_| {})
                .unwrap()["ok"],
            false
        );
        assert_eq!(
            link.respond(&query(3, "inventory.count"), 100, |_| {})
                .unwrap()["value"],
            17
        );
        assert!(
            link.respond(&query(4, "inventory.count"), 200, |_| {})
                .is_none()
        );
        assert!(link.respond(&vec![0; 16385], 100, |_| {}).is_none());
    }

    #[test]
    fn log_records_only_the_registered_name_and_correlation() {
        let mut link = Link::new(view(), 100).unwrap();
        let mut lines = Vec::new();
        for (id, name) in [(7, "ticket.summary"), (9, "saisie-interdite")] {
            link.respond(&query(id, name), 100, |t| lines.push(t.line()))
                .unwrap();
        }
        assert_eq!(lines.len(), 4);
        let joined = lines.join("");
        for hidden in [
            "Imprimante",
            "saisie-interdite",
            "Opérateur",
            "args",
            "value",
        ] {
            assert!(!joined.contains(hidden));
        }
        let last: Value = serde_json::from_str(&lines[3]).unwrap();
        assert_eq!(last.as_object().unwrap().len(), 7);
        assert_eq!(last["id"], 9);
        assert_eq!(last["revision"], 8);
        assert_eq!(last["name"], "unknown");
        assert_eq!(last["status"], "denied");
    }
}
