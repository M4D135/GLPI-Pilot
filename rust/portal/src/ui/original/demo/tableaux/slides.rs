//! Portable slide settings. The published client uses declaration order,
// explicit defaults and System.Text.Json escaping for optimistic concurrency.
use super::*;

const VERSION: &str = "La présentation accepte au maximum 40 diapositives, au format 1.";
const SLIDE: &str =
    "Chaque diapositive doit avoir un identifiant unique, un titre valide et au maximum 20 blocs.";
const ITEM: &str = "Un bloc de présentation désigne un widget absent ou répété sur la même diapositive, ou possède un identifiant dupliqué.";
const BOUNDS: &str = "Les blocs doivent rester dans la diapositive ; leur largeur et hauteur sont comprises entre 80 et 1 000.";
const LIMIT: &str = "La présentation accepte au maximum 300 placements de widgets.";
pub(super) const CHANGED: &str =
    "La présentation a changé depuis son ouverture. Rechargez-la avant de l’enregistrer.";
pub(super) const MISSING_DECK: &str = "La composition à enregistrer est absente.";
pub(super) const NO_RUN: &str = "Ce calcul n’est plus actif. Recalculez le tableau de bord.";
pub(super) const REV: &str = "Le relevé a changé. Rechargez la vue avant de poursuivre.";
const UNKNOWN: &str = "Format de présentation inconnu.";

fn normalize_keys(input: &Value, names: &[&str], error: &'static str) -> Local<Value> {
    let mut output = json!({});
    for (field, v) in input.as_object().ok_or(error)? {
        let key = names
            .iter()
            .copied()
            .find(|k| k.eq_ignore_ascii_case(field))
            .ok_or(UNKNOWN)?;
        output[key] = v.clone();
    }
    Ok(output)
}
fn id(v: &Value, error: &'static str) -> Local<String> {
    match v.get("id") {
        None => team::guid(),
        Some(id) => key(id).map(str::to_owned).map_err(|_| error),
    }
}
fn children<'a>(input: &'a Value, k: &str, max: usize, error: &'static str) -> Local<&'a [Value]> {
    match input.get(k) {
        None => Ok(&[]),
        Some(items) => items
            .as_array()
            .filter(|a| a.len() <= max)
            .map(Vec::as_slice)
            .ok_or(error),
    }
}
fn axis(item: &Value, position: &str, dimension: &str) -> Local<(u64, u64)> {
    let number = |key: &str, fallback| {
        item.get(key)
            .map_or(Ok(fallback), |v| v.as_u64().ok_or(BOUNDS))
    };
    let pos = number(position, 0)?;
    let size = number(dimension, 1000)?;
    if !(80..=1000).contains(&size) || pos > 1000 - size {
        return Err(BOUNDS);
    }
    Ok((pos, size))
}
pub(super) fn normalized(board: &Value, deck: &Value) -> Local<Value> {
    if deck.is_null() {
        return Ok(Value::Null);
    }
    let root = normalize_keys(deck, &["version", "slides"], VERSION)?;
    if root.get("version").is_some_and(|v| *v != 1) {
        return Err(VERSION);
    }
    let slides = children(&root, "slides", 40, VERSION)?;
    let hidden = list(&board["sections"])?
        .iter()
        .filter(|s| s["hidden"] == true)
        .filter_map(|s| s["key"].as_str())
        .collect::<BTreeSet<_>>();
    let visible = array(&board["widgets"])?
        .iter()
        .filter(|w| w["hidden"] != true && !hidden.contains(w["section"].as_str().unwrap_or("")))
        .map(|w| key(&w["id"]))
        .collect::<Local<BTreeSet<_>>>()?;
    let mut seen = BTreeSet::new();
    let mut item_ids = BTreeSet::new();
    let mut result = Vec::new();
    for raw in slides {
        let slide = normalize_keys(raw, &["id", "title", "items"], SLIDE)?;
        let slide_id = id(&slide, SLIDE)?;
        let title = slide
            .get("title")
            .map_or(Some(""), Value::as_str)
            .ok_or(SLIDE)?;
        if !seen.insert(slide_id.clone())
            || title.encode_utf16().count() > 180
            || title.chars().any(char::is_control)
        {
            return Err(SLIDE);
        }
        let mut used = BTreeSet::new();
        let mut items = Vec::new();
        for raw in children(&slide, "items", 20, SLIDE)? {
            let item = normalize_keys(raw, &["id", "widgetId", "x", "y", "width", "height"], ITEM)?;
            let item_id = id(&item, ITEM)?;
            let widget = key(&item["widgetId"]).map_err(|_| ITEM)?;
            if !item_ids.insert(item_id.clone())
                || !visible.contains(widget)
                || !used.insert(widget.to_owned())
            {
                return Err(ITEM);
            }
            let (x, width) = axis(&item, "x", "width")?;
            let (y, height) = axis(&item, "y", "height")?;
            if item_ids.len() > 300 {
                return Err(LIMIT);
            }
            items.push(
                json!({"id":item_id,"widgetId":widget,"x":x,"y":y,"width":width,"height":height}),
            );
        }
        result.push(json!({"id":slide_id,"title":title,"items":items}));
    }
    Ok(json!({"version":1,"slides":result}))
}
pub(super) fn fingerprint(deck: &Value) -> Local<String> {
    Ok(format!("{:X}", Sha256::digest(team::wire(deck, false)?)))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ui::original::preferences;
    #[test]
    fn published_slide_errors_exact_fingerprints_and_same_run_after_saving() {
        let reference: Value =
            serde_json::from_str(include_str!("../../../../../../parity/slides-session.json"))
                .unwrap();
        let mut settings = preferences::defaults();
        let mut demo = Demo::open(settings.clone()).unwrap();
        let mut call = |op: &str, a: &Value, s: &mut Value| demo.tableaux(op, a, s, 0);
        call(
            "dashboard.layout.save",
            &json!({"layout":reference["seed"]}),
            &mut settings,
        )
        .unwrap();
        let run = call("dashboard.get", &json!({"boardId":"board"}), &mut settings).unwrap();
        let mut previous = Value::Null;
        for step in reference["calls"].as_array().unwrap() {
            let op = format!(
                "dashboard.presentation.{}",
                step["action"].as_str().unwrap()
            );
            let mode = step["mode"].as_str().unwrap();
            let mut args = json!({"revision":0,"runId":run["runId"],"baseFingerprint":previous});
            match mode {
                "run" => args["runId"] = json!("absent"),
                "revision" => args["revision"] = json!(-1),
                "stale" => args["baseFingerprint"] = json!("bad"),
                _ => {}
            }
            if mode != "missing" {
                args["deck"] = step["value"].clone();
            }
            let old = settings.clone();
            match call(&op, &args, &mut settings) {
                Err(UNKNOWN) if mode == "unknown" => {
                    assert!(step["error"].as_str().unwrap().contains("'ghost'"))
                }
                Err(error) => assert_eq!(step["error"], error, "{mode}"),
                Ok(mut answer) => {
                    if step["action"] == "save" {
                        let snapshot = answer.as_object_mut().unwrap().remove("settings").unwrap();
                        assert_eq!(snapshot, settings);
                    }
                    assert_eq!(step["answer"], answer, "{mode}");
                    previous = answer["fingerprint"].clone();
                }
            }
            assert_eq!(
                settings["dashboard"]["layout"]["boards"][0]["presentation"],
                step["stored"]
            );
            assert_eq!(step["delta"], 0);
            assert_eq!(
                step["events"],
                if settings != old {
                    json!(["settings.changed"])
                } else {
                    json!([])
                }
            );
        }
        let undo = call("dashboard.layout.undo", &json!({}), &mut settings).unwrap_err();
        assert_eq!(reference["undoError"], undo);
    }
    #[test]
    fn placement_limits_are_global_and_allow_reuse_on_a_new_slide() {
        let widgets = (0..20)
            .map(|id| json!({"id":format!("w{id}")}))
            .collect::<Vec<_>>();
        let board = json!({"widgets":widgets});
        let mut slides = Vec::new();
        for slide in 0..16 {
            let items = (0..20)
                .map(|id| json!({"id":format!("i{slide}-{id}"),"widgetId":format!("w{id}")}))
                .collect::<Vec<_>>();
            slides.push(json!({"id":format!("s{slide}"),"items":items}));
        }
        let mut deck = json!({"slides":slides});
        assert_eq!(normalized(&board, &deck), Err(LIMIT));
        deck["slides"].as_array_mut().unwrap().pop();
        assert!(normalized(&board, &deck).is_ok());
        deck["slides"][4]["items"][0]["id"] = json!("i2-0");
        assert_eq!(normalized(&board, &deck), Err(ITEM));
        assert_eq!(
            normalized(&board, &json!({"slides":vec![json!({});41]})),
            Err(VERSION)
        );
    }
}
