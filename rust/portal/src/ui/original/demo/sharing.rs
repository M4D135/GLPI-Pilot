//! Team operations for an isolated exercise. Nothing here publishes to a server.
use super::{
    BAD, Demo, Local, Value, json,
    library::{field, page},
    team,
};
pub(in super::super) const OPS: &[&str] = &[
    "workspace.list",
    "workspace.get",
    "workspace.save",
    "workspace.remove",
    "workspace.publishStatistics",
    "sharing.business.status",
    "workspace.publishPersonalNote",
    "workspace.operation.preview",
    "workspace.operation.apply",
];
const VERSION: &str =
    "Relisez la contribution avant de la modifier : sa version locale est nécessaire.";
fn version(args: &Value) -> Local<u64> {
    args["expectedRevision"].as_u64().ok_or(VERSION)
}
impl Demo {
    pub(in super::super) fn published(&self) -> bool {
        self.space
            .list("personal-note", "", "", 0, 1)
            .is_ok_and(|v| v["total"] == 1)
    }

    pub(in super::super) fn team_export(&self) -> Local<Vec<u8>> {
        self.space.export()
    }
    pub(super) fn share(&mut self, op: &str, args: &Value) -> Local<Value> {
        match op {
            "workspace.list" => {
                let (skip, take) = page(args, 50)?;
                self.space.list(
                    field(args, "kind", 30)?,
                    field(args, "ticketKey", 200)?,
                    field(args, "text", 2000)?,
                    skip,
                    take,
                )
            }
            "workspace.get" => Ok(json!(self.space.get(field(args, "id", 80)?)?)),
            "workspace.remove" => Ok(json!(
                self.space.remove(field(args, "id", 80)?, version(args)?)?
            )),
            "workspace.save" => {
                let v = &args["item"];
                if !v.is_object() {
                    return Err("Contribution manquante.");
                }
                let id = field(v, "id", 80)?;
                let kind = if v.get("kind").is_none() {
                    "note"
                } else {
                    field(v, "kind", 30)?
                };
                if !matches!(kind, "note" | "comment" | "knowledge" | "assignment") {
                    return Err(
                        "Utilisez la publication dédiée pour partager une configuration ou des statistiques.",
                    );
                }
                let ticket = field(v, "ticketKey", 200)?;
                if !ticket.is_empty()
                    && !(0..self.table.rows().len()).any(|i| self.key(i) == ticket)
                {
                    return Err("Le ticket lié doit être présent dans la bibliothèque locale.");
                }
                let title = field(v, "title", 300)?.trim();
                if title.is_empty() {
                    return Err("Le titre de la contribution est obligatoire.");
                }
                let mut x = team::Item::new(kind, title, "", ticket, "")?;
                let expected = if id.is_empty() {
                    args["expectedRevision"].as_u64()
                } else {
                    self.space.get(id)?;
                    x.id = id.into();
                    Some(version(args)?)
                };
                x.body = field(v, "body", 200000)?.into();
                x.assignee = field(v, "assignee", 200)?.into();
                x.status = if v.get("status").is_none() {
                    "draft".into()
                } else {
                    field(v, "status", 30)?.into()
                };
                x.author = "Simulation".into();
                Ok(json!(self.space.save(x, expected)?))
            }
            "workspace.publishStatistics" => self.publish_statistics(args),
            "sharing.business.status" => Ok(
                json!({"enabled":false,"documents":0,"conflicts":[],"moreConflicts":false,
       "warnings":["Simulation locale. Les contributions de cette session restent en mémoire, sans échange entre postes."]}),
            ),
            _ => Err(BAD),
        }
    }
    fn publish_statistics(&mut self, args: &Value) -> Local<Value> {
        let title = if args.get("title").is_some() {
            field(args, "title", 300)?
        } else {
            "Statistiques du relevé"
        };
        let data = self.table.rows();
        let count = data.len();
        let resolved = data
            .iter()
            .filter(|r| matches!(r[2].as_str(), "Résolu" | "Clos"))
            .count();
        let unassigned = data
            .iter()
            .filter(|r| !matches!(r[2].as_str(), "Résolu" | "Clos") && r[7].is_empty())
            .count();
        let date = self.opened.format("%Y-%m-%dT%H:%M:%S").to_string();
        let mut body = format!(
            "Statistiques du relevé\r\n\r\nObservation : {date}\r\nPérimètre : simulation\r\nLignes : {count} · état complet confirmé : oui\r\n\r\n"
        );
        let metrics: Vec<_> = [
            ("active", "Tickets actifs", count - resolved),
            ("resolved", "Résolus ou clos", resolved),
            ("unassigned", "Actifs sans technicien", unassigned),
        ]
        .into_iter()
        .map(|(key, label, value)| {
            body.push_str(&format!("{label} : {value} tickets\r\n"));
            json!({"key":key,"label":label,"value":value,"unit":"tickets","sample":count})
        })
        .collect();
        let mut totals = std::collections::BTreeMap::new();
        for row in data {
            *totals.entry(&row[2]).or_insert(0usize) += 1;
        }
        let buckets:Vec<_>=totals.into_iter().map(|(label,n)|json!({"label":label,"count":n,"value":n,"unit":"tickets","sample":count,"isAggregate":false})).collect();
        let payload = json!({"schema":"glpi-pilot.team-statistics","format":1,"calculatedAt":team::stamp(),"extractedAt":date,
    "source":"https://simulation.glpi-pilot.invalid/","scope":"simulation","rowCount":count,"expectedTotal":count,"complete":true,
    "metrics":metrics,"distributions":[{"key":"status","title":"Statut","available":true,"denominator":count,"buckets":buckets}]});
        let x = team::Item::publication("statistics", title, &body, "", &payload)?;
        Ok(json!(self.space.save(x, None)?))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn scoped_edit_requires_revision_and_disallows_impersonation() {
        let mut d = Demo::open(Value::Null).unwrap();
        let foreign = Demo::open(Value::Null).unwrap().key(3);
        let mut v = json!({"item":{"kind":"assignment","author":"Autre","title":"Relire","ticketKey":foreign,"body":" essai ","payload":{"extra":"refus"}}});
        assert!(d.share("workspace.save", &v).is_err());
        v["item"]["ticketKey"] = json!(d.key(3));
        let saved = d.share("workspace.save", &v).unwrap();
        assert_eq!(saved["author"], "Simulation");
        assert_eq!(saved["body"], " essai ");
        assert!(saved["payload"].is_null());
        v["item"]["id"] = saved["id"].clone();
        assert_eq!(d.share("workspace.save", &v).unwrap_err(), VERSION);
        v["expectedRevision"] = json!(1);
        v["item"]["status"] = json!("done");
        let updated = d.share("workspace.save", &v).unwrap();
        assert_eq!(updated["revision"], 2);
        assert!(d.share("workspace.save", &v).is_err());
        let id = json!({"id":saved["id"],"expectedRevision":2});
        assert_eq!(d.share("workspace.get", &id).unwrap(), updated);
        d.share("workspace.remove", &id).unwrap();
        assert!(d.share("workspace.get", &id).is_err());
        assert_eq!(d.share("workspace.list", &json!({})).unwrap()["total"], 0);
        assert_eq!(
            String::from_utf8(d.team_export().unwrap())
                .unwrap()
                .lines()
                .count(),
            1
        );
    }
    #[test]
    fn statistics_are_public_aggregates_only() {
        let mut d = Demo::open(Value::Null).unwrap();
        d.reader
            .personal
            .insert(3, json!({"notes":"seulement-local"}));
        let stat = d.share("workspace.publishStatistics", &json!({})).unwrap();
        assert_eq!(stat["payload"]["metrics"][0]["value"], 40);
        assert_eq!(stat["payload"]["metrics"][1]["value"], 20);
        assert!(!stat.to_string().contains("seulement-local"));
        assert!(!stat.to_string().contains(&d.table.rows()[3][1]));
        assert!(
            d.share("workspace.save", &json!({"item":stat,"expectedRevision":1}))
                .is_err()
        );
    }
}
