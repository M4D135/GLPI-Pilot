//! In-memory calendar links only. Never resolve a demonstration ID on the portal.
use super::{BAD, BTreeSet, Demo, Local, Value, json};
use glpi_pilot::ticket::treatment::contains;

fn number(args: &Value, k: &str, default: usize, max: usize) -> Local<usize> {
    let Some(raw) = args.get(k) else {
        return Ok(default);
    };
    usize::try_from(raw.as_u64().ok_or(BAD)?)
        .ok()
        .filter(|n| *n <= max)
        .ok_or(BAD)
}
fn ids(raw: &Value, n: usize, limit: usize) -> Local<BTreeSet<usize>> {
    let rows = raw.as_array().filter(|a| a.len() <= limit).ok_or(BAD)?;
    rows.iter()
        .map(|r| {
            usize::try_from(r.as_u64().ok_or(BAD)?)
                .ok()
                .filter(|i| *i < n)
                .ok_or("Une ligne sélectionnée n’existe plus dans le relevé.")
        })
        .collect()
}
fn text<'a>(args: &'a Value, k: &str) -> Local<&'a str> {
    args.get(k).map_or(Ok(""), |v| {
        v.as_str()
            .filter(|s| s.encode_utf16().count() <= 300)
            .map(str::trim)
            .ok_or(BAD)
    })
}
pub(super) fn technicians<'a>(args: &'a Value, identity: &'a str) -> Local<Vec<&'a str>> {
    if args
        .get("teams")
        .is_some_and(|v| v.as_array().is_none_or(|a| !a.is_empty()))
    {
        return Err("Le filtre par équipe du planning est indisponible en démonstration.");
    }
    let scope = args.get("scope").map_or(Some("all"), Value::as_str);
    if !matches!(scope, Some("mine" | "all")) {
        return Err("Périmètre du calendrier inconnu.");
    }
    if args
        .get("mine")
        .is_some_and(|m| m != (scope == Some("mine")))
    {
        return Err(BAD);
    }
    if scope == Some("mine") {
        return Ok(vec![identity]);
    }
    let Some(keys) = args.get("technicians") else {
        return Ok(vec![]);
    };
    keys.as_array()
        .filter(|a| a.len() <= 200)
        .ok_or(BAD)?
        .iter()
        .map(|v| {
            v.as_str()
                .filter(|s| !s.is_empty() && s.len() <= 400)
                .ok_or(BAD)
        })
        .collect()
}
impl Demo {
    pub(in crate::ui::original) fn calendar_search(
        &mut self,
        args: &Value,
        session: &Value,
        settings: &Value,
        rev: u64,
    ) -> Local<Option<BTreeSet<usize>>> {
        let Some(mut q) = args.get("ticketSearch").cloned() else {
            return Ok(None);
        };
        if !q.is_object() || q["revision"] != rev {
            return Err("La révision du relevé a changé.");
        }
        q["limit"] = json!(500);
        q["offset"] = json!(0);
        let list = self.read("records.list", &q, session, settings, rev)?;
        let rows = list["rows"]
            .as_array()
            .ok_or(BAD)?
            .iter()
            .map(|r| usize::try_from(r["index"].as_u64().ok_or(BAD)?).map_err(|_| BAD))
            .collect::<Local<BTreeSet<_>>>()?;
        let Some(sel) = q.get("selectedRows") else {
            return Ok(Some(rows));
        };
        let subset = ids(sel, self.table.rows().len(), 1_000_000)?;
        if !subset.is_subset(&rows) {
            return Err("La sélection ne correspond plus à la recherche. Revenez à la liste.");
        }
        Ok(Some(subset))
    }
    pub(super) fn calendar_ticket(&self, i: usize) -> Value {
        let row = &self.table.rows()[i];
        let people = if row[7].is_empty() {
            Vec::new()
        } else {
            vec![row[7].to_uppercase()]
        };
        json!({"key":self.key(i),"rowIndex":i,"installation":"simulation.glpi-pilot.invalid","id":row[0],"url":format!("https://simulation.glpi-pilot.invalid/front/ticket.form.php?id={}",row[0]),
   "title":row[1],"status":row[2],"type":row[13],"active":!matches!(row[2].as_str(),"Résolu"|"Clos"),"location":row[19],"address":"","siteId":"","due":row[21],"participantKeys":people,"teamKeys":[]})
    }
    pub(super) fn calendar_tickets(
        &self,
        args: &Value,
        search: Option<&BTreeSet<usize>>,
        revision: u64,
    ) -> Local<Value> {
        if args.get("revision").is_some_and(|v| v != revision) {
            return Err("La révision du relevé a changé.");
        }
        let n = self.table.rows().len();
        let mut chosen = args.get("indices").map(|v| ids(v, n, 2000)).transpose()?;
        if args.get("rowIndex").is_some() {
            chosen
                .get_or_insert_with(BTreeSet::new)
                .insert(number(args, "rowIndex", 0, n - 1)?);
        }
        let unplanned = args
            .get("unplanned")
            .map_or(Some(false), Value::as_bool)
            .ok_or(BAD)?;
        let people = technicians(args, &self.people.identity)?;
        let key = text(args, "ticketKey")?;
        let needle = text(args, "search")?;
        let offset = number(args, "offset", 0, 1_000_000)?;
        let limit = number(
            args,
            "limit",
            chosen
                .as_ref()
                .map(BTreeSet::len)
                .filter(|n| *n > 0)
                .unwrap_or(50),
            2000,
        )?;
        if limit == 0 {
            return Err(BAD);
        }
        let planned = if unplanned {
            self.planned_rows()?
        } else {
            BTreeSet::new()
        };
        let mut rows = Vec::new();
        for (i, r) in self.table.rows().iter().enumerate() {
            if search.is_some_and(|s| !s.contains(&i))
                || chosen.as_ref().is_some_and(|s| !s.contains(&i))
                || !key.is_empty() && self.key(i) != key
            {
                continue;
            }
            if unplanned && (matches!(r[2].as_str(), "Résolu" | "Clos") || planned.contains(&i)) {
                continue;
            }
            let name = r[7].to_uppercase();
            let who = if name.is_empty() {
                "@unassigned"
            } else {
                name.as_str()
            };
            if !people.is_empty() && !people.contains(&who) {
                continue;
            }
            if !needle.is_empty() && !contains(&format!("{} {} {}", r[0], r[1], r[19]), needle) {
                continue;
            }
            rows.push(self.calendar_ticket(i));
        }
        let total = rows.len();
        let page = rows
            .into_iter()
            .skip(offset)
            .take(limit)
            .collect::<Vec<_>>();
        Ok(
            json!({"tickets":page,"rows":page,"total":total,"offset":offset,"limit":limit,"revision":revision,"sourceRevision":revision}),
        )
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn ticket_search_is_scoped_to_the_current_list_and_exercise() {
        let mut d = Demo::open(Value::Null).unwrap();
        let session = d.describe(json!({"revision":4}));
        let select = |selected: Value| json!({"ticketSearch":{"revision":4,"search":"indisponible","selectedRows":selected}});
        assert!(
            d.calendar_search(&select(json!([0])), &session, &Value::Null, 4)
                .is_err()
        );
        assert!(
            d.calendar_search(&select(json!([3])), &session, &Value::Null, 5)
                .is_err()
        );
        let rows = d
            .calendar_search(&select(json!([3])), &session, &Value::Null, 4)
            .unwrap()
            .unwrap();
        let first = d.calendar_tickets(&json!({}), Some(&rows), 4).unwrap();
        assert_eq!(first["total"], 1);
        let key = &first["tickets"][0]["key"];
        assert_eq!(key, &d.key(3));
        let other = Demo::open(Value::Null).unwrap();
        assert_eq!(
            other
                .calendar_tickets(&json!({"ticketKey":key}), None, 5)
                .unwrap()["total"],
            0
        );
        assert_eq!(
            d.calendar_tickets(&json!({"indices":[]}), None, 4).unwrap()["total"],
            0
        );
        assert_eq!(
            d.calendar_tickets(&json!({"unplanned":true,"rowIndex":2}), None, 4)
                .unwrap()["total"],
            0
        );
        assert_eq!(
            d.calendar_tickets(&json!({"scope":"mine"}), None, 4)
                .unwrap()["total"],
            0
        );
        assert!(
            d.calendar_tickets(&json!({"revision":3,"indices":[3]}), None, 4)
                .is_err()
        );
        assert!(
            d.calendar_tickets(&json!({"indices":[60]}), None, 4)
                .is_err()
        );
    }
}
