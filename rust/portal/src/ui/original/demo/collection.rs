//! The exercise emulates the browser selection using a separate revision.
//! No external page, selector, source name, destination or URL is executed.
use super::{BAD, Demo, Local, Value, json, library::field, team};
use crate::history::csv_row;
use std::collections::BTreeSet;
pub(in super::super) const OPS: &[&str] = &[
    "collect.connect",
    "collect.pages",
    "collect.inspect",
    "collect.table",
    "collect.pick",
    "collect.show",
    "collect.hide",
    "collect.run",
    "collect.manual",
    "collect.selection",
    "collect.campaign",
    "collect.captureDownload",
    "library.loadRecords",
];
const URL: &str = "https://simulation.glpi-pilot.invalid/front/ticket.php";
const OLD: &str = "La sélection du navigateur a changé. Actualisez les onglets et inspectez de nouveau le tableau.";
const INVALID: &str = "La sélection de recherches n’est pas valide. Rouvrez la collecte groupée.";
const UNKNOWN: &str = "Une recherche sélectionnée n’existe plus. Rouvrez la collecte groupée.";
const EMPTY: &str = "Aucune recherche n’est sélectionnée pour la collecte groupée. Ouvrez Recherches mémorisées pour en mémoriser une, puis choisissez les recherches à collecter.";
#[derive(Default)]
pub(super) struct Collection {
    revision: u64,
    visible: bool,
    history: Vec<Value>,
    pub(super) live: Option<super::List>,
}
impl Demo {
    pub(in super::super) fn simulation_settings(&self, s: &mut Value) {
        s["portalUrl"] = json!(URL);
        s["sources"] = json!([{"id":self.instance,"name":"Tickets fictifs","url":URL,"includedInCampaign":true}]);
        s["activeSourceId"] = json!(self.instance);
        for k in ["readySelector", "nextSelector", "tableSelector"] {
            s[k] = json!("")
        }
    }
    pub(in super::super) fn collect_csv(&self) -> Local<(Vec<u8>, usize)> {
        let mut csv = String::from("\u{feff}");
        let table = self.collector.live.as_ref().unwrap_or(&self.table);
        for row in std::iter::once(&table.headers).chain(table.rows()) {
            csv_row(
                &mut csv,
                &row.iter().map(String::as_str).collect::<Vec<_>>(),
            )?;
        }
        Ok((csv.into_bytes(), table.rows().len()))
    }
    fn source_copy(&self) -> Local<Value> {
        let (csv, n) = self.collect_csv()?;
        Ok(
            json!({"rows":n,"status":format!("Simulation · collecte locale · {n} lignes"),"runId":team::guid()?,"simulated":true,"digest":crate::document::hash(csv),"at":team::stamp()}),
        )
    }
    pub(in super::super) fn collect(
        &mut self,
        op: &str,
        a: &Value,
        s: &mut Value,
        revision: u64,
    ) -> Local<Value> {
        if !a.is_object() {
            return Err(BAD);
        }
        if matches!(op, "collect.inspect" | "collect.table" | "collect.manual")
            && a["revision"] != self.collector.revision
        {
            return Err(OLD);
        }
        if matches!(op, "collect.selection" | "collect.campaign" | "collect.run")
            && (op == "collect.selection" || a.get("revision").is_some())
            && a["revision"] != revision
        {
            return Err(BAD);
        }
        if matches!(
            op,
            "collect.connect" | "collect.pages" | "collect.inspect" | "collect.table"
        ) {
            self.collector.revision = self.collector.revision.checked_add(1).ok_or(BAD)?;
        }
        let browser = self.collector.revision;
        match op {
            "collect.connect" | "collect.pages" => Ok(
                json!({"pages":[{"index":0,"revision":browser,"title":"Démonstration · tickets fictifs","url":URL,"simulated":true}],"status":{"text":"Session locale simulée prête","tableAvailable":true,"explicitReady":true},"visible":self.collector.visible,"simulated":true}),
            ),
            "collect.show" => {
                self.collector.visible = true;
                Ok(
                    json!({"visible":true,"simulated":true,"message":"Session GLPI simulée disponible à partir du fichier local."}),
                )
            }
            "collect.hide" => {
                self.collector.visible = false;
                Ok(json!({"visible":false,"simulated":true}))
            }
            "collect.inspect" => Ok(
                json!([{"index":0,"revision":browser,"label":"Liste locale simulée","headers":self.table.headers,"rowCount":self.table.rows().len(),"columnCount":self.table.headers.len(),"simulated":true}]),
            ),
            "collect.table" => Ok(
                json!({"selected":true,"revision":browser,"label":"Liste locale simulée","simulated":true}),
            ),
            "collect.pick" => {
                let kind = field(a, "kind", 20)?;
                if !matches!(kind, "ready" | "next" | "table") {
                    return Err("Repère non pris en charge.");
                }
                let selector = format!("[data-simulation='{kind}']");
                s[format!("{kind}Selector")] = json!(selector);
                Ok(
                    json!({"cancelled":false,"simulated":true,"selector":selector,"message":"Repère mémorisé pour cette simulation uniquement."}),
                )
            }
            "collect.selection" => {
                let ids = a["ids"]
                    .as_array()
                    .filter(|v| v.len() <= 100)
                    .ok_or(INVALID)?;
                let mut selected = BTreeSet::new();
                for v in ids {
                    let id = v
                        .as_str()
                        .filter(|id| !id.trim().is_empty() && id.encode_utf16().count() <= 80)
                        .ok_or(INVALID)?;
                    if !selected.insert(id) {
                        return Err(INVALID);
                    }
                }
                let sources = s["sources"].as_array_mut().ok_or(BAD)?;
                if selected
                    .iter()
                    .any(|id| !sources.iter().any(|r| r["id"] == *id))
                {
                    return Err(UNKNOWN);
                }
                for src in sources {
                    src["includedInCampaign"] =
                        json!(src["id"].as_str().is_some_and(|id| selected.contains(id)))
                }
                Ok(json!({"settings":s,"revision":revision.checked_add(1).ok_or(BAD)?}))
            }
            "collect.campaign" => {
                let selected = s["sources"]
                    .as_array()
                    .filter(|v| v.len() <= 100)
                    .ok_or(BAD)?
                    .iter()
                    .filter(|r| r["includedInCampaign"] == true);
                let mut report = vec![];
                let mut receipts = vec![];
                for src in selected {
                    if src["url"] != URL || field(src, "id", 80)?.is_empty() {
                        return Err(UNKNOWN);
                    }
                    let began = team::stamp();
                    let read = self.source_copy()?;
                    report.push(json!({"id":src["id"],"name":field(src,"name",200)?,"startedAt":began,"finishedAt":read["at"],"state":"Terminé","rows":read["rows"],"detail":read["status"],"path":""}));
                    receipts.push(read);
                }
                if report.is_empty() {
                    return Err(EMPTY);
                }
                s["activeSourceId"] = report.last().ok_or(BAD)?["id"].clone();
                self.collector.history.extend(receipts);
                self.recent_collection();
                Ok(json!({"sources":report,"path":"","simulated":true}))
            }
            "collect.run" | "collect.manual" | "library.loadRecords" => {
                let read = self.source_copy()?;
                self.collector.history.push(read.clone());
                self.recent_collection();
                Ok(json!({"simulated":true,"path":"","nativePath":"","excelPath":"","run":read}))
            }
            _ => Err(BAD),
        }
    }
    pub(in super::super) fn recent_collection(&mut self) {
        self.archive_id = None;
        if let Some(table) = self.collector.live.take() {
            self.table = table;
            self.seed_people = super::technicians(&self.table);
        }
        self.selection = None;
        self.configuration_draft = None;
        self.terrain.selection_reset();
        let excess = self.collector.history.len().saturating_sub(100);
        self.collector.history.drain(..excess);
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_collection_browser_revision_and_replay_are_isolated() {
        let mut d = Demo::open(Value::Null).unwrap();
        let mut s = json!({});
        d.simulation_settings(&mut s);
        let pages = d.collect("collect.connect", &json!({}), &mut s, 7).unwrap();
        let rev = &pages["pages"][0]["revision"];
        let tables = d
            .collect("collect.inspect", &json!({"revision":rev}), &mut s, 7)
            .unwrap();
        assert_eq!(tables[0]["rowCount"], 60);
        assert_eq!(
            d.collect("collect.table", &json!({"revision":rev}), &mut s, 7)
                .unwrap_err(),
            OLD
        );
        let chosen = d
            .collect(
                "collect.table",
                &json!({"revision":tables[0]["revision"]}),
                &mut s,
                7,
            )
            .unwrap();
        let read = d.collect("collect.manual", &chosen, &mut s, 7).unwrap();
        assert_eq!(read["run"]["rows"], 60);
        for kind in ["ready", "next", "table"] {
            let r = d
                .collect("collect.pick", &json!({"kind":kind}), &mut s, 7)
                .unwrap();
            assert_eq!(r["selector"], s[format!("{kind}Selector")]);
        }
        assert!(
            d.collect("collect.pick", &json!({"kind":"url"}), &mut s, 7)
                .is_err()
        );
        let (data, n) = d.collect_csv().unwrap();
        assert_eq!(n, 60);
        assert!(data.starts_with(b"\xef\xbb\xbf\"ID\";"));
        assert_eq!(crate::document::hash(data), read["run"]["digest"]);
    }
    #[test]
    fn original_campaign_validates_every_source_before_committing_and_never_joins_rows() {
        let mut d = Demo::open(Value::Null).unwrap();
        let mut s = json!({});
        d.simulation_settings(&mut s);
        let id = s["activeSourceId"].clone();
        let before = s.clone();
        for bad in [json!([id, id]), json!(["unknown"]), json!([""])] {
            assert!(
                d.collect(
                    "collect.selection",
                    &json!({"revision":7,"ids":bad}),
                    &mut s,
                    7
                )
                .is_err()
            );
            assert_eq!(before, s);
        }
        let a = json!({"revision":7,"ids":[]});
        d.collect("collect.selection", &a, &mut s, 7).unwrap();
        assert_eq!(
            d.collect("collect.campaign", &json!({}), &mut s, 8)
                .unwrap_err(),
            EMPTY
        );
        s["sources"]
            .as_array_mut()
            .unwrap()
            .push(json!({"id":"other","name":"Seconde","url":URL}));
        d.collect(
            "collect.selection",
            &json!({"revision":8,"ids":[id,"other"]}),
            &mut s,
            8,
        )
        .unwrap();
        let result = d
            .collect("collect.campaign", &json!({"revision":9}), &mut s, 9)
            .unwrap();
        assert_eq!(result["sources"][0]["rows"], 60);
        assert_eq!(result["sources"][1]["rows"], 60);
        assert_eq!(d.collector.history.len(), 2);
        assert_eq!(d.table.rows().len(), 60);
    }
}
