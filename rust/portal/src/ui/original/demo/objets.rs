//! In-memory local object discovery, collection and search over Demo's 60 seeded rows.
//! Never simulates remote GLPI access or disk attachment downloads.
use super::{BAD, Demo, Local, team};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "objects.archives",
    "objects.discover",
    "objects.collect",
    "objects.search",
    "objects.open",
];

const ERR_UNKNOWN_MODULE: &str = "Module absent du relevé local de simulation.";
const ERR_TICKET_NOT_FOUND: &str = "Ticket absent du relevé de simulation.";
const ERR_NO_REMOTE_OPEN: &str = "Aucun accès GLPI distant en simulation : seule l’ouverture locale d’un ticket du relevé est disponible.";
const ERR_NO_REMOTE_DOCS: &str = "Le téléchargement des pièces jointes GLPI nécessite un accès distant et un dossier local hors simulation.";

#[derive(Default)]
pub(super) struct State {
    archives: BTreeMap<String, ModuleArchive>,
}

#[derive(Clone)]
struct ModuleArchive {
    module: String,
    expected: usize,
    complete: bool,
    observed_at: String,
    entries: Vec<ObjectRecord>,
}

#[derive(Clone)]
struct ObjectRecord {
    module: String,
    id: String,
    title: String,
    headers: Vec<String>,
    cells: Vec<String>,
    fields: BTreeMap<String, String>,
}

fn opt_text<'a>(a: &'a Value, key: &str, max_utf16: usize) -> Local<&'a str> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= max_utf16 && !s.contains('\0') => {
            Ok(s.trim())
        }
        _ => Err(BAD),
    }
}

fn opt_bool(a: &Value, key: &str) -> Local<bool> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(false),
        Some(Value::Bool(b)) => Ok(*b),
        _ => Err(BAD),
    }
}

fn opt_usize(a: &Value, key: &str) -> Local<usize> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(0),
        Some(v) => usize::try_from(v.as_u64().ok_or(BAD)?).map_err(|_| BAD),
    }
}

impl Demo {
    pub(in crate::ui::original) fn objets(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        match op {
            "objects.archives" => Ok(self.objects_archives()),
            "objects.discover" => Ok(self.objects_discover()),
            "objects.collect" => self.objects_collect(a),
            "objects.search" => self.objects_search(a),
            "objects.open" => self.objects_open(a, rev),
            "objects.documents" => Err(ERR_NO_REMOTE_DOCS),
            _ => Err(BAD),
        }
    }

    fn build_module_records(&self, module: &str, include_fields: bool) -> Local<Vec<ObjectRecord>> {
        let rows = self.table.rows();
        match module {
            "ticket" => {
                let mut out = Vec::with_capacity(rows.len());
                for (i, r) in rows.iter().enumerate() {
                    let mut fields = BTreeMap::new();
                    if include_fields {
                        let sections = self.sections(i)?;
                        fields.insert(
                            "Entrées de journal".to_owned(),
                            sections[1].rows.len().to_string(),
                        );
                        if !r[22].trim().is_empty() {
                            fields.insert("Solution".to_owned(), r[22].clone());
                        }
                    }
                    out.push(ObjectRecord {
                        module: "ticket".to_owned(),
                        id: r[0].clone(),
                        title: r[1].clone(),
                        headers: self.table.headers.clone(),
                        cells: r.clone(),
                        fields,
                    });
                }
                Ok(out)
            }
            "location" => {
                let mut by_site: BTreeMap<String, (usize, usize, BTreeSet<String>)> =
                    BTreeMap::new();
                for r in rows {
                    let site = r[19].trim();
                    if site.is_empty() {
                        continue;
                    }
                    let entry = by_site.entry(site.to_owned()).or_default();
                    entry.0 += 1;
                    if !matches!(r[2].as_str(), "Résolu" | "Clos") {
                        entry.1 += 1;
                    }
                    if !r[8].trim().is_empty() {
                        entry.2.insert(r[8].trim().to_owned());
                    }
                }
                let headers = vec![
                    "Lieu".to_owned(),
                    "Tickets".to_owned(),
                    "Actifs".to_owned(),
                    "Catégories".to_owned(),
                ];
                Ok(by_site
                    .into_iter()
                    .enumerate()
                    .map(|(idx, (site, (total, active, cats)))| {
                        let cats_str = cats.into_iter().collect::<Vec<_>>().join(", ");
                        let mut fields = BTreeMap::new();
                        if include_fields {
                            fields.insert(
                                "Source".to_owned(),
                                "Agrégé depuis le relevé local".to_owned(),
                            );
                        }
                        ObjectRecord {
                            module: "location".to_owned(),
                            id: (idx + 1).to_string(),
                            title: site.clone(),
                            headers: headers.clone(),
                            cells: vec![site, total.to_string(), active.to_string(), cats_str],
                            fields,
                        }
                    })
                    .collect())
            }
            "user" => {
                let mut by_person: BTreeMap<String, (BTreeSet<&'static str>, usize)> =
                    BTreeMap::new();
                for r in rows {
                    let tech = r[7].trim();
                    if !tech.is_empty() {
                        let e = by_person.entry(tech.to_owned()).or_default();
                        e.0.insert("Technicien");
                        e.1 += 1;
                    }
                    let req = r[6].trim();
                    if !req.is_empty() {
                        let e = by_person.entry(req.to_owned()).or_default();
                        e.0.insert("Demandeur");
                        e.1 += 1;
                    }
                }
                let headers = vec![
                    "Nom".to_owned(),
                    "Rôles observés".to_owned(),
                    "Tickets liés".to_owned(),
                ];
                Ok(by_person
                    .into_iter()
                    .enumerate()
                    .map(|(idx, (name, (roles, count)))| {
                        let roles_str = roles.into_iter().collect::<Vec<_>>().join(" / ");
                        ObjectRecord {
                            module: "user".to_owned(),
                            id: (idx + 1).to_string(),
                            title: name.clone(),
                            headers: headers.clone(),
                            cells: vec![name, roles_str, count.to_string()],
                            fields: BTreeMap::new(),
                        }
                    })
                    .collect())
            }
            "group" => {
                let mut by_group: BTreeMap<String, usize> = BTreeMap::new();
                for r in rows {
                    for g in r[14].lines().map(str::trim).filter(|s| !s.is_empty()) {
                        *by_group.entry(g.to_owned()).or_default() += 1;
                    }
                }
                let headers = vec!["Groupe".to_owned(), "Tickets liés".to_owned()];
                Ok(by_group
                    .into_iter()
                    .enumerate()
                    .map(|(idx, (name, count))| ObjectRecord {
                        module: "group".to_owned(),
                        id: (idx + 1).to_string(),
                        title: name.clone(),
                        headers: headers.clone(),
                        cells: vec![name, count.to_string()],
                        fields: BTreeMap::new(),
                    })
                    .collect())
            }
            "itilcategory" => {
                let mut by_cat: BTreeMap<String, (usize, usize)> = BTreeMap::new();
                for r in rows {
                    let cat = r[8].trim();
                    if cat.is_empty() {
                        continue;
                    }
                    let e = by_cat.entry(cat.to_owned()).or_default();
                    e.0 += 1;
                    if matches!(r[2].as_str(), "Résolu" | "Clos") {
                        e.1 += 1;
                    }
                }
                let headers = vec![
                    "Catégorie".to_owned(),
                    "Tickets".to_owned(),
                    "Résolus ou clos".to_owned(),
                ];
                Ok(by_cat
                    .into_iter()
                    .enumerate()
                    .map(|(idx, (cat, (total, resolved)))| ObjectRecord {
                        module: "itilcategory".to_owned(),
                        id: (idx + 1).to_string(),
                        title: cat.clone(),
                        headers: headers.clone(),
                        cells: vec![cat, total.to_string(), resolved.to_string()],
                        fields: BTreeMap::new(),
                    })
                    .collect())
            }
            _ => Err(ERR_UNKNOWN_MODULE),
        }
    }

    fn local_modules(&self) -> Vec<(&'static str, &'static str, usize)> {
        let defs: [(&'static str, &'static str); 5] = [
            ("ticket", "Tickets"),
            ("location", "Lieux"),
            ("user", "Techniciens et demandeurs"),
            ("group", "Groupes"),
            ("itilcategory", "Catégories"),
        ];
        defs.into_iter()
            .filter_map(|(key, label)| {
                let count = self.build_module_records(key, false).ok()?.len();
                (count > 0).then_some((key, label, count))
            })
            .collect()
    }

    fn objects_discover(&self) -> Value {
        Value::Array(
            self.local_modules()
                .into_iter()
                .map(|(key, label, count)| {
                    json!({
                        "key": key,
                        "label": label,
                        "count": count
                    })
                })
                .collect(),
        )
    }

    fn objects_archives(&self) -> Value {
        Value::Array(
            self.objets
                .archives
                .values()
                .map(|a| {
                    json!({
                        "module": a.module,
                        "records": a.entries.len(),
                        "expected": a.expected,
                        "complete": a.complete,
                        "observedAt": a.observed_at
                    })
                })
                .collect(),
        )
    }

    fn objects_collect(&mut self, a: &Value) -> Local<Value> {
        let selected = opt_text(a, "module", 80)?;
        let _restart = opt_bool(a, "restart")?;
        let include_fields = opt_bool(a, "fields")?;
        let available = self.local_modules();
        let targets: Vec<&'static str> = if selected.is_empty() {
            available.into_iter().map(|(k, _, _)| k).collect()
        } else {
            let found = available
                .into_iter()
                .find(|(k, _, _)| *k == selected)
                .map(|(k, _, _)| k)
                .ok_or(ERR_UNKNOWN_MODULE)?;
            vec![found]
        };

        let stamp = team::stamp();
        let mut completed = 0usize;
        for module in targets {
            let entries = self.build_module_records(module, include_fields)?;
            let expected = entries.len();
            self.objets.archives.insert(
                module.to_owned(),
                ModuleArchive {
                    module: module.to_owned(),
                    expected,
                    complete: true,
                    observed_at: stamp.clone(),
                    entries,
                },
            );
            completed += 1;
        }
        Ok(json!({ "completed": completed, "failures": [] }))
    }

    pub(super) fn object_archive(&self, a: &Value) -> Local<(Vec<u8>, usize)> {
        use std::io::Write;
        let module = opt_text(a, "module", 80)?;
        let mut out = Vec::new();
        let mut count = 0;
        let mut line = |v: Value| -> Local<()> {
            writeln!(out, "{v}").map_err(|_| BAD)?;
            if out.len() > 16 * 1024 * 1024 {
                return Err("Archive trop volumineuse.");
            }
            Ok(())
        };
        line(
            json!({"kind":"glpi-object-archive","version":1,"installation":"simulation.glpi-pilot.invalid"}),
        )?;
        let modules = self
            .objets
            .archives
            .values()
            .filter(|m| module.is_empty() || module == m.module)
            .collect::<Vec<_>>();
        if modules.is_empty() {
            return Err(ERR_UNKNOWN_MODULE);
        }
        for m in &modules {
            line(
                json!({"kind":"module","module":m.module,"archived":m.entries.len(),"expected":m.expected,"complete":m.complete,"observedAt":m.observed_at,"headers":m.entries.first().map(|r|&r.headers)}),
            )?;
        }
        for m in modules {
            for r in &m.entries {
                line(
                    json!({"kind":"object","module":r.module,"id":r.id,"title":r.title,"cells":r.cells,"fields":r.fields}),
                )?;
                count += 1;
            }
        }
        Ok((out, count))
    }
    fn objects_search(&self, a: &Value) -> Local<Value> {
        let module_filter = opt_text(a, "module", 80)?;
        let raw_text = opt_text(a, "text", 300)?;
        let offset = opt_usize(a, "offset")?;
        // Same as the original archive query. A phrase must occur inside a
        // single field and the numeric identifier is matched as a whole.
        let query = raw_text.to_ascii_lowercase();
        let mut matches = Vec::new();
        for (mod_key, archive) in &self.objets.archives {
            if !module_filter.is_empty() && mod_key != module_filter {
                continue;
            }
            for rec in &archive.entries {
                if !query.is_empty()
                    && rec.id != raw_text
                    && !std::iter::once(&rec.title)
                        .chain(&rec.cells)
                        .chain(rec.fields.values())
                        .any(|v| v.to_ascii_lowercase().contains(&query))
                {
                    continue;
                }
                matches.push(rec);
            }
        }

        matches.sort_by_key(|r| (&r.module, r.id.len(), &r.id));
        let more = matches.len() > offset.saturating_add(50);
        let rows: Vec<Value> = matches
            .into_iter()
            .skip(offset)
            .take(50)
            .map(|rec| {
                let mut truncated = false;
                let cells: Vec<String> = rec
                    .cells
                    .iter()
                    .map(|c| {
                        if c.chars().count() > 2000 {
                            truncated = true;
                            c.chars().take(2000).collect()
                        } else {
                            c.clone()
                        }
                    })
                    .collect();
                json!({
                    "module": rec.module,
                    "id": rec.id,
                    "title": rec.title,
                    "headers": rec.headers,
                    "cells": cells,
                    "fields": rec.fields,
                    "truncated": truncated
                })
            })
            .collect();

        Ok(json!({ "rows": rows, "more": more }))
    }

    fn objects_open(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let module = opt_text(a, "module", 80)?;
        let id = opt_text(a, "id", 20)?;
        if module == "ticket" && !id.is_empty() {
            let row = self
                .table
                .rows()
                .iter()
                .position(|r| r[0] == id)
                .ok_or(ERR_TICKET_NOT_FOUND)?;
            self.ticket_op(
                "workplace.ticket.open",
                &json!({ "rowIndex": row, "revision": rev }),
                rev,
            )?;
            return Ok(json!({
                "opened": true,
                "simulated": true,
                "ticketKey": self.key(row)
            }));
        }
        Err(ERR_NO_REMOTE_OPEN)
    }
}

#[cfg(test)]
mod tests {
    use super::super::time;
    use super::*;

    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    #[test]
    fn discover_collect_and_search_derive_all_records_from_demo_rows() {
        let mut d = demo();
        assert_eq!(
            d.objets("objects.archives", &json!({}), 1)
                .unwrap()
                .as_array()
                .unwrap()
                .len(),
            0
        );

        let discovered = d.objets("objects.discover", &json!({}), 1).unwrap();
        let mods = discovered.as_array().unwrap();
        assert_eq!(mods.len(), 5);
        assert_eq!(mods[0]["key"], "ticket");
        assert_eq!(mods[0]["count"], 60);

        // Reject unknown module.
        assert_eq!(
            d.objets("objects.collect", &json!({ "module": "inconnu" }), 1)
                .unwrap_err(),
            ERR_UNKNOWN_MODULE
        );

        // Collect all discovered local modules with fields.
        let report = d
            .objets("objects.collect", &json!({ "fields": true }), 1)
            .unwrap();
        assert_eq!(report["completed"], 5);
        assert_eq!(report["failures"].as_array().unwrap().len(), 0);

        let archives = d.objets("objects.archives", &json!({}), 1).unwrap();
        assert_eq!(archives.as_array().unwrap().len(), 5);

        // Search tickets with pagination (60 rows -> page 0 has 50 + more=true, page 1 has 10 + more=false).
        let page0 = d
            .objets(
                "objects.search",
                &json!({ "module": "ticket", "offset": 0 }),
                1,
            )
            .unwrap();
        assert_eq!(page0["rows"].as_array().unwrap().len(), 50);
        assert_eq!(page0["more"], true);
        assert!(page0["rows"][0]["fields"]["Entrées de journal"].is_string());

        let page1 = d
            .objets(
                "objects.search",
                &json!({ "module": "ticket", "offset": 50 }),
                1,
            )
            .unwrap();
        assert_eq!(page1["rows"].as_array().unwrap().len(), 10);
        assert_eq!(page1["more"], false);

        // Search locations derived from column 19 ("Site exemple A").
        let loc = d
            .objets(
                "objects.search",
                &json!({ "module": "location", "text": "Site exemple A" }),
                1,
            )
            .unwrap();
        assert_eq!(loc["rows"].as_array().unwrap().len(), 1);
        assert_eq!(loc["rows"][0]["title"], "Site exemple A");
    }

    #[test]
    fn open_allows_local_ticket_only_and_refuses_remote_access_and_documents() {
        let mut d = demo();
        let opened = d
            .objets("objects.open", &json!({ "module": "ticket", "id": "4" }), 9)
            .unwrap();
        assert_eq!(opened["opened"], true);
        assert_eq!(opened["ticketKey"], d.key(3));

        assert_eq!(
            d.objets(
                "objects.open",
                &json!({ "module": "ticket", "id": "999" }),
                9
            )
            .unwrap_err(),
            ERR_TICKET_NOT_FOUND
        );
        assert_eq!(
            d.objets("objects.open", &json!({ "module": "location" }), 9)
                .unwrap_err(),
            ERR_NO_REMOTE_OPEN
        );
        assert_eq!(
            d.objets("objects.documents", &json!({}), 9).unwrap_err(),
            ERR_NO_REMOTE_DOCS
        );
    }
}
