//! Routing and weather are configured here. Only the dedicated, explicitly
//! confirmed tour operations may send coordinates to a provider.
use super::*;
use crate::workspace::{Store, providers::Settings};
impl Book {
    pub(super) fn services(
        &mut self,
        role: Role,
        store: Option<&Store>,
        op: &str,
        a: &Value,
        guard: impl Fn() -> Local<()>,
    ) -> Local<Value> {
        if role == Role::User {
            return Err(personal::DENIED);
        }
        guard()?;
        let previous = match store {
            Some(db) => db.providers(role)?,
            None => self.exercise_providers.clone().unwrap_or_default(),
        };
        match op {
            "terrain.services.get" => {
                guard()?;
                Ok(previous.view())
            }
            "terrain.services.save" => {
                let next = Settings::original(&a["settings"])?;
                let answer = next.view();
                if let Some(db) = store {
                    db.save_checked_providers(role, &previous, &next, guard)?;
                } else {
                    guard()?;
                    self.exercise_providers = Some(next)
                }
                Ok(answer)
            }
            _ => Err(UNAVAILABLE),
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn tourservices_640_replays_25_requests_and_reopens_private_storage_without_contacting_providers()
     {
        let data: Value = serde_json::from_str(include_str!(
            "../../../../../../parity/tourservices-session.json"
        ))
        .unwrap();
        let calls = data["calls"].as_array().unwrap();
        let temp = std::env::temp_dir().join(format!("glpi-services-{}", team::guid().unwrap()));
        std::fs::create_dir(&temp).unwrap();
        let mut book = Book::default();
        let mut errors = 0;
        for (i, c) in calls.iter().enumerate() {
            let role = match s(c, "role") {
                "admin" => Role::Admin,
                "tech" => Role::Tech,
                _ => Role::User,
            };
            let op = format!("terrain.services.{}", s(c, "name"));
            let db = Store::open(&temp, "https://services.invalid/", Role::Tech).unwrap();
            let reply = book.services(role, Some(&db), &op, &c["input"], || Ok(()));
            assert_eq!(
                reply.as_ref().err().copied().unwrap_or(""),
                c["error"],
                "case {i}"
            );
            errors += usize::from(reply.is_err());
            assert_eq!(reply.unwrap_or(Value::Null), c["result"], "case {i}");
            drop(db);
            let saved = Store::open(&temp, "https://services.invalid/", Role::Tech)
                .unwrap()
                .providers(Role::Tech)
                .unwrap();
            assert_eq!(saved.view(), c["active"], "case {i}");
        }
        assert_eq!((calls.len(), errors), (25, 17));
        let db = Store::open(&temp, "https://services.invalid/", Role::Tech).unwrap();
        let custom = json!({"settings":{"routingProfile":"cargo"}});
        let checks = std::cell::Cell::new(0);
        let aborted = book.services(
            Role::Tech,
            Some(&db),
            "terrain.services.save",
            &custom,
            || {
                checks.set(checks.get() + 1);
                if checks.get() == 3 {
                    Err(PROFILE)
                } else {
                    Ok(())
                }
            },
        );
        assert_eq!(aborted, Err(PROFILE));
        book.services(Role::Admin, None, "terrain.services.save", &custom, || {
            Ok(())
        })
        .unwrap();
        assert_eq!(db.providers(Role::Admin).unwrap(), Settings::default());
        drop(db);
        std::fs::remove_dir_all(&temp).unwrap();
    }
}
