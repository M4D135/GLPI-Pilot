//! Layout editing does not require opening an extract. Only object definitions
//! from the published client are embedded, never test responses or ticket data.
use super::*;

static TEMPLATES: LazyLock<Value> =
    LazyLock::new(|| serde_json::from_str(include_str!("boards.json")).expect("board templates"));

fn overlay(seed: &Value, changes: &Value) -> Local<Value> {
    let mut value = seed.clone();
    value
        .as_object_mut()
        .ok_or(INVALID)?
        .extend(changes.as_object().ok_or(INVALID)?.clone());
    Ok(value)
}
fn create(name: &str, preset: &str) -> Local<Value> {
    let changes = TEMPLATES["presets"].get(preset).ok_or("Modèle inconnu.")?;
    let mut board = overlay(&TEMPLATES["board"], changes)?;
    board["id"] = json!(team::guid()?);
    board["name"] = json!(if name.trim().is_empty() {
        "Tableau de bord personnel"
    } else {
        name
    });
    for widget in board["widgets"].as_array_mut().ok_or(INVALID)? {
        *widget = overlay(&TEMPLATES["widget"], widget)?;
        widget["id"] = json!(team::guid()?);
    }
    Ok(board)
}
// Only accept the trusted definition read from the active profile. The page
// supplies the saved query ID and the target, never the source of the widget.
pub(in crate::ui::original) fn widget_args(a: &Value, q: &Value) -> Local<Value> {
    let grouped = a["grouped"] == true && q["groupBy"].as_str().is_some_and(|x| !x.is_empty());
    let prefix = if grouped { "query-group" } else { "query" };
    let kind = if grouped { "distribution" } else { "metric" };
    let source = format!("{prefix}:{}", key(&q["id"])?);
    let widget = overlay(
        &TEMPLATES["widget"],
        &json!({"id":team::guid()?,"kind":kind,
        "title":q["name"],"sourceKey":source,"span":4,"height":320,"autoHeight":true}),
    )?;
    let mut args = json!({"personal":a["personal"]==true,"widget":widget});
    if let Some(id) = a.get("boardId") {
        args["boardId"] = id.clone();
    }
    Ok(args)
}
fn renew_copy(layout: &mut Value) -> Local<()> {
    let id = team::guid()?;
    layout["activeBoardId"] = json!(id);
    let b = &mut layout["boards"][0];
    b["id"] = json!(id);
    let mut name = text(&b["name"], 120)?.to_owned();
    while name.encode_utf16().count() > 110 {
        name.pop();
    }
    b["name"] = json!(format!("{name} · copie"));
    let mut keys = BTreeMap::new();
    for w in b["widgets"].as_array_mut().ok_or(INVALID)? {
        let old = key(&w["id"])?.to_owned();
        let new_id = team::guid()?;
        w["id"] = json!(new_id);
        if keys.insert(old, new_id).is_some() {
            return Err(INVALID);
        }
    }
    if !b["presentation"].is_null() {
        for slide in b["presentation"]["slides"].as_array_mut().ok_or(INVALID)? {
            for item in slide["items"].as_array_mut().ok_or(INVALID)? {
                item["widgetId"] = json!(keys.get(key(&item["widgetId"])?).ok_or(INVALID)?);
            }
        }
    }
    Ok(())
}

pub(in crate::ui::original) fn handles(op: &str) -> bool {
    matches!(
        op,
        "queries.widget.add"
            | "dashboard.layout.get"
            | "dashboard.layout.save"
            | "dashboard.layout.append"
            | "dashboard.layout.undo"
            | "dashboard.layout.redo"
            | "dashboard.board.create"
            | "dashboard.business.copy"
            | "dashboard.business.reset"
    )
}
impl State {
    pub(super) fn arrange(
        &mut self,
        op: &str,
        a: &Value,
        s: &mut Value,
        data: Option<&Source<'_>>,
    ) -> Local<Value> {
        let g = if matches!(op, "dashboard.business.copy" | "dashboard.business.reset") {
            if a["businessView"].as_str().unwrap_or("").trim().is_empty() {
                return Err("Choisissez une rubrique.");
            }
            group(a).map_err(|_| "Rubrique de pilotage inconnue.")?
        } else {
            group(a)?
        };
        let business = g.starts_with("business-");
        let old = layout_for(s, &g, data)?;
        match op {
            "dashboard.layout.get" => Ok(old),
            "queries.widget.add" if !business => {
                let mut next = old.clone();
                let id = a.get("boardId").unwrap_or(&old["activeBoardId"]).clone();
                let target = next["boards"]
                    .as_array_mut()
                    .ok_or(INVALID)?
                    .iter_mut()
                    .find(|b| b["id"] == id)
                    .ok_or("Dashboard absent.")?;
                target["widgets"]
                    .as_array_mut()
                    .ok_or(INVALID)?
                    .push(a["widget"].clone());
                self.change(s, &g, old, next, "save")?;
                Ok(json!({"added":true,"boardId":id}))
            }
            "dashboard.business.reset" if business => {
                s["dashboard"]["business"]["boardOverrides"]
                    .as_array_mut()
                    .ok_or(INVALID)?
                    .retain(|b| b["id"] != g);
                self.journals.remove(&g);
                self.run = None;
                Ok(json!({"saved":true,"boardId":g}))
            }
            "dashboard.business.copy" if business => {
                let target = layout(s, "layout")?;
                let mut cp = old;
                renew_copy(&mut cp)?;
                let (merged, _) = append(target.clone(), &cp)?;
                let saved = self.change(s, "layout", target, merged, "save")?;
                Ok(json!({"saved":true,"boardId":saved["boardId"]}))
            }
            "dashboard.layout.save" | "dashboard.layout.append" => {
                let append_only = op.ends_with("append");
                if append_only && business {
                    return Err(
                        "Ajoutez les dispositions dans Tableaux personnalisés ; les rubriques natives restent disponibles séparément.",
                    );
                }
                if !business
                    && (append_only || a.get("baseFingerprint").is_some())
                    && a["baseFingerprint"] != hash(&old)?
                {
                    return Err(
                        "La disposition a changé depuis l’aperçu. Importez de nouveau le fichier pour vérifier son ajout.",
                    );
                }
                if append_only {
                    if business {
                        return Err(INVALID);
                    }
                    let (merged, added) = append(old.clone(), &a["layout"])?;
                    let result = self.change(s, &g, old, merged, "save")?;
                    Ok(
                        json!({"saved":true,"boardId":result["boardId"],"added":array(&added)?.len(),"addedBoards":added}),
                    )
                } else {
                    self.change(s, &g, old, a["layout"].clone(), "save")?;
                    Ok(json!({"saved":true}))
                }
            }
            "dashboard.layout.undo" | "dashboard.layout.redo" => {
                let j = self.journal(&g, &old)?;
                let redo = op.ends_with("redo");
                let next = if redo { &j.redo } else { &j.undo }
                    .last()
                    .ok_or(if redo {
                        "Aucune modification à rétablir."
                    } else {
                        "Aucune modification à annuler."
                    })?
                    .clone();
                self.change(s, &g, old, next, if redo { "redo" } else { "undo" })
            }
            "dashboard.board.create" => {
                if business {
                    return Err("Créez les tableaux supplémentaires dans Tableaux personnalisés.");
                }
                let preset = a
                    .get("preset")
                    .map_or(Some("empty"), Value::as_str)
                    .ok_or(INVALID)?;
                let name = match a.get("name") {
                    None => "Tableau de bord personnel",
                    Some(v) => v
                        .as_str()
                        .filter(|s| s.encode_utf16().count() <= 120)
                        .ok_or(INVALID)?,
                };
                let board = create(name, preset)?;
                let id = board["id"].clone();
                let mut l = old.clone();
                l["activeBoardId"] = id.clone();
                l["boards"].as_array_mut().ok_or(INVALID)?.push(board);
                self.change(s, &g, old, l, "save")?;
                Ok(json!({"boardId":id}))
            }

            _ => Err(INVALID),
        }
    }

    pub(in crate::ui::original) fn standalone(
        &mut self,
        op: &str,
        a: &Value,
        settings: &mut Value,
        rev: u64,
        commit: impl FnOnce(&Value) -> Local<()>,
    ) -> Local<Value> {
        if a.get("revision").is_some_and(|r| r != rev) {
            return Err(STALE);
        }
        let mut next = settings.clone();
        let mut state = self.clone();
        let response = state.arrange(op, a, &mut next, None)?;
        if *settings != next {
            commit(&next)?;
            *settings = next;
        }
        *self = state;
        Ok(response)
    }
}

fn width(v: &Value, k: &str, n: usize) -> bool {
    v.get(k)
        .is_none_or(|s| s.as_str().is_some_and(|s| s.encode_utf16().count() <= n))
}
fn one_of(v: &Value, k: &str, set: &[&str]) -> bool {
    v.get(k)
        .is_none_or(|v| v.as_str().is_some_and(|s| set.contains(&s)))
}
fn labels(v: &Value, k: &str, limit: usize, n: usize) -> bool {
    v.get(k).is_none_or(|v| {
        v.as_array().is_some_and(|a| {
            a.len() <= limit
                && a.iter()
                    .all(|s| s.as_str().is_some_and(|s| s.encode_utf16().count() <= n))
        })
    })
}
const ACCENTS: &[&str] = &["blue", "teal", "green", "orange", "red", "purple", "slate"];
pub(super) fn check_layout(l: &Value) -> Local<()> {
    if !labels(l, "catalogRecent", 30, 240)
        || !labels(l, "catalogFavorites", 512, 240)
        || l.get("filterPresets")
            .is_some_and(|p| p.as_array().is_none_or(|a| a.len() > 30))
    {
        return Err("Les favoris et contextes du dashboard dépassent les limites autorisées.");
    }
    for board in array(&l["boards"])? {
        if !width(board, "description", 600)
            || !one_of(board, "density", &["compact", "comfortable"])
            || board
                .get("sections")
                .is_some_and(|v| v.as_array().is_none_or(|a| a.len() > 60))
            || (!board["freshnessWarningHours"].is_null()
                && num(&board["freshnessWarningHours"], 1, 8760)? < 1)
        {
            return Err("La description, la densité ou les sections du dashboard sont invalides.");
        }
        let mut keys = BTreeSet::new();
        for section in list(&board["sections"])? {
            if !keys.insert(section["key"].as_str().unwrap_or(""))
                || !width(section, "key", 80)
                || !width(section, "description", 600)
                || text(&section["title"], 120).is_err()
                || !one_of(section, "accent", ACCENTS)
            {
                return Err(
                    "Une section possède un identifiant, un titre ou une présentation incorrects.",
                );
            }
        }
        if !labels(board, "collapsedSections", 60, 80) {
            return Err("Les sections du dashboard sont invalides.");
        }
        for widget in array(&board["widgets"])? {
            let span = num(&widget["span"], 4, 12)?;
            if span < 3
                || num(&widget["height"], 320, 960)? < 160
                || num(&widget["topCount"], 8, 30)? < 3
                || widget["gridX"].is_null() != widget["gridY"].is_null()
                || num(&widget["gridX"], 0, 9)? + span > 12
                || num(&widget["gridY"], 0, 10001)? > 10000
                || !width(widget, "title", 180)
                || !width(widget, "sourceKey", 120)
                || !width(widget, "note", 4000)
                || !one_of(widget, "accent", ACCENTS)
                || !one_of(
                    widget,
                    "style",
                    &["surface", "outline", "accent", "minimal"],
                )
                || !one_of(
                    widget,
                    "presentation",
                    &[
                        "bars",
                        "list",
                        "compact",
                        "donut",
                        "gauge",
                        "pareto",
                        "columns",
                        "heatmap",
                        "stacked",
                        "weather-volume",
                    ],
                )
            {
                return Err("Un widget possède une présentation ou une taille incorrecte.");
            }
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ui::original::preferences;
    #[test]
    fn copied_widgets_and_slides_keep_links_without_sharing_ids() {
        let mut layout = json!({"activeBoardId":"view","boards":[{"id":"view","name":format!("{}🚦","a".repeat(109)),
          "widgets":[{"id":"a"},{"id":"b"}],"presentation":{"slides":[{"items":[{"widgetId":"b"},{"widgetId":"a"},{"widgetId":"b"}]}]}}]});
        renew_copy(&mut layout).unwrap();
        let b = &layout["boards"][0];
        let items = &b["presentation"]["slides"][0]["items"];
        assert_ne!(b["id"], "view");
        assert_eq!(b["id"], layout["activeBoardId"]);
        assert_eq!(b["name"], format!("{} · copie", "a".repeat(109)));
        assert_ne!(b["widgets"][0]["id"], "a");
        assert_ne!(b["widgets"][1]["id"], "b");
        assert_ne!(items[0]["widgetId"], items[1]["widgetId"]);
        for (i, j) in [(0, 1), (1, 0), (2, 1)] {
            assert_eq!(items[i]["widgetId"], b["widgets"][j]["id"])
        }
    }
    #[test]
    fn published_preset_fields_and_layout_journals_match_in_both_source_contexts() {
        let fixture: Value =
            serde_json::from_str(include_str!("../../../../../../parity/boards-session.json"))
                .unwrap();
        for (preset, reference) in fixture["templates"].as_object().unwrap() {
            let mut board = create(preset, preset).unwrap();
            let mut ids = BTreeSet::new();
            assert!(ids.insert(board["id"].as_str().unwrap().to_string()));
            board["id"] = json!("board");
            for (i, w) in board["widgets"]
                .as_array_mut()
                .unwrap()
                .iter_mut()
                .enumerate()
            {
                assert!(ids.insert(w["id"].as_str().unwrap().to_string()));
                w["id"] = json!(format!("widget-{}", i + 1));
            }
            assert_eq!(board, *reference, "{preset}");
        }
        for scenario in fixture["cases"].as_array().unwrap() {
            let mut settings = preferences::defaults();
            let mut state = State::default();
            let mut demo = Demo::open(settings.clone()).unwrap();
            for step in scenario["calls"].as_array().unwrap() {
                let action = step["action"].as_str().unwrap();
                let op = format!("dashboard.{action}");
                let mut a = json!({"personal":step["personal"]});
                let g = group(&a).unwrap();
                let before = layout(&settings, &g).unwrap();
                for k in ["name", "preset"] {
                    if !step[k].is_null() {
                        a[k] = step[k].clone()
                    }
                }
                if action == "layout.save" {
                    a["layout"] = before.clone();
                    if !step["name"].is_null() {
                        a["layout"]["boards"][0]["name"] = step["name"].clone()
                    }
                    if step["preset"] == "stale" {
                        a["baseFingerprint"] = json!("stale")
                    }
                }
                let old = settings.clone();
                let answer = if matches!(action, "layout.export" | "layout.import") {
                    assert_eq!(step["response"]["cancelled"], true);
                    assert_eq!(
                        serde_json::from_slice::<Value>(&export(&settings, &a).unwrap()).unwrap(),
                        before
                    );
                    continue;
                } else if scenario["loaded"] == true {
                    demo.tableaux(&op, &a, &mut settings, 7)
                } else {
                    state.standalone(&op, &a, &mut settings, 7, |_| Ok(()))
                };
                let l = layout(&settings, &g).unwrap();
                let all = l["boards"].as_array().unwrap();
                assert_eq!(
                    json!(all.iter().map(|b| &b["name"]).collect::<Vec<_>>()),
                    step["names"],
                    "{action}"
                );
                let sel = all
                    .iter()
                    .position(|b| b["id"] == l["activeBoardId"])
                    .unwrap();
                assert_eq!(sel, step["selected"]);
                assert_eq!(step["delta"], 0);
                assert_eq!(
                    step["events"],
                    if settings != old {
                        json!(["settings.changed"])
                    } else {
                        json!([])
                    }
                );
                match answer {
                    Ok(mut result) => {
                        assert_eq!(step["error"], "");
                        if action == "layout.get" {
                            assert_eq!(result, before);
                            continue;
                        }
                        if let Some(id) = result.get_mut("boardId") {
                            assert_eq!(*id, l["activeBoardId"]);
                            *id = json!(sel);
                        }
                        assert_eq!(result, step["response"], "{action}");
                    }
                    Err(e) => assert_eq!(e, step["error"], "{action}"),
                }
            }
        }
    }
    #[test]
    fn a_denied_commit_changes_neither_the_preferences_nor_the_twenty_saved_steps() {
        let mut settings = preferences::defaults();
        let mut state = State::default();
        for i in 0..22 {
            let mut next = layout(&settings, "layout").unwrap();
            next["boards"][0]["name"] = json!(format!("Tour {i}"));
            state
                .standalone(
                    "dashboard.layout.save",
                    &json!({"layout":next}),
                    &mut settings,
                    9,
                    |_| Ok(()),
                )
                .unwrap();
        }
        let old = settings.clone();
        let op = "dashboard.layout.undo";
        assert!(
            state
                .standalone(op, &json!({}), &mut settings, 9, |_| Err(BAD))
                .is_err()
        );
        assert_eq!(settings, old);
        for n in (0..20).rev() {
            let result = state
                .standalone(op, &json!({}), &mut settings, 9, |_| Ok(()))
                .unwrap();
            assert_eq!(result["undo"], n);
        }
        assert!(
            state
                .standalone(op, &json!({}), &mut settings, 9, |_| Ok(()))
                .is_err()
        );
        assert_eq!(
            settings["dashboard"]["layout"]["boards"][0]["name"],
            "Tour 1"
        );
    }
}
