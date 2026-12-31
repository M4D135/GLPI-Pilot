//! A restored file has no proved GLPI installation. Never look up the
//! journal of the browser profile selected today on behalf of that file.
use super::*;
use glpi_pilot::collection::{
    LibraryCollectionOptions as Options, LibraryCollectionState as State,
};

pub(crate) const READ: &[&str] = &[
    "library.collection.get",
    "library.collection.events",
    "library.collection.status",
    "library.collection.reception",
    "library.collection.settings",
    "library.capture.latest",
    "library.capture.entries",
];

pub(crate) fn without_journal(
    role: Role,
    revision: u64,
    op: &str,
    a: &Value,
    installation: &str,
) -> Result<Value> {
    if role == Role::User {
        return Err(DENIED);
    }
    match op {
        "library.capture.latest" => Ok(Value::Null),
        "library.capture.entries" => {
            Err("Aucun journal associé à l’installation du relevé conservé n’est disponible.")
        }
        "library.collection.status" => Ok(idle()),
        "library.collection.settings" => Err(
            "Ce relevé conservé est consulté hors connexion. Lancez explicitement une nouvelle collecte GLPI pour retrouver les lectures et actions en ligne.",
        ),
        "library.collection.events" => {
            text(a, "runId", 32)?;
            let offset = bound(a, "offset", 0, 0, MAX)?;
            let limit = bound(a, "limit", 50, 1, 100)?;
            Ok(
                json!({"runId":"","total":0,"offset":offset,"limit":limit,"persisted":true,"items":[]}),
            )
        }
        "library.collection.reception" => {
            if a["revision"].as_u64() != Some(revision) {
                return Err(REVISION);
            }
            Ok(json!({"revision":revision,"unavailable":true}))
        }
        "library.collection.get" => {
            let state = State {
                options: Options::new(&crate::library::original::local_id()),
                ..State::default()
            };
            let message = if installation.is_empty() {
                "L’installation GLPI de ce relevé n’est pas identifiée. Aucun bilan d’une autre source n’est affiché ; consultez la bibliothèque pour retrouver les contenus conservés.".to_owned()
            } else {
                format!(
                    "Aucun passage conservé pour l’installation {installation}. Les contenus existants restent consultables dans la bibliothèque."
                )
            };
            Ok(
                json!({"state":state,"report":null,"availability":null,"readiness":null,"installation":installation,
                "activity":idle(),"applicationMustRemainOpen":true,"offlineSavedRun":true,"scope":state.scope,
                "catalog":null,"coverage":null,"inventory":null,"available":false,"message":message,"warnings":[],"teams":[],
                "automaticBlocked":true,"automaticBlockReason":"La consultation du cache ne déclenche aucune collecte ni programmation en ligne."}),
            )
        }
        _ => Err(BAD),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn offlinecollection_matches_58_cached_calls_even_with_another_site_selected() {
        let inputs: Value = serde_json::from_str(include_str!(concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../parity/offlinecollection-session.json"
        )))
        .unwrap();
        let mut count = 0;
        for data in inputs.as_array().unwrap() {
            let installation = match data["mode"].as_str().unwrap() {
                "file" => "",
                "browser" => "https://cache.invalid/desk",
                _ => unreachable!(),
            };
            for step in data["calls"].as_array().unwrap() {
                let op = step["op"].as_str().unwrap();
                assert!(READ.contains(&op));
                let role = Role::parse(step["role"].as_str().unwrap()).unwrap();
                let result = without_journal(
                    role,
                    data["revision"].as_u64().unwrap(),
                    op,
                    &step["input"],
                    installation,
                );
                match result {
                    Err(e) => assert_eq!(e, step["error"], "{op}"),
                    Ok(mut value) => {
                        assert_eq!(step["error"], "");
                        if op == "library.collection.get" {
                            let zone = &mut value["state"]["options"]["timeZone"];
                            assert_eq!(*zone, json!(crate::library::original::local_id()));
                            *zone = json!("local");
                        }
                        if matches!(op, "library.collection.status" | "library.collection.get") {
                            let activity = if op == "library.collection.status" {
                                &mut value
                            } else {
                                &mut value["activity"]
                            };
                            chrono::DateTime::parse_from_rfc3339(
                                activity["updatedAt"].as_str().unwrap(),
                            )
                            .unwrap();
                            activity["updatedAt"] = json!("observed");
                        }
                        assert_eq!(value, step["result"], "{op}");
                    }
                }
                count += 1;
            }
        }
        assert_eq!(count, 58);
    }
}
