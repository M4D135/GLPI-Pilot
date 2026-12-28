use chrono::NaiveDate;
use serde_json::{Map, Value, json};

pub(super) const OPS: &[&str] = &[
    "cache.state",
    "workplace.overview",
    "workplace.overview.rows",
    "calendar.summary",
    "workplace.day.get",
    "alerts.get",
    "alerts.measures",
    "alerts.rows",
    "dashboard.business.bootstrap",
    "dashboard.selection.get",
];

pub(super) fn session(revision: u64) -> serde_json::Value {
    json!({
        "profile": null,
        "revision": revision,
        "installation": "",
        "account": "",
        "administration": false,
        "loaded": false,
        "title": "Aucun relevé chargé",
        "rows": 0,
        "columns": 0,
        "complete": false,
        "date": null,
        "historical": false,
        "demo": false,
        "demoSimulation": false,
        "testMode": false,
        "testFileName": "",
        "testCanRestore": false,
        "simulation": false,
        "fileSource": false,
        "browserChannels": [],
        "cachedSource": false,
        "cachedSavedAt": null,
        "cachedRecovered": false,
        "cacheError": "",
        "fileName": "",
        "fileReadComplete": false,
        "fileSourceRows": null,
        "fileMissingFormulaValues": 0,
        "fileCanRestore": false,
        "capabilities": {
            "ticketDetails": false,
            "ticketDetailsReason": "Aucun relevé chargé.",
            "automaticCollection": false
        },
        "testSourceRows": null,
        "testFileReadComplete": false,
        "testMissingFormulaValues": 0,
        "status": "Aucun relevé chargé.",
        "warnings": [],
        "source": "",
        "provenance": null,
        "quality": null,
        "expectedTotal": null
    })
}

pub(super) fn read(
    op: &str,
    args: &serde_json::Value,
    settings: &serde_json::Value,
    revision: u64,
) -> Result<serde_json::Value, &'static str> {
    let Some(args) = args.as_object() else {
        return Err("Les paramètres de l’opération doivent être un objet.");
    };
    match op {
        "cache.state" => Ok(cache_state()),
        "workplace.overview" => overview(args, settings, revision),
        "workplace.overview.rows" => overview_rows(args),
        "calendar.summary" => calendar_summary(args, settings, revision),
        "workplace.day.get" => day_get(args, settings, revision),
        "alerts.get" => Ok(alerts_get(revision)),
        "alerts.measures" => Ok(json!([])),
        "alerts.rows" => alerts_rows(args),
        "dashboard.business.bootstrap" => Ok(bootstrap(revision)),
        "dashboard.selection.get" => dashboard_selection(args, settings),
        _ => Err("Opération inconnue."),
    }
}

fn cache_state() -> Value {
    json!({
        "available": false,
        "error": "",
        "fileName": "",
        "title": "",
        "sourceKind": "",
        "rows": 0,
        "extractedAt": null,
        "savedAt": null,
        "complete": false,
        "recovered": false
    })
}

fn overview(
    args: &Map<String, Value>,
    settings: &Value,
    revision: u64,
) -> Result<Value, &'static str> {
    let _ = string_list(args, "focusKeys")?;
    let _ = string_list(args, "technicianKeys")?;
    if let Some(focus) = optional_string(args, "focusKey", 1200)?
        && !focus.is_empty()
        && focus.trim().is_empty()
    {
        return Err(
            "Un groupe sélectionné n’est plus dans le relevé. Actualisez le choix du périmètre.",
        );
    }
    let mine = optional_bool(args, "mine")?.unwrap_or(false);
    let personal = personal_technician(settings);
    if mine && personal.is_empty() {
        return Err("Sélectionner une identité pour filtrer les tickets attribués.");
    }
    Ok(json!({
        "hasSource": false,
        "revision": revision,
        "personalTechnician": personal,
        "metrics": [],
        "priority": [],
        "people": [],
        "total": 0,
        "sourceTotal": 0,
        "grain": "",
        "extractedAt": null,
        "assignmentAvailable": false,
        "rosterNote": "",
        "warnings": []
    }))
}

fn overview_rows(args: &Map<String, Value>) -> Result<Value, &'static str> {
    let _ = required_string(args, "token", 64)?;
    let key = required_string(args, "key", 30)?;
    if !matches!(
        key.as_str(),
        "active" | "high" | "overdue" | "stale" | "old" | "pending" | "unassigned"
    ) {
        return Err("Indicateur inconnu.");
    }
    Err("Le périmètre a changé. Actualisez les priorités avant d’ouvrir leurs tickets.")
}

fn calendar_summary(
    args: &Map<String, Value>,
    settings: &Value,
    revision: u64,
) -> Result<Value, &'static str> {
    let from = parse_date(&required_string(args, "from", 10)?)?;
    let to = parse_date(&required_string(args, "to", 10)?)?;
    if to < from {
        return Err("La fin du calendrier doit être après ou égale au début.");
    }
    if (to - from).num_days() > 366 {
        return Err("Plage de calendrier trop large.");
    }
    let scope = optional_string(args, "scope", 10)?.unwrap_or_else(|| "all".to_owned());
    if scope != "all" && scope != "mine" {
        return Err("Périmètre du calendrier inconnu.");
    }
    let identity_required = scope == "mine" && personal_technician(settings).is_empty();
    Ok(json!({
        "revision": revision,
        "from": args.get("from").and_then(Value::as_str).unwrap_or(""),
        "to": args.get("to").and_then(Value::as_str).unwrap_or(""),
        "scope": scope,
        "identityRequired": identity_required,
        "upcoming": [],
        "issues": [],
        "summary": {"interventions": 0}
    }))
}

fn day_get(
    args: &Map<String, Value>,
    settings: &Value,
    revision: u64,
) -> Result<Value, &'static str> {
    let page = optional_u64(args, "page")?.unwrap_or(0);
    if page > 10_000 {
        return Err("Valeur numérique hors limites.");
    }
    let page_size = optional_u64(args, "pageSize")?.unwrap_or(8);
    if page_size == 0 || page_size > 50 {
        return Err("Valeur numérique hors limites.");
    }
    let search = optional_string(args, "search", 300)?.unwrap_or_default();
    let scope = match args.get("scope") {
        None | Some(Value::Null) => 0,
        Some(value) => {
            let scope = value.as_i64().ok_or("Périmètre invalide.")?;
            if !(0..=6).contains(&scope) {
                return Err("Périmètre invalide.");
            }
            scope
        }
    };
    Ok(json!({
        "revision": revision,
        "hasSource": false,
        "page": page,
        "pageSize": page_size,
        "search": search,
        "scope": scope,
        "rows": [],
        "total": 0,
        "personalName": "",
        "personalTechnician": personal_technician(settings),
        "sourceDate": null,
        "complete": false,
        "templates": {},
        "desktopReminders": false,
        "briefing": {"summary": "", "lines": []}
    }))
}

fn alerts_get(revision: u64) -> Value {
    json!({
        "revision": revision,
        "incidents": [],
        "health": [],
        "notices": [],
        "rules": []
    })
}

fn alerts_rows(args: &Map<String, Value>) -> Result<Value, &'static str> {
    let _ = required_string(args, "id", 64)?;
    Err("Alerte introuvable.")
}

fn dashboard_selection(args: &Map<String, Value>, settings: &Value) -> Result<Value, &'static str> {
    const MISSING: &str = "Tableau de bord introuvable.";
    let dashboard = &settings["dashboard"];
    let personal = optional_bool(args, "personal")?.unwrap_or_default();
    let business = optional_string(args, "businessView", 40)?.unwrap_or_default();
    let requested = optional_string(args, "boardId", 96)?.unwrap_or_default();
    let (active, boards) = match business.as_str() {
        "workspace" => (
            "business-workspace",
            &dashboard["business"]["boardOverrides"],
        ),
        "" => {
            let layout = &dashboard[if personal { "personalLayout" } else { "layout" }];
            (
                layout["activeBoardId"].as_str().unwrap_or_default(),
                &layout["boards"],
            )
        }
        _ => return Err("Rubrique de pilotage inconnue."),
    };
    let id = if requested.is_empty() {
        active
    } else {
        &requested
    };
    if id.is_empty() || business == "workspace" && id != active {
        return Err(MISSING);
    }
    let board = boards
        .as_array()
        .into_iter()
        .flatten()
        .find(|b| b["id"] == id);
    if board.is_none() && business.is_empty() {
        return Err(MISSING);
    }
    let selected = board.map(|b| &b["savedSelection"]).unwrap_or(&Value::Null);
    if !selected.is_null() && !selected.is_object() {
        return Err("Sélection enregistrée invalide.");
    }
    Ok(json!({"boardId":id,"selection":selected}))
}

fn bootstrap(revision: u64) -> Value {
    json!({
        "revision": revision,
        "hasSource": false,
        "business": {"weatherRules": []},
        "groups": [],
        "categories": [],
        "focus": [],
        "sites": [],
        "cities": [],
        "fingerprint": "",
        "configured": false,
        "savedSelection": null,
        "usingWeatherDefaults": true,
        "weatherThresholdPresets": [],
        "views": [],
        "emptyWeather": null
    })
}

fn personal_technician(settings: &Value) -> String {
    settings
        .get("dashboard")
        .and_then(|dashboard| dashboard.get("personalTechnician"))
        .and_then(Value::as_str)
        .unwrap_or("")
        .to_owned()
}

fn required_string(
    args: &Map<String, Value>,
    name: &str,
    max: usize,
) -> Result<String, &'static str> {
    let text = args
        .get(name)
        .and_then(Value::as_str)
        .ok_or("Champ texte invalide.")?;
    if text.is_empty() || text.encode_utf16().count() > max {
        return Err("Champ texte invalide.");
    }
    Ok(text.to_owned())
}

fn optional_string(
    args: &Map<String, Value>,
    name: &str,
    max: usize,
) -> Result<Option<String>, &'static str> {
    match args.get(name) {
        None | Some(Value::Null) => Ok(None),
        Some(value) => {
            let text = value.as_str().ok_or("Champ texte invalide.")?;
            if text.encode_utf16().count() > max {
                return Err("Champ texte invalide.");
            }
            Ok(Some(text.to_owned()))
        }
    }
}

fn optional_bool(args: &Map<String, Value>, name: &str) -> Result<Option<bool>, &'static str> {
    match args.get(name) {
        None | Some(Value::Null) => Ok(None),
        Some(value) => value.as_bool().map(Some).ok_or("Choix invalide."),
    }
}

fn optional_u64(args: &Map<String, Value>, name: &str) -> Result<Option<u64>, &'static str> {
    match args.get(name) {
        None | Some(Value::Null) => Ok(None),
        Some(value) => value
            .as_u64()
            .map(Some)
            .ok_or("Valeur numérique hors limites."),
    }
}

fn string_list(args: &Map<String, Value>, name: &str) -> Result<Vec<String>, &'static str> {
    match args.get(name) {
        None | Some(Value::Null) => Ok(Vec::new()),
        Some(value) => {
            let values = value.as_array().ok_or("Périmètre invalide.")?;
            if values.len() > 64 {
                return Err("Choisissez au maximum 64 équipes ou groupes.");
            }
            values
                .iter()
                .map(|value| {
                    let text = value.as_str().ok_or("Périmètre invalide.")?;
                    if text.is_empty()
                        || text.trim().is_empty()
                        || text.encode_utf16().count() > 1200
                    {
                        return Err("Périmètre invalide.");
                    }
                    Ok(text.to_owned())
                })
                .collect()
        }
    }
}

fn parse_date(text: &str) -> Result<NaiveDate, &'static str> {
    let bytes = text.as_bytes();
    if bytes.len() != 10
        || bytes[4] != b'-'
        || bytes[7] != b'-'
        || !bytes
            .iter()
            .enumerate()
            .all(|(index, byte)| index == 4 || index == 7 || byte.is_ascii_digit())
    {
        return Err("Date invalide.");
    }
    NaiveDate::parse_from_str(text, "%Y-%m-%d").map_err(|_| "Date invalide.")
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn settings() -> Value {
        json!({"dashboard": {"personalTechnician": ""}})
    }

    #[test]
    fn original_restore_selection_is_scoped_to_the_actual_board() {
        let mut s = settings();
        let show = |s: &Value, a: Value| read("dashboard.selection.get", &a, s, 2);
        let args = json!({"businessView":"workspace"});
        assert_eq!(
            show(&s, args.clone()).unwrap(),
            json!({"boardId":"business-workspace","selection":null})
        );
        s["dashboard"]["business"] = json!({"boardOverrides":[{"id":"business-workspace","savedSelection":{"focusKeys":["exemple"]}}]});
        s["dashboard"]["personalLayout"] = json!({"activeBoardId":"moi","boards":[{"id":"moi","savedSelection":{"technicianKey":"ALEX EXEMPLE"}}]});
        assert_eq!(
            show(&s, args).unwrap()["selection"]["focusKeys"][0],
            "exemple"
        );
        assert_eq!(
            show(&s, json!({"personal":true})).unwrap()["selection"]["technicianKey"],
            "ALEX EXEMPLE"
        );
        assert!(show(&s, json!({"boardId":"moi"})).is_err());
        assert!(show(&s, json!({"businessView":"workspace","boardId":"moi"})).is_err());
        assert!(show(&s, json!({"personal":0})).is_err());
    }
    #[test]
    fn ops_are_reads_only() {
        for op in [
            "cache.state",
            "workplace.overview",
            "workplace.overview.rows",
            "calendar.summary",
            "workplace.day.get",
            "alerts.get",
            "alerts.measures",
            "alerts.rows",
            "dashboard.business.bootstrap",
        ] {
            assert!(OPS.contains(&op), "{op}");
        }
        for op in [
            "alerts.evaluate",
            "alerts.acknowledge",
            "alerts.snooze",
            "alerts.resolve",
            "alerts.rules",
            "workplace.preferences.save",
            "workplace.queue.move",
            "workplace.template.save",
            "workplace.template.remove",
            "cache.restore",
            "cache.clear",
            "collect.run",
            "library.tickets.total",
        ] {
            assert!(!OPS.contains(&op), "{op}");
        }
    }

    #[test]
    fn session_is_empty_survey() {
        let value = session(7);
        assert_eq!(value["loaded"], json!(false));
        assert_eq!(value["revision"], json!(7));
        assert_eq!(value["rows"], json!(0));
        assert_eq!(value["title"], json!("Aucun relevé chargé"));
        assert_eq!(value["cachedSource"], json!(false));
        assert_eq!(value["historical"], json!(false));
        assert_eq!(value["capabilities"]["automaticCollection"], json!(false));
        assert_eq!(value["capabilities"]["ticketDetails"], json!(false));
    }

    #[test]
    fn cache_state_has_no_saved_survey() {
        let value = read("cache.state", &json!({}), &settings(), 0).unwrap();
        assert_eq!(value["available"], json!(false));
        assert_eq!(value["rows"], json!(0));
        assert_eq!(value["extractedAt"], json!(null));
        assert_eq!(value["savedAt"], json!(null));
    }

    #[test]
    fn overview_is_empty_without_token() {
        let value = read(
            "workplace.overview",
            &json!({"focusKeys": [], "technicianKeys": [], "mine": false}),
            &settings(),
            3,
        )
        .unwrap();
        assert_eq!(value["hasSource"], json!(false));
        assert_eq!(value["revision"], json!(3));
        assert!(value.get("token").is_none());
        assert_eq!(value["metrics"], json!([]));
        assert_eq!(value["priority"], json!([]));
        assert_eq!(value["people"], json!([]));
        assert_eq!(value["total"], json!(0));
    }

    #[test]
    fn overview_rejects_invalid_scope_and_mine_without_identity() {
        assert!(read("workplace.overview", &json!({"mine": true}), &settings(), 0).is_err());
        assert!(
            read(
                "workplace.overview",
                &json!({"mine": "oui"}),
                &settings(),
                0
            )
            .is_err()
        );
        assert!(
            read(
                "workplace.overview",
                &json!({"focusKeys": "team:1"}),
                &settings(),
                0
            )
            .is_err()
        );
        assert!(
            read(
                "workplace.overview",
                &json!({"focusKeys": [""]}),
                &settings(),
                0
            )
            .is_err()
        );
        assert!(
            read(
                "workplace.overview",
                &json!({"technicianKeys": [1]}),
                &settings(),
                0
            )
            .is_err()
        );
        let mut args = Map::new();
        args.insert(
            "focusKeys".to_owned(),
            Value::Array((0..65).map(|_| json!("team")).collect()),
        );
        assert!(read("workplace.overview", &Value::Object(args), &settings(), 0).is_err());
    }

    #[test]
    fn overview_rows_never_fakes_selection() {
        assert!(
            read(
                "workplace.overview.rows",
                &json!({"token": "abc", "key": "unknown"}),
                &settings(),
                0
            )
            .is_err()
        );
        assert!(
            read(
                "workplace.overview.rows",
                &json!({"token": "abc", "key": "active"}),
                &settings(),
                0
            )
            .is_err()
        );
        assert!(
            read(
                "workplace.overview.rows",
                &json!({"key": "active"}),
                &settings(),
                0
            )
            .is_err()
        );
    }

    #[test]
    fn calendar_summary_is_initially_empty() {
        let value = read(
            "calendar.summary",
            &json!({"from": "2026-01-01", "to": "2026-01-08", "scope": "all"}),
            &settings(),
            1,
        )
        .unwrap();
        assert_eq!(value["upcoming"], json!([]));
        assert_eq!(value["issues"], json!([]));
        assert_eq!(value["summary"]["interventions"], json!(0));
        assert_eq!(value["identityRequired"], json!(false));
    }

    #[test]
    fn calendar_summary_requires_identity_for_mine_and_valid_dates() {
        let value = read(
            "calendar.summary",
            &json!({"from": "2026-01-01", "to": "2026-01-08", "scope": "mine"}),
            &settings(),
            0,
        )
        .unwrap();
        assert_eq!(value["identityRequired"], json!(true));
        let with_identity = read(
            "calendar.summary",
            &json!({"from": "2026-01-01", "to": "2026-01-08", "scope": "mine"}),
            &json!({"dashboard": {"personalTechnician": "tech-1"}}),
            0,
        )
        .unwrap();
        assert_eq!(with_identity["identityRequired"], json!(false));
        assert!(
            read(
                "calendar.summary",
                &json!({"from": "2026-02-30", "to": "2026-03-01", "scope": "all"}),
                &settings(),
                0
            )
            .is_err()
        );
        assert!(
            read(
                "calendar.summary",
                &json!({"from": "2026-01-08", "to": "2026-01-01", "scope": "all"}),
                &settings(),
                0
            )
            .is_err()
        );
        assert!(
            read(
                "calendar.summary",
                &json!({"from": "2026-01-01", "to": "2026-01-08", "scope": "other"}),
                &settings(),
                0
            )
            .is_err()
        );
        assert!(
            read(
                "calendar.summary",
                &json!({"to": "2026-01-08"}),
                &settings(),
                0
            )
            .is_err()
        );
    }

    #[test]
    fn day_get_initial_shape_and_controls() {
        let value = read(
            "workplace.day.get",
            &json!({"page": 0, "pageSize": 8}),
            &settings(),
            2,
        )
        .unwrap();
        assert_eq!(value["rows"], json!([]));
        assert_eq!(value["total"], json!(0));
        assert_eq!(value["pageSize"], json!(8));
        assert_eq!(value["search"], json!(""));
        assert_eq!(value["scope"], json!(0));
        assert_eq!(value["personalName"], json!(""));
        assert_eq!(value["templates"], json!({}));
        assert_eq!(value["briefing"]["lines"], json!([]));
        let echo = read(
            "workplace.day.get",
            &json!({"page": 1, "pageSize": 8, "search": "pompe", "scope": 2}),
            &settings(),
            2,
        )
        .unwrap();
        assert_eq!(echo["search"], json!("pompe"));
        assert_eq!(echo["scope"], json!(2));
        assert!(read("workplace.day.get", &json!({"scope": 7}), &settings(), 0).is_err());
        assert!(read("workplace.day.get", &json!({"pageSize": 0}), &settings(), 0).is_err());
        assert!(read("workplace.day.get", &json!({"page": -1}), &settings(), 0).is_err());
        let mut args = json!({"page": 0, "pageSize": 8});
        args["search"] = json!("x".repeat(301));
        assert!(read("workplace.day.get", &args, &settings(), 0).is_err());
    }

    #[test]
    fn alerts_are_empty_and_never_fake_rows() {
        let value = read("alerts.get", &json!({}), &settings(), 0).unwrap();
        assert_eq!(value["incidents"], json!([]));
        assert_eq!(value["health"], json!([]));
        assert_eq!(value["notices"], json!([]));
        assert_eq!(value["rules"], json!([]));
        assert_eq!(
            read("alerts.measures", &json!({}), &settings(), 0).unwrap(),
            json!([])
        );
        assert!(read("alerts.rows", &json!({"id": "a1"}), &settings(), 0).is_err());
        assert!(read("alerts.rows", &json!({}), &settings(), 0).is_err());
    }

    #[test]
    fn bootstrap_does_not_run_reminders() {
        let value = read("dashboard.business.bootstrap", &json!({}), &settings(), 4).unwrap();
        assert_eq!(value["hasSource"], json!(false));
        assert_eq!(value["revision"], json!(4));
        assert_eq!(value["focus"], json!([]));
        assert_eq!(value["groups"], json!([]));
        assert!(read("workplace.reminders.check", &json!({}), &settings(), 0).is_err());
    }

    #[test]
    fn writes_unknown_operations_and_non_object_args_fail() {
        for op in [
            "alerts.evaluate",
            "alerts.acknowledge",
            "alerts.snooze",
            "alerts.resolve",
            "alerts.rules",
            "workplace.preferences.save",
            "workplace.queue.move",
            "workplace.template.save",
            "workplace.template.remove",
            "cache.restore",
            "cache.clear",
            "collect.run",
            "library.tickets.total",
            "identity.get",
        ] {
            assert!(read(op, &json!({}), &settings(), 0).is_err(), "{op}");
        }
        assert!(read("cache.state", &json!([]), &settings(), 0).is_err());
    }
}
