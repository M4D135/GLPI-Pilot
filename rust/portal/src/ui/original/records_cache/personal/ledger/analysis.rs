use super::*;
use chrono::{Duration, NaiveDate};
use comparison::Grid;
mod playback;
mod variations;
use glpi_pilot::ticket::normalize_id;
use std::collections::{BTreeMap, HashMap, HashSet, VecDeque};

const MAX_SNAPSHOTS: usize = 120;
const MAX_ROWS: u64 = 2_000_000;
const MAX_INTERVALS: usize = 100_000;
const MAX_CALENDAR_DAYS: usize = 3660;

#[derive(Clone)]
struct Report {
    source_key: String,
    snapshot_count: usize,
    analysed_at: DateTime<FixedOffset>,
    first_observation: Option<DateTime<FixedOffset>>,
    last_observation: Option<DateTime<FixedOffset>>,
    freshness_hours: f64,
    comparable_pairs: usize,
    broken_pairs: usize,
    coverage_percent: f64,
    warnings: Vec<String>,
    movements: Vec<Value>,
    transfers: Vec<Value>,
    cohorts: Vec<Value>,
    status_intervals: Vec<Value>,
    status_durations: Vec<Value>,
    calendar: Vec<Value>,
    variations: Vec<Value>,
    scenarios: Vec<Value>,
    anomalies: Vec<Value>,
}

#[derive(Default)]
pub(in crate::ui::original::records_cache::personal) struct Session {
    report: Option<(String, Report)>,
}

impl Session {
    pub(in crate::ui::original::records_cache::personal) fn request(
        &mut self,
        book: &Book<'_>,
        work: &Work<'_>,
        session: &Value,
        op: &str,
        a: &Value,
        callbacks: (impl FnOnce() -> Local<String>, impl Fn(Value) -> Local<()>),
    ) -> Local<Value> {
        if work.role == Role::User {
            return Err(DENIED);
        }
        match op {
            "history.analyze" => self.analyze(book, work, a, callbacks),
            "history.analysis.page" => self.analysis_page(a),
            "history.analysis.rows" => self.analysis_rows(work, session, a),
            _ => Err(BAD),
        }
    }

    fn analyze(
        &mut self,
        book: &Book<'_>,
        work: &Work<'_>,
        a: &Value,
        callbacks: (impl FnOnce() -> Local<String>, impl Fn(Value) -> Local<()>),
    ) -> Local<Value> {
        let (generate, notify) = callbacks;
        let selected_id = field(a, "snapshotId", 96, "Champ texte invalide : snapshotId")?;
        let count = integer(a, "count", 30, 1, Some(MAX_SNAPSHOTS as i64))? as usize;
        let cadence_hours = integer(a, "cadenceHours", 24, 1, Some(720))?;
        let selected = book
            .list()
            .find(|m| m["id"] == selected_id)
            .cloned()
            .ok_or("Archive introuvable.")?;
        let source_key = selected["sourceKey"]
            .as_str()
            .filter(|s| !s.is_empty())
            .ok_or("Le contexte de cette archive n’est pas confirmé.")?
            .to_owned();
        let selected_at = instant(&selected["capturedAt"]).ok_or(BROKEN)?;
        let mut metas = Vec::new();
        for meta in book.list() {
            if metas.len() >= count {
                break;
            }
            if meta["sourceKey"].as_str() != Some(source_key.as_str()) {
                continue;
            }
            let at = instant(&meta["capturedAt"]).ok_or(BROKEN)?;
            if at <= selected_at {
                metas.push(meta.clone());
            }
        }
        metas.sort_by(|x, y| instant(&x["capturedAt"]).cmp(&instant(&y["capturedAt"])));
        let mut total_rows: u64 = 0;
        for meta in &metas {
            total_rows += meta["rows"].as_u64().ok_or(BROKEN)?;
            if total_rows > MAX_ROWS {
                return Err(
                    "La sélection dépasse 2 millions de lignes cumulées. Réduisez le nombre de relevés.",
                );
            }
        }
        let mut docs = Vec::with_capacity(metas.len());
        let mut bytes = 0_usize;
        for meta in &metas {
            let item = Doc::load(book, meta)?;
            bytes = bytes.saturating_add(item.memory());
            if bytes > 256 * 1024 * 1024 {
                return Err(TOO_LARGE);
            }
            docs.push(item);
            notify(json!({"operation":"history","done":docs.len(),"total":metas.len()}))?;
        }
        let replay = (a["replay"] == true).then(|| playback::observe(&docs, cadence_hours));
        let report = analyze_documents(work, docs, cadence_hours, work.now)?;
        let id = generate()?;
        let freshness = if report.freshness_hours.is_finite() {
            json!(report.freshness_hours)
        } else {
            Value::Null
        };
        let mut value = json!({
            "reportId": id,
            "sourceKey": report.source_key,
            "snapshotCount": report.snapshot_count,
            "analysedAt": report.analysed_at.to_rfc3339(),
            "firstObservation": stamp_or_null(report.first_observation),
            "lastObservation": stamp_or_null(report.last_observation),
            "freshnessHours": freshness,
            "comparablePairs": report.comparable_pairs,
            "brokenPairs": report.broken_pairs,
            "coveragePercent": report.coverage_percent,
            "warnings": report.warnings,
            "scenarios": report.scenarios,
            "sections": ["movements", "calendar", "transfers", "cohorts", "durations", "intervals", "variations", "anomalies", "scenarios"]
        });
        if let Some(data) = replay {
            value["replay"] = data;
        }
        self.report = Some((id, report));
        Ok(value)
    }

    fn analysis_page(&self, a: &Value) -> Local<Value> {
        let report_id = field(a, "reportId", 96, "Champ texte invalide : reportId")?;
        let (_, report) = self
            .report
            .as_ref()
            .filter(|(id, _)| *id == report_id)
            .ok_or("Analyse expirée. Relancez-la.")?;
        let raw_kind = field(a, "section", 40, "Champ texte invalide : section")?;
        let kind = if raw_kind.is_empty() {
            "movements"
        } else {
            raw_kind
        };
        let offset = size(a, "offset", 0, 0, i32::MAX as u64)? as usize;
        let limit = size(a, "limit", 100, 1, 200)? as usize;
        let section = match kind {
            "movements" => &report.movements,
            "calendar" => &report.calendar,
            "transfers" => &report.transfers,
            "cohorts" => &report.cohorts,
            "durations" => &report.status_durations,
            "intervals" => &report.status_intervals,
            "variations" => &report.variations,
            "anomalies" => &report.anomalies,
            "scenarios" => &report.scenarios,
            _ => return Err("Analyse inconnue."),
        };
        let total = section.len();
        let rows: Vec<Value>=section.iter().enumerate().skip(offset).take(limit).map(|(index,t)|{
            if kind!="transfers" {return t.clone()}
            let ids=t["tickets"].as_array().map(Vec::as_slice).unwrap_or_default();
            json!({"index":index,"dimension":t["dimension"],"before":t["before"],"after":t["after"],
                "count":t["count"],"tickets":&ids[..ids.len().min(100)],"totalTickets":ids.len()})
        }).collect();
        Ok(json!({"total": total, "offset": offset, "limit": limit, "rows": rows}))
    }

    fn analysis_rows(&self, work: &Work<'_>, session: &Value, a: &Value) -> Local<Value> {
        if a["revision"] != work.revision {
            return Err("Le relevé a changé. Rechargez la vue avant de poursuivre.");
        }
        let report_id = field(a, "reportId", 96, "Champ texte invalide : reportId")?;
        let (_, report) = self
            .report
            .as_ref()
            .filter(|(id, _)| *id == report_id)
            .ok_or("Analyse expirée.")?;
        let file = work.file.ok_or(BROKEN)?;
        let key = session["archive"]
            .as_str()
            .map(str::to_owned)
            .or_else(|| enrichment::source_key(session));
        if key.as_deref() != Some(&report.source_key) {
            return Err(
                "Chargez un relevé du même contexte pour retrouver les contributeurs présents.",
            );
        }
        let index = integer(a, "transferIndex", -1, -1, None)?;
        if index < 0 || index as usize >= report.transfers.len() {
            return Err("Flux absent.");
        }
        let wanted: HashSet<String> = report.transfers[index as usize]["tickets"]
            .as_array()
            .map(|arr| {
                arr.iter()
                    .filter_map(|v| v.as_str().map(str::to_owned))
                    .collect()
            })
            .unwrap_or_default();
        let headers = &file.table.headers;
        let cols = file.mapping.indices(headers);
        let column = *cols.get("id").ok_or("Colonne d’identifiant absente.")?;
        let rows = file.table.rows();
        let mut filtered: Vec<usize> = Vec::new();
        for (row_idx, row) in rows.iter().enumerate() {
            if let Some(id) = normalize_id(row.get(column).map_or("", String::as_str))
                && wanted.contains(&id)
            {
                filtered.push(row_idx);
            }
        }
        size(a, "offset", 0, 0, i32::MAX as u64)?;
        size(a, "limit", 50, 1, 100)?;
        if let Some(col) = a.get("columnOffset")
            && col.as_u64().is_none_or(|v| v > 16384)
        {
            return Err("Valeur numérique hors limites : columnOffset");
        }
        demo::tableaux::analytics_page(&file.table, &filtered, a, work.revision)
    }
}

struct Doc {
    grid: Grid,
    at: DateTime<FixedOffset>,
    day: NaiveDate,
    counters: Value,
}
impl std::ops::Deref for Doc {
    type Target = Grid;
    fn deref(&self) -> &Grid {
        &self.grid
    }
}
impl Doc {
    fn load(book: &Book<'_>, meta: &Value) -> Local<Self> {
        let grid = Grid::fetch(book, meta["id"].as_str().ok_or(BROKEN)?)?;
        let at = instant(&meta["capturedAt"]).ok_or(BROKEN)?;
        let day = crate::schedule::local_time(at.timestamp())
            .ok_or(BROKEN)?
            .date();
        Ok(Self {
            grid,
            at,
            day,
            counters: Value::Null,
        })
    }
    fn memory(&self) -> usize {
        self.data
            .rows
            .iter()
            .chain(std::iter::once(&self.data.headers))
            .map(|row| {
                std::mem::size_of_val(row)
                    + row.capacity() * std::mem::size_of::<String>()
                    + row.iter().map(String::capacity).sum::<usize>()
            })
            .sum()
    }
    fn cell(&self, row: usize, col: usize) -> &str {
        self.data
            .rows
            .get(row)
            .and_then(|r| r.get(col))
            .map_or("", String::as_str)
    }

    fn status(&self, row: usize) -> u8 {
        self.cols.get("status").map_or(0, |&c| {
            crate::signals::status(self.map.normalize("status", self.cell(row, c)))
        })
    }

    fn id_rows(&self) -> Vec<(String, usize)> {
        let Some(&col) = self.cols.get("id") else {
            return Vec::new();
        };
        let mut seen: HashSet<String> = HashSet::new();
        let mut rows = Vec::new();
        for (i, row) in self.data.rows.iter().enumerate() {
            if let Some(id) = normalize_id(row.get(col).map_or("", String::as_str))
                && !id.is_empty()
                && seen.insert(id.clone())
            {
                rows.push((id, i));
            }
        }
        rows
    }
}

struct TransferEntry {
    dimension: &'static str,
    before: String,
    after: String,
    ids: HashSet<String>,
}

struct IntervalRec {
    ticket: String,
    before: String,
    after: String,
    from: String,
    to: String,
    maximum_hours: f64,
    same: bool,
}

struct DurationGroup {
    ticket: String,
    status: String,
    minimum_hours: f64,
    maximum_hours: f64,
    intervals: usize,
}

fn analyze_documents(
    work: &Work<'_>,
    mut docs: Vec<Doc>,
    cadence_hours: i64,
    now: DateTime<FixedOffset>,
) -> Local<Report> {
    if !(1..=720).contains(&cadence_hours) {
        return Err("Valeur numérique hors limites : cadenceHours");
    }
    if docs.len() > MAX_SNAPSHOTS
        || docs.iter().map(|d| d.data.rows.len() as u64).sum::<u64>() > MAX_ROWS
    {
        return Err(
            "L’analyse accepte au maximum 120 relevés et 2 millions de lignes cumulées. Réduisez la période.",
        );
    }
    let mut distinct_keys: HashSet<&str> = HashSet::new();
    for doc in &docs {
        distinct_keys.insert(doc.meta["sourceKey"].as_str().unwrap_or(""));
    }
    if distinct_keys.len() > 1 {
        return Err(
            "Une analyse historique doit porter sur une seule recherche et un seul contexte GLPI.",
        );
    }
    let mut report = Report {
        source_key: docs
            .last()
            .and_then(|d| d.meta["sourceKey"].as_str())
            .unwrap_or_default()
            .to_owned(),
        snapshot_count: docs.len(),
        analysed_at: now,
        first_observation: docs.first().map(|d| d.at),
        last_observation: docs.last().map(|d| d.at),
        freshness_hours: match docs.last() {
            Some(last) => (now - last.at).num_milliseconds().max(0) as f64 / 3_600_000.0,
            None => f64::NAN,
        },
        comparable_pairs: 0,
        broken_pairs: 0,
        coverage_percent: 0.0,
        warnings: Vec::new(),
        movements: Vec::new(),
        transfers: Vec::new(),
        cohorts: Vec::new(),
        status_intervals: Vec::new(),
        status_durations: Vec::new(),
        calendar: Vec::new(),
        variations: Vec::new(),
        scenarios: Vec::new(),
        anomalies: Vec::new(),
    };
    if docs.is_empty() {
        return Ok(report);
    }
    if report.freshness_hours > cadence_hours as f64 * 1.5 {
        report.warnings.push(format!(
            "Dernière observation de cette sélection âgée de {} h ; cadence attendue {} h. Aucun état actuel n’est déduit des archives.",
            fmt_hours(report.freshness_hours),
            fmt_hours(cadence_hours as f64)
        ));
    }
    let mut changes_by_day: BTreeMap<NaiveDate, i64> = BTreeMap::new();
    let mut transfer_index: HashMap<(&'static str, String, String), usize> = HashMap::new();
    let mut transfer_entries: Vec<TransferEntry> = Vec::new();
    let mut intervals: Vec<IntervalRec> = Vec::new();
    let mut covered_hours = 0.0;
    for i in 1..docs.len() {
        let before = &docs[i - 1];
        let after = &docs[i];
        if !comparable(&before.meta, &after.meta)
            || !interval_within(before.at, after.at, cadence_hours)
        {
            report.broken_pairs += 1;
            report.movements.push(json!({"from": before.meta["capturedAt"].clone(), "to": after.meta["capturedAt"].clone(), "appeared": 0, "balance":0,"absent": 0, "resolved": 0, "reopened": 0, "changed": 0, "comparable": false, "note": "Intervalle interrompu : cadence, recherche, règles, colonnes, complétude ou identités incompatibles. Aucun mouvement déduit."}));
            continue;
        }
        let result = comparison::compare_pair(before, after);
        if result["compatible"] != true {
            report.broken_pairs += 1;
            continue;
        }
        report.comparable_pairs += 1;
        let added = result["added"].as_u64().ok_or(BROKEN)? as usize;
        let absent = result["absent"].as_u64().ok_or(BROKEN)? as usize;
        let resolved = result["resolutionsObserved"].as_u64().ok_or(BROKEN)? as usize;
        let reopened = result["reopeningsObserved"].as_u64().ok_or(BROKEN)? as usize;
        let changed = result["changed"].as_u64().ok_or(BROKEN)? as usize;
        report.movements.push(json!({"from": before.meta["capturedAt"].clone(), "to": after.meta["capturedAt"].clone(), "appeared": added, "balance":added as i64-absent as i64,"absent": absent, "resolved": resolved, "reopened": reopened, "changed": changed, "comparable": true, "note": "Apparitions et absences du périmètre ; résolutions et réouvertures observées parmi les identifiants présents aux deux dates."}));
        covered_hours += hours_between(before.at, after.at);
        *changes_by_day.entry(after.day).or_insert(0) += (added + absent + changed) as i64;
        let old_rows = before.id_rows();
        let new_rows = after.id_rows();
        let old_map: HashMap<&str, usize> = old_rows
            .iter()
            .map(|(id, idx)| (id.as_str(), *idx))
            .collect();
        let dimensions: [(&'static str, Option<usize>, Option<usize>); 2] = [
            (
                "Techniciens",
                before.cols.get("assignee").copied(),
                after.cols.get("assignee").copied(),
            ),
            (
                "Groupes",
                before.cols.get("group").copied(),
                after.cols.get("group").copied(),
            ),
        ];
        for (id, row) in &new_rows {
            let Some(&old_row) = old_map.get(id.as_str()) else {
                continue;
            };
            for (dimension, a, b) in dimensions {
                let (Some(a), Some(b)) = (a, b) else {
                    continue;
                };
                let left = before.cell(old_row, a);
                let right = after.cell(*row, b);
                if left == right {
                    continue;
                }
                let key = (
                    dimension,
                    if left.is_empty() {
                        "Non renseigné".to_owned()
                    } else {
                        left.to_owned()
                    },
                    if right.is_empty() {
                        "Non renseigné".to_owned()
                    } else {
                        right.to_owned()
                    },
                );
                let pos = if let Some(&pos) = transfer_index.get(&key) {
                    pos
                } else {
                    let pos = transfer_entries.len();
                    transfer_entries.push(TransferEntry {
                        dimension,
                        before: key.1.clone(),
                        after: key.2.clone(),
                        ids: HashSet::new(),
                    });
                    transfer_index.insert(key, pos);
                    pos
                };
                transfer_entries[pos].ids.insert(id.clone());
            }
            let old_status = before
                .cols
                .get("status")
                .map_or("", |&c| before.cell(old_row, c));
            let new_status = after
                .cols
                .get("status")
                .map_or("", |&c| after.cell(*row, c));
            if !old_status.is_empty() && !new_status.is_empty() && intervals.len() < MAX_INTERVALS {
                intervals.push(IntervalRec {
                    ticket: id.clone(),
                    before: old_status.to_owned(),
                    after: new_status.to_owned(),
                    from: before.meta["capturedAt"]
                        .as_str()
                        .unwrap_or_default()
                        .to_owned(),
                    to: after.meta["capturedAt"]
                        .as_str()
                        .unwrap_or_default()
                        .to_owned(),
                    maximum_hours: hours_between(before.at, after.at),
                    same: old_status == new_status,
                });
            }
        }
    }
    transfer_entries.sort_by(|x, y| {
        y.ids
            .len()
            .cmp(&x.ids.len())
            .then_with(|| x.before.encode_utf16().cmp(y.before.encode_utf16()))
    });
    report.transfers = transfer_entries
        .into_iter()
        .map(|entry| {
            let mut tickets: Vec<String> = entry.ids.into_iter().collect();
            tickets.sort_unstable();
            json!({"dimension": entry.dimension, "before": entry.before, "after": entry.after, "count": tickets.len(), "tickets": tickets})
        })
        .collect();
    let Some(first) = docs.first() else {
        return Ok(report);
    };
    let Some(last) = docs.last() else {
        return Ok(report);
    };
    let mut day = first.day;
    let last_day = last.day;
    while day <= last_day && report.calendar.len() < MAX_CALENDAR_DAYS {
        let count = docs.iter().filter(|d| d.day == day).count();
        report.calendar.push(json!({"date": midnight(day), "observations": count, "changesObserved": changes_by_day.get(&day).copied().unwrap_or(0), "gap": count == 0, "note": if count == 0 { "Aucune collecte ce jour : activité inconnue." } else { "Évolutions constatées à la collecte, pas horodatage des événements GLPI." }}));
        let Some(next) = day.succ_opt() else { break };
        day = next;
    }
    let duration = hours_between(first.at, last.at);
    report.coverage_percent = if duration > 0.0 {
        100.0 * covered_hours / duration
    } else {
        0.0
    };
    let mut duration_index: HashMap<(String, String), usize> = HashMap::new();
    let mut duration_groups: Vec<DurationGroup> = Vec::new();
    for interval in &intervals {
        let mut statuses = vec![interval.before.clone()];
        if !same_ignore_case(&interval.before, &interval.after) {
            statuses.push(interval.after.clone());
        }
        for status in statuses {
            let key = (interval.ticket.clone(), status.clone());
            let pos = if let Some(&pos) = duration_index.get(&key) {
                pos
            } else {
                let pos = duration_groups.len();
                duration_groups.push(DurationGroup {
                    ticket: interval.ticket.clone(),
                    status,
                    minimum_hours: 0.0,
                    maximum_hours: 0.0,
                    intervals: 0,
                });
                duration_index.insert(key, pos);
                pos
            };
            if same_ignore_case(&interval.before, &interval.after) {
                duration_groups[pos].minimum_hours += interval.maximum_hours;
            }
            duration_groups[pos].maximum_hours += interval.maximum_hours;
            duration_groups[pos].intervals += 1;
        }
    }
    report.status_durations = duration_groups
        .into_iter()
        .map(|g| {
            json!({"ticket": g.ticket, "status": g.status, "minimumHours": g.minimum_hours, "maximumHours": g.maximum_hours, "intervals": g.intervals, "assumption": "Durée conditionnelle sur les seuls intervalles couverts, en supposant aucune transition cachée entre deux observations. Même statut : intervalle entier ; transition : [0 ; durée de l’intervalle] pour chacun des deux statuts. Sans cette hypothèse, la borne minimale reste 0 h."})
        })
        .collect();
    report.status_intervals = intervals
        .iter()
        .map(|iv| {
            json!({"ticket": iv.ticket, "before": iv.before, "after": iv.after, "from": iv.from, "to": iv.to, "maximumHours": iv.maximum_hours, "note": if iv.same { "Même statut aux deux observations ; des transitions intermédiaires restent possibles. Temps continu non prouvé, borne 0 à la durée de l’intervalle." } else { "Transition constatée dans cet intervalle, heure exacte inconnue. Temps dans chacun des statuts borné entre 0 et la durée de l’intervalle." }})
        })
        .collect();
    let interval_count = intervals.len();
    build_cohorts(&docs, cadence_hours, &mut report);
    variations::calculate(work, &mut docs, cadence_hours, &mut report)?;
    build_statistics(&docs, cadence_hours, &mut report);
    if report.broken_pairs > 0 {
        report.warnings.push(format!(
            "{} intervalle(s) sans comparabilité ou avec collecte manquante. Les courbes et calculs s’interrompent.",
            report.broken_pairs
        ));
    }
    if interval_count == MAX_INTERVALS {
        report.warnings.push("Détail des intervalles de statut limité aux 100000 premières lignes ; aucun total de durée complète n’est annoncé.".to_owned());
    }
    report.warnings.push("Les transferts comptent les identifiants distincts par couple d’affectations observées. Une affectation multiple reste un libellé entier, sans inventer un transfert individuel.".to_owned());
    Ok(report)
}

fn build_cohorts(docs: &[Doc], cadence_hours: i64, report: &mut Report) {
    let mut seen: HashSet<String> = HashSet::new();
    for (i, baseline) in docs.iter().enumerate() {
        if baseline.meta["state"] != "Comparable" {
            continue;
        }
        let cohort: Vec<String> = baseline
            .id_rows()
            .into_iter()
            .filter(|(id, _)| !seen.contains(id))
            .map(|(id, _)| id)
            .collect();
        seen.extend(cohort.iter().cloned());
        if cohort.is_empty() {
            continue;
        }
        for horizon in [1_i64, 7, 30] {
            let target = baseline.at.checked_add_signed(Duration::days(horizon));
            let index = docs
                .iter()
                .skip(i)
                .position(|d| {
                    target.is_some_and(|t| d.at >= t && d.at - t <= Duration::hours(cadence_hours))
                })
                .map(|pos| i + pos);
            let continuous = match index {
                Some(idx) => (i + 1..=idx).all(|j| {
                    comparable(&docs[j - 1].meta, &docs[j].meta)
                        && interval_within(docs[j - 1].at, docs[j].at, cadence_hours)
                }),
                None => false,
            };
            if !continuous {
                report.cohorts.push(json!({"date": midnight(baseline.day), "initial": cohort.len(), "horizonDays": horizon, "active": Value::Null, "resolvedOrClosed": Value::Null, "absent": Value::Null, "unknown": Value::Null, "observation": Value::Null, "note": "Horizon non couvert par une chaîne comparable ; aucune valeur imputée."}));
                continue;
            }
            let Some(idx) = index else {
                continue;
            };
            let observation = &docs[idx];
            let rows: HashMap<String, usize> = observation.id_rows().into_iter().collect();
            let (mut active, mut resolved, mut absent, mut unknown) = (0, 0, 0, 0);
            for id in &cohort {
                match rows.get(id) {
                    None => absent += 1,
                    Some(&row) => match observation.status(row) {
                        1..=4 => active += 1,
                        5 | 6 => resolved += 1,
                        _ => unknown += 1,
                    },
                }
            }
            report.cohorts.push(json!({"date": midnight(baseline.day), "initial": cohort.len(), "horizonDays": horizon, "active": active, "resolvedOrClosed": resolved, "absent": absent, "unknown": unknown, "observation": observation.meta["capturedAt"].clone(), "note": "Cohorte de première observation dans les archives sélectionnées, pas cohorte de création supposée. Les absents gardent un statut inconnu."}));
        }
    }
}

fn build_statistics(docs: &[Doc], cadence_hours: i64, report: &mut Report) {
    if docs.is_empty() {
        return;
    }
    let mut start = docs.len() - 1;
    while start > 0
        && comparable(&docs[start - 1].meta, &docs[start].meta)
        && interval_within(docs[start - 1].at, docs[start].at, cadence_hours)
    {
        start -= 1;
    }
    let continuous: Vec<&Doc> = docs[start..]
        .iter()
        .filter(|d| d.meta["state"] == "Comparable")
        .collect();
    for key in ["total", "active", "overdue", "high"] {
        let mut window: VecDeque<f64> = VecDeque::new();
        for sample in &continuous {
            let Some(value) = metric_value(&sample.counters, key) else {
                window.clear();
                continue;
            };
            if window.len() >= 7 {
                let mut reference: Vec<f64> = window.iter().copied().collect();
                reference.sort_by(|a, b| a.total_cmp(b));
                let median = quantile(&reference, 0.5);
                let mut deviations: Vec<f64> = window.iter().map(|v| (v - median).abs()).collect();
                deviations.sort_by(|a, b| a.total_cmp(b));
                let scale = 1.4826 * quantile(&deviations, 0.5);
                let unusual = if scale == 0.0 {
                    value != median
                } else {
                    (value - median).abs() > 3.0 * scale
                };
                report.anomalies.push(json!({"at": sample.meta["capturedAt"].clone(), "metric": key, "value": value, "referenceMedian": median, "robustDeviation": scale, "unusual": unusual, "note": format!("Référence : {} observations comparables précédentes, médiane et écart robuste 1,4826 × MAD ; seuil 3 écarts. Signal exploratoire, pas diagnostic causal.", reference.len())}));
            }
            window.push_back(value);
            if window.len() > 30 {
                window.pop_front();
            }
        }
    }
    let mut stock: Vec<&Doc> = continuous
        .iter()
        .rev()
        .take_while(|d| metric_value(&d.counters, "total").is_some())
        .take(60)
        .copied()
        .collect();
    stock.reverse();
    for horizon in [1_i64, 7, 30] {
        let span_days = stock.first().zip(stock.last()).map_or(0.0, |(f, l)| {
            (l.at - f.at).num_milliseconds() as f64 / 86_400_000.0
        });
        if stock.len() < 8 || span_days < 3.0 {
            report.scenarios.push(json!({"horizonDays": horizon, "central": Value::Null, "lower": Value::Null, "upper": Value::Null, "sample": stock.len(), "note": "Au moins 8 observations comparables continues couvrant 3 jours sont nécessaires."}));
            continue;
        }
        let x: Vec<f64> = stock
            .iter()
            .map(|d| (d.at - stock[0].at).num_milliseconds() as f64 / 86_400_000.0)
            .collect();
        let y: Vec<f64> = stock
            .iter()
            .map(|d| metric_value(&d.counters, "total").unwrap_or(0.0))
            .collect();
        let xm = x.iter().sum::<f64>() / x.len() as f64;
        let ym = y.iter().sum::<f64>() / y.len() as f64;
        let sxx = x.iter().map(|v| (v - xm) * (v - xm)).sum::<f64>();
        let slope = x
            .iter()
            .enumerate()
            .map(|(i, v)| (v - xm) * (y[i] - ym))
            .sum::<f64>()
            / sxx;
        let residual = (x
            .iter()
            .enumerate()
            .map(|(i, v)| (y[i] - (ym + slope * (v - xm))).powi(2))
            .sum::<f64>()
            / (stock.len() - 2) as f64)
            .sqrt();
        let target = *x.last().unwrap_or(&0.0) + horizon as f64;
        let projected = ym + slope * (target - xm);
        let band = student95(stock.len() as i64 - 2)
            * residual
            * (1.0 + 1.0 / stock.len() as f64 + (target - xm).powi(2) / sxx).sqrt();
        report.scenarios.push(json!({"horizonDays": horizon, "central": projected.max(0.0), "lower": (projected - band).max(0.0), "upper": (projected + band).max(0.0), "sample": stock.len(), "note": "Scénario linéaire si la tendance se prolonge ; bande prédictive du modèle linéaire à 95 % (Student) sous hypothèses de résidus indépendants et de variance stable. Aucun changement d’organisation ni saisonnalité modélisé."}));
    }
}

fn comparable(a: &Value, b: &Value) -> bool {
    let (Some(before_at), Some(after_at)) = (instant(&a["capturedAt"]), instant(&b["capturedAt"]))
    else {
        return false;
    };
    before_at < after_at
        && a["sourceKey"].as_str().is_some_and(|s| !s.is_empty())
        && a["sourceKey"] == b["sourceKey"]
        && a["complete"] == true
        && b["complete"] == true
        && a["searchVerified"] == true
        && b["searchVerified"] == true
        && a["scopeVerified"] == true
        && b["scopeVerified"] == true
        && a["identityReliable"] == true
        && b["identityReliable"] == true
        && a["schemaFingerprint"] == b["schemaFingerprint"]
        && a["rulesFingerprint"] == b["rulesFingerprint"]
}

fn interval_within(a: DateTime<FixedOffset>, b: DateTime<FixedOffset>, cadence_hours: i64) -> bool {
    b - a <= Duration::milliseconds(cadence_hours.saturating_mul(5_400_000))
}

fn hours_between(a: DateTime<FixedOffset>, b: DateTime<FixedOffset>) -> f64 {
    (b - a).num_milliseconds() as f64 / 3_600_000.0
}

fn fmt_hours(value: f64) -> String {
    let rounded = (value * 10.0).round() / 10.0;
    if rounded.fract() == 0.0 {
        format!("{}", rounded as i64)
    } else {
        format!("{rounded:.1}")
    }
}

fn metric_value(meta: &Value, key: &str) -> Option<f64> {
    meta.get(key)?.as_f64().filter(|n| n.is_finite())
}

fn quantile(sorted: &[f64], q: f64) -> f64 {
    let rank = (sorted.len() - 1) as f64 * q;
    let floor = rank.floor() as usize;
    let ceil = rank.ceil() as usize;
    sorted[floor] + (sorted[ceil] - sorted[floor]) * (rank - floor as f64)
}

fn student95(freedom: i64) -> f64 {
    const VALUES: [f64; 30] = [
        12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228, 2.201, 2.179, 2.160,
        2.145, 2.131, 2.120, 2.110, 2.101, 2.093, 2.086, 2.080, 2.074, 2.069, 2.064, 2.060, 2.056,
        2.052, 2.048, 2.045, 2.042,
    ];
    if freedom <= 30 {
        VALUES[freedom.max(1) as usize - 1]
    } else if freedom <= 40 {
        2.042
    } else if freedom <= 60 {
        2.021
    } else {
        2.0
    }
}

fn integer(a: &Value, k: &str, default: i64, min: i64, max: Option<i64>) -> Local<i64> {
    match a.get(k) {
        None => Ok(default),
        Some(v) => v
            .as_i64()
            .filter(|n| *n >= min && max.is_none_or(|mx| *n <= mx))
            .ok_or(match k {
                "count" => "Valeur numérique hors limites : count",
                "cadenceHours" => "Valeur numérique hors limites : cadenceHours",
                "transferIndex" => "Valeur numérique hors limites : transferIndex",
                _ => "Valeur numérique hors limites : limit",
            }),
    }
}

fn stamp_or_null(at: Option<DateTime<FixedOffset>>) -> Value {
    match at {
        Some(v) => json!(v.to_rfc3339()),
        None => Value::Null,
    }
}

fn same_ignore_case(a: &str, b: &str) -> bool {
    a.to_lowercase() == b.to_lowercase()
}

#[cfg(test)]
mod tests;

fn midnight(day: NaiveDate) -> Value {
    let wall = day.and_time(chrono::NaiveTime::MIN);
    let Some(offset) = crate::schedule::fixed(wall)
        .ok()
        .flatten()
        .and_then(|utc| i32::try_from(wall.and_utc().timestamp() - utc).ok())
        .and_then(FixedOffset::east_opt)
    else {
        return Value::Null;
    };
    stamp_or_null(wall.and_local_timezone(offset).single())
}
