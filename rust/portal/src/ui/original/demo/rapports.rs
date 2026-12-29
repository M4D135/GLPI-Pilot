use super::{BAD, Demo, List, Local, Value, documents::File, json, team};
use std::collections::BTreeSet;
pub(in crate::ui::original) const OPS: &[&str] = &[
    "queries.widget.add",
    "dashboard.catalog",
    "reports.preview",
    "reports.export",
];
const INVALID: &str = "La sélection contient un bloc absent, masqué ou répété. Reprenez la sélection sur le tableau actif.";
#[derive(Default)]
pub(super) struct State {
    prepared: Option<(String, Value)>,
}
fn select(v: &Value, a: &Value, all: bool) -> Local<Vec<Value>> {
    if a.get("includeOverview").is_some_and(|x| x != false) {
        return Err(INVALID);
    }
    let sections = v["board"]["sections"].as_array();
    let visible = v["widgets"]
        .as_array()
        .ok_or(BAD)?
        .iter()
        .filter(|w| {
            w["settings"]["hidden"] != true
                && !sections.is_some_and(|s| {
                    s.iter().any(|item| {
                        item["key"] == w["settings"]["section"] && item["hidden"] == true
                    })
                })
        })
        .collect::<Vec<_>>();
    let ids = if all && a.get("selectedWidgetIds").is_none() {
        visible.iter().map(|w| w["id"].clone()).collect::<Vec<_>>()
    } else {
        a["selectedWidgetIds"].as_array().ok_or(INVALID)?.clone()
    };
    if !(1..=120).contains(&ids.len()) {
        return Err(INVALID);
    }
    let mut seen = BTreeSet::new();
    let mut data = vec![];
    for id in &ids {
        let k = id.as_str().ok_or(INVALID)?;
        if k.is_empty() || k.encode_utf16().count() > 96 || !seen.insert(k) {
            return Err(INVALID);
        }
        let item = visible.iter().find(|x| x["id"] == *id).ok_or(INVALID)?;
        let c = &item["content"];
        let title = [
            &item["settings"]["title"],
            &c["title"],
            &c["label"],
            &item["settings"]["sourceKey"],
            id,
        ]
        .into_iter()
        .filter_map(Value::as_str)
        .find(|s| !s.is_empty())
        .ok_or(INVALID)?;
        let mut rows = Vec::<Vec<String>>::new();
        if item["available"] != true {
            rows.push(vec![
                "Indisponible".into(),
                item["unavailableReason"].as_str().unwrap_or("").into(),
            ])
        } else if let Some(buckets) = c["buckets"].as_array() {
            for bucket in buckets {
                rows.push(vec![
                    bucket["label"].as_str().unwrap_or("").into(),
                    bucket["value"].to_string(),
                ])
            }
        } else if let Some(n) = c.get("value") {
            rows.push(vec![
                c["unit"].as_str().unwrap_or("Valeur").into(),
                n.to_string(),
            ])
        } else if let Some(note) = c["text"].as_str() {
            rows.push(vec!["Note".into(), note.into()])
        } else if let Some(items) = c.as_array() {
            for (i, line) in items.iter().enumerate() {
                rows.push(vec![(i + 1).to_string(), line.to_string()])
            }
        } else {
            rows.push(vec!["Données".into(), c.to_string()])
        }
        if rows.is_empty() {
            rows.push(vec!["Aucune donnée".into(), String::new()])
        }
        data.push(json!({"id":id,"kind":item["settings"]["kind"],"title":title,"columns":["Libellé","Valeur"],"rows":rows,"warnings":[],"notes":[]}))
    }
    let deck = &a["presentation"];
    super::tableaux::check_deck(&v["board"], deck)?;
    if !deck.is_null() {
        let mut used = BTreeSet::new();
        let ordered = deck["slides"]
            .as_array()
            .ok_or(BAD)?
            .iter()
            .flat_map(|slide| slide["items"].as_array().into_iter().flatten())
            .map(|e| e["widgetId"].clone())
            .filter(|v| used.insert(v.to_string()))
            .collect::<Vec<_>>();
        if ordered != ids {
            return Err(INVALID);
        }
    }
    Ok(data)
}
fn fingerprint(a: &Value, selected: &[Value]) -> Value {
    json!({"run":a["runId"],"revision":a["revision"],"presentation":a["presentation"],"selection":selected.iter().map(|v|&v["id"]).collect::<Vec<_>>()})
}
fn html(s: &str) -> String {
    s.replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
}
impl Demo {
    pub(in crate::ui::original) fn rapports(
        &mut self,
        op: &str,
        a: &Value,
        s: &mut Value,
        rev: u64,
    ) -> Local<Value> {
        if op == "queries.widget.add" {
            return self.add_query_widget(a, s);
        }
        let v = self.report_view(a, s, rev)?;
        if op == "dashboard.catalog" {
            return Ok(v["catalog"].clone());
        }
        let widgets = select(v, a, false)?;
        let token = team::guid()?;
        let date = self.opened.to_string().replace(' ', "T");
        let result = json!({"selectionToken":token,"runId":a["runId"],"revision":rev,"title":v["name"],"context":[{"key":"Tableau","value":v["name"]},{"key":"Source de données","value":"Démonstration — données fictives"},{"key":"Date du relevé","value":date}],"warnings":["Relevé de simulation"],"extractedAt":date,"generatedAt":team::stamp(),"widgets":widgets,"presentation":a["presentation"]});
        self.rapports.prepared = Some((token, fingerprint(a, &widgets)));
        Ok(result)
    }
    pub(in crate::ui::original) fn rapport_export(
        &self,
        a: &Value,
        s: &Value,
        rev: u64,
    ) -> Local<File> {
        let v = self.report_view(a, s, rev)?;
        let selected = select(v, a, true)?;
        if let Some(token) = a.get("selectionToken")
            && !self
                .rapports
                .prepared
                .as_ref()
                .is_some_and(|(id, fp)| token == id && *fp == fingerprint(a, &selected))
        {
            return Err(INVALID);
        }
        let mut rows = vec![];
        for w in selected {
            for r in w["rows"].as_array().ok_or(BAD)? {
                rows.push(vec![
                    w["title"].as_str().ok_or(BAD)?.to_owned(),
                    r[0].as_str().ok_or(BAD)?.to_owned(),
                    r[1].as_str().ok_or(BAD)?.to_owned(),
                ])
            }
        }
        let headers = vec![
            "Indicateur".to_owned(),
            "Libellé".to_owned(),
            "Valeur".to_owned(),
        ];
        match a["format"].as_str() {
            Some("html") => {
                let mut out = format!(
                    "<!doctype html><html lang=fr><meta charset=utf-8><title>Bilan GLPI Pilot</title><style>body{{font:16px system-ui;margin:2em}}table{{border-collapse:collapse}}td,th{{border:1px solid #999;padding:.5em;white-space:pre-wrap}}</style><h1>{}</h1><p>Données fictives · {}</p><table><thead><tr><th>Indicateur</th><th>Libellé</th><th>Valeur</th></tr></thead><tbody>",
                    html(v["name"].as_str().ok_or(BAD)?),
                    self.opened
                );
                for r in &rows {
                    out.push_str("<tr>");
                    for cell in r {
                        out.push_str(&format!("<td>{}</td>", html(cell)))
                    }
                    out.push_str("</tr>")
                }
                out.push_str("</tbody></table></html>");
                Ok(File::new(
                    "GLPI-bilan",
                    "html",
                    out.into_bytes(),
                    rows.len(),
                ))
            }
            Some("csv" | "xlsx") => {
                File::table("GLPI-bilan", List::from_snapshot(headers, rows)?, a)
            }
            _ => Err("Les exports locaux de simulation sont disponibles en HTML, CSV ou Excel."),
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn report_catalog_selected_widget_and_three_file_formats() {
        let mut d = Demo::open(Value::Null).unwrap();
        let mut s = super::super::super::preferences::defaults();
        let id = d
            .query_library()
            .iter()
            .find(|q| q["baseProbe"] == "active")
            .unwrap()["id"]
            .clone();
        let add = d
            .add_query_widget(&json!({"queryId":id,"grouped":true}), &mut s)
            .unwrap();
        let dashboard = d
            .tableaux(
                "dashboard.get",
                &json!({"boardId":add["boardId"]}),
                &mut s,
                7,
            )
            .unwrap();
        let w = dashboard["widgets"]
            .as_array()
            .unwrap()
            .iter()
            .find(|x| x["settings"]["sourceKey"] == format!("query-group:{}", id.as_str().unwrap()))
            .unwrap();
        assert_eq!(w["rowCount"], 40);
        let mut a = json!({"revision":7,"runId":dashboard["runId"],"selectedWidgetIds":[w["id"]]});
        let p = d.rapports("reports.preview", &a, &mut s, 7).unwrap();
        a["selectionToken"] = p["selectionToken"].clone();
        for kind in ["html", "xlsx", "csv"] {
            a["format"] = json!(kind);
            assert!(d.rapport_export(&a, &s, 7).unwrap().count > 0);
        }
        a["selectionToken"] = json!("autre");
        assert!(d.rapport_export(&a, &s, 7).is_err());
    }
    #[test]
    fn saved_tour_and_reference_csv_are_consumable() {
        let mut d = Demo::open(Value::Null).unwrap();
        let a = json!({"revision":7,"draftVersion":1});
        let t = d.ref_table(&a, 7).unwrap();
        let bytes = t
            .export(&(0..t.rows().len()).collect::<Vec<_>>(), "csv")
            .unwrap();
        let p = d.import_reference(&a, 7, "simulation.csv", &bytes).unwrap();
        assert_eq!(p["additions"], 0);
        assert_eq!(p["modifications"], 0);
        d.tours(
            "terrain.tours.select",
            &json!({"rows":[12],"revision":7}),
            7,
            None,
        )
        .unwrap();
        let made=d.tours("terrain.tours.create",&json!({"revision":7,"name":"Visite de test","technician":"Alex Exemple","date":"2027-01-05"}),7,None).unwrap();
        let publish = json!({"id":made["draft"]["id"]});
        assert!(d.tours("workspace.publishTour", &publish, 7, None).is_err());
        d.tours("terrain.tours.save", &made, 7, None).unwrap();
        let item = d.tours("workspace.publishTour", &publish, 7, None).unwrap();
        assert_eq!(item["kind"], "tour");
        assert_eq!(
            item["payload"]["tour"]["tickets"].as_array().unwrap().len(),
            1
        );
    }
    #[test]
    fn report_selection_preserves_order_and_rejects_repeated_or_hidden_ids() {
        let v = json!({"board":{"sections":[{"hidden":true,"key":"secret"}]},"widgets":[{"id":"a"},{"id":"b"},{"id":"c","settings":{"section":"secret"}}]});
        let view = |ids: Value| select(&v, &json!({"selectedWidgetIds":ids}), false);
        assert!(view(json!(["a", "a"])).is_err());
        assert!(view(json!(["a", "c"])).is_err());
        assert!(view(json!([])).is_err());
        assert_eq!(view(json!(["b", "a"])).unwrap()[0]["id"], "b");
        assert_eq!(html("<b>&"), "&lt;b&gt;&amp;");
    }
}
