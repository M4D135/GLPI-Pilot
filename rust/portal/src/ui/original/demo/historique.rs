//! In-memory simulation wiring for history.* and populations.* against the seeded Demo table.
use super::{BAD, Demo, Local, team};
use crate::{
    analytics::{Inventory, Population, site_id},
    signals::status,
};
use chrono::{Duration, NaiveDate, NaiveDateTime};
use glpi_pilot::ticket::normalize_id;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "history.list",
    "history.open",
    "history.archive",
    "history.protect",
    "history.compare",
    "history.changes",
    "history.absent.references",
    "history.analyze",
    "history.analysis.page",
    "history.analysis.rows",
    "history.ticket",
    "populations.list",
    "populations.upsert",
    "populations.delete",
];

const MAX_SNAPSHOTS: usize = 120;
const MAX_ANALYSIS_ROWS: usize = 2_000_000;
const MAX_CHANGES: usize = 100_000;
const STALE_REV: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";
const NOT_FOUND: &str = "Archive introuvable.";
const BAD_ORDER: &str = "Le relevé précédent doit être antérieur au relevé suivant.";
const SAME_SNAP: &str = "Choisissez deux relevés distincts dans l’ordre chronologique.";
const EXPIRED_CMP: &str = "Comparaison expirée. Relancez-la.";
const EXPIRED_REPORT: &str = "Analyse expirée. Relancez-la.";
const FULL_HISTORY: &str =
    "Historique plein. Libérez une archive protégée avant d’en ajouter une autre.";
const POP_CHANGED: &str = "Cette référence a changé. Rechargez l’inventaire.";
const POP_SCOPE: &str = "L’effectif doit utiliser ce contexte et un site du référentiel actuel.";
const ABSENT_KIND: &str = "Absent du relevé";

#[derive(Default)]
pub(super) struct State {
    snapshots: Vec<Snapshot>,
    comparison: Option<ComparisonCache>,
    report: Option<AnalysisCache>,
    populations: Option<Inventory>,
}

#[derive(Clone)]
struct Snapshot {
    id: String,
    run_id: String,
    captured_at: NaiveDateTime,
    source_key: String,
    source_label: String,
    headers: Vec<String>,
    rows: Vec<Vec<String>>,
    protected: bool,
    compressed_bytes: usize,
    schema_fingerprint: String,
    rules_fingerprint: String,
}

#[derive(Clone)]
struct ChangeRow {
    kind: &'static str,
    ticket_id: String,
    field: String,
    before: String,
    after: String,
    previous_row: Option<usize>,
    current_row: Option<usize>,
}

struct ComparisonCache {
    id: String,
    source_key: String,
    compatible: bool,
    before_rows: Vec<Vec<String>>,
    changes: Vec<ChangeRow>,
}

struct TransferFlow {
    dimension: &'static str,
    before: String,
    after: String,
    tickets: Vec<String>,
}

struct AnalysisCache {
    id: String,
    source_key: String,
    movements: Vec<Value>,
    calendar: Vec<Value>,
    transfers: Vec<TransferFlow>,
    cohorts: Vec<Value>,
    durations: Vec<Value>,
    intervals: Vec<Value>,
    variations: Vec<Value>,
    anomalies: Vec<Value>,
    scenarios: Vec<Value>,
}

struct DiffResult {
    compatible: bool,
    warnings: Vec<String>,
    added_columns: Vec<String>,
    removed_columns: Vec<String>,
    column_changes: Vec<String>,
    added: usize,
    absent: usize,
    changed: usize,
    unchanged: usize,
    resolutions_observed: usize,
    reopenings_observed: usize,
    reassignments_observed: usize,
    truncated: bool,
    summary: String,
    active_stock: Option<Value>,
    changes: Vec<ChangeRow>,
}

fn opt_text<'a>(a: &'a Value, key: &str, max_utf16: usize) -> Local<&'a str> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= max_utf16 => Ok(s.trim()),
        _ => Err(BAD),
    }
}

fn req_bool(a: &Value, key: &str) -> Local<bool> {
    a.get(key).and_then(Value::as_bool).ok_or(BAD)
}

fn opt_usize(a: &Value, key: &str, default: usize, min: usize, max: usize) -> Local<usize> {
    match a.get(key) {
        None | Some(Value::Null) => Ok(default),
        Some(v) => {
            let n = usize::try_from(v.as_u64().ok_or(BAD)?).map_err(|_| BAD)?;
            if (min..=max).contains(&n) {
                Ok(n)
            } else {
                Err(BAD)
            }
        }
    }
}

fn check_revision(a: &Value, rev: u64) -> Local<()> {
    match a.get("revision").and_then(Value::as_u64) {
        Some(r) if r == rev => Ok(()),
        _ => Err(STALE_REV),
    }
}

fn iso(dt: NaiveDateTime) -> String {
    dt.format("%Y-%m-%dT%H:%M:%S").to_string()
}

fn clip(s: &str, max_chars: usize) -> String {
    s.chars().take(max_chars).collect()
}

fn metadata_json(s: &Snapshot) -> Value {
    json!({
        "id": s.id,
        "runId": s.run_id,
        "capturedAt": iso(s.captured_at),
        "sourceLabel": s.source_label,
        "sourceKey": s.source_key,
        "rows": s.rows.len(),
        "columns": s.headers.len(),
        "expectedTotal": s.rows.len(),
        "complete": true,
        "searchVerified": true,
        "scopeVerified": true,
        "identityReliable": true,
        "protected": s.protected,
        "state": "Comparable",
        "method": "simulation-locale",
        "applicationVersion": "6.4-rust",
        "compressedBytes": s.compressed_bytes,
        "schemaFingerprint": s.schema_fingerprint,
        "rulesFingerprint": s.rules_fingerprint,
        "simulated": true
    })
}

pub(super) fn pop_to_json(p: &Population) -> Value {
    json!({
        "sourceKey": p.source_key,
        "siteId": p.site_id,
        "siteLabel": p.site_label,
        "unit": p.unit,
        "unitLabel": if p.unit == "people" { "Personnes" } else { "Postes" },
        "count": p.count,
        "fromDate": p.from_date,
        "untilDate": p.until_date,
        "reference": p.reference
    })
}

fn pop_from_json(v: &Value) -> Local<Population> {
    let obj = v.as_object().ok_or(BAD)?;
    let str_field = |k: &str| -> Local<String> {
        obj.get(k)
            .and_then(Value::as_str)
            .map(|s| s.trim().to_owned())
            .ok_or(BAD)
    };
    let count =
        u32::try_from(obj.get("count").and_then(Value::as_u64).ok_or(BAD)?).map_err(|_| BAD)?;
    let reference = match obj.get("reference") {
        None | Some(Value::Null) => String::new(),
        Some(Value::String(s)) => s.clone(),
        _ => return Err(BAD),
    };
    Ok(Population {
        source_key: str_field("sourceKey")?,
        site_id: str_field("siteId")?,
        site_label: str_field("siteLabel")?,
        unit: str_field("unit")?,
        from_date: str_field("fromDate")?,
        until_date: str_field("untilDate")?,
        count,
        reference,
        unit_label: None,
    })
}

fn diff_snapshots(before: &Snapshot, after: &Snapshot) -> DiffResult {
    let before_headers: BTreeSet<&str> = before.headers.iter().map(String::as_str).collect();
    let after_headers: BTreeSet<&str> = after.headers.iter().map(String::as_str).collect();
    let added_columns: Vec<String> = after_headers
        .difference(&before_headers)
        .map(|s| (*s).to_owned())
        .collect();
    let removed_columns: Vec<String> = before_headers
        .difference(&after_headers)
        .map(|s| (*s).to_owned())
        .collect();
    let column_changes: Vec<String> = removed_columns
        .iter()
        .map(|c| format!("« {c} » manquante · filtres et requêtes sur ce champ à vérifier."))
        .collect();

    let compatible = before.source_key == after.source_key;
    let mut warnings = Vec::new();
    if !compatible {
        warnings.push(
            "Les deux relevés appartiennent à des contextes différents ; comparaison métier suspendue."
                .into(),
        );
    }

    let old_idx: BTreeMap<&str, usize> = before
        .rows
        .iter()
        .enumerate()
        .map(|(i, r)| (r[0].as_str(), i))
        .collect();
    let new_idx: BTreeMap<&str, usize> = after
        .rows
        .iter()
        .enumerate()
        .map(|(i, r)| (r[0].as_str(), i))
        .collect();

    let mut changes = Vec::new();
    let mut truncated = false;
    let mut push_change = |c: ChangeRow| {
        if changes.len() < MAX_CHANGES {
            changes.push(c);
        } else {
            truncated = true;
        }
    };

    let active = |code: u8| matches!(code, 1..=4);
    let mut added = 0usize;
    let mut absent = 0usize;
    let mut changed = 0usize;
    let mut unchanged = 0usize;
    let mut resolutions_observed = 0usize;
    let mut reopenings_observed = 0usize;
    let mut reassignments_observed = 0usize;

    let (
        mut s_before,
        mut s_entered,
        mut s_resolved,
        mut s_reopened,
        mut s_left,
        mut s_after,
        mut s_unknown,
    ) = (0i64, 0i64, 0i64, 0i64, 0i64, 0i64, 0i64);

    let tracked: &[(usize, &str)] = &[
        (1, "Titre"),
        (2, "Statut"),
        (5, "Priorité"),
        (7, "Attribué à - Technicien"),
        (8, "Catégorie"),
        (14, "Attribué à - Groupe de techniciens"),
        (19, "Lieu"),
        (21, "Échéance"),
        (22, "Solution"),
    ];

    for (i, row) in after.rows.iter().enumerate() {
        let code = status(&row[2]);
        s_after += i64::from(active(code));
        s_unknown += i64::from(code == 0);
        let Some(&j) = old_idx.get(row[0].as_str()) else {
            added += 1;
            s_entered += i64::from(active(code));
            push_change(ChangeRow {
                kind: "Apparu",
                ticket_id: row[0].clone(),
                field: "Présence".into(),
                before: "Absent du relevé précédent".into(),
                after: "Présent".into(),
                previous_row: None,
                current_row: Some(i),
            });
            continue;
        };
        let prior = &before.rows[j];
        let prev_code = status(&prior[2]);
        if active(prev_code) && code >= 5 {
            resolutions_observed += 1;
            s_resolved += 1;
        } else if prev_code >= 5 && active(code) {
            reopenings_observed += 1;
            s_reopened += 1;
        }
        if prior[7] != row[7] || prior[14] != row[14] {
            reassignments_observed += 1;
        }
        let mut row_changed = false;
        for &(col, label) in tracked {
            if col < prior.len() && col < row.len() && prior[col] != row[col] {
                row_changed = true;
                push_change(ChangeRow {
                    kind: "Modifié",
                    ticket_id: row[0].clone(),
                    field: label.into(),
                    before: prior[col].clone(),
                    after: row[col].clone(),
                    previous_row: Some(j),
                    current_row: Some(i),
                });
            }
        }
        if row_changed {
            changed += 1;
        } else {
            unchanged += 1;
        }
    }

    for (j, row) in before.rows.iter().enumerate() {
        let code = status(&row[2]);
        s_before += i64::from(active(code));
        s_unknown += i64::from(code == 0);
        if !new_idx.contains_key(row[0].as_str()) {
            absent += 1;
            s_left += i64::from(active(code));
            push_change(ChangeRow {
                kind: ABSENT_KIND,
                ticket_id: row[0].clone(),
                field: "Présence".into(),
                before: "Présent".into(),
                after: "Statut inconnu hors du relevé".into(),
                previous_row: Some(j),
                current_row: None,
            });
        }
    }

    let unexplained = s_after - (s_before + s_entered - s_resolved + s_reopened - s_left);
    let active_stock = (compatible && s_unknown < (before.rows.len() + after.rows.len()) as i64)
        .then(|| {
            json!({
                "before": s_before,
                "entered": s_entered,
                "resolved": s_resolved,
                "reopened": s_reopened,
                "leftScope": s_left,
                "after": s_after,
                "unknown": s_unknown,
                "unexplained": unexplained
            })
        });
    let summary = format!(
        "{added} apparus · {absent} absents du relevé · {changed} modifiés · {unchanged} inchangés"
    );

    DiffResult {
        compatible,
        warnings,
        added_columns,
        removed_columns,
        column_changes,
        added,
        absent,
        changed,
        unchanged,
        resolutions_observed,
        reopenings_observed,
        reassignments_observed,
        truncated,
        summary,
        active_stock,
        changes,
    }
}

impl Demo {
    pub(super) fn history_source_key(&self) -> String {
        format!("demo:{}", self.instance)
    }

    fn demo_sites(&self) -> Vec<(String, String)> {
        let names: BTreeSet<&str> = self
            .table
            .rows()
            .iter()
            .map(|r| r[19].trim())
            .filter(|s| !s.is_empty())
            .collect();
        names
            .into_iter()
            .map(|name| (site_id(name), name.to_owned()))
            .collect()
    }

    pub(super) fn populations_mut(&mut self) -> &mut Inventory {
        self.historique
            .populations
            .get_or_insert_with(|| Inventory {
                version: 1,
                entries: Vec::new(),
            })
    }

    pub(in crate::ui::original) fn historique(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        match op {
            "history.list" => self.hist_list(a),
            "history.open" => {
                let snap = self
                    .historique
                    .snapshots
                    .iter()
                    .find(|x| a["id"] == x.id && x.source_key == self.history_source_key())
                    .ok_or("Archive introuvable.")?;
                if snap.headers != self.table.headers
                    || snap.rows.len() != self.table.rows().len()
                    || snap
                        .rows
                        .iter()
                        .zip(self.table.rows())
                        .any(|(x, y)| x.first() != y.first())
                {
                    return Err("Relevé incompatible avec cette simulation.");
                }
                let next = super::List::from_snapshot(snap.headers.clone(), snap.rows.clone())?;
                let result = json!({"revision":rev.checked_add(1).ok_or(BAD)?,"metadata":metadata_json(snap)});
                let current = std::mem::replace(&mut self.table, next);
                self.collector.live.get_or_insert(current);
                self.archive_id = Some(snap.id.clone());
                self.terrain.selection_reset();
                self.selection = None;
                self.configuration_draft = None;
                self.historique.comparison = None;
                self.historique.report = None;
                self.seed_people = super::technicians(&self.table);
                Ok(result)
            }
            "history.archive" => self.hist_archive(a, rev),
            "history.protect" => self.hist_protect(a),
            "history.compare" => self.hist_compare(a),
            "history.changes" => self.hist_changes(a),
            "history.absent.references" => self.hist_absent_references(a, rev),
            "history.analyze" => self.hist_analyze(a),
            "history.analysis.page" => self.hist_analysis_page(a),
            "history.analysis.rows" => self.hist_analysis_rows(a, rev),
            "history.ticket" => self.hist_ticket(a),
            "populations.list" => self.pop_list(a, rev),
            "populations.upsert" => self.pop_upsert(a, rev),
            "populations.delete" => self.pop_delete(a),
            _ => Err(BAD),
        }
    }

    pub(super) fn archive_rows(&self, a: &Value) -> Local<super::List> {
        let id = opt_text(a, "id", 96)?;
        let s = self
            .historique
            .snapshots
            .iter()
            .find(|s| s.id == id)
            .ok_or("Archive introuvable.")?;
        super::List::from_snapshot(s.headers.clone(), s.rows.clone())
    }
    pub(super) fn replace_inventory(&mut self, data: Inventory) {
        self.historique.populations = Some(data);
        self.historique.report = None;
    }
    pub(in crate::ui::original) fn inventory_data(&mut self) -> Local<(Vec<u8>, usize)> {
        let entries = self.populations_mut();
        let data = serde_json::to_vec_pretty(entries).map_err(|_| BAD)?;
        if data.len() > 4194304 {
            return Err("Le référentiel d’effectifs dépasse 4 Mio.");
        }
        Ok((data, entries.entries.len()))
    }
    fn hist_archive(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let source_key = self.history_source_key();
        let instant: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
        let captured_at = crate::schedule::local_time(instant.timestamp()).ok_or(BAD)?
            + Duration::nanoseconds(i64::from(instant.timestamp_subsec_nanos()));
        let rows: Vec<Vec<String>> = self.table.rows().to_vec();
        let mut encoder = flate2::write::GzEncoder::new(Vec::new(), flate2::Compression::fast());
        serde_json::to_writer(&mut encoder, &rows).map_err(|_| BAD)?;
        let compressed_bytes = encoder.finish().map_err(|_| BAD)?.len();
        let schema_fingerprint =
            crate::document::hash(serde_json::to_vec(&self.table.headers).map_err(|_| BAD)?);
        let rules_fingerprint = crate::document::hash(&source_key);
        let snap = Snapshot {
            id: team::guid()?,
            run_id: team::guid()?,
            captured_at,
            source_key,
            source_label: "Simulation · Démonstration · tickets fictifs".into(),
            headers: self.table.headers.clone(),
            rows,
            protected: false,
            compressed_bytes,
            schema_fingerprint,
            rules_fingerprint,
        };
        let meta = metadata_json(&snap);
        if self.historique.snapshots.len() >= MAX_SNAPSHOTS {
            let pos = self
                .historique
                .snapshots
                .iter()
                .position(|s| !s.protected)
                .ok_or(FULL_HISTORY)?;
            self.historique.snapshots.remove(pos);
        }
        self.historique.snapshots.push(snap);
        Ok(meta)
    }

    fn hist_list(&self, a: &Value) -> Local<Value> {
        let filter_key = opt_text(a, "sourceKey", 200)?;
        let offset = opt_usize(a, "offset", 0, 0, 1_000_000)?;
        let limit = opt_usize(a, "limit", 100, 1, 200)?;
        let mut ordered: Vec<&Snapshot> = self.historique.snapshots.iter().collect();
        ordered.sort_by_key(|s| std::cmp::Reverse(s.captured_at));

        let mut counts: BTreeMap<&str, (&str, usize)> = BTreeMap::new();
        for s in &ordered {
            counts
                .entry(s.source_key.as_str())
                .and_modify(|e| e.1 += 1)
                .or_insert((s.source_label.as_str(), 1));
        }
        let sources: Vec<Value> = counts
            .into_iter()
            .take(500)
            .map(|(k, (label, n))| json!({ "key": k, "label": format!("{label} · {n} relevés") }))
            .collect();

        let selected: Vec<&Snapshot> = ordered
            .into_iter()
            .filter(|s| filter_key.is_empty() || s.source_key == filter_key)
            .collect();
        let total = selected.len();
        let rows: Vec<Value> = selected
            .into_iter()
            .skip(offset)
            .take(limit)
            .map(metadata_json)
            .collect();

        Ok(json!({
            "total": total,
            "offset": offset,
            "limit": limit,
            "rows": rows,
            "sources": sources,
            "currentSourceKey": self.history_source_key(),
            "retention": {
                "enabled": true,
                "retentionDays": 90,
                "maximumSnapshots": MAX_SNAPSHOTS,
                "storageBudgetMb": 64,
                "restoreLastOnStartup": false
            }
        }))
    }

    fn hist_protect(&mut self, a: &Value) -> Local<Value> {
        let id = opt_text(a, "id", 96)?;
        let protect = req_bool(a, "protect")?;
        let snap = self
            .historique
            .snapshots
            .iter_mut()
            .find(|s| s.id == id)
            .ok_or(NOT_FOUND)?;
        snap.protected = protect;
        Ok(json!({ "saved": true }))
    }

    fn hist_compare(&mut self, a: &Value) -> Local<Value> {
        let before_id = opt_text(a, "beforeId", 96)?;
        let after_id = opt_text(a, "afterId", 96)?;
        if before_id.is_empty() || after_id.is_empty() || before_id == after_id {
            return Err(SAME_SNAP);
        }
        let before = self
            .historique
            .snapshots
            .iter()
            .find(|s| s.id == before_id)
            .ok_or(NOT_FOUND)?
            .clone();
        let after = self
            .historique
            .snapshots
            .iter()
            .find(|s| s.id == after_id)
            .ok_or(NOT_FOUND)?
            .clone();
        if before.captured_at >= after.captured_at {
            return Err(BAD_ORDER);
        }
        let diff = diff_snapshots(&before, &after);
        let cmp_id = team::guid()?;
        let count = diff.changes.len();
        self.historique.comparison = Some(ComparisonCache {
            id: cmp_id.clone(),
            source_key: before.source_key.clone(),
            compatible: diff.compatible,
            before_rows: before.rows.clone(),
            changes: diff.changes,
        });
        Ok(json!({
            "comparisonId": cmp_id,
            "compatible": diff.compatible,
            "warnings": diff.warnings,
            "addedColumns": diff.added_columns,
            "removedColumns": diff.removed_columns,
            "added": diff.added,
            "absent": diff.absent,
            "changed": diff.changed,
            "unchanged": diff.unchanged,
            "activeStock": diff.active_stock,
            "resolutionsObserved": diff.resolutions_observed,
            "reopeningsObserved": diff.reopenings_observed,
            "reassignmentsObserved": diff.reassignments_observed,
            "truncated": diff.truncated,
            "summary": diff.summary,
            "count": count,
            "columnChanges": diff.column_changes,
            "before": metadata_json(&before),
            "after": metadata_json(&after)
        }))
    }

    fn hist_changes(&self, a: &Value) -> Local<Value> {
        let cmp_id = opt_text(a, "comparisonId", 96)?;
        let cache = self
            .historique
            .comparison
            .as_ref()
            .filter(|c| c.id == cmp_id)
            .ok_or(EXPIRED_CMP)?;
        let kind = opt_text(a, "kind", 50)?;
        let term = opt_text(a, "search", 300)?.to_lowercase();
        let offset = opt_usize(a, "offset", 0, 0, 1_000_000)?;
        let limit = opt_usize(a, "limit", 100, 1, 200)?;

        let mut kinds = Vec::new();
        for c in &cache.changes {
            if !kinds.contains(&c.kind) {
                kinds.push(c.kind);
            }
        }
        let filtered: Vec<&ChangeRow> = cache
            .changes
            .iter()
            .filter(|c| {
                (kind.is_empty() || c.kind == kind)
                    && (term.is_empty()
                        || [
                            c.ticket_id.as_str(),
                            c.field.as_str(),
                            c.before.as_str(),
                            c.after.as_str(),
                            c.kind,
                        ]
                        .iter()
                        .any(|v| v.to_lowercase().contains(&term)))
            })
            .collect();
        let total = filtered.len();
        let rows: Vec<Value> = filtered
            .into_iter()
            .skip(offset)
            .take(limit)
            .map(|c| {
                json!({
                    "kind": c.kind,
                    "ticketId": c.ticket_id,
                    "field": c.field,
                    "before": clip(&c.before, 1000),
                    "after": clip(&c.after, 1000),
                    "previousRow": c.previous_row,
                    "currentRow": c.current_row
                })
            })
            .collect();
        Ok(json!({
            "total": total,
            "offset": offset,
            "limit": limit,
            "kinds": kinds,
            "rows": rows
        }))
    }

    fn hist_absent_references(&self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let cmp_id = opt_text(a, "comparisonId", 96)?;
        let cache = self
            .historique
            .comparison
            .as_ref()
            .filter(|c| c.id == cmp_id)
            .ok_or(EXPIRED_CMP)?;
        let source_key = self.history_source_key();
        if !cache.compatible || cache.source_key != source_key {
            return Err(
                "Chargez une recherche actuelle du même contexte confirmé pour préparer la vérification des absents.",
            );
        }
        let mut seen = BTreeSet::new();
        let mut rows = Vec::new();
        for c in &cache.changes {
            if c.kind == ABSENT_KIND
                && let Some(prev) = c.previous_row
                && seen.insert(prev)
            {
                rows.push(prev);
            }
        }
        let total = rows.len();
        let references: Vec<Value> = rows
            .into_iter()
            .take(1000)
            .filter_map(|r| cache.before_rows.get(r))
            .map(|row| {
                json!({
                    "id": row[0],
                    "url": format!("https://simulation.glpi-pilot.invalid/front/ticket.form.php?id={}", row[0])
                })
            })
            .collect();
        let label = format!(
            "Absents du relevé · {} références à vérifier séparément des archives",
            references.len()
        );
        Ok(json!({
            "revision": rev,
            "sourceKey": source_key,
            "references": references,
            "total": total,
            "truncated": total > 1000,
            "label": label
        }))
    }

    fn hist_analyze(&mut self, a: &Value) -> Local<Value> {
        let selected_id = opt_text(a, "snapshotId", 96)?;
        let count = opt_usize(a, "count", 30, 1, MAX_SNAPSHOTS)?;
        let cadence_hours = opt_usize(a, "cadenceHours", 24, 1, 720)?;

        let selected = self
            .historique
            .snapshots
            .iter()
            .find(|s| s.id == selected_id)
            .ok_or(NOT_FOUND)?
            .clone();
        let mut docs: Vec<Snapshot> = self
            .historique
            .snapshots
            .iter()
            .filter(|s| {
                s.source_key == selected.source_key && s.captured_at <= selected.captured_at
            })
            .cloned()
            .collect();
        docs.sort_by_key(|s| std::cmp::Reverse(s.captured_at));
        docs.truncate(count);
        docs.reverse();

        let total_rows: usize = docs.iter().map(|d| d.rows.len()).sum();
        if total_rows > MAX_ANALYSIS_ROWS {
            return Err(
                "La sélection dépasse 2 millions de lignes cumulées. Réduisez le nombre de relevés.",
            );
        }

        let mut movements = Vec::new();
        let mut transfer_map: BTreeMap<(&'static str, String, String), BTreeSet<String>> =
            BTreeMap::new();
        let mut intervals = Vec::new();
        let mut dur_map: BTreeMap<(String, String), (f64, usize)> = BTreeMap::new();
        let mut changes_by_day: BTreeMap<NaiveDate, usize> = BTreeMap::new();
        let mut obs_by_day: BTreeMap<NaiveDate, usize> = BTreeMap::new();
        for d in &docs {
            *obs_by_day.entry(d.captured_at.date()).or_default() += 1;
        }

        let mut comparable_pairs = 0usize;
        let mut broken_pairs = 0usize;
        for pair in docs.windows(2) {
            let (before, after) = (&pair[0], &pair[1]);
            let diff = diff_snapshots(before, after);
            if diff.compatible {
                comparable_pairs += 1;
            } else {
                broken_pairs += 1;
            }
            let balance = diff.added as i64 - diff.absent as i64;
            let hours = ((after.captured_at - before.captured_at)
                .num_seconds()
                .max(0) as f64)
                / 3600.0;
            *changes_by_day.entry(after.captured_at.date()).or_default() += diff.changes.len();
            movements.push(json!({
                "from": iso(before.captured_at),
                "to": iso(after.captured_at),
                "appeared": diff.added,
                "absent": diff.absent,
                "balance": balance,
                "resolved": diff.resolutions_observed,
                "reopened": diff.reopenings_observed,
                "changed": diff.changed,
                "comparable": diff.compatible,
                "note": if diff.compatible { "Observation directe entre deux relevés." } else { "Rupture de contexte." }
            }));
            for c in &diff.changes {
                if c.kind == "Modifié" && c.field == "Statut" {
                    intervals.push(json!({
                        "ticket": c.ticket_id,
                        "before": c.before,
                        "after": c.after,
                        "from": iso(before.captured_at),
                        "to": iso(after.captured_at),
                        "maximumHours": (hours * 10.0).round() / 10.0,
                        "note": "Transition constatée entre deux relevés ; borne minimale 0 h."
                    }));
                    let entry = dur_map
                        .entry((c.ticket_id.clone(), c.before.clone()))
                        .or_insert((0.0, 0));
                    entry.0 += hours;
                    entry.1 += 1;
                } else if c.kind == "Modifié"
                    && (c.field == "Attribué à - Technicien"
                        || c.field == "Attribué à - Groupe de techniciens")
                {
                    let dim = if c.field == "Attribué à - Technicien" {
                        "Techniciens"
                    } else {
                        "Groupes"
                    };
                    let b_lbl = if c.before.is_empty() {
                        "Non renseigné".to_owned()
                    } else {
                        c.before.clone()
                    };
                    let a_lbl = if c.after.is_empty() {
                        "Non renseigné".to_owned()
                    } else {
                        c.after.clone()
                    };
                    transfer_map
                        .entry((dim, b_lbl, a_lbl))
                        .or_default()
                        .insert(c.ticket_id.clone());
                }
            }
        }

        let mut transfers: Vec<TransferFlow> = transfer_map
            .into_iter()
            .map(|((dimension, before, after), tickets)| TransferFlow {
                dimension,
                before,
                after,
                tickets: tickets.into_iter().collect(),
            })
            .collect();
        transfers.sort_by(|a, b| {
            b.tickets
                .len()
                .cmp(&a.tickets.len())
                .then_with(|| a.before.cmp(&b.before))
        });

        let durations: Vec<Value> = dur_map
            .into_iter()
            .map(|((ticket, st), (max_h, count))| {
                json!({
                    "ticket": ticket,
                    "status": st,
                    "minimumHours": 0.0,
                    "maximumHours": (max_h * 10.0).round() / 10.0,
                    "intervals": count,
                    "assumption": "Durée encadrée par les dates de collecte ; pas de transition intermédiaire prouvée."
                })
            })
            .collect();

        let first_obs = docs.first().unwrap().captured_at;
        let last_obs = docs.last().unwrap().captured_at;
        let mut calendar = Vec::new();
        let mut day = first_obs.date();
        let mut covered_days = 0usize;
        let mut total_days = 0usize;
        while day <= last_obs.date() && total_days < 400 {
            total_days += 1;
            let obs = obs_by_day.get(&day).copied().unwrap_or(0);
            let chg = changes_by_day.get(&day).copied().unwrap_or(0);
            let gap = obs == 0;
            if !gap {
                covered_days += 1;
            }
            calendar.push(json!({
                "date": format!("{day}T00:00:00"),
                "observations": obs,
                "changesObserved": chg,
                "gap": gap,
                "note": if gap { "Aucune collecte ce jour" } else { "Collecte observée" }
            }));
            day += Duration::days(1);
        }
        let coverage_percent = if total_days == 0 {
            0.0
        } else {
            ((covered_days as f64 / total_days as f64) * 1000.0).round() / 10.0
        };

        let mut variations = Vec::new();
        if docs.len() >= 2 {
            let overall = diff_snapshots(docs.first().unwrap(), docs.last().unwrap());
            if let Some(stock) = overall.active_stock {
                let before_v = stock["before"].as_i64().unwrap_or(0);
                let after_v = stock["after"].as_i64().unwrap_or(0);
                let entered = stock["entered"].as_i64().unwrap_or(0);
                let left = stock["leftScope"].as_i64().unwrap_or(0);
                let internal = stock["reopened"].as_i64().unwrap_or(0)
                    - stock["resolved"].as_i64().unwrap_or(0);
                variations.push(json!({
                    "label": "Stock actif",
                    "before": before_v,
                    "after": after_v,
                    "enteredContributors": entered,
                    "leftContributors": left,
                    "changedContributors": internal,
                    "explainedDelta": entered - left + internal,
                    "note": "Variation observée entre le premier et le dernier relevé."
                }));
            }
        }

        let mut warnings = Vec::new();
        if docs.len() < 2 {
            warnings.push(
                "Une seule archive sélectionnée : aucune évolution entre relevés ne peut être calculée."
                    .into(),
            );
        }
        if docs.len() < 8 || (last_obs - first_obs).num_days() < 3 {
            warnings.push(format!(
                "Scénarios non calculables : au moins 8 relevés comparables couvrant 3 jours sont nécessaires (cadence attendue : {cadence_hours} h)."
            ));
        }

        let report_id = team::guid()?;
        let freshness_hours = ((self.opened - last_obs).num_seconds().max(0) as f64) / 3600.0;
        let scenarios: Vec<Value> = Vec::new();
        self.historique.report = Some(AnalysisCache {
            id: report_id.clone(),
            source_key: selected.source_key.clone(),
            movements,
            calendar,
            transfers,
            cohorts: Vec::new(),
            durations,
            intervals,
            variations,
            anomalies: Vec::new(),
            scenarios: scenarios.clone(),
        });

        Ok(json!({
            "reportId": report_id,
            "sourceKey": selected.source_key,
            "snapshotCount": docs.len(),
            "analysedAt": iso(self.opened),
            "firstObservation": iso(first_obs),
            "lastObservation": iso(last_obs),
            "freshnessHours": (freshness_hours * 10.0).round() / 10.0,
            "comparablePairs": comparable_pairs,
            "brokenPairs": broken_pairs,
            "coveragePercent": coverage_percent,
            "warnings": warnings,
            "scenarios": scenarios,
            "sections": [
                "movements", "calendar", "transfers", "cohorts", "durations",
                "intervals", "variations", "anomalies", "scenarios"
            ]
        }))
    }

    fn hist_analysis_page(&self, a: &Value) -> Local<Value> {
        let report_id = opt_text(a, "reportId", 96)?;
        let report = self
            .historique
            .report
            .as_ref()
            .filter(|r| r.id == report_id)
            .ok_or(EXPIRED_REPORT)?;
        let section = opt_text(a, "section", 40)?;
        let section = if section.is_empty() {
            "movements"
        } else {
            section
        };
        let offset = opt_usize(a, "offset", 0, 0, 1_000_000)?;
        let limit = opt_usize(a, "limit", 100, 1, 200)?;

        let all: Vec<Value> = match section {
            "movements" => report.movements.clone(),
            "calendar" => report.calendar.clone(),
            "transfers" => report
                .transfers
                .iter()
                .enumerate()
                .map(|(index, t)| {
                    json!({
                        "index": index,
                        "dimension": t.dimension,
                        "before": t.before,
                        "after": t.after,
                        "count": t.tickets.len(),
                        "tickets": t.tickets.iter().take(100).cloned().collect::<Vec<_>>(),
                        "totalTickets": t.tickets.len()
                    })
                })
                .collect(),
            "cohorts" => report.cohorts.clone(),
            "durations" => report.durations.clone(),
            "intervals" => report.intervals.clone(),
            "variations" => report.variations.clone(),
            "anomalies" => report.anomalies.clone(),
            "scenarios" => report.scenarios.clone(),
            _ => return Err("Analyse inconnue."),
        };
        let total = all.len();
        let rows: Vec<Value> = all.into_iter().skip(offset).take(limit).collect();
        Ok(json!({ "total": total, "offset": offset, "limit": limit, "rows": rows }))
    }

    fn hist_analysis_rows(&self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let report_id = opt_text(a, "reportId", 96)?;
        let report = self
            .historique
            .report
            .as_ref()
            .filter(|r| r.id == report_id)
            .ok_or(EXPIRED_REPORT)?;
        if report.source_key != self.history_source_key() {
            return Err(
                "Chargez un relevé du même contexte pour retrouver les contributeurs présents.",
            );
        }
        let idx = opt_usize(a, "transferIndex", usize::MAX, 0, usize::MAX - 1)
            .map_err(|_| "Flux absent.")?;
        let flow = report.transfers.get(idx).ok_or("Flux absent.")?;
        let wanted: BTreeSet<&str> = flow.tickets.iter().map(String::as_str).collect();
        let offset = opt_usize(a, "offset", 0, 0, 1_000_000)?;
        let limit = opt_usize(a, "limit", 100, 1, 200)?;

        let matched: Vec<usize> = self
            .table
            .rows()
            .iter()
            .enumerate()
            .filter(|(_, r)| normalize_id(&r[0]).is_some_and(|id| wanted.contains(id.as_str())))
            .map(|(i, _)| i)
            .collect();
        let total = matched.len();
        let rows: Vec<Value> = matched
            .into_iter()
            .skip(offset)
            .take(limit)
            .map(|i| {
                let r = &self.table.rows()[i];
                json!({
                    "rowIndex": i,
                    "id": r[0],
                    "title": r[1],
                    "status": r[2],
                    "assignee": r[7],
                    "cells": r
                })
            })
            .collect();
        Ok(json!({
            "revision": rev,
            "total": total,
            "offset": offset,
            "limit": limit,
            "headers": self.table.headers,
            "rows": rows
        }))
    }

    fn hist_ticket(&self, a: &Value) -> Local<Value> {
        let source_key = opt_text(a, "sourceKey", 200)?;
        let raw_id = opt_text(a, "ticketId", 64)?;
        let wanted = normalize_id(raw_id).ok_or("Identifiant de ticket invalide.")?;
        let limit = opt_usize(a, "limit", 500, 1, 500)?;

        let mut ordered: Vec<&Snapshot> = self
            .historique
            .snapshots
            .iter()
            .filter(|s| source_key.is_empty() || s.source_key == source_key)
            .collect();
        ordered.sort_by_key(|s| std::cmp::Reverse(s.captured_at));

        let mut out = Vec::new();
        for snap in ordered {
            if let Some(row) = snap.rows.iter().find(|r| r[0] == wanted) {
                out.push(json!({
                    "snapshotId": snap.id,
                    "capturedAt": iso(snap.captured_at),
                    "ticketId": row[0],
                    "status": row[2],
                    "assignee": row[7],
                    "comparable": true
                }));
                if out.len() == limit {
                    break;
                }
            }
        }
        Ok(Value::Array(out))
    }

    fn pop_list(&mut self, a: &Value, rev: u64) -> Local<Value> {
        let source_key = self.history_source_key();
        let req_key = opt_text(a, "sourceKey", 200)?;
        let filter_key = if req_key.is_empty() {
            source_key.as_str()
        } else {
            req_key
        };
        let offset = opt_usize(a, "offset", 0, 0, 1_000_000)?;
        let limit = opt_usize(a, "limit", 100, 1, 200)?;
        let sites: Vec<Value> = self
            .demo_sites()
            .into_iter()
            .map(|(id, name)| json!({ "id": id, "name": name, "cityId": "" }))
            .collect();
        let all: Vec<Value> = self
            .populations_mut()
            .entries
            .iter()
            .filter(|e| filter_key.is_empty() || e.source_key == filter_key)
            .map(pop_to_json)
            .collect();
        let total = all.len();
        let rows: Vec<Value> = all.into_iter().skip(offset).take(limit).collect();
        Ok(json!({
            "revision": rev,
            "sourceKey": source_key,
            "total": total,
            "offset": offset,
            "limit": limit,
            "rows": rows,
            "sites": sites,
            "canEdit": true,
            "blockedReason": "",
            "simulation": true,
            "sourceDate": self.opened.date().to_string(),
            "historical": false,
            "note": "Effectifs d’essai conservés uniquement dans cette simulation. Les archives déjà enregistrées gardent leurs références d’origine."
        }))
    }

    fn pop_upsert(&mut self, a: &Value, rev: u64) -> Local<Value> {
        check_revision(a, rev)?;
        let source_key = self.history_source_key();
        let entry = pop_from_json(a.get("entry").ok_or(BAD)?)?;
        let known_sites = self.demo_sites();
        if entry.source_key != source_key || !known_sites.iter().any(|(id, _)| *id == entry.site_id)
        {
            return Err(POP_SCOPE);
        }
        let previous = match a.get("previous") {
            None | Some(Value::Null) => None,
            Some(v) => Some(pop_from_json(v)?),
        };
        let mut next = self.populations_mut().clone();
        if let Some(prev) = previous {
            let pos = next
                .entries
                .iter()
                .position(|e| e.key() == prev.key())
                .ok_or(POP_CHANGED)?;
            if next.entries[pos] != prev {
                return Err(POP_CHANGED);
            }
            next.entries.remove(pos);
        }
        next.entries.push(entry);
        next.validate(&source_key)?;
        self.historique.populations = Some(next);
        Ok(json!({ "saved": true }))
    }

    fn pop_delete(&mut self, a: &Value) -> Local<Value> {
        let source_key = self.history_source_key();
        let entry = pop_from_json(a.get("entry").ok_or(BAD)?)?;
        let mut next = self.populations_mut().clone();
        let pos = next
            .entries
            .iter()
            .position(|e| e.key() == entry.key())
            .ok_or(POP_CHANGED)?;
        if next.entries[pos] != entry {
            return Err(POP_CHANGED);
        }
        next.entries.remove(pos);
        next.validate(&source_key)?;
        self.historique.populations = Some(next);
        Ok(json!({ "deleted": true }))
    }
}

#[cfg(test)]
mod tests {
    use super::super::time;
    use super::*;

    #[test]
    fn opening_a_snapshot_keeps_the_live_view_and_rejects_bad_ids() {
        let mut d = demo();
        let p = d
            .historique("history.archive", &json!({"revision":7}), 7)
            .unwrap();
        let original = d.table.rows()[0][1].clone();
        let mut rows = d.table.rows().to_vec();
        rows[0][1] = "Nouvelle version".into();
        d.table = super::super::List::from_snapshot(d.table.headers.clone(), rows).unwrap();
        assert!(
            d.historique("history.open", &json!({"id":"absent"}), 7)
                .is_err()
        );
        let opened = d
            .historique("history.open", &json!({"id":p["id"]}), 7)
            .unwrap();
        assert_eq!(opened["revision"], 8);
        assert_eq!(d.table.rows()[0][1], original);
        d.recent_collection();
        assert_eq!(d.table.rows()[0][1], "Nouvelle version");
        assert!(d.archive_id.is_none());
    }
    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 08:00").unwrap()).unwrap()
    }

    #[test]
    fn archive_protect_compare_changes_and_ticket_history() {
        let mut d = demo();
        assert_eq!(
            d.historique("history.archive", &json!({ "revision": 6 }), 7)
                .unwrap_err(),
            STALE_REV
        );
        let first = d
            .historique("history.archive", &json!({ "revision": 7 }), 7)
            .unwrap();
        let id1 = first["id"].as_str().unwrap().to_owned();
        assert_eq!(first["rows"], 60);
        assert_eq!(first["protected"], false);

        d.historique("history.protect", &json!({ "id": id1, "protect": true }), 7)
            .unwrap();
        // Simulate a real table mutation between two archives.
        let mut rows = d.table.rows().to_vec();
        rows[0][2] = "Résolu".into();
        rows[0][7] = "Nora Exemple".into();
        let mut second_snap = d.historique.snapshots[0].clone();
        second_snap.id = team::guid().unwrap();
        second_snap.captured_at += Duration::hours(2);
        second_snap.rows = rows;
        second_snap.protected = false;
        let id2 = second_snap.id.clone();
        d.historique.snapshots.push(second_snap);

        assert_eq!(
            d.historique(
                "history.compare",
                &json!({ "beforeId": id2, "afterId": id1 }),
                7
            )
            .unwrap_err(),
            BAD_ORDER
        );
        let cmp = d
            .historique(
                "history.compare",
                &json!({ "beforeId": id1, "afterId": id2 }),
                7,
            )
            .unwrap();
        assert_eq!(cmp["compatible"], true);
        assert_eq!(cmp["changed"], 1);
        assert_eq!(cmp["resolutionsObserved"], 1);
        assert_eq!(cmp["reassignmentsObserved"], 1);
        let cmp_id = cmp["comparisonId"].as_str().unwrap();

        let chg = d
            .historique(
                "history.changes",
                &json!({ "comparisonId": cmp_id, "kind": "Modifié" }),
                7,
            )
            .unwrap();
        assert!(chg["total"].as_u64().unwrap() >= 2);
        assert_eq!(
            d.historique("history.changes", &json!({ "comparisonId": "old" }), 7)
                .unwrap_err(),
            EXPIRED_CMP
        );

        let ticket_hist = d
            .historique(
                "history.ticket",
                &json!({ "sourceKey": first["sourceKey"], "ticketId": "1" }),
                7,
            )
            .unwrap();
        assert_eq!(ticket_hist.as_array().unwrap().len(), 2);
        assert_eq!(ticket_hist[0]["status"], "Résolu");
    }

    #[test]
    fn analyze_and_transfer_rows_work_and_reject_stale_revision() {
        let mut d = demo();
        let a = d
            .historique("history.archive", &json!({ "revision": 7 }), 7)
            .unwrap();
        let mut next = d.historique.snapshots[0].clone();
        next.id = team::guid().unwrap();
        next.captured_at += Duration::hours(4);
        next.rows[0][7] = "Nora Exemple".into();
        let id2 = next.id.clone();
        d.historique.snapshots.push(next);

        let report = d
            .historique(
                "history.analyze",
                &json!({ "snapshotId": id2, "count": 10, "cadenceHours": 24 }),
                7,
            )
            .unwrap();
        assert_eq!(report["snapshotCount"], 2);
        assert_eq!(report["comparablePairs"], 1);
        let report_id = report["reportId"].as_str().unwrap();

        let transfers = d
            .historique(
                "history.analysis.page",
                &json!({ "reportId": report_id, "section": "transfers" }),
                7,
            )
            .unwrap();
        assert_eq!(transfers["total"], 1);
        assert_eq!(
            d.historique(
                "history.analysis.rows",
                &json!({ "reportId": report_id, "revision": 6, "transferIndex": 0 }),
                7
            )
            .unwrap_err(),
            STALE_REV
        );
        let contributors = d
            .historique(
                "history.analysis.rows",
                &json!({ "reportId": report_id, "revision": 7, "transferIndex": 0 }),
                7,
            )
            .unwrap();
        assert_eq!(contributors["total"], 1);
        assert_eq!(contributors["rows"][0]["id"], "1");
        assert_eq!(a["rows"], 60);
    }

    #[test]
    fn populations_validate_overlaps_scope_revision_and_delete() {
        let mut d = demo();
        let list = d.historique("populations.list", &json!({}), 7).unwrap();
        assert_eq!(list["canEdit"], true);
        let source_key = list["sourceKey"].as_str().unwrap().to_owned();
        let site_id_val = list["sites"][0]["id"].as_str().unwrap().to_owned();
        let site_name = list["sites"][0]["name"].as_str().unwrap().to_owned();

        let entry = json!({
            "sourceKey": source_key,
            "siteId": site_id_val,
            "siteLabel": site_name,
            "unit": "people",
            "count": 120,
            "fromDate": "2024-01-01",
            "untilDate": "2024-06-30",
            "reference": "Inventaire fictif"
        });
        assert_eq!(
            d.historique(
                "populations.upsert",
                &json!({ "revision": 6, "entry": entry }),
                7
            )
            .unwrap_err(),
            STALE_REV
        );
        d.historique(
            "populations.upsert",
            &json!({ "revision": 7, "entry": entry }),
            7,
        )
        .unwrap();

        // Overlapping inclusive period must be rejected by Inventory::validate.
        let overlap = json!({
            "sourceKey": source_key,
            "siteId": site_id_val,
            "siteLabel": site_name,
            "unit": "people",
            "count": 130,
            "fromDate": "2024-06-30",
            "untilDate": "2024-12-31",
            "reference": ""
        });
        assert!(
            d.historique(
                "populations.upsert",
                &json!({ "revision": 7, "entry": overlap }),
                7
            )
            .is_err()
        );

        let updated = json!({
            "sourceKey": source_key,
            "siteId": site_id_val,
            "siteLabel": site_name,
            "unit": "people",
            "count": 140,
            "fromDate": "2024-01-01",
            "untilDate": "2024-06-30",
            "reference": "Mis à jour"
        });
        d.historique(
            "populations.upsert",
            &json!({ "revision": 7, "entry": updated, "previous": entry }),
            7,
        )
        .unwrap();
        assert_eq!(
            d.historique("populations.delete", &json!({ "entry": entry }), 7)
                .unwrap_err(),
            POP_CHANGED
        );
        d.historique("populations.delete", &json!({ "entry": updated }), 7)
            .unwrap();
        assert_eq!(
            d.historique("populations.list", &json!({}), 7).unwrap()["total"],
            0
        );
    }

    #[test]
    fn protected_capacity_limit_blocks_overflow() {
        let mut d = demo();
        for _ in 0..MAX_SNAPSHOTS {
            let meta = d
                .historique("history.archive", &json!({ "revision": 7 }), 7)
                .unwrap();
            d.historique(
                "history.protect",
                &json!({ "id": meta["id"], "protect": true }),
                7,
            )
            .unwrap();
        }
        assert_eq!(
            d.historique("history.archive", &json!({ "revision": 7 }), 7)
                .unwrap_err(),
            FULL_HISTORY
        );
    }
}
