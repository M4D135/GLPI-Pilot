//! The workplace shares the dashboard's observed business profile. Never
//! use the empty dashboard profile when a real table is already loaded.
use super::*;

pub(super) fn choices(
    role: Role,
    file: Option<&LocalFileState>,
    session: &Value,
    settings: &Value,
    revision: u64,
) -> Local<Value> {
    if role == Role::User {
        return Err(personal::DENIED);
    }
    let (people, _) = catalogue(&Roster::default(), file, false);
    let mut techs = people.into_iter().collect::<Vec<_>>();
    techs.sort_by(|(ka, a), (kb, b)| {
        demo::vues::by_text(&a.label, &b.label).then_with(|| ka.cmp(kb))
    });
    let technicians = techs
        .into_iter()
        .map(|(key, p)| json!({"key":key,"name":p.label}))
        .collect::<Vec<_>>();
    let current = file.map_or_else(
        || {
            settings["dashboard"]["personalTechnician"]
                .as_str()
                .unwrap_or_default()
        },
        |f| f.calendar_person(settings),
    );
    let source = file.map(|f| f.workload_source(session)).transpose()?;
    let profile = demo::tableaux::weather::bootstrap(
        file.map_or(settings, |f| f.settings(settings)),
        revision,
        source.as_ref(),
    )?;
    Ok(json!({"profile":profile,"personalTechnician":key(current),"technicians":technicians}))
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn scope_640_replays_five_profiles_with_role_changes_and_exact_order() {
        let cases: Value = serde_json::from_str(
            include_str!("../../../../../../parity/scopechoices-session.json")
                .trim_start_matches('\u{feff}'),
        )
        .unwrap();
        let mut calls = 0;
        for c in cases.as_array().unwrap() {
            let mut s = c["settings"].clone();
            s["dashboard"]["personalTechnician"] = c["personalTechnician"].clone();
            let mut f = LocalFileState::new(
                "Fictif".into(),
                List::from_snapshot(
                    serde_json::from_value(c["headers"].clone()).unwrap(),
                    serde_json::from_value(c["rows"].clone()).unwrap(),
                )
                .unwrap(),
                false,
            );
            f.mapping =
                demo::correspondance::State::restored(&json!({"columnMappings":c["mappings"]}))
                    .unwrap();
            let file = (c["mode"] != "noSource").then_some(&f);
            for call in c["calls"].as_array().unwrap() {
                let role = Role::parse(call["role"].as_str().unwrap()).unwrap();
                let answer = choices(
                    role,
                    file,
                    &Value::Null,
                    &s,
                    call["revision"].as_u64().unwrap(),
                );
                assert_eq!(
                    answer.as_ref().err().copied().unwrap_or_default(),
                    call["error"],
                    "{}",
                    c["mode"]
                );
                if let Ok(result) = answer {
                    assert_eq!(
                        result["technicians"], call["result"]["technicians"],
                        "{}",
                        c["mode"]
                    );
                    assert_eq!(result, call["result"], "{}", c["mode"]);
                }
                calls += 1;
            }
        }
        assert_eq!(calls, 15);
    }
}
