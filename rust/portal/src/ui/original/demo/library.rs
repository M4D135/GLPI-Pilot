//! In-memory library for the original 60-ticket exercise. Never touches the live cache.
use super::{BAD, Demo, Local, Value, json, team};
use glpi_pilot::context::plain;
pub(super) mod sim;

pub(in super::super) const OPS: &[&str] = &[
    "library.settings.save",
    "library.folder.pick",
    "library.sharedFolder.pick",
    "library.connection.test",
    "library.sync",
    "library.tick",
    "library.get",
    "library.search",
    "library.ticket",
    "library.reference",
    "library.open",
    "library.capture",
    "library.capture.latest",
    "library.capture.entries",
];
const SITE: &str = "simulation.glpi-pilot.invalid";
const MISSING: &str = "Ticket absent de la bibliothèque de simulation.";
#[derive(Default)]
pub(super) struct Snapshot {
    rows: Vec<Record>,
    run: Value,
}
struct Record {
    doc: Value,
    search: String,
    citations: Vec<(String, Value)>,
}

pub(super) fn field<'a>(args: &'a Value, k: &str, n: usize) -> Local<&'a str> {
    match args.get(k) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= n && !s.contains('\0') => Ok(s),
        _ => Err(BAD),
    }
}
pub(super) fn page(args: &Value, default: u64) -> Local<(u64, u64)> {
    let get = |key: &str, d: u64| args.get(key).map_or(Ok(d), |v| v.as_u64().ok_or(BAD));
    let (skip, take) = (get("offset", 0)?, get("limit", default)?);
    if skip > 1_000_000 || !(1..=100).contains(&take) {
        return Err(BAD);
    }
    Ok((skip, take))
}
fn flag(args: &Value, k: &str) -> Local<bool> {
    args.get(k).map_or(Ok(false), |v| v.as_bool().ok_or(BAD))
}
impl Demo {
    pub(in crate::ui::original) fn local_answer(
        &mut self,
        q: &str,
        installation: &str,
    ) -> Local<Value> {
        if !matches!(installation, "" | SITE) {
            return Err(MISSING);
        }
        let mut search = crate::library::resolution::assistant::Search::new(q)?;
        if self.library.rows.is_empty() {
            self.library = self.snapshot()?;
        }
        for row in &self.library.rows {
            let doc = &row.doc;
            if !matches!(doc["status"].as_str(), Some("Résolu" | "Clos")) {
                continue;
            }
            let history = doc["detail"]["sections"][1]["data"]["rows"]
                .as_array()
                .ok_or(BAD)?;
            let Some(solution) = history
                .iter()
                .find(|r| r[0] == "Solution")
                .and_then(|r| r[3].as_str())
            else {
                continue;
            };
            let source = crate::library::resolution::Evidence {
                number: doc["ticket"]["id"]
                    .as_str()
                    .ok_or(BAD)?
                    .parse()
                    .map_err(|_| BAD)?,
                title: doc["title"].as_str().ok_or(BAD)?.to_owned(),
                solution: solution.into(),
                revision: 1,
            };
            search.offer(
                doc["key"].as_str().ok_or(BAD)?,
                doc["ticket"].clone(),
                &source,
                history.iter().filter_map(|r| r[3].as_str()),
            );
        }
        Ok(search.answer(true))
    }
    fn snapshot(&self) -> Local<Snapshot> {
        self.snapshot_rows(&(0..self.table.rows().len()).collect::<Vec<_>>())
    }
    pub(super) fn snapshot_rows(&self, indices: &[usize]) -> Local<Snapshot> {
        let start = team::stamp();
        let mut data = Vec::new();
        let mut keys = std::collections::BTreeSet::new();
        for &i in indices {
            let r = self.table.rows().get(i).ok_or(BAD)?;
            if !keys.insert(&r[0]) || r[0].is_empty() {
                return Err(BAD);
            }
            let ticket = self.calendar_ticket(i);
            let mut citations = Vec::new();
            let mut content = Vec::new();
            let mut sections = Vec::new();
            for section in self.sections(i)? {
                for row in &section.rows {
                    let text = row.join(" · ");
                    let norm = plain(&text);
                    content.push(norm.clone());
                    let solution = section.kind != "fields" && row.iter().any(|v| v == "Solution");
                    citations.push((norm,json!({"section":section.name,"excerpt":text.chars().take(400).collect::<String>(),
          "observedAt":start,"current":true,"isSolution":solution})));
                }
                sections.push(json!({"name":section.name,"kind":section.kind,"data":{"headers":section.headers,"rows":section.rows}}));
            }
            let doc = json!({"key":self.key(i),"installation":SITE,"ticket":ticket,"title":r[1],"status":r[2],
      "lastModifiedRaw":r[3],"readAt":start,"conflicts":0,"detailComplete":true,"detailsCurrent":true,
      "detail":{"readAt":start,"ticket":ticket,"title":r[1],"sections":sections}});
            data.push(Record {
                doc,
                search: content.join(" "),
                citations,
            });
        }
        let total = data.len();
        let verified = total > 0
            && total == indices.len()
            && data
                .iter()
                .zip(indices)
                .all(|(item, &i)| item.doc["ticket"]["id"] == self.table.rows()[i][0]);
        if !verified {
            return Err(BAD);
        }
        let run = json!({"runId":team::guid()?,"startedAt":start,"completedAt":team::stamp(),"status":"completed",
    "message":format!("{total} fiches fictives relues dans la simulation. Aucun accès à GLPI."),
    "processed":total,"targeted":total,"read":total,"failed":0,"partial":0,"conflicts":0,
    "unconfirmed":0,"retryCount":0,"finalScopeVerified":verified});
        Ok(Snapshot { rows: data, run })
    }
    pub(super) fn library(&mut self, op: &str, args: &Value) -> Local<Value> {
        match op {
            "library.settings.save" => return sim::settings_save(&mut self.sim_library, args),
            "library.folder.pick" => return Ok(sim::folder_pick()),
            "library.sharedFolder.pick" => return Ok(sim::shared_folder_pick()),
            "library.connection.test" => return Ok(sim::connection_test()),
            "library.tick" => return sim::tick(self),
            "library.sync" => return sim::sync(self),
            _ => (),
        }
        if op == "library.capture" {
            let mode = field(args, "mode", 32)?;
            if !matches!(mode, "" | "incremental" | "all")
                || args
                    .as_object()
                    .is_some_and(|o| o.keys().any(|k| k != "mode"))
            {
                return Err("Seule la relecture du relevé de simulation complet est disponible.");
            }
            self.library = self.snapshot()?;
            return Ok(self.library.run.clone());
        }
        if op == "library.capture.latest" {
            return Ok(self.library.run.clone());
        }
        if op == "library.capture.entries" {
            return self.library.entries(args);
        }
        if self.library.rows.is_empty() {
            self.library = self.snapshot()?
        }
        let rows = &self.library.rows;
        match op {
            "library.get" => {
                let n = rows.len();
                let resolved = rows
                    .iter()
                    .filter(|x| x.doc["ticket"]["active"] == false)
                    .count();
                Ok(
                    json!({"stats":{"ticketCount":n,"contentCount":n,"resolvedCount":resolved,"conflictCount":0,"pendingCount":0},
        "sources":[{"installation":SITE,"label":"GLPI de simulation","ticketCount":n}],
        "settings":self.sim_library.public_settings(),"sync":self.sim_library.sync_public(),
        "team":{"pending":self.space.pending_count()},"relaisExport":{"available":false,"message":"La simulation reste en mémoire."}}),
                )
            }
            "library.search" => self.library.search(args),
            "library.reference" => {
                let mut result =
                    crate::library::lookup("https://simulation.glpi-pilot.invalid", args, |_| {
                        Ok(None)
                    })?;
                if let Some(r) = rows.iter().find(|r| {
                    r.doc["ticket"]["id"]
                        == args["id"]
                            .as_str()
                            .unwrap_or_default()
                            .trim_start_matches('0')
                }) {
                    result["found"] = json!(true);
                    result["key"] = r.doc["key"].clone();
                    result["ticket"] = r.doc["ticket"].clone();
                }
                Ok(result)
            }
            "library.open" | "library.ticket" => {
                let key = field(args, "key", 200)?;
                let record = rows.iter().find(|r| r.doc["key"] == key).ok_or(MISSING)?;
                if op == "library.open" {
                    return Ok(json!({"opened":true,"simulation":true}));
                }
                Ok(record.doc.clone())
            }
            _ => Err(BAD),
        }
    }
}
impl Snapshot {
    fn entries(&self, args: &Value) -> Local<Value> {
        let id = field(args, "runId", 32)?;
        if id.is_empty() || self.run["runId"] != id {
            return Err("Collecte absente de la simulation.");
        }
        let (offset, limit) = page(args, 50)?;
        let retry = flag(args, "retryOnly")?;
        let rows = if retry {
            &self.rows[..0]
        } else {
            &self.rows[..]
        };
        let items: Vec<_> = rows
            .iter()
            .skip(offset as usize)
            .take(limit as usize)
            .map(|x| {
                json!({
     "ticketId":x.doc["ticket"]["id"],"ticketKey":x.doc["key"],"hasContent":true,"retryable":false,
     "stateLabel":"Contenu lu","message":"Fiche et historique de la simulation."})
            })
            .collect();
        Ok(json!({"items":items,"total":rows.len(),"offset":offset,"limit":limit}))
    }
    fn search(&self, args: &Value) -> Local<Value> {
        let (offset, limit) = page(args, 25)?;
        let resolved = flag(args, "resolvedOnly")?;
        let site = field(args, "installation", 3000)?;
        let raw = field(args, "text", 2000)?.trim();
        let query = plain(raw);
        let tokens: Vec<_> = query.split_whitespace().take(20).collect();
        let id = raw.trim_start_matches('#');
        let mut hits = Vec::new();
        for rec in &self.rows {
            if !site.is_empty() && site != SITE || resolved && rec.doc["ticket"]["active"] != false
            {
                continue;
            }
            let exact = !id.is_empty() && rec.doc["ticket"]["id"] == id;
            let score = tokens.iter().filter(|w| rec.search.contains(**w)).count();
            if !exact && !raw.is_empty() && score == 0 {
                continue;
            }
            hits.push((std::cmp::Reverse((exact, score)), rec));
        }
        hits.sort_by_key(|v| v.0);
        let total = hits.len();
        let rows: Vec<_> = hits
            .into_iter()
            .skip(offset as usize)
            .take(limit as usize)
            .map(|(_, rec)| {
                let mut summary = rec.doc.clone();
                summary.as_object_mut().unwrap().remove("detail");
                let mut selected: Vec<_> = rec
                    .citations
                    .iter()
                    .filter(|(norm, c)| {
                        tokens.iter().any(|t| norm.contains(t))
                            || resolved && c["isSolution"] == true
                    })
                    .collect();
                selected.sort_by_key(|(_, c)| resolved && c["isSolution"] != true);
                summary["citations"] = json!(
                    selected
                        .into_iter()
                        .take(3)
                        .map(|(_, c)| c)
                        .collect::<Vec<_>>()
                );
                summary
            })
            .collect();
        Ok(json!({"total":total,"rows":rows,"offset":offset,"limit":limit}))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn answer_points_open_the_same_retained_ticket_and_exclude_personal_notes() {
        let mut d = Demo::open(Value::Null).unwrap();
        d.reader
            .personal
            .insert(3, json!({"notes":"note-invisible"}));
        let q = d.table.rows()[3][1].clone();
        let reply = d.local_answer(&q, SITE).unwrap();
        assert_eq!(reply["simulated"], true);
        assert!(reply["total"].as_u64().unwrap() > 0);
        for (src, point) in reply["sources"]
            .as_array()
            .unwrap()
            .iter()
            .zip(reply["points"].as_array().unwrap())
        {
            let opened = d
                .library("library.ticket", &json!({"key":point["sourceKey"]}))
                .unwrap();
            assert_eq!(src["ticket"]["id"], opened["ticket"]["id"]);
            assert_eq!(src["excerpt"], point["quote"]);
            assert!(
                opened["detail"]["sections"][1]["data"]["rows"]
                    .as_array()
                    .unwrap()
                    .iter()
                    .any(|r| r[0] == "Solution" && r[3] == point["quote"])
            );
        }
        assert!(!reply.to_string().contains("note-invisible"));
        assert!(d.local_answer(&q, "autre").is_err());
        assert_eq!(
            d.local_answer("bonjour problème", SITE).unwrap()["total"],
            0
        );
    }
    #[test]
    fn capture_is_scoped_keeps_history_and_omits_personal_data() {
        let mut d = Demo::open(Value::Null).unwrap();
        d.reader
            .personal
            .insert(3, json!({"notes":"privée-unique"}));
        assert_eq!(
            d.library("library.capture.latest", &json!({})).unwrap(),
            Value::Null
        );
        let run = d
            .library("library.capture", &json!({"mode":"all"}))
            .unwrap();
        assert_eq!(run["processed"], 60);
        assert_eq!(
            d.library("library.capture.latest", &json!({})).unwrap(),
            run
        );
        let key = d.key(3);
        let result = d
            .library("library.search", &json!({"text":"#4","resolvedOnly":true}))
            .unwrap();
        assert_eq!(result["rows"][0]["key"], key);
        assert_eq!(
            d.library("library.search", &json!({"resolvedOnly":true}))
                .unwrap()["total"],
            20
        );
        assert_eq!(
            d.library("library.search", &json!({"installation":"ailleurs"}))
                .unwrap()["total"],
            0
        );
        let doc = d.library("library.ticket", &json!({"key":key})).unwrap();
        let hit = d.library("library.reference", &doc["ticket"]).unwrap();
        assert_eq!(hit["key"], key);
        assert_eq!(hit["found"], true);
        assert_eq!(
            doc["detail"]["sections"][1]["data"]["rows"]
                .as_array()
                .unwrap()
                .len(),
            4
        );
        assert!(!doc.to_string().contains("privée-unique"));
        assert!(
            d.library("library.ticket", &json!({"key":"étranger"}))
                .is_err()
        );
        let page = json!({"runId":run["runId"],"offset":58,"limit":5});
        assert_eq!(
            d.library("library.capture.entries", &page).unwrap()["items"]
                .as_array()
                .unwrap()
                .len(),
            2
        );
        assert!(
            d.library("library.capture", &json!({"mode":"all","ids":["7"]}))
                .is_err()
        );
        assert!(d.library("library.capture.entries", &page).is_ok());
        d.library("library.capture", &json!({"mode":"incremental"}))
            .unwrap();
        assert!(d.library("library.capture.entries", &page).is_err());
    }
}
