//! Compare complete widget settings and layout lifetime against the frozen
//! reference. A new board ID is allowed only for a collision.
use super::*;
use crate::ui::original::preferences;

#[derive(Default)]
struct Ids(BTreeMap<String, String>);
impl Ids {
    fn alias(&mut self, field: &mut Value) {
        let s = field.as_str().unwrap();
        if matches!(s, "main" | "other" | "local" | "retained") {
            return;
        }
        assert_eq!(s.len(), 32);
        assert!(s.bytes().all(|b| b.is_ascii_hexdigit()));
        let index = self.0.len();
        *field = json!(
            self.0
                .entry(s.to_string())
                .or_insert_with(|| format!("new-{index}"))
        );
    }
    fn widgets(&mut self, board: &mut Value) {
        let mut unique = BTreeSet::new();
        for w in board["widgets"].as_array_mut().unwrap() {
            self.alias(&mut w["id"]);
            assert!(unique.insert(w["id"].as_str().unwrap().to_owned()));
        }
    }
}

#[test]
fn original_layout_exchange_and_query_widgets_across_sessions() {
    let cases: Value = serde_json::from_str(include_str!(
        "../../../../../../parity/layouts-session.json"
    ))
    .unwrap();
    let saved = json!({"name":"Par statut","id":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","groupBy":"role:status"});
    for case in cases.as_array().unwrap() {
        let mut state = State::default();
        let demo = Demo::open(preferences::defaults()).unwrap();
        let mut s = preferences::defaults();
        let mut ids = Ids::default();
        let mut preview = Value::Null;
        let personal = case["personal"].as_bool().unwrap();
        let group = if personal { "personalLayout" } else { "layout" };
        let call = |state: &mut State, op: &str, a: &Value, s: &mut Value| {
            if case["loaded"] == true {
                state.dispatch(&Source::exercise(&demo), op, a, s, 7)
            } else {
                state.standalone(op, a, s, 7, |_| Ok(()))
            }
        };
        call(
            &mut state,
            "dashboard.layout.save",
            &json!({"personal":personal,"layout":case["seed"]}),
            &mut s,
        )
        .unwrap();
        for step in case["calls"].as_array().unwrap() {
            let action = step["action"].as_str().unwrap();
            let mode = step["mode"].as_str().unwrap();
            let mut args = json!({"personal":personal});
            let before = s.clone();
            let result = match action {
                "widget" => {
                    let mut lib = super::super::requetes::State::original();
                    let session = json!({});
                    let mapping = Default::default();
                    lib.with_source(
                        None,
                        &mapping,
                        &session,
                        "queries.save",
                        &json!({"query":saved}),
                        7,
                    )
                    .unwrap();
                    let key = if mode == "absent" {
                        json!("inconnue")
                    } else {
                        saved["id"].clone()
                    };
                    let q = lib.with_source(
                        None,
                        &mapping,
                        &session,
                        "queries.get",
                        &json!({"id":key}),
                        7,
                    );
                    if mode == "group" {
                        args["boardId"] = json!("other");
                        args["grouped"] = json!(true);
                    }
                    if mode == "missing" {
                        args["boardId"] = json!("absent");
                    }
                    q.and_then(|query| boards::widget_args(&args, &query))
                        .and_then(|a| call(&mut state, "queries.widget.add", &a, &mut s))
                }
                "import" | "export" if mode == "cancel" => continue, // dialogue belongs to Host
                "export" => {
                    let mut layout: Value =
                        serde_json::from_slice(&export(&s, &args).unwrap()).unwrap();
                    for b in layout["boards"].as_array_mut().unwrap() {
                        ids.widgets(b);
                    }
                    assert_eq!(layout, case["portable"]);
                    continue;
                }
                "import" => {
                    let bytes = serde_json::to_vec(&case["incoming"]).unwrap();
                    preview = import(&s, &args, &bytes).unwrap();
                    let mut view = preview.clone();
                    assert_eq!(view["layout"], case["import"]);
                    view.as_object_mut().unwrap().remove("layout");
                    assert_eq!(view["baseFingerprint"].as_str().unwrap().len(), 64);
                    view["baseFingerprint"] = json!("checked");
                    Ok(view)
                }
                "append" => {
                    args["layout"] = preview["layout"].clone();
                    args["baseFingerprint"] = if mode == "stale" {
                        json!("bad")
                    } else {
                        preview["baseFingerprint"].clone()
                    };
                    call(&mut state, "dashboard.layout.append", &args, &mut s)
                }
                _ => call(
                    &mut state,
                    &format!("dashboard.layout.{action}"),
                    &args,
                    &mut s,
                ),
            };
            match result {
                Err(e) => assert_eq!(step["error"], e, "{action}/{mode}"),
                Ok(mut answer) => {
                    if let Some(id) = answer.get_mut("boardId") {
                        ids.alias(id);
                    }
                    if let Some(items) = answer.get_mut("addedBoards").and_then(Value::as_array_mut)
                    {
                        for b in items {
                            if b["sourceId"] == "main" {
                                assert_eq!(b["id"].as_str().unwrap().len(), 32);
                                b["id"] = json!("changed");
                            } else {
                                assert_eq!(b["id"], b["sourceId"]);
                            }
                        }
                    }
                    assert_eq!(answer, step["answer"], "{action}/{mode}");
                }
            }
            assert_eq!(
                step["events"],
                if s == before {
                    json!([])
                } else {
                    json!(["settings.changed"])
                }
            );
            assert_eq!(step["delta"], 0);
            let mut current = layout(&s, group).unwrap();
            let mut boards = vec![];
            for b in current["boards"].as_array_mut().unwrap() {
                ids.alias(&mut b["id"]);
                ids.widgets(b);
                boards.push(json!({"id":b["id"],"name":b["name"],"widgets":b["widgets"]}));
            }
            ids.alias(&mut current["activeBoardId"]);
            assert_eq!(current["activeBoardId"], step["active"]);
            assert_eq!(json!(boards), step["boards"], "{action}/{mode}");
        }
    }
}
