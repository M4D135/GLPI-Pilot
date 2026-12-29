//! Identity selection in a temporary exercise, never change the Windows profile.
use super::{
    BAD, Demo, Local, Value, json,
    library::{field, page},
};
use glpi_pilot::context::{plain, technician_display};
pub(in crate::ui::original) const OPS: &[&str] = &[
    "identity.get",
    "identity.set",
    "identity.clear",
    "identity.create",
    "calendar.identity",
];
const STALE: &str =
    "Cette identité n’est plus disponible. Actualisez la liste avant de la choisir.";
impl Demo {
    pub(super) fn resource_label(&self, key: &str) -> Option<&String> {
        self.seed_people
            .get(key)
            .or_else(|| self.people.created.get(key))
    }
    fn catalogue(&self, a: &Value, rev: u64) -> Local<Value> {
        let (skip, take) = page(a, 50)?;
        let query = plain(field(a, "search", 300)?.trim());
        let current = self
            .resource_label(&self.people.identity)
            .map(|name| json!({"key":self.people.identity,"label":name}));
        let mut people = vec![];
        if !a
            .get("currentOnly")
            .map_or(Ok(false), |v| v.as_bool().ok_or(BAD))?
        {
            for (key, name) in self.seed_people.iter().chain(&self.people.created) {
                if !plain(name).contains(&query) && !plain(key).contains(&query) {
                    continue;
                }
                let count = self
                    .table
                    .rows()
                    .iter()
                    .filter(|r| r[7].to_uppercase() == *key)
                    .count();
                people.push(json!({"key":key,"label":name,"fromCalendar":true,"fromSource":count!=0,"ticketCount":(count!=0).then_some(count)}))
            }
            people.sort_by_key(|v| {
                (
                    plain(v["label"].as_str().unwrap_or("")),
                    v["key"].to_string(),
                )
            });
        }
        let total = people.len();
        let selected = people
            .into_iter()
            .skip(skip as usize)
            .take(take as usize)
            .collect::<Vec<_>>();
        Ok(
            json!({"revision":rev,"current":current,"people":selected,"total":total,"offset":skip,"limit":take,"hasSource":true,"message":""}),
        )
    }
    pub(in crate::ui::original) fn identity(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        if op == "identity.get" {
            return self.catalogue(a, rev);
        }
        if (a.get("revision").is_some() || matches!(op, "identity.set" | "identity.create"))
            && a["revision"] != rev
        {
            return Err(STALE);
        }
        let (key, label) = match op {
            "identity.clear" => (String::new(), String::new()),
            "identity.create" => {
                let raw = field(a, "label", 300)?;
                let label = technician_display(raw);
                let key = label.to_uppercase();
                if label.is_empty()
                    || key.encode_utf16().count() > 400
                    || label.contains([',', ';'])
                    || raw.chars().any(|c| {
                        c.is_control()
                            || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')
                    })
                {
                    return Err("Saisissez une seule personne sur une seule ligne.");
                }
                if let Some(name) = self.resource_label(&key) {
                    (key, name.clone())
                } else {
                    if self.seed_people.len() + self.people.created.len() >= 2000 {
                        return Err("Le calendrier accepte au maximum 2 000 ressources.");
                    }
                    self.people.created.insert(key.clone(), label.clone());
                    (key, label)
                }
            }
            "calendar.identity" | "identity.set" => {
                let key = field(a, "key", 400)?;
                let name = self.resource_label(key).ok_or(STALE)?;
                (key.to_owned(), name.clone())
            }
            _ => return Err(BAD),
        };
        self.people.identity.clone_from(&key);
        self.selection = None;
        if op == "calendar.identity" {
            return Ok(json!({"personalTechnician":key,"label":label}));
        }
        Ok(json!({"revision":rev,"key":key,"label":label}))
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_identity_catalog_pagination_personal_scope_and_clear() {
        let mut d = Demo::at(Value::Null, super::super::time("01/03/2024 16:00").unwrap()).unwrap();
        let page = d
            .identity(
                "identity.get",
                &json!({"search":"exemple","limit":2,"offset":1}),
                8,
            )
            .unwrap();
        assert_eq!(page["total"], 6);
        assert_eq!(page["people"].as_array().unwrap().len(), 2);
        let choose = json!({"revision":8,"key":"ALEX EXEMPLE"});
        assert!(d.identity("identity.set", &choose, 9).is_err());
        d.identity("identity.set", &choose, 8).unwrap();
        let t = d
            .calendar_tickets(&json!({"scope":"mine"}), None, 8)
            .unwrap();
        assert_eq!(t["total"], 10);
        for bad in ["", "  ", "A;B", "A\nB"] {
            assert!(
                d.identity("identity.create", &json!({"revision":8,"label":bad}), 8)
                    .is_err()
            );
        }
        let made = d
            .identity(
                "identity.create",
                &json!({"revision":8,"label":" Zoë   Exemple "}),
                8,
            )
            .unwrap();
        assert_eq!(made["label"], "Zoë Exemple");
        let dup = d
            .identity(
                "identity.create",
                &json!({"revision":8,"label":"zoe\u{308} exemple"}),
                8,
            )
            .unwrap();
        assert_eq!(made, dup);
        assert_eq!(
            d.identity("identity.get", &json!({"currentOnly":true}), 8)
                .unwrap()["current"]["key"],
            made["key"]
        );
        d.identity("identity.clear", &json!({"revision":8}), 8)
            .unwrap();
        let after = d
            .identity("identity.get", &json!({"search":"zoe"}), 8)
            .unwrap();
        assert_eq!(after["total"], 1);
        assert!(after["current"].is_null());
        assert_eq!(
            d.identity("calendar.identity", &made, 8).unwrap()["personalTechnician"],
            made["key"]
        );
    }
}
