//! Build the native business profile from the active source. Configured rules,
// including a zero threshold or a hidden team, take precedence over defaults.
use super::*;

const STARTERS: [(&str, &str, u32); 14] = [
    ("metric", "active", 100),
    ("metric", "active-incidents", 50),
    ("metric", "active-requests", 50),
    ("type", "active", 50),
    ("category", "active", 10),
    ("team", "active", 10),
    ("metric", "pending", 10),
    ("metric", "without-group", 10),
    ("metric", "without-technician", 10),
    ("metric", "active-multiple-groups", 10),
    ("metric", "active-no-author", 10),
    ("metric", "high", 10),
    ("metric", "old", 10),
    ("metric", "stale", 10),
];

fn stable(kind: &str, v: &str) -> String {
    format!(
        "{kind}-{}",
        &format!("{:x}", Sha256::digest(v.as_bytes()))[..20]
    )
}

fn observations(data: &Source<'_>, column: usize) -> Vec<String> {
    let mut found = BTreeMap::new();
    let mut add = |value: &str| {
        let text = value.trim();
        if text.is_empty()
            || value.encode_utf16().count() > 1000
            || matches!(
                glpi_pilot::copies::lists::mapping::norm(text).as_str(),
                "non renseigne" | "aucun" | "aucune" | "null" | "none"
            )
        {
            return;
        }
        let key = text.to_uppercase().encode_utf16().collect::<Vec<_>>();
        found.entry(key).or_insert_with(|| text.to_owned());
        if found.len() > 2000 {
            found.pop_last();
        }
    };
    for row in 0..data.table.rows().len() {
        let value = data.cell(row, column);
        if column == 14 {
            for group in data.parts(value) {
                add(group)
            }
        } else {
            add(value)
        }
    }
    found.into_values().collect()
}

fn initial(groups: &[String], categories: &[String]) -> Vec<Value> {
    let mut rows = vec![];
    let mut add = |kind: &str, id: &str, label: &str, key: &str, note: &str| {
        let threshold = STARTERS
            .iter()
            .find(|(k, s, _)| *k == kind && *s == key)
            .map(|p| p.2)
            .unwrap_or_default();
        let values = if kind == "metric" {
            vec![]
        } else {
            vec![label]
        };
        rows.push(
            json!({"id":id,"label":label,"kind":kind,"sourceKey":key,"values":values,
            "orangeAbove":threshold,"redAbove":2*threshold,"visible":true,"weatherEnabled":true,
            "includeDescendants":kind=="category","note":note}),
        );
    };
    add(
        "metric",
        "native-stock",
        "Tickets en cours",
        "active",
        "Incidents et demandes · attente et planification incluses.",
    );
    add(
        "metric",
        "native-incidents",
        "Incidents en cours",
        "active-incidents",
        "",
    );
    add(
        "metric",
        "native-requests",
        "Demandes en cours",
        "active-requests",
        "",
    );
    let mut roots = BTreeSet::new();
    for root in categories
        .iter()
        .filter_map(|s| s.split('>').next())
        .map(str::trim)
        .filter(|s| !s.is_empty() && roots.insert(s.to_uppercase()))
        .take(8)
    {
        add("category", &stable("category", root), root, "active", "");
    }
    for label in groups.iter().take(18) {
        add("team", &stable("team", label), label, "active", "")
    }
    rows
}

fn legacy(layout: &Value, profile: &mut Value) -> Local<bool> {
    let is_rule = |w: &&Value| w["kind"] == "metric" && w["presentation"] == "weather-volume";
    let mut best = None;
    let mut size = 1;
    for board in list(&layout["boards"])? {
        let widgets = list(&board["widgets"])?;
        let n = widgets.iter().filter(is_rule).count();
        if n > size {
            best = Some((board, widgets));
            size = n
        }
    }
    let Some((board, widgets)) = best else {
        return Ok(false);
    };
    let mut rules = vec![];
    for w in widgets.iter().filter(is_rule) {
        let f = list(&w["filters"])?
            .iter()
            .find(|f| {
                f["exclude"] != true
                    && matches!(f["kind"].as_str(), Some("distribution" | "matrix-row"))
            })
            .unwrap_or(&Value::Null);
        let kind = match f["sourceKey"].as_str() {
            Some("group-status" | "active-group") => "team",
            Some("category" | "active-category") => "category",
            Some("type" | "active-type") => "type",
            _ => "metric",
        };
        let values = if kind == "metric" {
            json!([])
        } else if list(&f["values"])?.is_empty()
            && f["value"].as_str().is_some_and(|s| !s.is_empty())
        {
            json!([f["value"]])
        } else {
            f["values"].clone()
        };
        rules.push(json!({"id":w["id"],"label":if w["title"]==""{&w["sourceKey"]}else{&w["title"]},"kind":kind,
            "sourceKey":w["sourceKey"],"values":values,"orangeAbove":w["warningValue"],"redAbove":w["criticalValue"],
            "visible":w["hidden"]!=true,"weatherEnabled":true,"includeDescendants":f["includeDescendants"]==true,"note":w["note"]}));
    }
    profile["weatherRules"] = json!(rules);
    if profile["notes"] == "" {
        let mut seen = BTreeSet::new();
        let notes = widgets
            .iter()
            .filter(|w| w["kind"] == "note" && w["hidden"] != true)
            .filter_map(|w| w["note"].as_str())
            .filter(|s| !s.is_empty() && seen.insert(*s))
            .collect::<Vec<_>>()
            .join("\n\n");
        profile["notes"] = json!(String::from_utf16_lossy(
            &notes.encode_utf16().take(4000).collect::<Vec<_>>()
        ));
    }
    if profile["freshnessWarningHours"] == 48 {
        profile["freshnessWarningHours"] = board["freshnessWarningHours"].clone();
    }
    Ok(true)
}

fn profile(s: &Value, groups: &[String], categories: &[String]) -> Local<(Value, bool, bool)> {
    let mut b = s["dashboard"]["business"].clone();
    if b.is_null() {
        b = json!({"weatherRules":[],"boardOverrides":[],"notes":"","freshnessWarningHours":48,"siteInterventionThreshold":4})
    }
    if !b.is_object() {
        return Err(INVALID);
    }
    let configured = !list(&b["weatherRules"])?.is_empty();
    let defaults = !configured && !legacy(&s["dashboard"]["layout"], &mut b)?;
    if defaults {
        b["weatherRules"] = json!(initial(groups, categories));
    }
    let overridden = list(&b["boardOverrides"])?
        .iter()
        .any(|b| b["id"] == "business-weather");
    Ok((b, configured, defaults && !overridden))
}

fn team_groups(b: &Value) -> Local<Vec<Value>> {
    let focus=list(&b["weatherRules"])?.iter().filter(|r|r["kind"]=="team").map(|r|json!({
        "key":format!("team:{}",r["id"].as_str().unwrap_or_default()),"label":r["label"],"groups":r["values"]
    })).collect::<Vec<_>>();
    Ok(focus)
}
pub(in crate::ui::original) fn collection_teams(settings: &Value) -> Local<Value> {
    let (b, _, _) = profile(settings, &[], &[])?;
    let mut groups = team_groups(&b)?;
    groups.retain(|g| {
        g["groups"]
            .as_array()
            .is_some_and(|values| !values.is_empty())
    });
    Ok(Value::Array(groups))
}

pub(in crate::ui::original) fn bootstrap(
    s: &Value,
    rev: u64,
    data: Option<&Source<'_>>,
) -> Local<Value> {
    let (groups, categories) = data
        .map(|d| (observations(d, 14), observations(d, 8)))
        .unwrap_or_default();
    let (b, configured, defaults) = profile(s, &groups, &categories)?;
    let saved = list(&b["boardOverrides"])?
        .iter()
        .find(|board| board["id"] == "business-workspace")
        .map(|board| &board["savedSelection"]);
    let focus = team_groups(&b)?;
    let views=MODELS.iter().map(|m|if m["id"]=="business-workspace"{json!({"key":"workspace","title":"Pilotage","description":"La météo, les risques et l’activité du service dans un périmètre commun."})}else{json!({"key":m["id"].as_str().unwrap_or("").trim_start_matches("business-"),"title":m["name"],"description":m["description"]})}).collect::<Vec<_>>();
    let cities = list(&s["cities"]["cities"])?
        .iter()
        .map(|city| json!({"id":city["id"],"name":city["name"]}))
        .collect::<Vec<_>>();
    let presets = STARTERS
        .map(|(kind, key, n)| json!({"kind":kind,"sourceKey":key,"orangeAbove":n,"redAbove":2*n}));
    let empty = if data.is_none() {
        weather_board(&b)?
    } else {
        Value::Null
    };
    Ok(
        json!({"revision":rev,"hasSource":data.is_some(),"business":b,"groups":groups,"categories":categories,
        "focus":focus,"sites":list(&s["cities"]["sites"])?,"cities":cities,
        "fingerprint":crate::ui::original::pilot::fingerprint(s)?,"configured":configured,"savedSelection":saved,
        "usingWeatherDefaults":defaults,"weatherThresholdPresets":presets,"views":views,"emptyWeather":empty}),
    )
}

fn weather_board(b: &Value) -> Local<Value> {
    if let Some(saved) = list(&b["boardOverrides"])?
        .iter()
        .find(|board| board["id"] == "business-weather")
    {
        return Ok(saved.clone());
    }
    let mut board = MODELS
        .iter()
        .find(|m| m["id"] == "business-weather")
        .ok_or(MISSING)?
        .clone();
    board["freshnessWarningHours"] = b["freshnessWarningHours"].clone();
    let templates = array(&board["widgets"])?;
    let template = templates
        .iter()
        .find(|w| w["presentation"] == "weather-volume")
        .ok_or(MISSING)?;
    let note = templates
        .iter()
        .find(|w| w["section"] == "actions" && w["kind"] == "note")
        .ok_or(MISSING)?;
    let rules = list(&b["weatherRules"])?;
    let mut widgets = vec![];
    let mut previous = Vec::new();
    let mut seen = BTreeSet::new();
    for r in rules {
        let kind = r["kind"].as_str().ok_or(INVALID)?;
        let (section, accent) = match kind {
            "category" => ("categories", "purple"),
            "team" => ("teams", "teal"),
            _ => ("stock", "blue"),
        };
        let weather = r["weatherEnabled"] != false;
        let mut w = template.clone();
        w["id"] = json!(stable("weather-rule", key(&r["id"])?));
        w["section"] = json!(section);
        w["accent"] = json!(accent);
        w["sourceKey"] = r["sourceKey"].clone();
        w["title"] = r["label"].clone();
        w["span"] = json!(if kind == "metric" && r["sourceKey"] == "active" {
            12
        } else {
            4
        });
        w["hidden"] = json!(r["visible"] == false);
        w["presentation"] = json!(if weather { "weather-volume" } else { "compact" });
        w["warningValue"] = json!(weather.then_some(&r["orangeAbove"]));
        w["criticalValue"] = json!(weather.then_some(&r["redAbove"]));
        w["note"] = r["note"].clone();
        let mut filters = Vec::new();
        if kind != "metric" {
            let filter = |values: &[Value], exclude: bool| {
                json!({
                    "kind":if kind=="team"{"matrix-row"}else{"distribution"},
                    "sourceKey":match kind{"team"=>"group-status","category"=>"active-category",_=>"active-type"},
                    "value":"","value2":"","values":values,"exclude":exclude,
                    "includeDescendants":kind=="category"&&r["includeDescendants"]==true
                })
            };
            let values = list(&r["values"])?;
            filters.push(filter(values, false));
            if kind == "team" {
                filters.extend(previous.chunks(32).map(|p| filter(p, true)));
                for value in values {
                    if seen.insert(value.as_str().ok_or(INVALID)?) {
                        previous.push(value.clone());
                    }
                }
            }
        }
        w["filters"] = json!(filters);
        widgets.push(w);
    }
    let mut add = |mut w: Value| {
        w["id"] = json!(format!("business-weather-{}", widgets.len()));
        widgets.push(w);
    };
    for (kind, section, title, body) in [
        (
            "category",
            "categories",
            "Catégories du relevé",
            "Les catégories apparaissent dès qu’elles sont présentes dans le relevé. Possibilité de définir leurs racines dans Paramètres du pilotage.",
        ),
        (
            "team",
            "teams",
            "Équipes du relevé",
            "Les groupes du relevé alimentent cette section. Paramètres du pilotage permet de les réunir en équipes et de régler leur ordre.",
        ),
    ] {
        if !rules.iter().any(|r| r["kind"] == kind) {
            let mut item = note.clone();
            item["title"] = json!(title);
            item["note"] = json!(body);
            item["section"] = json!(section);
            add(item);
        }
    }
    for w in templates.iter().filter(|w| w["section"] == "context") {
        add(w.clone())
    }
    let mut actions = note.clone();
    if b["notes"].as_str().is_some_and(|s| !s.is_empty()) {
        actions["note"] = b["notes"].clone();
    }
    add(actions);
    board["widgets"] = json!(widgets);
    Ok(board)
}
pub(super) fn board_for(s: &Value, data: Option<&Source<'_>>) -> Local<Value> {
    let (groups, categories) = data
        .map(|d| (observations(d, 14), observations(d, 8)))
        .unwrap_or_default();
    let (b, _, _) = profile(s, &groups, &categories)?;
    weather_board(&b)
}

pub(in crate::ui::original) fn refresh(
    current: &Value,
    next: &mut Value,
    data: Option<&Source<'_>>,
) -> Local<()> {
    if list(&next["dashboard"]["business"]["boardOverrides"])?.is_empty() {
        return Ok(());
    }
    let (groups, categories) = data
        .map(|d| (observations(d, 14), observations(d, 8)))
        .unwrap_or_default();
    let (prior, _, _) = profile(current, &groups, &categories)?;
    let (mut changed, _, _) = profile(next, &groups, &categories)?;
    changed["boardOverrides"] = json!([]);
    let fresh = weather_board(&changed)?;
    let rules = list(&prior["weatherRules"])?;
    let threshold = changed["siteInterventionThreshold"].clone();
    let mut ids = BTreeSet::new();
    for saved in next["dashboard"]["business"]["boardOverrides"]
        .as_array_mut()
        .ok_or(INVALID)?
    {
        let id = key(&saved["id"])?.to_owned();
        if !ids.insert(id.clone()) || !MODELS.iter().any(|b| b["id"] == id) {
            return Err(INVALID);
        }
        if matches!(id.as_str(), "business-weather" | "business-workspace") {
            replace_rules(saved, rules, &fresh, &changed)?;
        } else if id == "business-sites" {
            for w in saved["widgets"].as_array_mut().ok_or(INVALID)? {
                if w["kind"] == "sites" {
                    w["warningValue"] = threshold.clone()
                }
            }
        }
        let mut layout = current["dashboard"]["layout"].clone();
        if layout.is_null() {
            layout =
                json!({"version":1,"catalogFavorites":[],"catalogRecent":[],"filterPresets":[]})
        }
        layout["activeBoardId"] = json!(id);
        layout["boards"] = json!([saved]);
        validate(&layout)?;
    }
    Ok(())
}

fn replace_rules(saved: &mut Value, prior: &[Value], fresh: &Value, business: &Value) -> Local<()> {
    let workspace = saved["id"] == "business-workspace";
    let is_rule = |w: &Value| {
        w["id"]
            .as_str()
            .is_some_and(|s| s.starts_with("weather-rule-"))
    };
    let old = std::mem::take(saved["widgets"].as_array_mut().ok_or(INVALID)?);
    let mut preserved = vec![];
    let mut removed = vec![];
    let mut pos = None;
    for w in old {
        if is_rule(&w)
            || ((!workspace || w["section"] == "weather")
                && prior.iter().any(|r| {
                    r["id"] == w["id"] || r["label"] == w["title"] && w["kind"] == "metric"
                }))
        {
            pos.get_or_insert(preserved.len());
            removed.push(w);
        } else {
            preserved.push(w)
        }
    }
    let mut remap = BTreeMap::new();
    let mut new_widgets = vec![];
    let sections = saved["sections"].as_array_mut().ok_or(INVALID)?;
    for item in array(&fresh["widgets"])?.iter().filter(|w| is_rule(w)) {
        let mut w = item.clone();
        if workspace {
            w["section"] = json!("weather")
        }
        if let Some(old) = removed
            .iter()
            .find(|prev| prev["id"] == w["id"] || prev["title"] == w["title"])
        {
            remap.insert(key(&old["id"])?, w["id"].clone());
            for k in [
                "span",
                "height",
                "autoHeight",
                "startNewRow",
                "gridX",
                "gridY",
                "style",
                "accent",
                "locked",
                "selectionThresholds",
                "weatherThresholdPolicy",
            ] {
                if let Some(v) = old.get(k) {
                    w[k] = v.clone()
                }
            }
            if sections.iter().any(|s| s["key"] == old["section"]) {
                w["section"] = old["section"].clone()
            }
        }
        new_widgets.push(w)
    }
    for section in array(&fresh["sections"])? {
        if new_widgets.iter().any(|w| w["section"] == section["key"])
            && !sections.iter().any(|s| s["key"] == section["key"])
        {
            sections.push(section.clone())
        }
    }
    if let Some(slides) = saved
        .get_mut("presentation")
        .and_then(|v| v.get_mut("slides"))
        .and_then(Value::as_array_mut)
    {
        for slide in slides {
            for item in slide["items"].as_array_mut().ok_or(INVALID)? {
                if let Some(id) = remap.get(key(&item["widgetId"])?) {
                    item["widgetId"] = id.clone()
                }
            }
        }
    }
    let pos = pos.unwrap_or_default();
    preserved.splice(pos..pos, new_widgets);
    if let Some(note) = preserved
        .iter_mut()
        .find(|w| w["kind"] == "note" && w["section"] == "actions")
    {
        note["note"] = business["notes"].clone()
    }
    saved["widgets"] = json!(preserved);
    saved["freshnessWarningHours"] = business["freshnessWarningHours"].clone();
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ui::original::{demo::correspondance, pilot};
    use glpi_pilot::copies::lists::List;

    #[test]
    fn published_empty_current_and_legacy_profiles_and_stale_edits() {
        let scenarios: Value = serde_json::from_str(include_str!(
            "../../../../../../parity/weather-session.json"
        ))
        .unwrap();
        for row in scenarios.as_array().unwrap() {
            let mut s = row["settings"].clone();
            let table = List::from_snapshot(
                serde_json::from_value(row["headers"].clone()).unwrap(),
                serde_json::from_value(row["rows"].clone()).unwrap(),
            )
            .unwrap();
            let mapping = correspondance::State::default();
            let data = Source::local(
                &table,
                &Value::Null,
                "current",
                Default::default(),
                &mapping,
            );
            let d = (row["mode"] != "empty").then_some(&data);
            let mut state = State::default();
            for c in row["events"].as_array().unwrap() {
                let old = s.clone();
                let args = &c["args"];
                let rev = c["rev"].as_u64().unwrap();
                let action = c["action"].as_str().unwrap();
                let response = match action {
                    "bootstrap" | "settings.get" => bootstrap(&s, rev, d),
                    "settings.save" => pilot::edit(&s, rev, args).map(|next| {
                        s = next;
                        state.invalidate_business();
                        json!({"saved":true,"revision":rev})
                    }),
                    "reset" => state.arrange("dashboard.business.reset", args, &mut s, d),
                    _ => panic!(),
                };
                assert_eq!(
                    response.as_ref().err().copied().unwrap_or_default(),
                    c["error"],
                    "{} {action} {}",
                    row["mode"],
                    c["kind"]
                );
                if response.is_err() || matches!(action, "bootstrap" | "settings.get") {
                    assert_eq!(s, old)
                }
                let answer = response.unwrap_or(Value::Null);
                if let Some(fields) = c["answer"].as_object() {
                    assert_eq!(answer.as_object().unwrap().len(), fields.len());
                    for (k, v) in fields {
                        assert_eq!(&answer[k], v, "{} {action} {} {k}", row["mode"], c["kind"]);
                    }
                } else {
                    assert_eq!(answer, Value::Null)
                }
                assert_eq!(c["delta"], 0);
            }
        }
    }

    #[test]
    fn refresh_retains_positions_notes_selected_thresholds_and_slide_references() {
        let mut b = json!({"weatherRules":initial(&[],&[]),"notes":"","freshnessWarningHours":48});
        let mut board = weather_board(&b).unwrap();
        let original = board["widgets"][0]["id"].clone();
        board["widgets"][0]["span"] = json!(6);
        board["widgets"][0]["selectionThresholds"] = json!([{"marker":"copy"}]);
        board["presentation"] = json!({"slides":[{"items":[{"widgetId":original}]}]});
        let prior = b["weatherRules"].clone();
        b["weatherRules"][0]["id"] = json!("new");
        b["weatherRules"][0]["redAbove"] = json!(650);
        b["notes"] = json!("Réunion");
        b["freshnessWarningHours"] = json!(36);
        let fresh = weather_board(&b).unwrap();
        replace_rules(&mut board, prior.as_array().unwrap(), &fresh, &b).unwrap();
        let first = &board["widgets"][0];
        assert_ne!(original, first["id"]);
        assert_eq!(first["span"], 6);
        assert_eq!(first["criticalValue"], 650);
        assert_eq!(first["selectionThresholds"][0]["marker"], "copy");
        assert_eq!(
            first["id"],
            board["presentation"]["slides"][0]["items"][0]["widgetId"]
        );
        assert_eq!(board["freshnessWarningHours"], 36);
        assert_eq!(
            board["widgets"].as_array().unwrap().last().unwrap()["note"],
            "Réunion"
        );
    }

    #[test]
    fn hidden_team_keeps_priority_zero_and_null_keep_their_meanings() {
        let mut r = initial(&["Nord".into(), "Sud".into()], &["Accès > VPN".into()]);
        r[4]["visible"] = json!(false);
        r[5]["orangeAbove"] = json!(0);
        r[5]["redAbove"] = Value::Null;
        let board = weather_board(&json!({"weatherRules":r})).unwrap();
        let widgets = &board["widgets"];
        assert_eq!(widgets[4]["hidden"], true);
        assert_eq!(widgets[5]["filters"][1]["values"], json!(["Nord"]));
        assert_eq!(widgets[5]["filters"][1]["exclude"], true);
        assert_eq!(widgets[5]["warningValue"], 0);
        assert_eq!(widgets[5]["criticalValue"], Value::Null);
        assert_eq!(widgets[3]["filters"][0]["includeDescendants"], true);
    }
}
