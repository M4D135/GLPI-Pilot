//! Original WebView handlers for offline source cache (`cache.clear`, `cache.restore`),
//! local file & test imports (`records.import`, `records.file.close`, `records.test.import`),
//! cell divergence diagnostics (`records.divergences`, `records.divergences.export`),
//! and rejection of expired historical package offers (`library.history.package`).
//! Strict separation: an imported file or cache never asserts live GLPI provenance.
use super::*;
use crate::site::Site;
use glpi_pilot::copies::{
    LIMIT,
    lists::{List, mapping},
};
use std::collections::BTreeMap;

pub(super) const OPS: &[&str] = &[
    "cache.state",
    "cache.clear",
    "cache.restore",
    "records.import",
    "records.file.close",
    "records.test.import",
    "records.divergences",
    "records.divergences.export",
    "library.history.package",
];

const ERR_SIM_CACHE_CLEAR: &str = "La démonstration ne peut pas effacer le cache réel.";
const ERR_SIM_CACHE_RESTORE: &str =
    "Fermez la démonstration avant de consulter le dernier relevé réel conservé.";
const ERR_CACHE_CONFIRM: &str = "Confirmez l’effacement du dernier relevé conservé. La base, le calendrier et les paramètres restent conservés.";
const ERR_NO_CACHE: &str =
    "Aucun relevé conservé. Importez une liste ou réalisez une collecte GLPI.";
const ERR_NO_FILE: &str = "Aucun fichier local n’est ouvert.";
const ERR_BAD_FILE: &str =
    "Choisissez un CSV, TSV, TXT, XLSX ou XLSM valide de 16 Mio au plus sur un disque local.";

const LIVE_DETAIL: &str =
    "Utilisez Relais pour interroger les conversations du relevé en lecture seule.";
const FILE_DETAIL: &str = "Cette source CSV / Excel contient la liste des tickets, sans leurs fiches détaillées. Utilisez la collecte GLPI par navigateur pour lire les suivis, tâches, solutions et documents.";
const OFFLINE: &str = "Ce relevé conservé est consulté hors connexion. Lancez explicitement une nouvelle collecte GLPI pour retrouver les lectures et actions en ligne.";
pub(super) mod alerts;
mod calendar_tickets;
#[cfg(test)]
pub(super) use calendar_tickets::tests as ticket_trace;
mod diagnostic;
pub(super) mod divergences;
mod export;
pub(super) mod field_book;
pub(super) mod history;
mod import;
pub(super) mod interpretation;
mod offline;
pub(super) mod people;
pub(super) mod personal;
pub(super) mod population_book;
mod queries;
mod shelf;
pub(super) mod technicians;
pub(super) mod terrain_book;
pub(super) mod workload;

pub(super) struct LocalFileState {
    observation_id: u64,
    name: String,
    test_mode: bool,
    pub(super) simulated_roster: crate::workspace::Roster,
    overview: Option<workload::overview::Selection>,
    simulated_technicians: Option<crate::harvest::dispatch::Book>,
    queries: Option<demo::requetes::State>,
    // Only the private reader can install an online table. It must not be
    // serialized, suspended or presented as a local workbook.
    browser: Option<String>,
    cached_browser: Option<crate::ui::lists::retained::BrowserSource>,
    shelf: Option<Value>,
    displayed: Option<diagnostic::Capture>,
    workbook_profile: bool,
    fingerprint: Option<String>,
    table: List,
    terrain_width: Option<usize>,
    views: demo::vues::State,
    boards: demo::tableaux::State,
    pub(super) mapping: demo::correspondance::State,
    settings: Option<Value>,
    instance: Option<(String, chrono::NaiveDateTime)>,
    pub(super) loaded_at: String,
    saved: Option<String>,
    cached: bool,
    archive: Option<Value>,
    recovered: bool,
    missing: usize,
    hidden: bool,
}
impl LocalFileState {
    pub(super) fn calendar_person<'a>(&'a self, settings: &'a Value) -> &'a str {
        if self.test_mode {
            self.simulated_roster.personal().unwrap_or_default()
        } else {
            settings["dashboard"]["personalTechnician"]
                .as_str()
                .unwrap_or_default()
        }
    }
    pub(super) fn calendar_scope(&self) -> Option<&str> {
        self.browser.as_ref()?;
        self.fingerprint.as_deref()
    }
    fn new(name: String, table: List, test_mode: bool) -> Self {
        // A second load can have identical timestamps, rows and filenames.
        // Never carry a tour selection over to another observation.
        use std::sync::atomic::{AtomicU64, Ordering};
        static NEXT: AtomicU64 = AtomicU64::new(1);
        Self {
            observation_id: NEXT.fetch_add(1, Ordering::Relaxed),
            name,
            test_mode,
            simulated_roster: Default::default(),
            overview: None,
            simulated_technicians: None,
            queries: None,
            browser: None,
            cached_browser: None,
            shelf: None,
            displayed: None,
            workbook_profile: false,
            fingerprint: None,
            table,
            terrain_width: None,
            views: Default::default(),
            boards: Default::default(),
            mapping: Default::default(),
            settings: None,
            instance: None,
            loaded_at: team::stamp(),
            saved: None,
            cached: false,
            archive: None,
            recovered: false,
            missing: 0,
            hidden: false,
        }
    }
    #[cfg(test)]
    pub(super) fn mapping(&mut self, op: &str, a: &Value, rev: u64) -> Local<Value> {
        let result = self.mapping.answer(
            Some(&self.table),
            Some(&self.loaded_at),
            demo::correspondance::Target::Local,
            op,
            a,
            rev,
        )?;
        if op == "mapping.save" {
            self.boards = Default::default();
            self.instance = None;
        }
        Ok(result)
    }
    pub(super) fn weather_source(&self) -> demo::tableaux::Source<'_> {
        demo::tableaux::Source::local(
            &self.table,
            &Value::Null,
            "",
            Default::default(),
            &self.mapping,
        )
    }
    pub(super) fn invalidate_business(&mut self) {
        self.boards.invalidate_business();
        if !self.test_mode && !self.workbook_profile {
            self.settings = None;
        }
    }
    pub(super) fn set_settings(&mut self, v: Value) {
        self.settings = Some(v);
        self.boards = Default::default();
    }
    /// In test mode the entire profile is private. A real user edit becomes
    /// visible only after the encrypted settings store has accepted the write.
    pub(super) fn dispatch_board(
        &mut self,
        op: &str,
        a: &Value,
        session: &Value,
        settings: &mut Value,
        rev: u64,
        commit: impl FnOnce(&Value) -> Local<()>,
    ) -> Local<Value> {
        if self.test_mode || self.workbook_profile {
            return self.board(op, a, session, settings, rev);
        }
        if !matches!(
            op,
            "dashboard.selection.remember"
                | "queries.widget.add"
                | "dashboard.layout.save"
                | "dashboard.layout.undo"
                | "dashboard.layout.redo"
                | "dashboard.board.create"
                | "dashboard.business.copy"
                | "dashboard.business.reset"
                | "dashboard.presentation.save"
                | "dashboard.layout.append"
                | "dashboard.weatherSelection.save"
                | "dashboard.weatherSelection.remove"
        ) {
            self.settings = None;
            return self.board(op, a, session, settings, rev);
        }
        let before = self.boards.clone();
        self.settings = None;
        let result = self
            .board(op, a, session, settings, rev)
            .and_then(|answer| {
                let next = self.settings.take().ok_or(ERR_NO_FILE)?;
                if next != *settings {
                    commit(&next)?;
                    *settings = next;
                }
                Ok(answer)
            });
        if result.is_err() {
            self.boards = before;
            self.settings = None;
        }
        result
    }
    pub(super) fn board(
        &mut self,
        op: &str,
        a: &Value,
        session: &Value,
        settings: &Value,
        rev: u64,
    ) -> Local<Value> {
        let key = match &self.instance {
            Some((key, _)) => key.clone(),
            None => match &self.fingerprint {
                Some(key) => key.clone(),
                None => team::guid()?,
            },
        };
        // A drill-down, export or copy belongs to the calculation, even after
        // midnight. Archived rows retain their extraction time, including the
        // original local day at the offset recorded by the archive.
        let opened =
            if let Some((_, previous)) = self.instance.as_ref().filter(|_| op != "dashboard.get") {
                *previous
            } else if self.cached {
                chrono::DateTime::parse_from_rfc3339(&self.loaded_at)
                    .map_err(|_| ERR_BAD_FILE)?
                    .naive_local()
            } else {
                demo::now()?
            };
        let mut data =
            demo::tableaux::Source::local(&self.table, session, &key, opened, &self.mapping);
        if let Some(queries) = &self.queries {
            data.queries = queries.library();
        }
        let s = self.settings.get_or_insert_with(|| settings.clone());
        let value = self.boards.dispatch(&data, op, a, s, rev)?;
        self.instance = Some((key, opened));
        Ok(value)
    }
    pub(super) fn settings<'a>(&'a self, live: &'a Value) -> &'a Value {
        self.settings.as_ref().unwrap_or(live)
    }
    fn describe(&self, mut session: Value, restore: bool) -> Value {
        let rows = self.table.rows().len();
        let columns = self.table.headers.len();
        if let Some(shelf) = &self.shelf {
            return self.describe_shelf(shelf, session);
        }
        if let Some(snapshot) = &self.archive {
            let meta = json!({
                "loaded":true,"title":self.name,"historical":true,"cachedSource":false,"fileSource":false,
                "testMode":false,"sourceKind":"browser","rows":rows,"columns":columns,
                "date":self.loaded_at,"loadedAt":self.loaded_at,"complete":snapshot["complete"],
                "source":snapshot["sourceLabel"],"expectedTotal":snapshot["expectedTotal"],
                "archive":snapshot["sourceKey"],"snapshotId":snapshot["id"],
                "status":format!("Archive en lecture seule · {rows} lignes · {columns} colonnes"),
                "provenance":{"method":snapshot["method"],"sourceKind":"browser","runId":snapshot["runId"],
                    "requestedUrl":snapshot["sourceLabel"],"searchVerified":snapshot["searchVerified"],
                    "scopeVerified":snapshot["scopeVerified"],"finishedAt":self.loaded_at},
                "capabilities":{"ticketDetails":false,"ticketDetailsReason":OFFLINE,"automaticCollection":false}
            });
            if let (Some(target), Value::Object(fields)) = (session.as_object_mut(), meta) {
                target.extend(fields)
            }
            return session;
        }
        if let Some(saved) = self.cached_browser.as_ref().filter(|_| self.cached) {
            let address = saved.address();
            let complete = rows == saved.expected;
            let source = json!({
                "loaded":true,"title":self.name,"historical":true,"cachedSource":true,"cachedSavedAt":self.saved,
                "cachedRecovered":self.recovered,"recovered":self.recovered,"fileSource":false,"fileName":"",
                "testMode":false,"simulation":false,"demo":false,"demoSimulation":false,"sourceKind":"browser",
                "rows":rows,"columns":columns,"date":self.loaded_at,"loadedAt":self.loaded_at,
                "source":address,"installation":&crate::hash(&saved.installation)[..24],
                "complete":complete,"expectedTotal":saved.expected,
                "quality":{"sourceRows":rows,"expectedRows":saved.expected,"rowCountVerified":complete,
                    "allPagesRequested":saved.method!="displayed-page"},
                "provenance":{"method":saved.method,"sourceKind":"browser","runId":saved.run,
                    "requestedUrl":address,"scopeFingerprint":self.fingerprint,"finishedAt":self.loaded_at,
                    "searchVerified":false,"scopeVerified":false},
                "status":format!("Cache GLPI · {rows} tickets sur {} · lecture hors connexion",saved.expected),
                "capabilities":{"ticketDetails":false,"ticketDetailsReason":OFFLINE,"automaticCollection":false}
            });
            if let (Some(target), Value::Object(fields)) = (session.as_object_mut(), source) {
                target.extend(fields)
            }
            return session;
        }
        if let Some(home) = &self.browser {
            let mut meta = json!({
                "loaded":true,"title":self.name,"sourceKind":"browser","rows":rows,"columns":columns,
                "date":self.loaded_at,"loadedAt":self.loaded_at,"complete":true,"expectedTotal":rows,
                "source":home,"installation":home,"fileSource":false,"cachedSource":false,"testMode":false,
                "quality":{"sourceRows":rows,"expectedRows":rows,"allPagesRequested":true,
                "rowCountVerified":true,"finalTotalVerified":true,"scopeStable":true},
                "provenance":{"sourceKind":"browser","method":"ticket-history-index",
                    "requestedUrl":home,"scopeFingerprint":self.fingerprint,"searchVerified":true,
                    "initialScopeVerified":true,"scopeVerified":true,"finishedAt":self.loaded_at},
                "status":format!("Historique GLPI · {rows} tickets tous statuts hors corbeille"),
                "capabilities":{"ticketDetails":false,"ticketDetailsReason":LIVE_DETAIL,"automaticCollection":false}
            });
            if let Some(displayed) = &self.displayed {
                displayed.describe(&mut meta, rows);
            }
            if let (Some(target), Value::Object(fields)) = (session.as_object_mut(), meta) {
                target.extend(fields);
            }
            return session;
        }
        let test = self.test_mode;
        let file = !test && !self.cached;
        let read = !self.hidden && self.missing == 0;
        let title = if self.cached {
            "Cache local"
        } else if test {
            "Simulation"
        } else {
            "Source CSV / Excel"
        };
        let receipt = if self.hidden {
            "lignes ou colonnes masquées exclues"
        } else if self.missing != 0 {
            "valeurs calculées indisponibles"
        } else {
            "fichier entièrement lu"
        };
        let origin = if self.cached { "cache" } else { "file" };
        let meta = json!({
            "loaded":true,"title":self.name,"sourceKind":origin,"rows":rows,"columns":columns,
            "date":self.loaded_at,"loadedAt":self.loaded_at,"complete":false,"expectedTotal":null,
            "quality":{"sourceRows":rows,"expectedRows":null,"rowCountVerified":read,"allPagesRequested":false},
            "historical":self.cached,"demo":false,"demoSimulation":false,"simulation":test,
            "testMode":test,"testFileName":if test{self.name.as_str()}else{""},"testCanRestore":test&&restore,
            "testFileReadComplete":test&&read,"testSourceRows":test.then_some(rows),"testMissingFormulaValues":if test{self.missing}else{0},
            "fileSource":file,"fileName":self.name,"fileReadComplete":file&&read,
            "fileCanRestore":file&&restore,"fileSourceRows":file.then_some(rows),"fileMissingFormulaValues":if file{self.missing}else{0},
            "cachedSavedAt":self.saved,"cachedSource":self.cached,"cachedRecovered":self.recovered,"recovered":self.recovered,
            "status":format!("{title} · {rows} lignes · {columns} colonnes · {receipt}"),
            "provenance":{"sourceKind":origin,"originalFileName":self.name,"searchVerified":false,"scopeVerified":false,
            "method":if self.cached{"cache"}else if self.name.to_lowercase().ends_with(".xlsx"){"xlsx"}else if self.name.to_lowercase().ends_with(".xlsm"){"xlsm"}else{"csv"},
            "scopeFingerprint":self.fingerprint.as_deref().unwrap_or_default(),"finishedAt":self.loaded_at},
            "capabilities":{"ticketDetails":false,"ticketDetailsReason":if self.cached{OFFLINE}else{FILE_DETAIL},"automaticCollection":false}
        });
        if let (Some(target), Value::Object(fields)) = (session.as_object_mut(), meta) {
            target.extend(fields);
        }
        session
    }
    fn grid_request(&mut self, op: &str, a: &Value, session: &Value, rev: u64) -> Local<Value> {
        if !matches!(
            op,
            "records.quality"
                | "records.views"
                | "records.saveView"
                | "records.removeView"
                | "records.columns"
                | "records.schema"
        ) && a.get("revision").is_some_and(|r| r != rev)
        {
            return Err(grid::REVISION);
        }
        match op {
            "records.saveView" | "records.removeView" | "records.views" => {
                self.views.named_view(&self.table, op, a, rev)
            }
            "records.schema" => Ok(json!({"available":false})),
            "records.columns" => self.views.columns(&mut self.table, a, session, rev),
            "records.quality" => {
                let stamp = chrono::DateTime::parse_from_rfc3339(&self.loaded_at)
                    .map_err(|_| ERR_NO_FILE)?;
                Ok(super::quality::report(
                    &self.table,
                    &self.mapping,
                    stamp,
                    session,
                ))
            }
            _ => {
                let mut v = grid::mapped(&mut self.table, session, op, a, &self.mapping)?;
                if op == "records.list" && self.views.has_columns(&self.table.headers) {
                    v["columns"] = json!(self.views.columns);
                }
                Ok(v)
            }
        }
    }
}

#[derive(Default)]
pub(super) struct State {
    pub(super) cache_error: String,
    pub(super) file: Option<LocalFileState>,
    empty_queries: Option<demo::requetes::State>,
    previous: Vec<LocalFileState>,
    draft: Option<import::Draft>,
}
impl State {
    pub(super) fn check_operation(&self, op: &str) -> Local<()> {
        let Some(f) = &self.file else { return Ok(()) };
        if f.shelf.is_some()
            && matches!(
                op,
                "library.ticket" | "library.reference" | "library.resolution" | "library.open"
            )
        {
            return Ok(());
        }
        let common = (op.starts_with("workplace.actions.") && op != "workplace.actions.invalidate")
            || op.starts_with("workplace.enrichment.")
            || matches!(
                op,
                "library.capture"
                    | "library.open"
                    | "workplace.document.download"
                    | "workplace.queue.add"
            );
        let detail = op.starts_with("workplace.ticket.")
            && !matches!(op, "workplace.ticket.list" | "workplace.ticket.close");
        if f.cached {
            let offline = matches!(
                op,
                "workplace.ticket.compare"
                    | "workplace.ticket.open"
                    | "workplace.ticket.section"
                    | "workplace.ticket.cell"
                    | "workplace.ticket.position"
                    | "workplace.ticket.search"
                    | "workplace.ticket.insights"
                    | "workplace.ticket.links"
                    | "workplace.ticket.intelligence"
                    | "workplace.ticket.recurrence"
                    | "workplace.ticket.handover"
            );
            if common
                || (detail && !offline)
                || matches!(
                    op,
                    "workplace.relation.open"
                        | "library.collection.preview"
                        | "library.collection.settings"
                        | "terrain.tours.route"
                        | "terrain.tours.weather"
                )
            {
                return Err(OFFLINE);
            }
        } else if common
            || detail
            || matches!(
                op,
                "library.ticket" | "library.reference" | "library.resolution"
            )
        {
            return Err(if f.browser.is_some() {
                LIVE_DETAIL
            } else {
                FILE_DETAIL
            });
        }
        Ok(())
    }
    pub(super) fn title_source(&self, root: &str) -> bool {
        self.file.as_ref().is_none_or(|f| {
            !f.test_mode
                && !f.cached
                && f.shelf.is_none()
                && f.browser.as_deref().is_some_and(|home| {
                    Site::parse(home)
                        .zip(Site::parse(root))
                        .is_some_and(|(a, b)| a.home() == b.home())
                })
        })
    }
    pub(super) fn restored_file(&self) -> bool {
        self.file
            .as_ref()
            .is_some_and(|f| f.cached && !f.test_mode && f.browser.is_none() && f.shelf.is_none())
    }

    pub(super) fn live(&self) -> bool {
        self.file.as_ref().is_some_and(|f| f.browser.is_some())
    }
    pub(super) fn install_history(&mut self, home: &str, table: List, scope: String) {
        let mut next = LocalFileState::new("Historique GLPI".into(), table, false);
        next.browser = Some(home.to_owned());
        next.fingerprint = Some(scope);
        *self = Self::default();
        self.file = Some(next);
    }
    pub(super) fn forget_history(&mut self) -> bool {
        if !self.live() && self.file.as_ref().is_none_or(|f| f.shelf.is_none()) {
            return false;
        }
        *self = Self::default();
        true
    }
    pub(super) fn testing(&self) -> bool {
        self.file.as_ref().is_some_and(|f| f.test_mode)
    }
    pub(super) fn suspend(&mut self) -> Box<Self> {
        self.forget_history();
        self.draft = None;
        Box::new(std::mem::take(self))
    }
    fn activate(&mut self, next: LocalFileState) {
        // At most two suspended layers, a saved snapshot and a user file.
        if !next.test_mode {
            self.previous.retain(|f| f.cached);
        }

        if let Some(old) = self.file.take()
            && old.browser.is_none()
            && (next.test_mode && !old.test_mode || !next.test_mode && old.cached)
        {
            self.previous.push(old);
        }
        self.draft = None;
        self.file = Some(next);
    }
    fn close_file(&mut self, test: bool) -> bool {
        if self
            .file
            .as_ref()
            .is_none_or(|f| f.test_mode != test || f.cached || f.browser.is_some())
        {
            return false;
        }
        self.draft = None;
        self.file = self.previous.pop();
        true
    }
    pub(super) fn describe(&self, session: Value) -> Value {
        let mut session = session;
        if !self.testing() {
            session["cacheError"] = json!(self.cache_error);
        }
        if let Some(f) = &self.file {
            f.describe(session, !self.previous.is_empty())
        } else {
            session
        }
    }
    pub(super) fn grid(&mut self, op: &str, a: &Value, session: &Value, rev: u64) -> Local<Value> {
        self.file
            .as_mut()
            .ok_or(ERR_NO_FILE)?
            .grid_request(op, a, session, rev)
    }
}
pub(super) fn reads_grid(op: &str) -> bool {
    matches!(
        op,
        "records.list"
            | "records.cell"
            | "records.columns"
            | "records.schema"
            | "records.basket"
            | "records.quality"
            | "records.views"
            | "records.saveView"
            | "records.removeView"
    )
}
#[cfg(test)]
pub(super) fn compute_divergences(
    left_headers: &[String],
    left_rows: &[Vec<String>],
    right_headers: &[String],
    right_rows: &[Vec<String>],
) -> Local<Value> {
    let left_id = mapping::resolve(left_headers, &Default::default())
        .into_iter()
        .find(|r| r.key == "id")
        .and_then(|r| r.index)
        .ok_or("La liste affichée ne contient pas de colonne d’identifiant de ticket.")?;
    let right_id = mapping::resolve(right_headers, &Default::default())
        .into_iter()
        .find(|r| r.key == "id")
        .and_then(|r| r.index)
        .ok_or("Le CSV comparé ne contient pas de colonne d’identifiant de ticket.")?;

    let mut left_map: BTreeMap<&str, (usize, &[String])> = BTreeMap::new();
    for (idx, row) in left_rows.iter().enumerate() {
        let key = row.get(left_id).map(String::as_str).unwrap_or("").trim();
        if key.is_empty() || left_map.insert(key, (idx, row.as_slice())).is_some() {
            return Err(
                "Les deux listes doivent fournir les mêmes numéros de ticket, uniques, et des colonnes communes.",
            );
        }
    }
    let mut right_map: BTreeMap<&str, (usize, &[String])> = BTreeMap::new();
    for (idx, row) in right_rows.iter().enumerate() {
        let key = row.get(right_id).map(String::as_str).unwrap_or("").trim();
        if key.is_empty() || right_map.insert(key, (idx, row.as_slice())).is_some() {
            return Err(
                "Les deux listes doivent fournir les mêmes numéros de ticket, uniques, et des colonnes communes.",
            );
        }
    }
    if left_map.len() != right_map.len() || left_map.keys().ne(right_map.keys()) {
        return Err(
            "Les deux listes doivent fournir les mêmes numéros de ticket, uniques, et des colonnes communes.",
        );
    }

    let common_cols: Vec<(usize, usize, &str)> = left_headers
        .iter()
        .enumerate()
        .filter_map(|(li, lh)| {
            right_headers
                .iter()
                .position(|rh| rh.eq_ignore_ascii_case(lh))
                .map(|ri| (li, ri, lh.as_str()))
        })
        .collect();
    if common_cols.is_empty() {
        return Err(
            "Les deux listes doivent fournir les mêmes numéros de ticket, uniques, et des colonnes communes.",
        );
    }

    let mut diffs = Vec::new();
    let mut total_divergences = 0usize;
    for (ticket, (l_idx, l_row)) in &left_map {
        let (r_idx, r_row) = right_map[ticket];
        for &(li, ri, col_name) in &common_cols {
            let lv = l_row.get(li).map(String::as_str).unwrap_or("");
            let rv = r_row.get(ri).map(String::as_str).unwrap_or("");
            if lv != rv {
                total_divergences += 1;
                if diffs.len() < 80 {
                    let first_utf16 = lv
                        .encode_utf16()
                        .zip(rv.encode_utf16())
                        .position(|(a, b)| a != b)
                        .unwrap_or_else(|| {
                            lv.encode_utf16().count().min(rv.encode_utf16().count())
                        });
                    diffs.push(json!({
                        "ticket": ticket,
                        "column": col_name,
                        "leftRow": l_idx,
                        "rightRow": r_idx,
                        "firstUtf16Offset": first_utf16,
                        "leftLength": lv.encode_utf16().count(),
                        "rightLength": rv.encode_utf16().count(),
                        "leftPreview": lv.chars().take(160).collect::<String>(),
                        "rightPreview": rv.chars().take(160).collect::<String>()
                    }));
                }
            }
        }
    }

    Ok(json!({
        "comparedRows": left_map.len(),
        "comparedColumns": common_cols.len(),
        "totalDivergences": total_divergences,
        "truncated": total_divergences > diffs.len(),
        "divergences": diffs,
        "note": "Indices de lignes et de colonnes à partir de 0 ; positions du texte en unités UTF-16, à partir de 0."
    }))
}

fn read_list(name: &str, data: &[u8]) -> Local<List> {
    let ext = name
        .rsplit_once('.')
        .ok_or(ERR_BAD_FILE)?
        .1
        .to_ascii_lowercase();
    match ext.as_str() {
        "xlsx" => List::excel(data).map_err(|_| ERR_BAD_FILE),
        "csv" | "tsv" | "txt" => crate::ui::lists::decode(data)
            .map(|(list, _)| list)
            .map_err(|_| ERR_BAD_FILE),
        _ => Err(ERR_BAD_FILE),
    }
}
impl Host {
    pub(super) fn live_grid(&mut self, op: &str, args: &Value) -> Local<Value> {
        let session = self.current();
        if let Some(value) = self.prepare_grid(op, args)? {
            return Ok(value);
        }
        if op == "records.list" {
            return self.records_page(&session, args);
        }
        self.records_cache.grid(op, args, &session, self.revision)
    }
    fn prepare_grid(&mut self, op: &str, args: &Value) -> Local<Option<Value>> {
        let session = self.current();
        if self.records_cache.live()
            && matches!(op, "records.schema" | "records.basket" | "records.list")
        {
            let profile = self.profile;
            let epoch = policy::generation();
            let valid = || {
                !policy::blocked() && policy::profile() == profile && policy::generation() == epoch
            };
            let file = self.records_cache.file.as_mut().ok_or(UNAVAILABLE)?;
            if let Some(reply) = file.history_command(
                &work::local(self.check)?,
                profile.active(),
                valid,
                op,
                args,
                self.revision,
            )? {
                return Ok(Some(reply));
            }
        }
        if !self.records_cache.testing()
            && matches!(
                op,
                "records.list"
                    | "records.views"
                    | "records.saveView"
                    | "records.removeView"
                    | "records.columns"
            )
        {
            let profile = self.profile;
            let epoch = policy::generation();
            let store =
                demo::vues::store::Store::new(&work::local(self.check)?, profile.active(), || {
                    !policy::blocked()
                        && policy::profile() == profile
                        && policy::generation() == epoch
                })?;
            let active = self.records_cache.file.as_mut();
            if op == "records.removeView" {
                return store.named(op, args, &[], self.revision).map(Some);
            }
            let file = active.ok_or("Aucun relevé chargé.")?;
            match op {
                "records.saveView" | "records.views" => {
                    return store
                        .named(op, args, &file.table.headers, self.revision)
                        .map(Some);
                }
                "records.columns" => {
                    return store
                        .columns(
                            &mut file.table,
                            &mut file.views,
                            args,
                            &session,
                            self.revision,
                        )
                        .map(Some);
                }
                "records.list" if !file.views.has_columns(&file.table.headers) => {
                    store.load_columns(&file.table, &mut file.views)?
                }
                _ => (),
            }
        }
        Ok(None)
    }
    pub(super) fn records_cache_action(
        &mut self,
        win: &Window,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let role = self.profile.active();
        if role == Role::User {
            return Err(PROFILE);
        }
        if policy::blocked() {
            return Err(PROFILE);
        }

        match op {
            "cache.clear" | "cache.restore" | "cache.state" => self.offline_action(op, a),
            "records.import" | "records.test.import" => {
                self.import_file(win, op == "records.test.import", a)
            }
            "records.file.close" | "records.test.exit" => {
                let test = op == "records.test.exit";
                let closed = self.records_cache.close_file(test);
                if closed {
                    self.revision += 1;
                }
                Ok(self.current())
            }
            "records.divergences" | "records.divergences.export" => {
                self.diagnostic_action(win, op, a)
            }
            "library.history.package" => {
                crate::library::index::original_access(role, op, false)?;
                Err(UNAVAILABLE)
            }
            _ => Err(UNAVAILABLE),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn divergences_detect_exact_utf16_offset_and_reject_mismatched_ids() {
        let headers = vec!["ID".into(), "Titre".into(), "Statut".into()];
        let left = vec![
            vec!["101".into(), "Imprimante bloquée".into(), "En cours".into()],
            vec!["102".into(), "VPN coupé".into(), "Résolu".into()],
        ];
        let right = vec![
            vec!["101".into(), "Imprimante bloquee".into(), "En cours".into()],
            vec!["102".into(), "VPN coupé".into(), "Résolu".into()],
        ];
        let rep = compute_divergences(&headers, &left, &headers, &right).unwrap();
        assert_eq!(rep["comparedRows"], 2);
        assert_eq!(rep["totalDivergences"], 1);
        assert_eq!(rep["divergences"][0]["ticket"], "101");
        assert_eq!(rep["divergences"][0]["column"], "Titre");
        assert_eq!(rep["divergences"][0]["firstUtf16Offset"], 16);

        // Mismatched ticket sets must be refused
        let bad = vec![vec!["999".into(), "Autre".into(), "Clos".into()]];
        assert!(compute_divergences(&headers, &left, &headers, &bad).is_err());
    }
}

#[cfg(test)]
mod source_tests {
    use super::*;
    fn file(name: &str, body: &str, test: bool) -> LocalFileState {
        LocalFileState::new(name.into(), read_list(name, body.as_bytes()).unwrap(), test)
    }
    #[test]
    fn version_640_guards_for_each_command_and_baskets_with_exact_errors() {
        let fixture: Value =
            serde_json::from_str(include_str!("../../../../parity/source-access.json")).unwrap();
        let data = "Titre;ID;Statut\nAlpha;1;Nouveau\nBeta;2;Clos\nGamma;3;En attente";
        let mut state = State::default();
        for check in fixture["checks"].as_array().unwrap() {
            let mut source = file("fictif.csv", data, false);
            source.cached = check["cache"] == true;
            state.activate(source);
            let mut refused = vec![];
            for op in include_str!("../../../../parity/operations.txt").lines() {
                if let Err(message) = state.check_operation(op) {
                    assert_eq!(message, check["error"], "{op}");
                    refused.push(op);
                }
            }
            assert_eq!(json!(refused), check["refused"]);
        }
        for test in [false, true] {
            let mut source = file("basket.csv", data, test);
            let session = source.describe(json!({"revision":7}), false);
            for case in fixture["baskets"]
                .as_array()
                .unwrap()
                .iter()
                .filter(|v| v["test"] == test)
            {
                let r = source.grid_request("records.basket", &case["request"], &session, 7);
                assert_eq!(
                    json!(r.as_ref().err().copied().unwrap_or("")),
                    case["error"],
                    "{case}"
                );
                assert_eq!(r.unwrap_or_default(), case["result"]);
                assert_eq!(
                    source
                        .grid_request("records.basket", &json!({}), &session, 7)
                        .unwrap(),
                    case["after"]
                );
            }
            let many = |n| json!({"revision":7,"rows":vec![1;n]});
            assert_eq!(
                source
                    .grid_request("records.basket", &many(10_000), &session, 7)
                    .unwrap()["count"],
                1
            );
            assert!(
                source
                    .grid_request("records.basket", &many(10_001), &session, 7)
                    .is_err()
            );
        }
    }
    #[test]
    fn file_and_test_restore_the_right_rows_and_basket_without_mutating_the_cache() {
        let mut state = State::default();
        let data = "Titre;ID;Statut\nAlpha;18;Nouveau\nBeta;20;Clos";
        let mut cache = file("cache.csv", data, false);
        cache.cached = true;
        state.activate(cache);
        state.activate(file("extrait.csv", data, false));
        let session = state.describe(json!({"revision":4}));
        assert_eq!(session["fileCanRestore"], true);
        state
            .grid(
                "records.basket",
                &json!({"revision":4,"rows":[1]}),
                &session,
                4,
            )
            .unwrap();
        state.activate(file("test.csv", data, true));
        state.activate(file("remplace.csv", data, true));
        assert!(!state.close_file(false));
        assert!(state.file.as_ref().unwrap().table.basket().is_empty());
        assert_eq!(state.describe(json!({}))["testCanRestore"], true);
        assert!(state.close_file(true));
        let session = state.describe(json!({"revision":7}));
        assert_eq!(session["fileName"], "extrait.csv");
        let view = state
            .grid("records.list", &json!({"basketOnly":true}), &session, 7)
            .unwrap();
        assert_eq!(view["total"], 1);
        assert_eq!(view["rows"][0]["cells"][1], "20");
        assert!(state.close_file(false));
        assert!(state.file.as_ref().unwrap().table.basket().is_empty());
        assert_eq!(state.describe(json!({}))["cachedSource"], true);
        assert!(!state.close_file(false));
        let saved = state.suspend();
        assert!(state.file.is_none());
        assert_eq!(saved.describe(json!({}))["cachedSource"], true);
    }
    #[test]
    fn archived_dashboard_clock_stays_on_the_original_day_for_drill_down() {
        let mut f = file(
            "ticket.csv",
            "Statut;Priorité;Titre;ID\nNouveau;Haute;Panne;18\nEn attente;;Rappel;20",
            false,
        );
        f.cached = true;
        f.loaded_at = "2026-10-22T00:15:00+02:00".into();
        let session = f.describe(json!({"revision":5}), false);
        let settings = preferences::defaults();
        let q = json!({"businessView":"weather"});
        let board = f
            .board("dashboard.get", &q, &session, &settings, 5)
            .unwrap();
        assert_eq!(board["snapshot"]["calculatedAt"], "2026-10-22T00:15:00");
        let rows = json!({"runId":board["runId"],"revision":5,"kind":"metric","key":"active"});
        f.loaded_at = "unreadable".into();
        assert_eq!(
            f.board("dashboard.get", &q, &session, &settings, 5)
                .unwrap_err(),
            ERR_BAD_FILE
        );
        assert_eq!(
            f.board("dashboard.rows", &rows, &session, &settings, 5)
                .unwrap()["total"],
            2
        );
        f.cached = false;
        let live = f
            .board("dashboard.get", &q, &session, &settings, 5)
            .unwrap();
        assert_ne!(
            live["snapshot"]["calculatedAt"],
            board["snapshot"]["calculatedAt"]
        );
    }
    #[test]
    fn mapped_source_drives_the_dashboard_even_when_the_status_is_not_column_three() {
        let mut f = file(
            "ticket.csv",
            "Statut;Priorité;Titre;ID\nNouveau;Haute;Panne;18\nClos;Haute;Clôture;19\nEn attente;;Rappel;20",
            false,
        );
        let session = f.describe(json!({"revision":5}), false);
        let settings = preferences::defaults();
        let before = settings.clone();
        let q = json!({"businessView":"weather"});
        let board = f
            .board("dashboard.get", &q, &session, &settings, 5)
            .unwrap();
        let metric = |key: &str| {
            board["snapshot"]["metrics"]
                .as_array()
                .unwrap()
                .iter()
                .find(|m| m["key"] == key)
                .unwrap()
        };
        assert_eq!(metric("active")["value"], 2);
        assert_eq!(metric("high")["value"], 1);
        assert_eq!(metric("high")["sample"], 1);
        assert_eq!(metric("high")["missingSample"], 1);
        assert_eq!(board["fileSource"], true);
        assert_eq!(board["simulation"], false);
        let rows = json!({"runId":board["runId"],"revision":5,"kind":"metric","key":"active"});
        let page = f
            .board("dashboard.rows", &rows, &session, &settings, 5)
            .unwrap();
        assert_eq!(page["total"], 2);
        assert_eq!(page["rows"][1]["index"], 2);
        let ids = f
            .board("dashboard.copyIds", &rows, &session, &settings, 5)
            .unwrap();
        assert_eq!(ids["_text"], "18;20");
        assert!(
            f.board("dashboard.rows", &rows, &session, &settings, 6)
                .is_err()
        );
        assert!(
            f.board(
                "dashboard.rows",
                &json!({"revision":5,"runId":"stale"}),
                &session,
                &settings,
                5
            )
            .is_err()
        );
        f.board(
            "dashboard.board.create",
            &json!({"name":"Local"}),
            &session,
            &settings,
            5,
        )
        .unwrap();
        assert_ne!(f.settings(&settings), &before);
        assert_eq!(settings, before);
    }
    #[test]
    fn file_permissions_block_glpi_writes_and_preview_never_changes_column_roles() {
        let mut state = State::default();
        let data = "Titre;État privé;Numéro interne\nTest;Ouvert;418\nTest;Clos;421";
        state.activate(file("roles.csv", data, false));
        for op in [
            "workplace.actions.prepare",
            "workplace.ticket.open",
            "workplace.enrichment.launch",
            "library.ticket",
            "library.capture",
            "workplace.document.download",
        ] {
            assert_eq!(state.check_operation(op), Err(FILE_DETAIL));
        }
        for op in [
            "workplace.actions.invalidate",
            "workplace.ticket.close",
            "records.cell",
            "dashboard.get",
        ] {
            assert!(state.check_operation(op).is_ok());
        }
        let f = state.file.as_mut().unwrap();
        let edit = json!({"revision":3,"settings":{"columnMappings":{"status":"État privé","id":"Numéro interne"},"valueDictionaries":{"status":{"Ouvert":"Nouveau"}}}});
        let session = f.describe(json!({"revision":3}), false);
        let cell = json!({"revision":3,"row":0,"column":1});
        let preview = f.mapping("mapping.preview", &edit, 3).unwrap();
        assert!(
            preview
                .as_array()
                .unwrap()
                .iter()
                .any(|v| v["role"] == "status" && v["interpreted"] == "Nouveau")
        );
        assert_ne!(
            f.grid_request("records.cell", &cell, &session, 3).unwrap()["role"],
            "status"
        );
        assert!(f.mapping("mapping.save", &edit, 4).is_err());
        assert_eq!(f.mapping("mapping.save", &edit, 3).unwrap()["revision"], 4);
        let session = f.describe(json!({"revision":4}), false);
        let read = f
            .grid_request(
                "records.cell",
                &json!({"revision":4,"row":0,"column":1}),
                &session,
                4,
            )
            .unwrap();
        assert_eq!(read["raw"], "Ouvert");
        assert_eq!(read["interpreted"], "Nouveau");
        assert_eq!(read["date"], session["date"]);
        let items = f
            .grid_request(
                "records.list",
                &json!({"statusScope":"active","numbers":["418"]}),
                &session,
                4,
            )
            .unwrap();
        assert_eq!(items["total"], 1);
        assert_eq!(items["numberRows"]["418"], 0);
        let board = f
            .board(
                "dashboard.get",
                &json!({}),
                &session,
                &preferences::defaults(),
                4,
            )
            .unwrap();
        assert_eq!(board["sourceStatusesKnown"], true);
        assert_eq!(board["sourceIdentityReliable"], true);
        f.cached = true;
        assert_eq!(state.check_operation("workplace.ticket.open"), Ok(()));
        assert_eq!(state.check_operation("workplace.ticket.edit"), Err(OFFLINE));
        assert_eq!(state.check_operation("terrain.tours.route"), Err(OFFLINE));
    }
    #[test]
    fn refused_save_leaves_the_current_run_live_and_test_import_never_persists() {
        let mut settings = preferences::defaults();
        let start = settings.clone();
        for test in [false, true] {
            let mut f = file("isolé.csv", "Titre;ID;Statut\nAlpha;1;Nouveau", test);
            let session = f.describe(json!({"revision":4}), false);
            let run = f
                .dispatch_board(
                    "dashboard.get",
                    &json!({}),
                    &session,
                    &mut settings,
                    4,
                    |_| panic!(),
                )
                .unwrap();
            let request = json!({"selection":{"focusKeys":["group:A"]}});
            let reply = f.dispatch_board(
                "dashboard.selection.remember",
                &request,
                &session,
                &mut settings,
                4,
                |_| {
                    assert!(!test);
                    Err(PROFILE)
                },
            );
            if test {
                assert_eq!(reply.unwrap()["saved"], true);
            } else {
                assert_eq!(reply, Err(PROFILE));
                let rows = f
                    .dispatch_board(
                        "dashboard.rows",
                        &json!({"revision":4,"runId":run["runId"]}),
                        &session,
                        &mut settings,
                        4,
                        |_| panic!(),
                    )
                    .unwrap();
                assert_eq!(rows["total"], 1);
            }
            assert_eq!(settings, start);
        }
    }
    #[test]
    fn ambiguous_and_unknown_values_never_create_verified_weather() {
        let settings = preferences::defaults();
        for data in [
            "ID;Titre\n1;Nouveau",
            "ID;Statut\n1;Autre",
            "ID;Statut\n1;Nouveau\n1;Clos",
        ] {
            let mut f = file("tickets.csv", data, false);
            let session = f.describe(json!({"revision":1}), false);
            let board = f
                .board(
                    "dashboard.get",
                    &json!({"businessView":"weather"}),
                    &session,
                    &settings,
                    1,
                )
                .unwrap();
            assert!(
                board["sourceIdentityReliable"] == false || board["sourceStatusesKnown"] == false
            );
            for w in board["widgets"].as_array().unwrap() {
                assert!(!matches!(
                    w["content"]["volumeWeather"]["state"].as_str(),
                    Some("rain" | "sun" | "watch")
                ));
            }
        }
    }
}
