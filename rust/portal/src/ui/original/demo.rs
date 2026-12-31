//! The exercise owns its table, basket and selections. No portal or private store is opened.
pub(super) mod apprentissage;
pub(super) mod automate;
pub(super) mod banc;
mod catalog;
pub(super) mod collecteur;
mod config;
pub(super) mod conflits;
pub(super) mod correspondance;
pub(super) mod demandes;
pub(super) mod documents;
pub(super) mod echanges;
pub(super) mod enrichissement;
pub(super) mod historique;
pub(super) mod imports;
pub(super) mod materiel;
pub(super) mod objets;
pub(super) mod poste;
pub(super) mod rapports;
pub(super) mod redaction;
pub(super) mod requetes;
pub(super) mod resolution;
pub(super) mod sources;
pub(super) mod synthese;
pub(super) mod tableaux;
pub(super) mod vues;
pub(super) use config::OPS as CONFIG_OPS;
mod collection;
mod library;
mod notes;
mod people;
pub(super) use collection::OPS as COLLECT_OPS;
pub(super) mod identity;
pub(super) mod terrain;
pub(super) use people::OPS as PEOPLE_OPS;
pub(super) use people::planning::OPS as PLAN_OPS;
pub(super) use terrain::OPS as TERRAIN_OPS;
mod sharing;
pub(super) use library::OPS as LIBRARY_OPS;
pub(super) use sharing::OPS as SHARED_OPS;
mod forms;
pub(super) use forms::OPS as FORM_OPS;
pub(in crate::ui::original) mod diary;
pub(super) mod personal;
mod reader;
use super::{Local, grid, home, team};
use chrono::NaiveDateTime;
use glpi_pilot::copies::lists::{List, demo};
pub(super) use reader::OPS as READER_OPS;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(super) const OPS: &[&str] = &[
    "app.demo",
    "records.test.exit",
    "records.quality",
    "records.list",
    "records.cell",
    "records.columns",
    "records.schema",
    "records.basket",
    "records.views",
    "workplace.scope",
    "calendar.tickets",
    "calendar.get",
    "calendar.preview",
    "calendar.save",
    "calendar.remove",
    "calendar.undo",
    "calendar.suggest",
    "calendar.shift",
    "calendar.reminders.check",
    "calendar.item",
    "calendar.forTicket",
];
const KEYS: [&str; 7] = [
    "active",
    "high",
    "overdue",
    "stale",
    "old",
    "pending",
    "unassigned",
];
const LABELS: [&str; 7] = [
    "Actifs",
    "Priorités hautes actives",
    "Échéance dépassée",
    "Sans modification ≥ 7 j",
    "Ouverts depuis ≥ 30 j",
    "En attente",
    "Sans technicien",
];
const STALE: &str = "Le périmètre a changé. Actualisez les priorités avant d’ouvrir leurs tickets.";
const BAD: &str = "Données de démonstration invalides.";
struct Selection {
    token: String,
    revision: u64,
    rows: [Vec<usize>; 7],
}
pub(super) struct Demo {
    pub(super) updates: super::updates::exercise::Exercise,
    table: List,
    book: diary::Book,
    tasks: [String; 6],
    historique: historique::State,
    archive_id: Option<String>,
    tableaux: tableaux::State,
    materiel: materiel::State,
    requetes: requetes::State,
    vues: vues::State,
    apprentissage: apprentissage::State,
    enrichissement: enrichissement::State,
    automate: automate::State,
    objets: objets::State,
    conflits: conflits::State,
    correspondance: correspondance::State,
    echanges: echanges::State,
    redaction: redaction::State,
    collecteur: collecteur::State,
    sources: sources::State,
    imports: imports::State,
    demandes: demandes::State,
    banc: banc::State,
    rapports: rapports::State,
    synthese: synthese::State,
    reader: reader::Reader,
    space: team::contributions::Space,
    pub(super) common: team::business::Business,
    configuration_draft: Option<config::Draft>,
    library: library::Snapshot,
    sim_library: library::sim::SimLibrary,
    notes: notes::Notes,
    people: people::People,
    collector: collection::Collection,
    terrain: terrain::Terrain,
    scenario: people::planning::Scenario,
    previous_scenario: Option<people::planning::Scenario>,
    actions: forms::Actions,
    seed_people: BTreeMap<String, String>,
    instance: String,
    opened: NaiveDateTime,
    selection: Option<Selection>,
    pub(super) previous: Value,
}
pub(super) fn now() -> Local<NaiveDateTime> {
    let utc: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
    crate::schedule::local_time(utc.timestamp()).ok_or("Date locale indisponible.")
}
fn time(s: &str) -> Local<NaiveDateTime> {
    NaiveDateTime::parse_from_str(s, "%d/%m/%Y %H:%M")
        .or_else(|_| NaiveDateTime::parse_from_str(s, "%d/%m/%Y %H:%M:%S"))
        .map_err(|_| BAD)
}
fn technicians(table: &List) -> BTreeMap<String, String> {
    table
        .rows()
        .iter()
        .filter(|r| !r[7].is_empty())
        .map(|r| (r[7].to_uppercase(), r[7].clone()))
        .collect()
}
fn classify(r: &[String], at: NaiveDateTime) -> Local<[bool; 6]> {
    if matches!(r[2].as_str(), "Résolu" | "Clos") {
        return Ok([false; 6]);
    }
    let pending = r[2] == "En attente";
    Ok([
        true,
        matches!(r[5].as_str(), "Haute" | "Très haute" | "Majeure"),
        !pending && time(&r[21])? < at,
        (at - time(&r[3])?).num_days() >= 7,
        (at - time(&r[4])?).num_days() >= 30,
        pending,
    ])
}
fn scope(table: &List, args: &Value, identity: &str) -> Local<Vec<usize>> {
    if args.get("mine").is_some_and(|v| !v.is_boolean()) {
        return Err(BAD);
    }
    if args["mine"] == true && identity.is_empty() {
        return Err("Sélectionner une identité pour filtrer les tickets attribués.");
    }
    if args
        .get("focusKeys")
        .is_some_and(|v| v.as_array().is_none_or(|a| !a.is_empty()))
        || args.get("focusKey").is_some_and(|v| v != "")
    {
        return Err("Aucun groupe enregistré dans la démonstration.");
    }
    let mut keys = BTreeSet::new();
    if let Some(value) = args.get("technicianKeys") {
        let known = technicians(table);
        for key in value.as_array().ok_or(BAD)? {
            let k = key.as_str().ok_or(BAD)?;
            if k != "@unassigned" && !known.contains_key(k) {
                return Err("Technicien inconnu.");
            }
            keys.insert(k);
        }
    }
    Ok(table
        .rows()
        .iter()
        .enumerate()
        .filter(|(_, r)| {
            if args["mine"] == true && r[7].to_uppercase() != identity {
                return false;
            }
            keys.is_empty()
                || if r[7].is_empty() {
                    keys.contains("@unassigned")
                } else {
                    keys.contains(r[7].to_uppercase().as_str())
                }
        })
        .map(|(i, _)| i)
        .collect())
}
impl Demo {
    pub(super) fn open(previous: Value) -> Local<Self> {
        Self::at(previous, now()?)
    }
    fn at(previous: Value, opened: NaiveDateTime) -> Local<Self> {
        let demo::Exercise { table, tasks } = demo::create(opened.date())?;
        if table.headers.len() != 23 || table.rows().iter().any(|r| r.len() != 23) {
            return Err(BAD);
        }
        Ok(Self {
            updates: Default::default(),
            previous,
            actions: Default::default(),
            common: team::business::Business::exercise(&table, &opened.and_utc().to_rfc3339())?,
            seed_people: technicians(&table),
            table,
            book: Default::default(),
            tasks,
            opened,
            historique: Default::default(),
            archive_id: None,
            tableaux: Default::default(),
            materiel: Default::default(),
            requetes: Default::default(),
            vues: Default::default(),
            apprentissage: Default::default(),
            enrichissement: Default::default(),
            automate: Default::default(),
            objets: Default::default(),
            conflits: Default::default(),
            correspondance: Default::default(),
            echanges: Default::default(),
            redaction: Default::default(),
            collecteur: Default::default(),
            sources: Default::default(),
            imports: Default::default(),
            demandes: Default::default(),
            banc: Default::default(),
            rapports: Default::default(),
            synthese: Default::default(),
            reader: Default::default(),
            space: Default::default(),
            configuration_draft: None,
            library: Default::default(),
            sim_library: Default::default(),
            notes: Default::default(),
            people: Default::default(),
            collector: Default::default(),
            terrain: Default::default(),
            scenario: people::planning::Scenario::new(opened.date()),
            previous_scenario: None,
            instance: team::guid()?,
            selection: None,
        })
    }
    pub(super) fn open_shared(&mut self, args: &Value, choose: bool) -> Local<()> {
        let next = self.common.load(args, choose, &self.table)?;
        self.archive_id = None;
        self.seed_people = technicians(&next);
        if self.resource_label(&self.people.identity).is_none() {
            self.people.identity.clear();
        }
        let current = std::mem::replace(&mut self.table, next);
        self.collector.live.get_or_insert(current);
        self.terrain.selection_reset();
        self.selection = None;
        self.configuration_draft = None;
        Ok(())
    }
    pub(super) fn invalidate_business(&mut self) {
        self.tableaux.invalidate_business()
    }
    pub(super) fn describe(&self, mut session: Value) -> Value {
        let title = "Démonstration · tickets fictifs";
        let n = self.table.rows().len();
        let demo = json!({"loaded":true,"title":title,"testFileName":title,"status":"Démonstration hors connexion","rows":n,"expectedTotal":n,"columns":self.table.headers.len(),
            "complete":true,"date":self.opened.format("%Y-%m-%dT%H:%M:%S").to_string(),"demo":true,"demoSimulation":true,"simulation":true,"testMode":true,"testSourceRows":n,"testFileReadComplete":true,
            "sourceKind":"demo","capabilities":{"ticketDetails":true,"ticketDetailsReason":"","automaticCollection":false}});
        session
            .as_object_mut()
            .unwrap()
            .extend(demo.as_object().unwrap().clone());
        if let Some(id) = &self.archive_id {
            session["historical"] = json!(true);
            session["snapshotId"] = json!(id);
            session["title"] = json!("Archive des tickets fictifs");
        }
        session
    }
    pub(super) fn read(
        &mut self,
        op: &str,
        args: &Value,
        session: &Value,
        settings: &Value,
        revision: u64,
    ) -> Local<Value> {
        if TERRAIN_OPS.contains(&op) {
            return self.correct(op, args, revision);
        }
        if PLAN_OPS.contains(&op) {
            return self.planning(op, args, revision);
        }
        if PEOPLE_OPS.contains(&op) {
            return self.people_op(op, args, revision);
        }
        if op == "library.capture"
            && (args.get("previewToken").is_some() || args.get("scope").is_some())
        {
            return self.capture_selection(args, revision);
        }
        if LIBRARY_OPS.contains(&op) {
            return self.library(op, args);
        }
        if SHARED_OPS.contains(&op) {
            if matches!(
                op,
                "workspace.publishPersonalNote"
                    | "workspace.operation.preview"
                    | "workspace.operation.apply"
            ) {
                return self.note_op(op, args, revision);
            }
            return self.share(op, args);
        }
        if FORM_OPS.contains(&op) {
            return self.form(op, args, revision);
        }
        if READER_OPS.contains(&op) {
            return self.ticket_op(op, args, revision);
        }
        match op {
            "calendar.suggest" => self.suggest_booking(args),
            "calendar.shift" => self.shift(args),
            "calendar.reminders.check" => self.reminders(args, std::time::SystemTime::now().into()),
            "calendar.save" | "calendar.remove" | "calendar.preview" | "calendar.undo" => {
                self.edit_booking(op, args)
            }
            "calendar.get" | "calendar.summary" | "calendar.item" | "calendar.forTicket" => {
                let found = self.calendar_search(args, session, settings, revision)?;
                let utc: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
                self.diary(
                    op,
                    args,
                    revision,
                    found.as_ref(),
                    utc.with_timezone(&chrono_tz::Europe::Paris).naive_local(),
                )
            }
            "calendar.tickets" => {
                let found = self.calendar_search(args, session, settings, revision)?;
                self.calendar_tickets(args, found.as_ref(), revision)
            }
            "workplace.scope" => {
                let roster = technicians(&self.table)
                    .into_iter()
                    .map(|(key, name)| json!({"key":key,"name":name}))
                    .collect::<Vec<_>>();
                let profile = home::read(
                    "dashboard.business.bootstrap",
                    &json!({}),
                    settings,
                    revision,
                )?;
                Ok(
                    json!({"profile":profile,"personalTechnician":self.people.identity,"technicians":roster}),
                )
            }
            "workplace.overview" => self.overview(args, revision, now()?),
            "workplace.overview.rows" => self.rows(args, revision),
            "records.views" => self.vues(op, args, revision),
            "records.columns" => self.columns(args, session, revision),
            "records.quality" => Ok(self.quality_report()),
            "records.list" => {
                let mut input = args.clone();
                let allowed = scope(&self.table, args, &self.people.identity)?;
                if allowed.len() != self.table.rows().len() {
                    let mut indices = Vec::new();
                    if let Some(chosen) = args.get("indices").filter(|x| !x.is_null()) {
                        for id in chosen.as_array().ok_or(BAD)? {
                            let i = usize::try_from(id.as_u64().ok_or(BAD)?).map_err(|_| BAD)?;
                            if i >= self.table.rows().len() {
                                return Err(BAD);
                            }
                            if allowed.contains(&i) {
                                indices.push(i)
                            }
                        }
                    } else {
                        indices = allowed
                    }
                    // Only the server-generated projection may inherit a revision.
                    // Never attach today's revision to row handles from another view.
                    if [
                        "indices",
                        "revision",
                        "transform",
                        "locateRow",
                        "rows",
                        "returnTo",
                    ]
                    .iter()
                    .all(|k| args.get(k).is_none())
                    {
                        input["revision"] = session["revision"].clone();
                    }
                    input["indices"] = json!(indices);
                }
                input["technicianKeys"] = json!([]);
                // The built-in exercise has no GLPI identity. Its random instance
                // lives across simulated writes, never across exercise restarts.
                let scope =
                    (args["rememberPosition"] == true && args["indices"].is_null()).then(|| {
                        crate::hash(
                            json!([
                                "demo",
                                self.instance,
                                self.archive_id,
                                self.people.identity,
                                session["profile"]["active"],
                                args["mine"],
                                args["technicianKeys"],
                                args["focusKeys"],
                                args["basketOnly"],
                                args["search"],
                                args["statusScope"],
                                args["transform"]["filters"]
                                    .as_array()
                                    .filter(|v| !v.is_empty())
                            ])
                            .to_string(),
                        )
                    });
                let mut result = grid::mapped_in(
                    &mut self.table,
                    session,
                    op,
                    &input,
                    &correspondance::State::default(),
                    scope.as_deref(),
                )?;
                if self.vues.has_columns(&self.table.headers) {
                    result["columns"] = json!(self.vues.columns);
                }
                result["locationsAvailable"] = json!(true);
                result["correctionAllowed"] = json!(true);
                for row in result["rows"].as_array_mut().ok_or(BAD)? {
                    let i = usize::try_from(row["index"].as_u64().ok_or(BAD)?).map_err(|_| BAD)?;
                    row["key"] = json!(self.key(i));
                    row["location"] = self.terrain.cell(&self.table.rows()[i])?;
                }
                Ok(result)
            }
            _ => grid::call(&mut self.table, session, op, args),
        }
    }
    fn rows(&self, args: &Value, revision: u64) -> Local<Value> {
        let selected = self
            .selection
            .as_ref()
            .filter(|s| s.revision == revision && args["token"] == s.token)
            .ok_or(STALE)?;
        let key = KEYS
            .iter()
            .position(|k| args["key"] == *k)
            .ok_or("Indicateur inconnu.")?;
        Ok(json!({"revision":revision,"rows":selected.rows[key]}))
    }
    fn overview(&mut self, args: &Value, revision: u64, at: NaiveDateTime) -> Local<Value> {
        let token = team::guid()?;
        let mut rows: [Vec<usize>; 7] = Default::default();
        let mut priority = Vec::new();
        let allowed = scope(&self.table, args, &self.people.identity)?;
        let mut people = BTreeMap::<String, [usize; 4]>::new();
        for &i in &allowed {
            let r = &self.table.rows()[i];
            let assigned = !r[7].is_empty();
            if assigned {
                people.entry(r[7].clone()).or_default()[0] += 1;
            }
            let [active, high, late, stale, old, pending] = classify(r, at)?;
            if !active {
                continue;
            }
            if let Some(person) = people.get_mut(&r[7]) {
                person[1] += 1;
                person[2] += usize::from(late);
                person[3] += usize::from(high);
            }
            for (bucket, include) in rows
                .iter_mut()
                .zip([true, high, late, stale, old, pending, !assigned])
            {
                if include {
                    bucket.push(i)
                }
            }
            let flags = [late, high, !assigned, stale, old];
            let reasons = flags
                .into_iter()
                .zip([
                    "Échéance dépassée",
                    "Priorité haute",
                    "Sans technicien",
                    "Sans mise à jour récente",
                    "Ancienneté à revoir",
                ])
                .filter_map(|(seen, s)| seen.then_some(s))
                .collect::<Vec<_>>();
            priority.push((flags.map(|v|!v),json!({"rowIndex":i,"id":r[0],"title":r[1],"status":r[2],"technician":r[7],"reasons":reasons})));
        }
        priority.sort_by_key(|r| r.0);
        let priority = priority
            .into_iter()
            .take(12)
            .map(|p| p.1)
            .collect::<Vec<_>>();
        let mut people=people.into_iter().map(|(name,[assigned,active,overdue,high])|json!({"name":name,"key":name.to_uppercase(),"assigned":assigned,"active":active,"overdue":overdue,"high":high})).collect::<Vec<_>>();
        people.sort_by_key(|p| std::cmp::Reverse(p["active"].as_u64()));
        let metrics = rows
            .iter()
            .enumerate()
            .map(|(i, r)| json!({"key":KEYS[i],"label":LABELS[i],"value":r.len(),"unit":"tickets"}))
            .collect::<Vec<_>>();
        let result = json!({"hasSource":true,"revision":revision,"token":token,"metrics":metrics,"priority":priority,"people":people,"total":allowed.len(),"sourceTotal":self.table.rows().len(),"personalTechnician":self.people.identity,"assignmentAvailable":true,"warnings":[]});
        self.selection = Some(Selection {
            token,
            revision,
            rows,
        });
        Ok(result)
    }
}
impl Demo {
    fn quality_report(&self) -> Value {
        super::quality::report(
            &self.table,
            &self.correspondance,
            self.opened.and_utc().fixed_offset(),
            &json!({"complete":true}),
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn exercise() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }
    #[test]
    fn demo_priority_change_returns_to_ticket_only_in_the_current_exercise() {
        let mut d = exercise();
        let s = d.describe(json!({"revision":7}));
        let q = json!({"revision":7,"rememberPosition":true,"limit":60});
        let first = d.read("records.list", &q, &s, &Value::Null, 7).unwrap();
        let row = first["rows"]
            .as_array()
            .unwrap()
            .iter()
            .find(|r| r["returnNumber"] == "4")
            .unwrap();
        assert_eq!(row["index"], 3);
        let s = d.describe(json!({"revision":8}));
        let mut q = json!({"revision":8,"rememberPosition":true,"limit":60,"transform":{"sorts":[],"filters":[]},"numbers":[],"returnTo":{"scope":first["returnScope"],"number":"4","header":null}});
        let next = d.read("records.list", &q, &s, &Value::Null, 8).unwrap();
        assert_eq!(next["returnTo"]["rowIndex"], 3);
        let other = exercise()
            .read("records.list", &q, &s, &Value::Null, 8)
            .unwrap();
        assert_eq!(other["returnTo"]["state"], "changed");
        q["search"] = json!("autre");
        let filtered = d.read("records.list", &q, &s, &Value::Null, 8).unwrap();
        assert_eq!(filtered["returnTo"]["state"], "changed");
    }
    #[test]
    fn filtered_projection_accepts_missing_revision_only_for_internal_indices() {
        let mut d = exercise();
        let s = d.describe(json!({"revision":7}));
        let mut query = |v: Value| d.read("records.list", &v, &s, &Value::Null, 7);
        // All seven, including two resolved. The home counter only includes five active.
        for args in [
            json!({"technicianKeys":["@unassigned"]}),
            json!({"technicianKeys":["@unassigned"],"revision":7,"indices":null}),
        ] {
            let result = query(args).unwrap();
            assert_eq!(result["total"], 7);
            assert_eq!(result["rows"].as_array().unwrap().len(), 7);
        }
        let empty = query(json!({"technicianKeys":["@unassigned"],"search":"absent-xyz"})).unwrap();
        assert_eq!(empty["total"], 0);
        assert_eq!(empty["rows"], json!([]));
        for v in [
            json!({"indices":[7]}),
            json!({"revision":6}),
            json!({"rows":[]}),
            json!({"locateRow":7}),
            json!({"transform":null}),
        ] {
            let mut args = v;
            args["technicianKeys"] = json!(["@unassigned"]);
            assert!(query(args).is_err());
        }
    }
    #[test]
    fn null_key_is_omitted_but_an_unrecognized_ticket_key_is_rejected() {
        let mut d = exercise();
        let mut a = json!({"rowIndex":3,"revision":7,"ticketKey":null});
        let ticket = d.ticket_op("workplace.ticket.open", &a, 7).unwrap();
        assert_eq!(ticket["rowIndex"], 3);
        assert_eq!(ticket["listedNumber"], "4");
        for bad in [json!("another-ticket"), json!(false)] {
            a["ticketKey"] = bad;
            assert!(d.ticket_op("workplace.ticket.open", &a, 7).is_err());
        }
    }
    #[test]
    fn overview_ticket_open_requires_consistent_number_and_source() {
        let mut d = exercise();
        let args = json!({"rowIndex":3,"revision":7,"ticketId":"4"});
        assert!(d.ticket_op("workplace.ticket.open", &args, 8).is_err());
        assert!(
            d.ticket_op(
                "workplace.ticket.open",
                &json!({"rowIndex":3,"revision":7,"ticketId":"5"}),
                7
            )
            .is_err()
        );
        assert!(d.ticket_op("workplace.get", &json!({}), 7).unwrap()["activeTicketKey"].is_null());
        let ticket = d.ticket_op("workplace.ticket.open", &args, 7).unwrap();
        let key = &ticket["personal"]["key"];
        assert_eq!(ticket["sections"][0]["rows"], 23);
        assert_eq!(ticket["sections"][1]["rows"], 4);
        for tab in ["simulation-fields", "simulation-timeline"] {
            let reply = d
                .ticket_op(
                    "workplace.ticket.tab",
                    &json!({"ticketKey":key,"tabKey":tab}),
                    7,
                )
                .unwrap();
            assert_eq!(reply["ticket"], ticket);
            assert_eq!(reply["simulated"], true);
        }
        let unknown = json!({"ticketKey":key,"tabKey":"wrong"});
        assert_eq!(
            d.ticket_op("workplace.ticket.tab", &unknown, 7)
                .unwrap_err(),
            "Onglet absent de la fiche locale."
        );
        let req = json!({"ticketKey":key,"sectionIndex":1,"type":"Suivi","from":"2024-02-24","to":"2024-02-24","search":"diagnostic"});
        let lines = d.ticket_op("workplace.ticket.section", &req, 7).unwrap();
        assert_eq!(lines["total"], 1);
        assert_eq!(lines["rows"][0]["index"], 2);
        let mut cell = json!({"ticketKey":key,"sectionIndex":1,"rowIndex":2,"columnIndex":3,"readAt":ticket["readAt"]});
        assert_eq!(
            d.ticket_op("workplace.ticket.cell", &cell, 7).unwrap()["text"],
            lines["rows"][0]["values"][3]
        );
        cell["readAt"] = Value::Null;
        assert!(d.ticket_op("workplace.ticket.cell", &cell, 7).is_err());
        assert!(
            exercise()
                .ticket_op("workplace.ticket.section", &req, 7)
                .is_err()
        );
    }
    #[test]
    fn overview_preserves_personal_note_after_invalid_change() {
        let mut d = exercise();
        let args = json!({"ticketId":"12"});
        let key =
            d.ticket_op("workplace.ticket.open", &args, 1).unwrap()["personal"]["key"].clone();
        d.ticket_op(
            "workplace.personal.save",
            &json!({"ticketKey":key,"notes":"Essai"}),
            1,
        )
        .unwrap();
        assert!(
            d.ticket_op(
                "workplace.personal.save",
                &json!({"ticketKey":key,"notes":"Effacé","pinned":"no"}),
                1
            )
            .is_err()
        );
        assert_eq!(
            d.ticket_op("workplace.ticket.open", &args, 1).unwrap()["personal"]["notes"],
            "Essai"
        );
        assert_eq!(
            exercise()
                .ticket_op("workplace.ticket.open", &args, 2)
                .unwrap()["personal"]["notes"],
            ""
        );
    }
    #[test]
    fn overview_sections_and_tabs_match_pinned_exercise() {
        let mut d = exercise();
        let data: Vec<Value> =
            serde_json::from_str(include_str!("../../../../parity/exercise.json")).unwrap();
        assert_eq!(data.len(), 8);
        for case in data {
            let ticket = d
                .ticket_op(
                    "workplace.ticket.open",
                    &json!({"revision":23,"rowIndex":case["index"]}),
                    23,
                )
                .unwrap();
            let key = &ticket["personal"]["key"];
            assert_eq!(ticket["title"], case["title"]);
            assert_eq!(ticket["sections"][0]["rows"], case["fields"]);
            for (n, tab) in case["tabs"].as_array().unwrap().iter().enumerate() {
                for name in ["key", "name", "loaded"] {
                    assert_eq!(ticket["tabs"][n][name], tab[name])
                }
                let result = d
                    .ticket_op(
                        "workplace.ticket.tab",
                        &json!({"ticketKey":key,"tabKey":tab["key"]}),
                        23,
                    )
                    .unwrap();
                assert_eq!(result["loaded"], tab["check"] == "accepted");
            }
            assert_eq!(
                d.ticket_op(
                    "workplace.ticket.tab",
                    &json!({"ticketKey":key,"tabKey":"no-such-tab"}),
                    23
                )
                .unwrap_err(),
                case["missing"]
            );
            let timeline = d
                .ticket_op(
                    "workplace.ticket.section",
                    &json!({"ticketKey":key,"sectionIndex":1}),
                    23,
                )
                .unwrap();
            assert_eq!(timeline["headers"], case["headers"]);
            let rows = timeline["rows"]
                .as_array()
                .unwrap()
                .iter()
                .map(|r| &r["values"])
                .collect::<Vec<_>>();
            assert_eq!(json!(rows), case["rows"]);
        }
    }
    #[test]
    fn overview_pinned_deadlines_and_priority_order() {
        let mut demo = exercise();
        let cases: Vec<Value> =
            serde_json::from_str(include_str!("../../../../parity/overview.json")).unwrap();
        assert_eq!(cases.len(), 4);
        for expected in cases {
            let at = NaiveDateTime::parse_from_str(
                expected["instant"].as_str().unwrap(),
                "%Y-%m-%d %H:%M:%S",
            )
            .unwrap();
            let show = demo.overview(&json!({}), 23, at).unwrap();
            let token = &show["token"];
            let order = show["priority"]
                .as_array()
                .unwrap()
                .iter()
                .map(|p| json!({"rowIndex":p["rowIndex"],"reasons":p["reasons"]}))
                .collect::<Vec<_>>();
            assert_eq!(json!(order), expected["priority"]);
            for key in KEYS {
                let args = json!({"token":token,"key":key});
                assert_eq!(demo.rows(&args, 23).unwrap(), expected["rows"][key]);
                assert_eq!(demo.rows(&args, 24).unwrap_err(), expected["stale"]);
            }
            assert_eq!(
                demo.rows(&json!({"key":"other","token":token}), 23)
                    .unwrap_err(),
                expected["unknown"]
            );
            assert_eq!(
                demo.rows(&json!({"key":"active","token":"expired"}), 23)
                    .unwrap_err(),
                expected["stale"]
            );
        }
    }
    #[test]
    fn overview_unassigned_same_result_as_opening_counter() {
        let mut demo = exercise();
        let at = demo.opened;
        let old = demo.overview(&json!({}), 8, at).unwrap();
        let args = json!({"token":old["token"],"key":"unassigned"});
        let unassigned = demo.rows(&args, 8).unwrap();
        let scoped = demo
            .overview(&json!({"technicianKeys":["@unassigned"]}), 8, at)
            .unwrap();
        assert!(demo.rows(&args, 8).is_err());
        assert_eq!(scoped["metrics"][0]["value"], 5);
        assert_eq!(
            unassigned["rows"],
            demo.rows(&json!({"key":"active","token":scoped["token"]}), 8)
                .unwrap()["rows"]
        );
        assert!(demo.overview(&json!({"mine":true}), 8, at).is_err());
        assert!(
            demo.overview(&json!({"technicianKeys":["typo"]}), 8, at)
                .is_err()
        );
    }
}
