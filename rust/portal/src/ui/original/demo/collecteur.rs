//! Relevé de simulation de la collecte de la bibliothèque.
//! Mémoire uniquement : aucun réseau, aucun fichier, aucune donnée réelle.
use super::{
    BAD, Demo, Local, Value, json,
    library::{field, page},
    team,
};
use glpi_pilot::{
    collection::{
        LibraryCollectionOptions, LibraryCollectionScope as Draft, LibraryCollectionState,
    },
    context::plain,
};
use std::collections::{BTreeMap, BTreeSet, hash_map::DefaultHasher};
use std::hash::Hasher;

pub(in crate::ui::original) const OPS: &[&str] = &[
    "library.collection.preview",
    "library.collection.scope",
    "library.collection.queues",
    "library.collection.status",
    "library.collection.control",
    "library.collection.events",
    "library.collection.reception",
    "library.collection.resumePreview",
];

const SITE: &str = "simulation.glpi-pilot.invalid";
const STALE: &str = "La sélection a changé. Prévisualiser de nouveau le périmètre.";
const NO_SESSION: &str = "La collecte ciblée n’est plus active.";

#[derive(Clone, Default)]
struct Coverage {
    selected: u64,
    complete: u64,
    missing: u64,
    partial: u64,
    changed: u64,
    unconfirmed: u64,
    to_read: u64,
}

impl Coverage {
    fn add(&mut self, state: &str) {
        self.selected += 1;
        match state {
            "complete" => self.complete += 1,
            "missing" => {
                self.missing += 1;
                self.to_read += 1;
            }
            "partial" => {
                self.partial += 1;
                self.to_read += 1;
            }
            "changed" => {
                self.changed += 1;
                self.to_read += 1;
            }
            "unconfirmed" => {
                self.unconfirmed += 1;
                self.to_read += 1;
            }
            _ => self.to_read += 1,
        }
    }
}

#[derive(Clone)]
struct Queue {
    dimension: String,
    label: String,
    coverage: Coverage,
    excluded: u64,
    reasons: BTreeMap<String, u64>,
    candidates: Vec<String>,
}

impl Queue {
    fn new(dimension: &str, label: String) -> Self {
        Self {
            dimension: dimension.to_owned(),
            label,
            coverage: Default::default(),
            excluded: 0,
            reasons: BTreeMap::new(),
            candidates: Vec::new(),
        }
    }
}

struct Preview {
    token: String,
    revision: u64,
    scope: Value,
    plan: Vec<usize>,
    queues: Vec<Queue>,
    coverage: Coverage,
    inventory: Value,
    description_available: bool,
    short_descriptions: u64,
}

#[derive(Clone)]
struct Activity {
    session_id: String,
    run_id: String,
    state: &'static str,
    phase: String,
    phase_code: String,
    message: String,
    error_code: String,
    requests: u64,
    processed: u64,
    total: u64,
    reused: u64,
    intent: &'static str,
    updated_at: String,
}

impl Default for Activity {
    fn default() -> Self {
        Self {
            session_id: String::new(),
            run_id: String::new(),
            state: "idle",
            phase: String::new(),
            phase_code: String::new(),
            message: String::new(),
            error_code: String::new(),
            requests: 0,
            processed: 0,
            total: 0,
            reused: 0,
            intent: "",
            updated_at: String::new(),
        }
    }
}

pub(super) struct State {
    settings: LibraryCollectionState,
    preview: Option<Preview>,
    activity: Activity,
    events: Vec<Value>,
    sequence: u64,
}

impl Default for State {
    fn default() -> Self {
        Self {
            settings: LibraryCollectionState {
                options: LibraryCollectionOptions::new("UTC"),
                ..Default::default()
            },
            preview: None,
            activity: Default::default(),
            events: Vec::new(),
            sequence: 0,
        }
    }
}

fn bool_field(a: &Value, k: &str, default: bool) -> Local<bool> {
    match a.get(k) {
        None | Some(Value::Null) => Ok(default),
        Some(v) => v.as_bool().ok_or(BAD),
    }
}

fn check_rev(a: &Value, rev: u64) -> Local<()> {
    if let Some(v) = a.get("revision")
        && !v.is_null()
        && v.as_u64() != Some(rev)
    {
        return Err(BAD);
    }
    Ok(())
}

fn bounded_u64(a: &Value, k: &str, default: u64, min: u64, max: u64) -> Local<u64> {
    match a.get(k) {
        None | Some(Value::Null) => Ok(default),
        Some(v) => {
            let n = v.as_u64().ok_or(BAD)?;
            if (min..=max).contains(&n) {
                Ok(n)
            } else {
                Err(BAD)
            }
        }
    }
}

use glpi_pilot::history::parse_date as parse_dt;
fn fingerprint(v: &Value) -> String {
    let mut h = DefaultHasher::new();
    h.write(v.to_string().as_bytes());
    format!("{:016x}", h.finish())
}

fn percent(c: &Coverage) -> u64 {
    (c.complete * 100).checked_div(c.selected).unwrap_or(0)
}

fn coverage_json(c: &Coverage) -> Value {
    json!({
        "selected": c.selected,
        "complete": c.complete,
        "missing": c.missing,
        "partial": c.partial,
        "changed": c.changed,
        "unconfirmed": c.unconfirmed,
        "toRead": c.to_read,
        "percent": percent(c),
    })
}

fn weight(p: &str) -> i32 {
    match p {
        "Très haute" => 3,
        "Haute" | "Majeure" => 2,
        _ => 0,
    }
}

fn suspicion_reason(desc: &str) -> &'static str {
    let t = desc.trim();
    if t.ends_with('…') || t.ends_with("...") || t.ends_with("[…]") || t.ends_with("[...]") {
        "Points de suspension en fin de texte"
    } else if matches!(
        t.chars().count(),
        100 | 150 | 200 | 250 | 255 | 256 | 500 | 512 | 1000 | 1024 | 2000 | 2048 | 4000 | 4096
    ) {
        "Longueur compatible avec un plafond d’export, à vérifier"
    } else {
        ""
    }
}

fn column_index(headers: &[String], name: &str) -> Local<usize> {
    headers
        .iter()
        .position(|h| h.trim().eq_ignore_ascii_case(name.trim()))
        .ok_or("Colonne de périmètre inconnue.")
}

fn row_matches(row: &[String], idx: usize, values: &[String]) -> bool {
    let cell = row.get(idx).map_or("", String::as_str);
    cell.split(['\n', ';']).any(|part| {
        values
            .iter()
            .any(|v| part.trim().eq_ignore_ascii_case(v.trim()))
    }) || values
        .iter()
        .any(|v| cell.trim().eq_ignore_ascii_case(v.trim()))
}

fn parse_scope(a: &Value) -> Local<Draft> {
    let d: Draft = serde_json::from_value(a.get("scope").ok_or(BAD)?.clone()).map_err(|_| BAD)?;
    d.validate()?;
    Ok(d)
}

fn significant(v: &str) -> BTreeSet<String> {
    const STOP: &str = "avec alors dans depuis des les une pour par pas plus sur sous est sont aux du de la le un et en au ce ces se sa son ses ne ou que qui the and for with from this that not";
    plain(v)
        .split_whitespace()
        .filter(|s| s.encode_utf16().count() > 2 && !STOP.split_whitespace().any(|w| &w == s))
        .map(str::to_owned)
        .collect()
}
const DATES: [(&str, &str, Option<usize>); 5] = [
    ("created", "Date d’ouverture", Some(4)),
    ("updated", "Dernière modification", Some(3)),
    ("resolved", "Date de résolution", Some(20)),
    ("closed", "Date de clôture", None),
    ("due", "Échéance de résolution", Some(21)),
];

fn add_queue(
    map: &mut BTreeMap<(String, String), Queue>,
    dimension: &str,
    label: String,
    state: &str,
    check: bool,
    ticket_id: &str,
) {
    let q = map
        .entry((dimension.to_owned(), label.clone()))
        .or_insert_with(|| Queue::new(dimension, label));
    q.coverage.add(state);
    if check || state != "complete" {
        q.candidates.push(ticket_id.to_owned());
    }
}

impl Demo {
    pub(in crate::ui::original) fn collecteur(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        if !a.is_object() {
            return Err(BAD);
        }
        match op {
            "library.collection.preview" => self.preview_collecteur(a, rev),
            "library.collection.scope" => self.scope_collecteur(a, rev),
            "library.collection.queues" => self.queues_collecteur(a, rev),
            "library.collection.status" => self.status_collecteur(a, rev),
            "library.collection.control" => self.control_collecteur(a, rev),
            "library.collection.events" => self.events_collecteur(a, rev),
            "library.collection.reception" => self.reception_collecteur(a, rev),
            "library.collection.resumePreview" => self.resume_collecteur(a, rev),
            _ => Err(BAD),
        }
    }

    fn is_busy(&self) -> bool {
        matches!(
            self.collecteur.activity.state,
            "running" | "pausing" | "stopping"
        )
    }

    fn preview_collecteur(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        if self.is_busy() {
            return Err("Mettre la collecte en pause avant de préparer un autre périmètre.");
        }
        let count_global = bool_field(a, "countGlobal", false)?;
        let draft = parse_scope(a)?;
        if !draft.enabled {
            if count_global {
                return Err(
                    "Le comptage global demande une connexion GLPI active. La simulation ne compte que le relevé chargé.",
                );
            }
            let plan: Vec<usize> = (0..self.table.rows().len()).collect();
            let (_, coverage, desc_avail, short) = self.scan_selection(&plan)?;
            let fp = fingerprint(&a["scope"]);
            let inventory = self.inventory_json(&plan, &fp);
            let token = team::guid()?;
            let preview = Preview {
                token: token.clone(),
                revision: rev,
                scope: a["scope"].clone(),
                plan,
                queues: Vec::new(),
                coverage: coverage.clone(),
                inventory: inventory.clone(),
                description_available: desc_avail,
                short_descriptions: short,
            };
            self.collecteur.preview = Some(preview);
            self.push_event(
                "Prévisualisation du périmètre",
                "preview",
                format!(
                    "Périmètre global de la simulation : {} tickets du relevé chargé.",
                    coverage.selected
                ),
                "info",
            );
            return Ok(self.model_json(
                a["scope"].clone(),
                &coverage,
                inventory,
                0,
                desc_avail,
                short,
                token,
                Vec::new(),
                Some(coverage.selected),
                "Périmètre global de la simulation. Aucun accès GLPI.",
            ));
        }
        let mut plan = self.filter_plan(&draft)?;
        self.sort_plan(&mut plan);
        let (queues, coverage, desc_avail, short) = self.scan_selection(&plan)?;
        let fp = fingerprint(&a["scope"]);
        let inventory = self.inventory_json(&plan, &fp);
        let token = team::guid()?;
        let warnings = if plan.is_empty() {
            vec!["Aucun ticket ne correspond à ce périmètre. Modifier les filtres puis prévisualiser de nouveau.".to_owned()]
        } else {
            Vec::new()
        };
        let preview = Preview {
            token: token.clone(),
            revision: rev,
            scope: a["scope"].clone(),
            plan,
            queues,
            coverage: coverage.clone(),
            inventory: inventory.clone(),
            description_available: desc_avail,
            short_descriptions: short,
        };
        self.collecteur.preview = Some(preview);
        self.push_event(
            "Prévisualisation du périmètre",
            "preview",
            format!(
                "Périmètre prévisualisé : {} tickets sélectionnés sur {}.",
                coverage.selected,
                self.table.rows().len()
            ),
            "info",
        );
        Ok(self.model_json(
            a["scope"].clone(),
            &coverage,
            inventory,
            coverage.selected,
            desc_avail,
            short,
            token,
            warnings,
            None,
            "Périmètre prévisualisé sur le relevé chargé. Les descriptions et conversations de simulation ont été relues.",
        ))
    }

    fn source_key(&self) -> String {
        fingerprint(&json!([
            self.instance,
            self.table.headers,
            self.table.rows()
        ]))
    }
    fn scope_catalog(&self, a: &Value) -> Local<Value> {
        let selected = field(a, "column", 10000)?;
        if !selected.is_empty() {
            column_index(&self.table.headers, selected)?;
        }
        let needle = plain(field(a, "search", 2000)?);
        let limit = bounded_u64(a, "limit", 200, 1, 500)? as usize;
        let mut fields = Vec::new();
        let dates=DATES.map(|(role,label,i)|json!({"role":role,"label":label,"column":i.map_or("",|i|self.table.headers[i].as_str()),"available":i.is_some()}));
        for (i, column) in self.table.headers.iter().enumerate() {
            if matches!(i, 0 | 1 | 3 | 4 | 18 | 20..=22) {
                continue;
            }
            let role = match i {
                2 => "status",
                5 => "priority",
                6 => "requester",
                7 => "assignee",
                8 => "category",
                13 => "type",
                14 => "group",
                19 => "location",
                _ => "",
            };
            let mut counts = BTreeMap::<String, usize>::new();
            if selected.is_empty() || selected == column {
                for row in self.table.rows() {
                    for v in row[i]
                        .lines()
                        .map(str::trim)
                        .filter(|v| !v.is_empty() && plain(v).contains(&needle))
                        .collect::<BTreeSet<_>>()
                    {
                        *counts.entry(v.to_string()).or_default() += 1;
                    }
                }
            }
            let truncated = counts.len() > limit;
            let values = counts
                .into_iter()
                .take(limit)
                .map(|(value, count)| json!({"value":value,"count":count}))
                .collect::<Vec<_>>();
            fields.push(json!({"column":column,"role":role,"label":column,"values":values,"truncated":truncated,"valuesLoaded":selected.is_empty()||selected==column}))
        }
        Ok(
            json!({"sourceFingerprint":self.source_key(),"fields":fields,"dateRoles":dates,"titleAvailable":true,"inventoryCount":self.table.rows().len(),"inventoryComplete":true,"observedAt":self.opened.format("%Y-%m-%dT%H:%M:%S").to_string(),"sourceUrl":format!("https://{SITE}/front/ticket.php")}),
        )
    }
    pub(in crate::ui::original) fn collection_model(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        if op == "library.collection.settings" {
            let mut next = self.collecteur.settings.clone();
            crate::library::apply_collection_settings(&mut next, a)?;
            self.collecteur.settings = next;
            return Ok(json!(self.collecteur.settings));
        }
        let mut model = self.scope_collecteur(&json!({}), rev)?;
        model["state"] = json!(self.collecteur.settings);
        model["activity"] = self.status_collecteur(&json!({}), rev)?;
        model["installation"] = json!(SITE);
        model["applicationMustRemainOpen"] = json!(true);
        model["windowSize"] = json!(25);
        model["maxRows"] = json!(self.table.rows().len());
        Ok(model)
    }
    pub(super) fn capture_selection(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let p = self
            .collecteur
            .preview
            .as_ref()
            .filter(|p| {
                p.revision == rev
                    && a["scope"] == p.scope
                    && a["previewToken"] == p.token
                    && p.inventory["sourceFingerprint"] == self.source_key()
            })
            .ok_or(STALE)?;
        let scope = parse_scope(a)?;
        if !matches!(a["mode"].as_str(), Some("all" | "incremental"))
            || !scope.enabled && a["confirmedGlobal"] != true
            || p.plan.is_empty()
        {
            return Err(BAD);
        }
        let next = self.snapshot_rows(&p.plan)?;
        self.library = next;
        let run = self.library("library.capture.latest", &json!({}))?;
        let id = run["runId"].as_str().ok_or(BAD)?.to_owned();
        self.collecteur.settings.run_id = id.clone();
        self.collecteur.settings.scope_run_id = id.clone();
        self.collecteur.settings.scope = scope;
        self.collecteur.settings.state = "completed".into();
        self.collecteur.activity.run_id = id;
        self.collecteur.preview = None;
        self.push_event(
            "Lecture des fiches",
            "completed",
            run["message"].as_str().unwrap_or_default().into(),
            "info",
        );
        Ok(run)
    }

    fn scope_collecteur(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let catalog = self.scope_catalog(a)?;
        let preview = self
            .collecteur
            .preview
            .as_ref()
            .filter(|p| p.revision == rev);
        Ok(json!({
            "scope": preview.map(|p| p.scope.clone()).unwrap_or_else(|| json!({"enabled": true, "fields": [], "fromDate": "", "toDate": ""})),
            "catalog": catalog,
            "coverage": preview.map(|p| coverage_json(&p.coverage)).unwrap_or(Value::Null),
            "inventory": preview.map(|p| p.inventory.clone()).unwrap_or(Value::Null),
            "available": true,
            "message": if preview.is_some() { "Périmètre prévisualisé pour le relevé chargé." } else { "Aucun périmètre prévisualisé. Prévisualiser le périmètre avant de lancer une collecte." },
            "previewToken": preview.map(|p| p.token.clone()).unwrap_or_default(),
            "queueCount": preview.map_or(0, |p| p.queues.len() as u64),
            "descriptionAvailable": preview.is_some_and(|p| p.description_available),
            "shortDescriptions": preview.map_or(0, |p| p.short_descriptions),
            "warnings": [],
            "teams": self.teams_json(),
            "preflight": preview.map(|p| json!({"available": true, "state": "ok", "tickets": p.coverage.selected, "descriptionAvailable": p.description_available, "shortDescriptions": p.short_descriptions})).unwrap_or(Value::Null),
        }))
    }

    fn queues_collecteur(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let token = field(a, "previewToken", 32)?;
        let Some(preview) = self.collecteur.preview.as_ref() else {
            return Err(STALE);
        };
        if token.is_empty() || token != preview.token || preview.revision != rev {
            return Err(STALE);
        }
        if a.get("index").is_some() {
            let idx = a["index"].as_u64().ok_or(BAD)? as usize;
            if idx >= preview.queues.len() {
                return Err("File de collecte absente.");
            }
            let offset = bounded_u64(a, "offset", 0, 0, 1_000_000)?;
            let q = &preview.queues[idx];
            let candidates: Vec<&String> = q
                .candidates
                .iter()
                .skip(offset as usize)
                .take(1000)
                .collect();
            return Ok(json!({
                "dimension": q.dimension,
                "label": q.label,
                "candidates": candidates,
                "offset": offset,
                "limit": 1000,
                "total": q.candidates.len(),
            }));
        }
        let offset = bounded_u64(a, "offset", 0, 0, 1_000_000)?;
        let rows: Vec<Value> = preview
            .queues
            .iter()
            .skip(offset as usize)
            .take(25)
            .map(|q| {
                json!({
                    "dimension": q.dimension,
                    "label": q.label,
                    "coverage": coverage_json(&q.coverage),
                    "excluded": q.excluded,
                    "reasons": q.reasons,
                    "count": q.candidates.len(),
                })
            })
            .collect();
        Ok(json!({
            "rows": rows,
            "offset": offset,
            "limit": 25,
            "total": preview.queues.len(),
            "previewToken": preview.token,
        }))
    }

    fn status_collecteur(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let act = self.collecteur.activity.clone();
        if !act.session_id.is_empty() || act.state != "idle" {
            return Ok(self.activity_json(&act));
        }
        let run = self.library("library.capture.latest", &json!({}))?;
        if run.is_null() {
            return Ok(self.activity_json(&act));
        }
        Ok(json!({
            "sessionId": "",
            "runId": run["runId"],
            "state": "completed",
            "phase": "Passage terminé",
            "phaseCode": "completed",
            "message": run["message"],
            "errorCode": "",
            "requests": 0,
            "processed": run["processed"],
            "total": run["targeted"],
            "reused": 0,
            "coverage": Value::Null,
            "preflight": Value::Null,
            "readiness": Value::Null,
            "coverageVerifiedAt": Value::Null,
            "waitSeconds": 0,
            "updatedAt": run["completedAt"],
        }))
    }

    fn control_collecteur(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let action = field(a, "action", 20)?;
        let session = field(a, "sessionId", 32)?;
        if !matches!(action, "pause" | "stop") {
            return Err("Commande de collecte inconnue.");
        }
        if session.is_empty()
            || session != self.collecteur.activity.session_id
            || !matches!(
                self.collecteur.activity.state,
                "running" | "pausing" | "stopping"
            )
        {
            return Ok(json!({"requested": false, "reason": NO_SESSION}));
        }
        if self.collecteur.activity.intent != "stop" {
            self.collecteur.activity.intent = if action == "stop" { "stop" } else { "pause" };
        }
        let stopping = self.collecteur.activity.intent == "stop";
        self.collecteur.activity.state = if stopping { "stopping" } else { "pausing" };
        self.collecteur.activity.updated_at = team::stamp();
        self.push_event(
            "Contrôle de la collecte",
            if stopping {
                "collection-stopped"
            } else {
                "collection-paused"
            },
            "Arrêt des nouvelles lectures ; conservation du point de reprise en cours.".to_owned(),
            "warning",
        );
        Ok(json!({
            "requested": true,
            "message": "Arrêt des nouvelles lectures ; conservation du point de reprise en cours.",
        }))
    }

    fn events_collecteur(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let run_id = field(a, "runId", 32)?;
        let (offset, limit) = page(a, 50)?;
        let mut total = 0u64;
        let mut skipped = 0u64;
        let mut items = Vec::new();
        for e in self.collecteur.events.iter().rev() {
            if !run_id.is_empty() && e["runId"] != run_id {
                continue;
            }
            total += 1;
            if skipped < offset {
                skipped += 1;
                continue;
            }
            if (items.len() as u64) < limit {
                items.push(e.clone());
            }
        }
        Ok(json!({
            "items": items,
            "total": total,
            "offset": offset,
            "limit": limit,
            "runId": if run_id.is_empty() { self.collecteur.activity.run_id.clone() } else { run_id.to_owned() },
            "persisted": false,
        }))
    }

    fn reception_collecteur(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        let run = self.library("library.capture.latest", &json!({}))?;
        if run.is_null() {
            return Ok(json!({"revision": rev, "unavailable": true}));
        }
        let mut offset = 0u64;
        let mut indexed = 0u64;
        let mut with_solution = 0u64;
        loop {
            let res = self.library(
                "library.search",
                &json!({"resolvedOnly": true, "offset": offset, "limit": 100}),
            )?;
            let rows = res["rows"].as_array().ok_or(BAD)?;
            if rows.is_empty() {
                break;
            }
            for row in rows {
                let mut has = false;
                if let Some(cits) = row["citations"].as_array() {
                    for c in cits {
                        if c["isSolution"] == true {
                            indexed += 1;
                            has = true;
                        }
                    }
                }
                if has {
                    with_solution += 1;
                }
            }
            offset += rows.len() as u64;
            if offset >= res["total"].as_u64().unwrap_or(offset) || offset > 1000 {
                break;
            }
        }
        Ok(json!({
            "revision": rev,
            "unavailable": false,
            "runId": run["runId"],
            "read": run["read"],
            "startedAt": run["startedAt"],
            "completedAt": run["completedAt"],
            "status": run["status"],
            "message": run["message"],
            "indexedSolutions": indexed,
            "withIndexedSolution": with_solution,
            "processed": run["processed"],
            "targeted": run["targeted"],
            "retryCount": run["retryCount"],
        }))
    }

    fn resume_collecteur(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_rev(a, rev)?;
        if self.is_busy() {
            return Err("Mettre la collecte en pause avant de contrôler la reprise.");
        }
        let run_id = field(a, "runId", 32)?;
        let run = self.library("library.capture.latest", &json!({}))?;
        let last_matches = !run_id.is_empty() && !run.is_null() && run["runId"] == run_id;
        let preview = self.collecteur.preview.as_ref();
        let known = preview.is_some() || last_matches;
        let matches = if run_id.is_empty() {
            preview.is_some_and(|p| p.revision == rev)
        } else {
            last_matches
        };
        Ok(json!({
            "installation": SITE,
            "known": known,
            "matches": matches,
            "lastSuccess": if run.is_null() || run["status"] != "completed" { Value::Null } else { run["completedAt"].clone() },
            "scope": preview.map(|p| p.scope.clone()).unwrap_or(Value::Null),
            "windowSize": 25,
            "inventory": preview.map(|p| p.inventory.clone()).unwrap_or(Value::Null),
            "state": self.collecteur.activity.state,
        }))
    }

    fn filter_plan(&self, draft: &Draft) -> Local<Vec<usize>> {
        let date = if draft.from_date.is_empty() && draft.to_date.is_empty() {
            None
        } else {
            Some(DATES.iter().find(|r|r.0==draft.date_role).and_then(|r|r.2).ok_or("La colonne de date choisie est absente ou ambiguë. Vérifiez les correspondances du relevé.")?)
        };
        let ids = draft
            .ticket_ids
            .iter()
            .map(|s| s.parse::<u64>().map(|n| n.to_string()).map_err(|_| BAD))
            .collect::<Local<BTreeSet<_>>>()?;
        let words = plain(&draft.text);
        let subject = significant(&draft.similar_subject);
        if !draft.similar_subject.trim().is_empty() && subject.is_empty() {
            return Err("Précisez le sujet recherché.");
        }
        let required = subject.len().min(2).max((3 * subject.len()).div_ceil(5));
        let filters = draft
            .fields
            .iter()
            .map(|f| Ok((column_index(&self.table.headers, &f.column)?, &f.values)))
            .collect::<Local<Vec<_>>>()?;
        let mut out = vec![];
        for (i, r) in self.table.rows().iter().enumerate() {
            if !ids.is_empty() && !ids.contains(&r[0])
                || filters
                    .iter()
                    .any(|(idx, values)| !row_matches(r, *idx, values))
            {
                continue;
            }
            let title = plain(&r[1]);
            if !words.split_whitespace().all(|w| title.contains(w))
                || required > 0 && significant(&title).intersection(&subject).count() < required
            {
                continue;
            }
            if let Some(idx) = date {
                let Some(when) = parse_dt(&r[idx]) else {
                    continue;
                };
                let day = when.date().to_string();
                if day < draft.from_date || !draft.to_date.is_empty() && day > draft.to_date {
                    continue;
                }
            }
            out.push(i);
        }
        Ok(out)
    }
    fn sort_plan(&self, plan: &mut [usize]) {
        plan.sort_by(|&a, &b| {
            let ra = &self.table.rows()[a];
            let rb = &self.table.rows()[b];
            weight(&rb[5])
                .cmp(&weight(&ra[5]))
                .then(parse_dt(&rb[3]).cmp(&parse_dt(&ra[3])))
                .then(a.cmp(&b))
        });
    }

    fn scan_selection(&self, plan: &[usize]) -> Local<(Vec<Queue>, Coverage, bool, u64)> {
        let mut map: BTreeMap<(String, String), Queue> = BTreeMap::new();
        let mut global = Coverage::default();
        let mut desc_avail = false;
        let mut short = 0u64;
        for &i in plan {
            let r = &self.table.rows()[i];
            let sections = self.sections(i)?;
            let state = if sections.is_empty() {
                "missing"
            } else if sections.iter().any(|s| !s.rows.is_empty()) {
                "complete"
            } else {
                "partial"
            };
            global.add(state);
            desc_avail = true;
            let suspicion = suspicion_reason(&r[18]);
            if !suspicion.is_empty() {
                short += 1;
            }
            let tech = if r[7].is_empty() {
                "Non renseignée".to_owned()
            } else {
                r[7].clone()
            };
            add_queue(&mut map, "Équipe", tech, state, false, &r[0]);
            add_queue(&mut map, "Statut", r[2].clone(), state, false, &r[0]);
            let age = match parse_dt(r.get(4).map_or("", String::as_str)) {
                Some(created) => {
                    let days = (self.opened.date() - created.date()).num_days();
                    if days < 0 {
                        "Date à vérifier"
                    } else if days < 8 {
                        "0 à 7 jours"
                    } else if days < 31 {
                        "8 à 30 jours"
                    } else if days < 91 {
                        "31 à 90 jours"
                    } else {
                        "Plus de 90 jours"
                    }
                }
                None => "Date à vérifier",
            };
            add_queue(&mut map, "Ancienneté", age.to_owned(), state, false, &r[0]);
            if !suspicion.is_empty() {
                add_queue(
                    &mut map,
                    "Description",
                    suspicion.to_owned(),
                    state,
                    true,
                    &r[0],
                );
            }
        }
        let mut queues: Vec<Queue> = map.into_values().collect();
        queues.sort_by(|a, b| {
            (a.dimension == "Équipe")
                .cmp(&(b.dimension == "Équipe"))
                .then(percent(&a.coverage).cmp(&percent(&b.coverage)))
                .then(b.coverage.to_read.cmp(&a.coverage.to_read))
                .then(a.label.cmp(&b.label))
        });
        Ok((queues, global, desc_avail, short))
    }

    fn inventory_json(&self, plan: &[usize], fp: &str) -> Value {
        let unknown = plan
            .iter()
            .filter(|&&i| {
                parse_dt(self.table.rows()[i].get(4).map_or("", String::as_str)).is_none()
            })
            .count();
        let observed = self.opened.format("%Y-%m-%dT%H:%M:%S").to_string();
        json!({
            "sourceUrl": format!("{SITE}/front/ticket.php"),
            "observedAt": observed,
            "complete": true,
            "count": self.table.rows().len(),
            "selected": plan.len(),
            "duplicateRows": 0,
            "invalidRows": 0,
            "ambiguousRows": 0,
            "unknownDates": unknown,
            "scopeFingerprint": fp,
            "sourceFingerprint": self.source_key(),
            "verifiedAt": observed,
            "nextOrdinal": 0,
            "installation": SITE,
            "selectedEntities": [],
            "currentEntities": [],
            "contextMatches": true,
        })
    }

    #[allow(clippy::too_many_arguments)]
    fn model_json(
        &self,
        scope: Value,
        coverage: &Coverage,
        inventory: Value,
        queue_count: u64,
        desc_avail: bool,
        short: u64,
        token: String,
        warnings: Vec<String>,
        global_total: Option<u64>,
        message: &str,
    ) -> Value {
        json!({
            "scope": scope,
            "catalog": self.scope_catalog(&json!({})).unwrap_or(Value::Null),
            "coverage": coverage_json(coverage),
            "inventory": inventory,
            "queueCount": queue_count,
            "descriptionAvailable": desc_avail,
            "shortDescriptions": short,
            "available": true,
            "message": message,
            "previewToken": token,
            "globalTotal": global_total,
            "warnings": warnings,
            "teams": self.teams_json(),
            "preflight": {"available": true, "state": if coverage.selected == 0 { "empty" } else { "ok" }, "tickets": coverage.selected, "descriptionAvailable": desc_avail, "shortDescriptions": short, "blocked": false},
        })
    }

    fn teams_json(&self) -> Value {
        let mut set = BTreeSet::new();
        for r in self.table.rows() {
            if !r[7].is_empty() {
                set.insert(r[7].clone());
            }
        }
        json!(
            set.iter()
                .map(|n| json!({"key": n.to_uppercase(), "label": n, "groups": [n]}))
                .collect::<Vec<_>>()
        )
    }

    fn activity_json(&self, act: &Activity) -> Value {
        json!({
            "sessionId": act.session_id,
            "runId": act.run_id,
            "state": act.state,
            "phase": act.phase,
            "phaseCode": act.phase_code,
            "message": act.message,
            "errorCode": act.error_code,
            "requests": act.requests,
            "processed": act.processed,
            "total": act.total,
            "reused": act.reused,
            "coverage": Value::Null,
            "preflight": Value::Null,
            "readiness": Value::Null,
            "coverageVerifiedAt": Value::Null,
            "waitSeconds": 0,
            "updatedAt": if act.updated_at.is_empty() { team::stamp() } else { act.updated_at.clone() },
        })
    }

    fn push_event(&mut self, stage: &str, code: &str, message: String, level: &str) {
        self.collecteur.sequence += 1;
        let event = json!({
            "sequence": self.collecteur.sequence,
            "at": team::stamp(),
            "stage": stage,
            "code": code,
            "message": message,
            "level": level,
            "ticketId": "",
            "runId": self.collecteur.activity.run_id.clone(),
        });
        self.collecteur.events.push(event);
        if self.collecteur.events.len() > 500 {
            self.collecteur
                .events
                .drain(..self.collecteur.events.len() - 500);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn selections_and_facets_match_631_and_capture_uses_preview_once() {
        let mut d = Demo::at(Value::Null, super::super::time("01/03/2024 16:00").unwrap()).unwrap();
        let sample: Value =
            serde_json::from_str(include_str!("../../../../../parity/scopes-gui.json")).unwrap();
        let cat = d.scope_catalog(&json!({"column":"Statut"})).unwrap();
        assert_eq!(cat["dateRoles"], sample["dateRoles"]);
        assert_eq!(cat["fields"][0]["values"], sample["facets"][0]["values"]);
        for v in sample["sampled"].as_array().unwrap() {
            let preview = d.preview_collecteur(v, 7).unwrap();
            let mut a =
                json!({"previewToken":preview["previewToken"],"scope":v["scope"],"mode":"all"});
            assert!(d.capture_selection(&a, 8).is_err());
            a["scope"]["text"] = json!("autre");
            assert!(d.capture_selection(&a, 7).is_err());
            a["scope"] = v["scope"].clone();
            let run = d.capture_selection(&a, 7).unwrap();
            assert!(d.capture_selection(&a, 7).is_err());
            let rows = d
                .library(
                    "library.capture.entries",
                    &json!({"runId":run["runId"],"limit":100}),
                )
                .unwrap();
            let mut ids = rows["items"]
                .as_array()
                .unwrap()
                .iter()
                .map(|r| r["ticketId"].as_str().unwrap())
                .collect::<Vec<_>>();
            ids.sort_unstable();
            assert_eq!(json!(ids), v["ids"]);
        }
    }

    fn demo() -> Demo {
        Demo::open(Value::Null).unwrap()
    }

    fn preview_args(d: &Demo, values: Vec<&str>) -> Value {
        json!({"scope": {"enabled": true, "fields": [{"column": d.table.headers[2], "values": values}], "fromDate": "", "toDate": ""}})
    }

    #[test]
    fn preview_selects_resolved_tickets_and_queues_are_bound_to_revision() {
        let mut d = demo();
        let out = d
            .collecteur(
                "library.collection.preview",
                &preview_args(&d, vec!["Résolu", "Clos"]),
                7,
            )
            .unwrap();
        assert_eq!(out["inventory"]["selected"], 20);
        assert_eq!(out["available"], true);
        let token = out["previewToken"].clone();
        let queues = d
            .collecteur(
                "library.collection.queues",
                &json!({"previewToken": token}),
                7,
            )
            .unwrap();
        assert!(!queues["rows"].as_array().unwrap().is_empty());
        assert!(
            d.collecteur(
                "library.collection.queues",
                &json!({"previewToken": token}),
                8,
            )
            .is_err()
        );
        assert!(
            d.collecteur(
                "library.collection.queues",
                &json!({"previewToken": "nope"}),
                7,
            )
            .is_err()
        );
    }

    #[test]
    fn preview_rejects_unknown_column_without_replacing_preview() {
        let mut d = demo();
        let first = d
            .collecteur(
                "library.collection.preview",
                &json!({"scope": {"enabled": true, "fields": [], "fromDate": "", "toDate": ""}}),
                7,
            )
            .unwrap();
        let token = first["previewToken"].clone();
        let bad = json!({"scope": {"enabled": true, "fields": [{"column": "absent", "values": ["x"]}], "fromDate": "", "toDate": ""}});
        assert!(d.collecteur("library.collection.preview", &bad, 7).is_err());
        assert!(
            d.collecteur(
                "library.collection.queues",
                &json!({"previewToken": token}),
                7,
            )
            .is_ok()
        );
    }

    #[test]
    fn scope_catalog_is_bounded_and_status_control_refuses_idle_session() {
        let mut d = demo();
        let out = d
            .collecteur(
                "library.collection.scope",
                &json!({"column": d.table.headers[2], "limit": 2}),
                7,
            )
            .unwrap();
        assert_eq!(out["available"], true);
        let col = out["catalog"]["fields"]
            .as_array()
            .unwrap()
            .iter()
            .find(|c| c["column"] == "Statut")
            .unwrap();
        assert_eq!(col["values"].as_array().unwrap().len(), 2);
        assert_eq!(col["truncated"], true);
        assert_eq!(
            d.collecteur("library.collection.status", &json!({}), 7)
                .unwrap()["state"],
            "idle"
        );
        let refused = d
            .collecteur(
                "library.collection.control",
                &json!({"action": "pause", "sessionId": "absente"}),
                7,
            )
            .unwrap();
        assert_eq!(refused["requested"], false);
        assert!(
            d.collecteur(
                "library.collection.control",
                &json!({"action": "restart", "sessionId": ""}),
                7,
            )
            .is_err()
        );
    }

    #[test]
    fn control_targets_only_the_running_session_and_stop_wins() {
        let mut d = demo();
        d.collecteur.activity.session_id = "s1".to_owned();
        d.collecteur.activity.state = "running";
        let paused = d
            .collecteur(
                "library.collection.control",
                &json!({"action": "pause", "sessionId": "s1"}),
                7,
            )
            .unwrap();
        assert_eq!(paused["requested"], true);
        assert_eq!(d.collecteur.activity.state, "pausing");
        let stopped = d
            .collecteur(
                "library.collection.control",
                &json!({"action": "stop", "sessionId": "s1"}),
                7,
            )
            .unwrap();
        assert_eq!(stopped["requested"], true);
        assert_eq!(d.collecteur.activity.state, "stopping");
        let events = d
            .collecteur("library.collection.events", &json!({}), 7)
            .unwrap();
        assert_eq!(events["persisted"], false);
        assert!(events["total"].as_u64().unwrap() >= 2);
    }

    #[test]
    fn reception_is_unavailable_then_reads_capture() {
        let mut d = demo();
        assert_eq!(
            d.collecteur("library.collection.reception", &json!({}), 7)
                .unwrap()["unavailable"],
            true
        );
        d.library("library.capture", &json!({"mode": "all"}))
            .unwrap();
        let out = d
            .collecteur("library.collection.reception", &json!({}), 7)
            .unwrap();
        assert_eq!(out["unavailable"], false);
        assert_eq!(out["read"], 60);
    }

    #[test]
    fn resume_preview_reports_unknown_run() {
        let mut d = demo();
        let out = d
            .collecteur(
                "library.collection.resumePreview",
                &json!({"runId": "inconnu"}),
                7,
            )
            .unwrap();
        assert_eq!(out["known"], false);
        assert_eq!(out["matches"], false);
        assert_eq!(out["installation"], SITE);
    }

    #[test]
    fn global_preview_refuses_global_count_in_simulation() {
        let mut d = demo();
        let bad = json!({"scope": {"enabled": false}, "countGlobal": true});
        assert!(d.collecteur("library.collection.preview", &bad, 7).is_err());
        let out = d
            .collecteur(
                "library.collection.preview",
                &json!({"scope": {"enabled": false}}),
                7,
            )
            .unwrap();
        assert_eq!(out["inventory"]["selected"], 60);
    }
}
