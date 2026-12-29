//! Read only seeded GLPI exercise data. Personal fields are ephemeral and keyed to the exercise.
use super::{BAD, Demo, Local, time};
use chrono::NaiveDate;
use glpi_pilot::ticket::{
    normalize_id,
    treatment::{self, Section},
};
use serde_json::{Value, json};
use std::collections::BTreeMap;

pub(in super::super) const OPS: &[&str] = &[
    "workplace.get",
    "workplace.queue.add",
    "workplace.queue.move",
    "workplace.ticket.close",
    "workplace.personal.remove",
    "workplace.personal.save",
    "workplace.ticket.open",
    "workplace.ticket.read",
    "workplace.ticket.browser",
    "workplace.ticket.tab",
    "workplace.ticket.section",
    "workplace.ticket.cell",
    "workplace.ticket.position",
    "workplace.ticket.search",
];
const TABS: [&str; 2] = ["simulation-fields", "simulation-timeline"];
const WRONG: &str = "La liste a changé pendant l’ouverture. Relancez la recherche.";
const OLD: &str = "La fiche a changé. Actualisez la rubrique avant de consulter son texte complet.";
#[derive(Default)]
pub(super) struct Reader {
    opened: Vec<usize>,
    recent: Vec<usize>,
    active: Option<usize>,
    pub(super) personal: BTreeMap<usize, Value>,
}
fn text<'a>(args: &'a Value, k: &str, n: usize) -> Local<&'a str> {
    match args.get(k) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= n => Ok(s.trim()),
        _ => Err(BAD),
    }
}
fn date(args: &Value, k: &str) -> Local<Option<NaiveDate>> {
    match text(args, k, 10)? {
        "" => Ok(None),
        s => NaiveDate::parse_from_str(s, "%Y-%m-%d")
            .map(Some)
            .map_err(|_| BAD),
    }
}
fn index(args: &Value, k: &str) -> Local<usize> {
    usize::try_from(args[k].as_u64().ok_or(BAD)?).map_err(|_| BAD)
}
impl Demo {
    pub(super) fn key(&self, i: usize) -> String {
        format!("{}-{i}", self.instance)
    }
    pub(super) fn opened_index(&self, args: &Value) -> Local<usize> {
        let key = text(args, "ticketKey", 80)?;
        self.reader
            .opened
            .iter()
            .copied()
            .find(|&i| self.key(i) == key)
            .ok_or(WRONG)
    }
    fn locate(&self, args: &Value, revision: u64) -> Local<usize> {
        let requested = text(args, "ticketId", 64)?;
        let id = if requested.is_empty() {
            None
        } else {
            Some(normalize_id(requested).ok_or(WRONG)?)
        };
        let by_key = if !args["ticketKey"].is_null() {
            let key = text(args, "ticketKey", 80)?;
            Some(
                self.reader
                    .personal
                    .keys()
                    .copied()
                    .find(|&i| self.key(i) == key)
                    .ok_or(WRONG)?,
            )
        } else {
            None
        };
        let i = if args.get("rowIndex").is_some() {
            if args["revision"] != revision {
                return Err(WRONG);
            }
            index(args, "rowIndex")?
        } else if let Some(i) = by_key {
            i
        } else {
            self.table
                .rows()
                .iter()
                .position(|r| Some(&r[0]) == id.as_ref())
                .ok_or(WRONG)?
        };
        let row = self.table.rows().get(i).ok_or(WRONG)?;
        if id.is_some_and(|s| s != row[0]) || by_key.is_some_and(|n| n != i) {
            return Err(WRONG);
        }
        Ok(i)
    }
    pub(super) fn sections(&self, i: usize) -> Local<[Section; 2]> {
        let r = &self.table.rows()[i];
        let fields = Section {
            name: "Fiche du ticket fictif".into(),
            kind: "fields".into(),
            headers: vec!["Champ".into(), "Valeur".into()],
            rows: self
                .table
                .headers
                .iter()
                .zip(r)
                .map(|(h, v)| vec![h.clone(), v.clone()])
                .collect(),
        };
        let mut history =
            super::super::super::lists::exercise_section(&self.table, &self.tasks, i)?;
        history.name = "Suivis, tâches et solutions de simulation".into();
        history.headers.truncate(4);
        for row in &mut history.rows {
            row.truncate(4)
        }
        // SimulationDetail inserts the imported solution ahead of the seeded timeline.
        if !r[22].is_empty() {
            history.rows.rotate_right(1);
            history.rows[0][2] = "Auteur absent du champ exporté".into();
        }
        if let Some(rows) = self.actions.history.get(&i) {
            history.rows.clone_from(rows);
        }
        Ok([fields, history])
    }
    fn stamp(&self, i: usize) -> String {
        if let Some(stamp) = self.actions.stamps.get(&i) {
            return stamp.clone();
        }
        self.opened.format("%Y-%m-%dT%H:%M:%S").to_string()
    }
    fn ticket(&self, i: usize, revision: u64) -> Local<Value> {
        let r = &self.table.rows()[i];
        let sections = self.sections(i)?;
        let tabs=sections.iter().enumerate().map(|(n,s)|json!({"key":TABS[n],"name":s.name,"category":if n==0{"other"}else{"timeline"},"loaded":true,"isActive":n==0})).collect::<Vec<_>>();
        let detail=sections.iter().enumerate().map(|(n,s)|json!({"key":TABS[n],"tabKey":TABS[n],"name":s.name,"kind":s.kind,"rows":s.rows.len(),"index":n,"complete":true})).collect::<Vec<_>>();
        let summary = sections[0].rows.clone();
        Ok(
            json!({"simulated":true,"readAt":self.stamp(i),"listedNumber":r[0],"rowIndex":i,"revision":revision,"title":r[1],"loaded":true,"personal":self.reader.personal.get(&i).ok_or(WRONG)?,
            "canRead":true,"readReason":"","cache":{"hasContent":true,"readAt":self.stamp(i),"autoRead":false},
            "sections":detail,"tabs":tabs,"summary":summary,"warnings":[],"unread":null}),
        )
    }
    fn workplace(&self, revision: u64) -> Value {
        let opened = self
            .reader
            .opened
            .iter()
            .filter_map(|i| self.reader.personal.get(i))
            .collect::<Vec<_>>();
        let mut tickets = self
            .reader
            .recent
            .iter()
            .filter_map(|i| self.reader.personal.get(i))
            .collect::<Vec<_>>();
        tickets.sort_by_key(|r| r["pinned"] != true);
        let tickets=tickets.into_iter().map(|t|json!({"key":t["key"],"id":t["id"],"title":t["title"],"pinned":t["pinned"],"queueOrder":t["queueOrder"],"reminderAt":t["reminderAt"],"snoozedUntil":t["snoozedUntil"],"offline":false})).collect::<Vec<_>>();
        json!({"revision":revision,"activeTicketKey":self.reader.active.map(|i|self.key(i)),"openTickets":opened,"tickets":tickets,"checklistTemplates":{},"sectionOrder":[],"favoriteSections":[],"defaultSection":"timeline","groupTimelineByDay":false,"autoRead":false})
    }
    fn remember_ticket(&mut self, i: usize) -> Local<()> {
        let r = &self.table.rows()[i];
        let key = self.key(i);
        let start = super::personal::position(&json!({}))?;
        self.reader.personal.entry(i).or_insert_with(||json!({"key":key,"id":r[0],"title":r[1],"url":"","pinned":false,"offline":false,"notes":"","queueOrder":null,"reminderAt":null,"snoozedUntil":null,"snoozeReason":"","checklist":[],"reminderContact":"","reminderZone":"","reminderAcknowledgedAt":null,"readingPosition":start,"followupDraft":"","lastActionReceipt":""}));

        if !self.reader.recent.contains(&i) {
            self.reader.recent.push(i);
        }
        Ok(())
    }
    fn add_to_queue(&mut self, args: &Value, revision: u64) -> Local<Value> {
        if args["revision"] != revision {
            return Err("Le relevé a changé. Actualisez la sélection.");
        }
        let rows = args["rows"].as_array().ok_or(BAD)?;
        let invalid = "Sélectionnez de 1 à 500 lignes existantes.";
        if !(1..=500).contains(&rows.len()) {
            return Err(invalid);
        }
        let indices = rows
            .iter()
            .map(|n| {
                n.as_u64()
                    .and_then(|x| usize::try_from(x).ok())
                    .filter(|&i| i < self.table.rows().len())
                    .ok_or(invalid)
            })
            .collect::<Local<Vec<_>>>()?;
        let mut next = self
            .reader
            .personal
            .values()
            .filter(|v| !v["queueOrder"].is_null())
            .count();
        let mut added = 0;
        for i in indices {
            self.remember_ticket(i)?;
            let v = self.reader.personal.get_mut(&i).ok_or(WRONG)?;
            if v["queueOrder"].is_null() {
                v["queueOrder"] = json!(next.min(499));
                added += 1;
                next += 1;
            }
        }
        Ok(json!({"added":added,"excluded":0,"warnings":[],"revision":revision}))
    }
    fn move_queue(&mut self, args: &Value, revision: u64) -> Local<Value> {
        let key = text(args, "ticketKey", 80)?;
        if !self.reader.personal.values().any(|v| v["key"] == key) {
            return Err(WRONG);
        }
        let dir = args
            .get("direction")
            .map_or(Some(1), Value::as_i64)
            .filter(|n| (-1..=1).contains(n))
            .ok_or(BAD)?;
        let mut q = self
            .reader
            .personal
            .iter()
            .filter_map(|(&i, v)| {
                Some((v["queueOrder"].as_u64()?, v["key"].as_str()?.to_owned(), i))
            })
            .collect::<Vec<_>>();
        q.sort_unstable();
        if let Some(pos) = q.iter().position(|v| v.1 == key) {
            let next = pos.saturating_add_signed(dir as isize).min(q.len() - 1);
            q.swap(pos, next);
            for (order, (_, _, i)) in q.into_iter().enumerate() {
                self.reader.personal.get_mut(&i).ok_or(WRONG)?["queueOrder"] = json!(order)
            }
        }
        Ok(self.workplace(revision))
    }
    pub(super) fn ticket_op(&mut self, op: &str, args: &Value, revision: u64) -> Local<Value> {
        if op == "workplace.queue.add" {
            return self.add_to_queue(args, revision);
        }
        if op == "workplace.queue.move" {
            return self.move_queue(args, revision);
        }
        if op == "workplace.get" {
            return Ok(self.workplace(revision));
        }
        if matches!(op, "workplace.ticket.close" | "workplace.personal.remove") {
            let key = text(args, "ticketKey", 80)?;
            let index = self
                .reader
                .personal
                .keys()
                .copied()
                .find(|&i| self.key(i) == key)
                .ok_or(WRONG)?;
            if op == "workplace.personal.remove" {
                if args["confirmed"] != true {
                    return Err("Confirmez le retrait de ce dossier et de ses notes locales.");
                }
                self.reader.personal.remove(&index);
                self.reader.recent.retain(|&i| i != index);
            }
            self.actions.leave(index);
            self.reader.opened.retain(|&i| i != index);
            if self.reader.active == Some(index) {
                self.reader.active = self.reader.opened.last().copied()
            }
            return Ok(self.workplace(revision));
        }
        if op == "workplace.ticket.open" {
            let i = self.locate(args, revision)?;
            self.remember_ticket(i)?;
            if !self.reader.opened.contains(&i) {
                if self.reader.opened.len() >= 12 {
                    let oldest = self
                        .reader
                        .recent
                        .iter()
                        .rev()
                        .find(|n| self.reader.opened.contains(n))
                        .copied()
                        .ok_or(BAD)?;
                    self.reader.opened.retain(|&n| n != oldest);
                }
                self.reader.opened.push(i);
            }
            self.reader.active = Some(i);
            self.reader.recent.retain(|&n| n != i);
            self.reader.recent.insert(0, i);
            return self.ticket(i, revision);
        }
        let i = self.opened_index(args)?;
        match op {
            "workplace.ticket.read" => self.ticket(i, revision),
            "workplace.ticket.browser" => Ok(
                json!({"simulated":true,"shown":true,"ticketKey":self.key(i),"ticket":self.ticket(i,revision)?,"message":"Fiche locale de simulation ouverte."}),
            ),
            "workplace.ticket.tab" => {
                let name = text(args, "tabKey", 2048)?;
                if !TABS.contains(&name) {
                    return Err("Onglet absent de la fiche locale.");
                }
                Ok(
                    json!({"loaded":true,"simulated":true,"warnings":[],"ticket":self.ticket(i,revision)?}),
                )
            }
            "workplace.ticket.position" => {
                let pos = super::personal::position(&args["position"])?;
                self.reader.personal.get_mut(&i).ok_or(WRONG)?["readingPosition"] = pos;
                Ok(json!({"saved":true}))
            }
            "workplace.personal.save" => {
                let order = self
                    .reader
                    .personal
                    .values()
                    .filter_map(|v| v["queueOrder"].as_u64())
                    .max()
                    .map_or(0, |v| v + 1);
                let current = self.reader.personal.get_mut(&i).ok_or(WRONG)?;
                *current = super::personal::save(current, args, order)?;
                Ok(current.clone())
            }
            "workplace.ticket.search" => {
                let sections = self.sections(i)?;
                let query = text(args, "search", 500)?;
                Ok(Value::Array(treatment::search(&sections,query,200).into_iter().map(|hit|json!({"section":hit.data.name,"index":hit.row,"key":TABS[hit.section],"text":hit.text()})).collect()))
            }
            _ => {
                let n = index(args, "sectionIndex")?;
                let sections = self.sections(i)?;
                let s = sections.get(n).ok_or("Rubrique inconnue.")?;
                if op == "workplace.ticket.cell" {
                    if args["readAt"] != self.stamp(i) {
                        return Err(OLD);
                    }
                    let col = index(args, "columnIndex")?;
                    let raw = s
                        .rows
                        .get(index(args, "rowIndex")?)
                        .and_then(|row| row.get(col))
                        .ok_or(BAD)?;
                    return Ok(json!({"text":raw,"header":s.headers[col],"section":s.name}));
                }
                if op != "workplace.ticket.section" {
                    return Err(BAD);
                }
                section_page(s, n, args, &self.stamp(i))
            }
        }
    }
}
fn section_page(s: &Section, n: usize, args: &Value, stamp: &str) -> Local<Value> {
    let search = text(args, "search", 500)?;
    let filter = treatment::Filter {
        kind: text(args, "type", 100)?,
        author: text(args, "author", 200)?,
        from: date(args, "from")?,
        to: date(args, "to")?,
    };
    if matches!((filter.from,filter.to),(Some(a),Some(b)) if a>b) {
        return Err("La fin du filtre précède son début.");
    }
    let size = if args.get("pageSize").is_some() {
        index(args, "pageSize")?
    } else {
        50
    };
    let mut page = if args.get("page").is_some() {
        index(args, "page")?
    } else {
        0
    };
    if !(1..=100).contains(&size) || page > 100000 {
        return Err(BAD);
    }
    let selection = treatment::select(std::slice::from_ref(s), filter);
    let mut matches = Vec::new();
    let mut types = Vec::new();
    for (i, r) in s.rows.iter().enumerate() {
        if n == 1 {
            if !types.contains(&&r[0]) {
                types.push(&r[0]);
            }
            if !selection
                .rows
                .iter()
                .any(|&v| std::ptr::eq(v, r.as_slice()))
            {
                continue;
            }
        }
        if !search.is_empty() && !r.iter().any(|v| treatment::contains(v, search)) {
            continue;
        }
        if args["focusRowIndex"] == i {
            page = matches.len() / size
        }
        let at = if n == 1 {
            Some(time(&r[1])?.format("%Y-%m-%dT%H:%M:%S").to_string())
        } else {
            None
        };
        matches.push(json!({"index":i,"values":r,"occurredAt":at,"truncatedColumns":[],"changed":false,"withheld":""}));
    }
    let count = matches.len();
    let rows = matches
        .into_iter()
        .skip(page * size)
        .take(size)
        .collect::<Vec<_>>();
    Ok(
        json!({"key":TABS[n],"sectionIndex":n,"readAt":stamp,"name":s.name,"kind":s.kind,"headers":s.headers,"total":count,"rows":rows,"page":page,"pageSize":size,"types":types,"complete":true,"warnings":[],"unreadableDates":selection.unreadable}),
    )
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn queue_is_atomic_preserves_tabs_and_renumbers_after_moving() {
        let mut d = Demo::open(Value::Null).unwrap();
        let add = "workplace.queue.add";
        let mv = "workplace.queue.move";
        for rows in [json!([2, 60]), json!([]), json!(vec![1; 501])] {
            assert!(
                d.ticket_op(add, &json!({"revision":3,"rows":rows}), 3)
                    .is_err()
            );
            assert!(d.reader.personal.is_empty());
        }
        let a = json!({"revision":3,"rows":[2,1,2,0]});
        assert!(d.ticket_op(add, &a, 4).is_err());
        assert_eq!(d.ticket_op(add, &a, 3).unwrap()["added"], 3);
        assert_eq!(d.ticket_op(add, &a, 3).unwrap()["added"], 0);
        assert!(d.reader.opened.is_empty());
        assert_eq!(d.reader.personal[&2]["queueOrder"], 0);
        let args = json!({"ticketKey":d.key(1),"direction":-1});
        for _ in 0..2 {
            d.ticket_op(mv, &args, 3).unwrap();
            assert_eq!(d.reader.personal[&1]["queueOrder"], 0);
            assert_eq!(d.reader.personal[&2]["queueOrder"], 1);
        }
        assert!(
            d.ticket_op(mv, &json!({"ticketKey":d.key(0),"direction":2}), 3)
                .is_err()
        );
    }
    #[test]
    fn exercise_open_state_matches_reference_and_closing_preserves_notes() {
        let fixture: Value =
            serde_json::from_str(include_str!("../../../../../parity/dossiers.json")).unwrap();
        let changes = fixture["changes"].as_array().unwrap();
        let mut demo = Demo::open(Value::Null).unwrap();
        for step in changes {
            let row = step["id"].as_u64().unwrap() - 1;
            let ticket = demo
                .ticket_op(
                    "workplace.ticket.open",
                    &json!({"rowIndex":row,"revision":35}),
                    35,
                )
                .unwrap();
            let state = demo.workplace(35);
            assert_eq!(state["activeTicketKey"], ticket["personal"]["key"]);
            let ids = state["openTickets"]
                .as_array()
                .unwrap()
                .iter()
                .map(|p| p["id"].as_str().unwrap().parse::<u64>().unwrap())
                .collect::<Vec<_>>();
            let expected = step["opened"]
                .as_array()
                .unwrap()
                .iter()
                .map(|k| {
                    changes.iter().find(|s| &s["key"] == k).unwrap()["id"]
                        .as_u64()
                        .unwrap()
                })
                .collect::<Vec<_>>();
            assert_eq!(ids, expected);
        }
        let key = demo.key(13);
        let args = json!({"ticketKey":key});
        demo.ticket_op(
            "workplace.personal.save",
            &json!({"ticketKey":key,"notes":"Texte"}),
            35,
        )
        .unwrap();
        let closed = demo.ticket_op("workplace.ticket.close", &args, 35).unwrap();
        assert_eq!(closed["activeTicketKey"], demo.key(12));
        assert!(
            demo.ticket_op("workplace.personal.remove", &args, 35)
                .is_err()
        );
        assert_eq!(
            demo.ticket_op("workplace.ticket.open", &args, 35).unwrap()["personal"]["notes"],
            "Texte"
        );
        demo.ticket_op(
            "workplace.personal.remove",
            &json!({"ticketKey":key,"confirmed":true}),
            35,
        )
        .unwrap();
        assert!(demo.ticket_op("workplace.ticket.open", &args, 35).is_err());
    }
}
