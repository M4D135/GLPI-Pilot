//! In-memory simulation wiring for `automation.*`, `alerts.rules` and `alerts.evaluate`.
//! Evaluates alert rules and safe in-memory recipe steps on Demo's 60 seeded rows.
//! No timers, no background threads, no disk exports, and no external actions.
use super::{BAD, Demo, Local, classify, team};
use chrono::{Datelike, Duration, NaiveDateTime, NaiveTime};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::collections::{BTreeMap, BTreeSet};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "automation.get",
    "automation.save",
    "automation.recipe",
    "automation.tick",
    "alerts.rules",
    "alerts.evaluate",
    "alerts.acknowledge",
    "alerts.snooze",
    "alerts.resolve",
];

const ERR_TIMES_MAX: &str = "Choisissez au maximum 24 horaires par jour.";
const ERR_TIMES_FMT: &str = "Les horaires fixes utilisent HH:mm, séparés par des points-virgules.";
const ERR_DAYS_FMT: &str = "Jours : 1 = lundi à 7 = dimanche, séparés par des virgules.";
const ERR_DAYS_EMPTY: &str = "Choisissez au moins un jour de lancement.";
const ERR_RECIPE_HEAD: &str = "La recette commence par une seule extraction sans condition ; elle comporte au maximum 20 étapes.";
const ERR_RECIPE_STEP: &str = "Une étape ou condition de recette n’est pas reconnue.";
const ERR_RULES_MAX: &str = "Conservez au maximum 50 règles d’alerte.";
const ERR_RULE_INVALID: &str =
    "Une règle d’alerte possède un nom, une mesure, un seuil ou un échantillon invalide.";
const ERR_RULE_RECOVERY: &str = "Choisissez entre 1 et 20 relevés. Le seuil de retour doit être strictement du côté normal du seuil de déclenchement.";
const ERR_RULE_DUP_ID: &str = "Les identifiants d’alertes doivent être uniques.";

const STEP_KINDS: &[&str] = &[
    "extract", "quality", "enrich", "archive", "csv", "xlsx", "alerts",
];
const STEP_CONDITIONS: &[&str] = &["always", "complete", "incomplete"];

#[derive(Default)]
pub(super) struct State {
    settings: AutomationSettings,
    next: Option<String>,
    health: Vec<HealthEntry>,
    rules: Vec<AlertRule>,
    incidents: Vec<AlertIncident>,
    observations: Vec<AlertObservation>,
    eval_seq: u64,
}

#[derive(Clone)]
struct RecipeStep {
    kind: String,
    condition: String,
    minimum_rows: u32,
    enabled: bool,
}

#[derive(Clone)]
struct AutomationSettings {
    collect_on_startup: bool,
    scheduled_extraction: bool,
    fixed_times: String,
    week_days: String,
    interval_minutes: u32,
    run_campaign: bool,
    use_recipe: bool,
    resume_after_reconnect: bool,
    quiet_hours: bool,
    quiet_start_hour: u32,
    quiet_end_hour: u32,
    freshness_hours: u32,
    failure_alert_threshold: u32,
    automatic_pagination_fallback: bool,
    steps: Vec<RecipeStep>,
}

impl Default for AutomationSettings {
    fn default() -> Self {
        Self {
            collect_on_startup: false,
            scheduled_extraction: false,
            fixed_times: String::new(),
            week_days: "1,2,3,4,5".to_owned(),
            interval_minutes: 60,
            run_campaign: false,
            use_recipe: false,
            resume_after_reconnect: true,
            quiet_hours: false,
            quiet_start_hour: 20,
            quiet_end_hour: 7,
            freshness_hours: 24,
            failure_alert_threshold: 3,
            automatic_pagination_fallback: true,
            steps: vec![
                RecipeStep {
                    kind: "extract".to_owned(),
                    condition: "always".to_owned(),
                    minimum_rows: 0,
                    enabled: true,
                },
                RecipeStep {
                    kind: "quality".to_owned(),
                    condition: "always".to_owned(),
                    minimum_rows: 0,
                    enabled: true,
                },
                RecipeStep {
                    kind: "alerts".to_owned(),
                    condition: "always".to_owned(),
                    minimum_rows: 0,
                    enabled: true,
                },
            ],
        }
    }
}

#[derive(Clone)]
struct HealthEntry {
    source_id: String,
    name: String,
    last_success: Option<String>,
    last_attempt: Option<String>,
    consecutive_failures: u32,
    last_error: String,
}

#[derive(Clone)]
struct AlertRule {
    id: String,
    name: String,
    enabled: bool,
    metric_key: String,
    operator: String,
    evaluation_mode: String,
    threshold: f64,
    recovery_threshold: Option<f64>,
    consecutive_samples: u32,
    minimum_sample: u32,
    require_complete: bool,
}

#[derive(Clone)]
struct LifecycleEvent {
    at: String,
    action: String,
    reason: String,
}

#[derive(Clone)]
struct AlertIncident {
    id: String,
    rule_id: String,
    rule_fingerprint: String,
    name: String,
    source_key: String,
    source_label: String,
    run_id: String,
    first_observed: String,
    last_observed: String,
    active: bool,
    acknowledged: bool,
    snoozed_until: Option<String>,
    value: Option<f64>,
    unit: String,
    detail: String,
    evaluation: String,
    occurrences: u32,
    contributor_ids: Vec<String>,
    new_contributor_ids: Vec<String>,
    new_contributor_count: Option<usize>,
    history: Vec<LifecycleEvent>,
}

#[derive(Clone)]
struct AlertObservation {
    rule_id: String,
    fingerprint: String,
    value: f64,
    trigger_streak: u32,
}

fn opt_bool(v: &Value, key: &str, default: bool) -> Local<bool> {
    match v.get(key) {
        None | Some(Value::Null) => Ok(default),
        Some(Value::Bool(b)) => Ok(*b),
        _ => Err(BAD),
    }
}

fn opt_u32(v: &Value, key: &str, default: u32, min: u32, max: u32) -> Local<u32> {
    match v.get(key) {
        None | Some(Value::Null) => Ok(default),
        Some(n) => {
            let val = u32::try_from(n.as_u64().ok_or(BAD)?).map_err(|_| BAD)?;
            if (min..=max).contains(&val) {
                Ok(val)
            } else {
                Err(BAD)
            }
        }
    }
}

fn opt_str<'a>(v: &'a Value, key: &str, max_utf16: usize) -> Local<&'a str> {
    match v.get(key) {
        None | Some(Value::Null) => Ok(""),
        Some(Value::String(s)) if s.encode_utf16().count() <= max_utf16 && !s.contains('\0') => {
            Ok(s.trim())
        }
        _ => Err(BAD),
    }
}

fn parse_times(raw: &str) -> Local<Vec<NaiveTime>> {
    let parts: Vec<&str> = raw
        .split([',', ';', ' ', '\t'])
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .collect();
    if parts.len() > 24 {
        return Err(ERR_TIMES_MAX);
    }
    let mut times = BTreeSet::new();
    for p in parts {
        if p.len() != 5 {
            return Err(ERR_TIMES_FMT);
        }
        let t = NaiveTime::parse_from_str(p, "%H:%M").map_err(|_| ERR_TIMES_FMT)?;
        times.insert(t);
    }
    Ok(times.into_iter().collect())
}

fn parse_days(raw: &str) -> Local<BTreeSet<u32>> {
    let mut days = BTreeSet::new();
    for p in raw.split(',').map(str::trim).filter(|s| !s.is_empty()) {
        let d: u32 = p.parse().map_err(|_| ERR_DAYS_FMT)?;
        if !(1..=7).contains(&d) {
            return Err(ERR_DAYS_FMT);
        }
        days.insert(d);
    }
    if days.is_empty() {
        return Err(ERR_DAYS_EMPTY);
    }
    Ok(days)
}

fn validate_recipe(steps: &[RecipeStep]) -> Local<()> {
    if steps.len() > 20 {
        return Err(ERR_RECIPE_HEAD);
    }
    for s in steps {
        if !STEP_KINDS.contains(&s.kind.as_str())
            || !STEP_CONDITIONS.contains(&s.condition.as_str())
            || s.minimum_rows > 1_000_000
        {
            return Err(ERR_RECIPE_STEP);
        }
    }
    let active: Vec<&RecipeStep> = steps.iter().filter(|s| s.enabled).collect();
    let extract_count = active.iter().filter(|s| s.kind == "extract").count();
    if active.is_empty()
        || active[0].kind != "extract"
        || extract_count != 1
        || active[0].condition != "always"
        || active[0].minimum_rows != 0
    {
        return Err(ERR_RECIPE_HEAD);
    }
    Ok(())
}

fn compute_next(settings: &AutomationSettings, after: NaiveDateTime) -> Local<Option<String>> {
    if !settings.scheduled_extraction {
        return Ok(None);
    }
    let times = parse_times(&settings.fixed_times)?;
    if times.is_empty() {
        let dt = after + Duration::minutes(i64::from(settings.interval_minutes));
        return Ok(Some(dt.format("%Y-%m-%dT%H:%M:%S").to_string()));
    }
    let days = parse_days(&settings.week_days)?;
    let start_date = after.date();
    for offset in 0..=8 {
        let date = start_date + Duration::days(offset);
        let iso_day = date.weekday().number_from_monday();
        if !days.contains(&iso_day) {
            continue;
        }
        for &t in &times {
            let candidate = date.and_time(t);
            if candidate > after {
                return Ok(Some(candidate.format("%Y-%m-%dT%H:%M:%S").to_string()));
            }
        }
    }
    Ok(None)
}

fn settings_json(s: &AutomationSettings) -> Value {
    let steps: Vec<Value> = s
        .steps
        .iter()
        .map(|st| {
            json!({
                "kind": st.kind,
                "condition": st.condition,
                "minimumRows": st.minimum_rows,
                "enabled": st.enabled
            })
        })
        .collect();
    json!({
        "collectOnStartup": s.collect_on_startup,
        "scheduledExtraction": s.scheduled_extraction,
        "fixedTimes": s.fixed_times,
        "weekDays": s.week_days,
        "intervalMinutes": s.interval_minutes,
        "runCampaign": s.run_campaign,
        "useRecipe": s.use_recipe,
        "resumeAfterReconnect": s.resume_after_reconnect,
        "quietHours": s.quiet_hours,
        "quietStartHour": s.quiet_start_hour,
        "quietEndHour": s.quiet_end_hour,
        "freshnessHours": s.freshness_hours,
        "failureAlertThreshold": s.failure_alert_threshold,
        "automaticPaginationFallback": s.automatic_pagination_fallback,
        "steps": steps
    })
}

fn parse_settings(a: &Value, current: &AutomationSettings) -> Local<AutomationSettings> {
    if !a.is_object() {
        return Err(BAD);
    }
    let fixed_times = opt_str(a, "fixedTimes", 256)?;
    parse_times(fixed_times)?;
    let week_days_raw = opt_str(a, "weekDays", 32)?;
    let week_days = if week_days_raw.is_empty() {
        current.week_days.as_str()
    } else {
        week_days_raw
    };
    parse_days(week_days)?;

    let steps = if let Some(arr) = a.get("steps") {
        let list = arr.as_array().ok_or(ERR_RECIPE_STEP)?;
        let mut out = Vec::with_capacity(list.len());
        for item in list {
            let kind = opt_str(item, "kind", 32)?.to_owned();
            let condition = {
                let c = opt_str(item, "condition", 32)?;
                if c.is_empty() { "always" } else { c }.to_owned()
            };
            let minimum_rows = opt_u32(item, "minimumRows", 0, 0, 1_000_000)?;
            let enabled = opt_bool(item, "enabled", true)?;
            out.push(RecipeStep {
                kind,
                condition,
                minimum_rows,
                enabled,
            });
        }
        out
    } else {
        current.steps.clone()
    };
    validate_recipe(&steps)?;

    Ok(AutomationSettings {
        collect_on_startup: opt_bool(a, "collectOnStartup", current.collect_on_startup)?,
        scheduled_extraction: opt_bool(a, "scheduledExtraction", current.scheduled_extraction)?,
        fixed_times: fixed_times.to_owned(),
        week_days: week_days.to_owned(),
        interval_minutes: opt_u32(a, "intervalMinutes", current.interval_minutes, 5, 10080)?,
        run_campaign: opt_bool(a, "runCampaign", current.run_campaign)?,
        use_recipe: opt_bool(a, "useRecipe", current.use_recipe)?,
        resume_after_reconnect: opt_bool(
            a,
            "resumeAfterReconnect",
            current.resume_after_reconnect,
        )?,
        quiet_hours: opt_bool(a, "quietHours", current.quiet_hours)?,
        quiet_start_hour: opt_u32(a, "quietStartHour", current.quiet_start_hour, 0, 23)?,
        quiet_end_hour: opt_u32(a, "quietEndHour", current.quiet_end_hour, 0, 23)?,
        freshness_hours: opt_u32(a, "freshnessHours", current.freshness_hours, 1, 720)?,
        failure_alert_threshold: opt_u32(
            a,
            "failureAlertThreshold",
            current.failure_alert_threshold,
            1,
            20,
        )?,
        automatic_pagination_fallback: opt_bool(
            a,
            "automaticPaginationFallback",
            current.automatic_pagination_fallback,
        )?,
        steps,
    })
}

fn is_guid_n(s: &str) -> bool {
    s.len() == 32 && s.bytes().all(|b| b.is_ascii_hexdigit())
}

fn parse_rule(v: &Value) -> Local<AlertRule> {
    if !v.is_object() {
        return Err(ERR_RULE_INVALID);
    }
    let id = v.get("id").and_then(Value::as_str).unwrap_or("").trim();
    let name = v.get("name").and_then(Value::as_str).unwrap_or("").trim();
    let metric_key = v
        .get("metricKey")
        .and_then(Value::as_str)
        .unwrap_or("")
        .trim();
    let operator = v
        .get("operator")
        .and_then(Value::as_str)
        .unwrap_or("gt")
        .trim();
    let evaluation_mode = v
        .get("evaluationMode")
        .and_then(Value::as_str)
        .unwrap_or("value")
        .trim();
    let threshold = v
        .get("threshold")
        .and_then(Value::as_f64)
        .ok_or(ERR_RULE_INVALID)?;
    let minimum_sample = match v.get("minimumSample") {
        None | Some(Value::Null) => 1,
        Some(n) => {
            u32::try_from(n.as_u64().ok_or(ERR_RULE_INVALID)?).map_err(|_| ERR_RULE_INVALID)?
        }
    };

    if !is_guid_n(id)
        || name.is_empty()
        || name.encode_utf16().count() > 120
        || metric_key.is_empty()
        || metric_key.encode_utf16().count() > 120
        || !matches!(evaluation_mode, "value" | "delta" | "percent")
        || !matches!(operator, "gt" | "gte" | "lt" | "lte")
        || !threshold.is_finite()
        || threshold.abs() > 1e12
        || minimum_sample > 1_000_000
    {
        return Err(ERR_RULE_INVALID);
    }

    let consecutive_samples = match v.get("consecutiveSamples") {
        None | Some(Value::Null) => 1,
        Some(n) => {
            let c = u32::try_from(n.as_u64().ok_or(ERR_RULE_RECOVERY)?)
                .map_err(|_| ERR_RULE_RECOVERY)?;
            if !(1..=20).contains(&c) {
                return Err(ERR_RULE_RECOVERY);
            }
            c
        }
    };
    let recovery_threshold = match v.get("recoveryThreshold") {
        None | Some(Value::Null) => None,
        Some(Value::String(s)) if s.trim().is_empty() => None,
        Some(n) => {
            let rec = n.as_f64().ok_or(ERR_RULE_RECOVERY)?;
            let high = matches!(operator, "gt" | "gte");
            if !rec.is_finite()
                || rec.abs() > 1e12
                || (high && rec >= threshold)
                || (!high && rec <= threshold)
            {
                return Err(ERR_RULE_RECOVERY);
            }
            Some(rec)
        }
    };

    Ok(AlertRule {
        id: id.to_owned(),
        name: name.to_owned(),
        enabled: opt_bool(v, "enabled", true).map_err(|_| ERR_RULE_INVALID)?,
        metric_key: metric_key.to_owned(),
        operator: operator.to_owned(),
        evaluation_mode: evaluation_mode.to_owned(),
        threshold,
        recovery_threshold,
        consecutive_samples,
        minimum_sample,
        require_complete: opt_bool(v, "requireComplete", true).map_err(|_| ERR_RULE_INVALID)?,
    })
}

fn rule_fingerprint(r: &AlertRule) -> String {
    let payload = if r.recovery_threshold.is_none() && r.consecutive_samples == 1 {
        json!({
            "MetricKey": r.metric_key,
            "Operator": r.operator,
            "Threshold": r.threshold,
            "MinimumSample": r.minimum_sample,
            "RequireComplete": r.require_complete,
            "EvaluationMode": r.evaluation_mode
        })
    } else {
        json!({
            "MetricKey": r.metric_key,
            "Operator": r.operator,
            "Threshold": r.threshold,
            "MinimumSample": r.minimum_sample,
            "RequireComplete": r.require_complete,
            "EvaluationMode": r.evaluation_mode,
            "RecoveryThreshold": r.recovery_threshold,
            "ConsecutiveSamples": r.consecutive_samples
        })
    };
    let digest = Sha256::digest(payload.to_string().as_bytes());
    let mut hex = String::with_capacity(64);
    for b in digest {
        use std::fmt::Write as _;
        let _ = write!(&mut hex, "{b:02X}");
    }
    hex
}

fn rule_json(r: &AlertRule) -> Value {
    json!({
        "id": r.id,
        "name": r.name,
        "enabled": r.enabled,
        "metricKey": r.metric_key,
        "operator": r.operator,
        "evaluationMode": r.evaluation_mode,
        "threshold": r.threshold,
        "recoveryThreshold": r.recovery_threshold,
        "consecutiveSamples": r.consecutive_samples,
        "minimumSample": r.minimum_sample,
        "requireComplete": r.require_complete
    })
}

fn incident_json(i: &AlertIncident) -> Value {
    let state = if !i.active {
        i.evaluation.as_str()
    } else if i.evaluation == "Indéterminée" {
        "Indéterminée"
    } else if i.snoozed_until.is_some() {
        "Reportée"
    } else if i.acknowledged {
        "Prise en compte"
    } else {
        "À traiter"
    };
    let display_value = match i.value {
        Some(v) => format!("{v:.2} {}", i.unit).trim().to_owned(),
        None => "Indisponible".to_owned(),
    };
    let contributors_label = match i.new_contributor_count {
        Some(c) => format!("{c} nouveau(x)"),
        None => "Comparaison indisponible".to_owned(),
    };
    let history: Vec<Value> = i
        .history
        .iter()
        .map(|h| json!({ "at": h.at, "action": h.action, "reason": h.reason }))
        .collect();
    json!({
        "id": i.id,
        "ruleId": i.rule_id,
        "ruleFingerprint": i.rule_fingerprint,
        "name": i.name,
        "sourceKey": i.source_key,
        "sourceLabel": i.source_label,
        "runId": i.run_id,
        "firstObserved": i.first_observed,
        "lastObserved": i.last_observed,
        "active": i.active,
        "acknowledged": i.acknowledged,
        "snoozedUntil": i.snoozed_until,
        "value": i.value,
        "unit": i.unit,
        "detail": i.detail,
        "evaluation": i.evaluation,
        "occurrences": i.occurrences,
        "contributorIds": i.contributor_ids,
        "newContributorIds": i.new_contributor_ids,
        "newContributorCount": i.new_contributor_count,
        "contributorsLabel": contributors_label,
        "state": state,
        "displayValue": display_value,
        "history": history
    })
}

struct MetricSnapshot {
    label: &'static str,
    unit: &'static str,
    value: f64,
    sample: usize,
    rows: Vec<usize>,
}

impl Demo {
    pub(in crate::ui::original) fn automate(
        &mut self,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        match op {
            "automation.get" => Ok(self.automation_get()),
            "automation.save" => self.automation_save(a),
            "automation.recipe" => self.automation_recipe(rev),
            "automation.tick" => Ok(json!({
                "skipped": true,
                "reason": "simulation",
                "message": "Aucune minuterie ni action externe en simulation."
            })),
            "alerts.rules" => self.alerts_rules(a),
            "alerts.evaluate" => self.alerts_evaluate(),
            "alerts.get" => Ok(
                json!({"revision":rev,"notices":[],"health":[],"rules":self.automate.rules.iter().map(rule_json).collect::<Vec<_>>(),"incidents":self.automate.incidents.iter().map(incident_json).collect::<Vec<_>>()}),
            ),
            "alerts.measures" => Ok(Value::Array(
                self.compute_metrics()?
                    .into_iter()
                    .map(
                        |(key, m)| json!({"key":key,"label":m.label,"value":m.value,"unit":m.unit}),
                    )
                    .collect(),
            )),
            "alerts.rows" | "alerts.acknowledge" | "alerts.snooze" | "alerts.resolve" => {
                self.alert_action(op, a, rev)
            }
            _ => Err(BAD),
        }
    }

    fn automation_get(&self) -> Value {
        let st = &self.automate;
        let health: Vec<Value> = st
            .health
            .iter()
            .map(|h| {
                json!({
                    "sourceId": h.source_id,
                    "name": h.name,
                    "lastSuccess": h.last_success,
                    "lastAttempt": h.last_attempt,
                    "consecutiveFailures": h.consecutive_failures,
                    "lastError": h.last_error
                })
            })
            .collect();
        let services = vec![json!({
            "label": "Programmation locale",
            "state": "off",
            "detail": "Simulation hors connexion : aucune minuterie ni tâche externe active."
        })];
        json!({
            "settings": settings_json(&st.settings),
            "next": st.next,
            "suspended": false,
            "suspensionReason": "",
            "services": services,
            "health": health,
            "alerts": []
        })
    }

    fn automation_save(&mut self, a: &Value) -> Local<Value> {
        let next_settings = parse_settings(a, &self.automate.settings)?;
        let next_deadline = compute_next(&next_settings, self.opened)?;
        self.automate.settings = next_settings;
        self.automate.next = next_deadline;
        Ok(json!({
            "settings": settings_json(&self.automate.settings),
            "next": self.automate.next
        }))
    }

    fn automation_recipe(&mut self, rev: u64) -> Local<Value> {
        let steps = self.automate.settings.steps.clone();
        validate_recipe(&steps)?;
        let row_count = self.table.rows().len();
        let mut outputs = Vec::new();

        for step in &steps {
            let should_run = step.enabled
                && (step.kind == "extract"
                    || (row_count >= step.minimum_rows as usize
                        && matches!(step.condition.as_str(), "always" | "complete")));
            if !should_run {
                continue;
            }
            match step.kind.as_str() {
                "extract" => {
                    outputs.push(json!({
                        "step": "extract",
                        "rows": row_count,
                        "simulated": true
                    }));
                }
                "quality" => {
                    let q = super::super::super::lists::exercise_quality(&self.table, self.opened)?;
                    outputs.push(q);
                }
                "enrich" => {
                    let mut located = 0usize;
                    for r in self.table.rows() {
                        if !r[19].trim().is_empty() {
                            located += 1;
                        }
                    }
                    outputs.push(json!({
                        "step": "enrich",
                        "located": located,
                        "total": row_count,
                        "simulated": true
                    }));
                }
                "archive" | "csv" | "xlsx" => {
                    outputs.push(json!({
                        "step": step.kind,
                        "skipped": true,
                        "reason": "Aucune écriture disque ni archive externe dans cette simulation."
                    }));
                }
                "alerts" => {
                    let incidents = self.alerts_evaluate()?;
                    outputs.push(json!({
                        "step": "alerts",
                        "incidents": incidents.as_array().map_or(0, Vec::len)
                    }));
                }
                _ => return Err(ERR_RECIPE_STEP),
            }
        }

        let stamp = team::stamp();
        if let Some(entry) = self
            .automate
            .health
            .iter_mut()
            .find(|h| h.source_id == "simulation")
        {
            entry.last_attempt = Some(stamp.clone());
            entry.last_success = Some(stamp);
            entry.consecutive_failures = 0;
            entry.last_error.clear();
        } else {
            self.automate.health.push(HealthEntry {
                source_id: "simulation".to_owned(),
                name: "Relevé de simulation".to_owned(),
                last_success: Some(stamp.clone()),
                last_attempt: Some(stamp),
                consecutive_failures: 0,
                last_error: String::new(),
            });
        }

        Ok(json!({
            "session": self.describe(json!({ "revision": rev })),
            "outputs": outputs,
            "simulated": true
        }))
    }

    fn alert_action(&mut self, op: &str, a: &Value, rev: u64) -> Local<Value> {
        let id = a["id"]
            .as_str()
            .filter(|s| s.encode_utf16().count() <= 80)
            .ok_or(BAD)?;
        let incident = self
            .automate
            .incidents
            .iter_mut()
            .find(|i| i.id == id)
            .ok_or("Alerte introuvable.")?;
        let (action, reason) = match op {
            "alerts.rows" => {
                let contributors = incident.contributor_ids.iter().collect::<BTreeSet<_>>();
                let rows = self
                    .table
                    .rows()
                    .iter()
                    .enumerate()
                    .filter(|(_, r)| contributors.contains(&r[0]))
                    .map(|(i, _)| i)
                    .collect::<Vec<_>>();
                if rows.len() != contributors.len() {
                    return Err("Chargez le relevé associé à cette alerte.");
                }
                return Ok(
                    json!({"revision":rev,"rows":rows,"contributors":incident.contributor_ids,"added":incident.new_contributor_ids}),
                );
            }
            "alerts.acknowledge" => {
                incident.acknowledged = true;
                ("Prise en compte", "Action locale".to_owned())
            }
            "alerts.snooze" => {
                let minutes = a
                    .get("minutes")
                    .map_or(Some(60), Value::as_i64)
                    .filter(|m| (5..=10080).contains(m))
                    .ok_or(BAD)?;
                let now: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
                let until = (now + Duration::minutes(minutes)).to_rfc3339();
                incident.snoozed_until = Some(until.clone());
                ("Report", until)
            }
            "alerts.resolve" => {
                let reason = a["reason"]
                    .as_str()
                    .map(str::trim)
                    .filter(|s| (3..=1000).contains(&s.encode_utf16().count()))
                    .ok_or("Précisez un motif de résolution entre 3 et 1 000 caractères.")?;
                incident.active = false;
                incident.evaluation = "Résolue localement".into();
                ("Résolution manuelle", reason.to_owned())
            }
            _ => return Err(BAD),
        };
        incident.history.push(LifecycleEvent {
            at: team::stamp(),
            action: action.into(),
            reason,
        });
        if incident.history.len() > 500 {
            incident.history.remove(0);
        }
        Ok(json!({"saved":true}))
    }
    fn alerts_rules(&mut self, a: &Value) -> Local<Value> {
        let raw_rules = a
            .get("rules")
            .and_then(Value::as_array)
            .ok_or(ERR_RULE_INVALID)?;
        if raw_rules.len() > 50 {
            return Err(ERR_RULES_MAX);
        }
        let mut parsed = Vec::with_capacity(raw_rules.len());
        let mut ids = BTreeSet::new();
        for item in raw_rules {
            let rule = parse_rule(item)?;
            if !ids.insert(rule.id.clone()) {
                return Err(ERR_RULE_DUP_ID);
            }
            parsed.push(rule);
        }

        for inc in self.automate.incidents.iter_mut().filter(|i| i.active) {
            let matching = parsed.iter().find(|r| r.id == inc.rule_id);
            if matching.is_none_or(|r| !r.enabled || rule_fingerprint(r) != inc.rule_fingerprint) {
                inc.active = false;
                inc.evaluation = "Règle retirée ou modifiée".to_owned();
            }
        }
        self.automate.rules = parsed;
        Ok(Value::Array(
            self.automate.rules.iter().map(rule_json).collect(),
        ))
    }

    fn compute_metrics(&self) -> Local<BTreeMap<&'static str, MetricSnapshot>> {
        let total = self.table.rows().len();
        let mut buckets: [Vec<usize>; 8] = Default::default();
        for (i, r) in self.table.rows().iter().enumerate() {
            let [active, high, late, stale, old, pending] = classify(r, self.opened)?;
            if !active {
                buckets[7].push(i);
                continue;
            }
            buckets[0].push(i);
            if high {
                buckets[1].push(i);
            }
            if late {
                buckets[2].push(i);
            }
            if stale {
                buckets[3].push(i);
            }
            if old {
                buckets[4].push(i);
            }
            if pending {
                buckets[5].push(i);
            }
            if r[7].trim().is_empty() {
                buckets[6].push(i);
            }
        }
        let mut map = BTreeMap::new();
        let defs: [(&'static str, &'static str, Vec<usize>); 9] = [
            ("total", "Total des tickets", (0..total).collect()),
            ("active", "Tickets actifs", std::mem::take(&mut buckets[0])),
            (
                "high",
                "Priorités hautes actives",
                std::mem::take(&mut buckets[1]),
            ),
            (
                "overdue",
                "Échéance dépassée",
                std::mem::take(&mut buckets[2]),
            ),
            (
                "stale",
                "Sans modification ≥ 7 j",
                std::mem::take(&mut buckets[3]),
            ),
            (
                "old",
                "Ouverts depuis ≥ 30 j",
                std::mem::take(&mut buckets[4]),
            ),
            ("pending", "En attente", std::mem::take(&mut buckets[5])),
            (
                "unassigned",
                "Sans technicien",
                std::mem::take(&mut buckets[6]),
            ),
            (
                "resolved",
                "Résolus ou clos",
                std::mem::take(&mut buckets[7]),
            ),
        ];
        for (key, label, rows) in defs {
            map.insert(
                key,
                MetricSnapshot {
                    label,
                    unit: "tickets",
                    value: rows.len() as f64,
                    sample: total,
                    rows,
                },
            );
        }
        Ok(map)
    }

    fn alerts_evaluate(&mut self) -> Local<Value> {
        let metrics = self.compute_metrics()?;
        self.automate.eval_seq += 1;
        let run_id = format!("sim-run-{}", self.automate.eval_seq);
        let source_key = format!("simulation:{}", self.instance);
        let source_label = "simulation.glpi-pilot.invalid".to_owned();
        let stamp = team::stamp();
        let rules = self.automate.rules.clone();

        for rule in rules.iter().filter(|r| r.enabled) {
            let fp = rule_fingerprint(rule);
            let prev_idx = self.automate.incidents.iter().rposition(|i| {
                i.active
                    && i.source_key == source_key
                    && i.rule_id == rule.id
                    && i.rule_fingerprint == fp
            });
            let metric = metrics.get(rule.metric_key.as_str());
            let baseline_pos = self
                .automate
                .observations
                .iter()
                .rposition(|o| o.rule_id == rule.id && o.fingerprint == fp);
            let baseline_val = baseline_pos.map(|p| self.automate.observations[p].value);
            let baseline_streak =
                baseline_pos.map_or(0, |p| self.automate.observations[p].trigger_streak);

            let unavailable: Option<&'static str> = match metric {
                None => Some("Mesure indisponible : état précédent conservé."),
                Some(m) if m.sample < rule.minimum_sample as usize => {
                    Some("Échantillon inférieur au minimum : état précédent conservé.")
                }
                _ => None,
            };

            let measured = match (unavailable, metric) {
                (None, Some(m)) => match rule.evaluation_mode.as_str() {
                    "value" => Some(m.value),
                    "delta" => baseline_val.map(|b| m.value - b),
                    "percent" => baseline_val
                        .filter(|b| *b != 0.0)
                        .map(|b| 100.0 * (m.value - b) / b.abs()),
                    _ => None,
                },
                _ => None,
            };

            if unavailable.is_none()
                && let Some(m) = metric
            {
                self.automate.observations.push(AlertObservation {
                    rule_id: rule.id.clone(),
                    fingerprint: fp.clone(),
                    value: m.value,
                    trigger_streak: 0,
                });
            }

            let final_unavailable = unavailable.or_else(|| {
                measured
                    .filter(|v| v.is_finite())
                    .is_none()
                    .then_some("Variation indisponible : aucun relevé antérieur comparable, ou base de pourcentage nulle.")
            });

            if let Some(reason) = final_unavailable {
                if let Some(pos) = baseline_pos {
                    self.automate.observations[pos].trigger_streak = 0;
                }
                if let Some(idx) = prev_idx {
                    let inc = &mut self.automate.incidents[idx];
                    inc.evaluation = "Indéterminée".to_owned();
                    inc.detail = reason.to_owned();
                    inc.last_observed = stamp.clone();
                    inc.run_id = run_id.clone();
                }
                continue;
            }

            let evaluated = measured.unwrap_or(0.0);
            let m = metric.unwrap();
            let triggered = match rule.operator.as_str() {
                "gt" => evaluated > rule.threshold,
                "gte" => evaluated >= rule.threshold,
                "lt" => evaluated < rule.threshold,
                "lte" => evaluated <= rule.threshold,
                _ => false,
            };

            if triggered && prev_idx.is_none() {
                let streak = baseline_streak + 1;
                if let Some(last_obs) = self.automate.observations.last_mut() {
                    last_obs.trigger_streak = if streak < rule.consecutive_samples {
                        streak
                    } else {
                        0
                    };
                }
                if streak < rule.consecutive_samples {
                    continue;
                }
            }

            if !triggered {
                if let Some(idx) = prev_idx {
                    if let Some(recovery) = rule.recovery_threshold {
                        let still_held = match rule.operator.as_str() {
                            "gt" | "gte" => evaluated >= recovery,
                            _ => evaluated <= recovery,
                        };
                        if still_held {
                            let inc = &mut self.automate.incidents[idx];
                            inc.value = Some(evaluated);
                            inc.evaluation = "En attente de retour à la normale".to_owned();
                            inc.run_id = run_id.clone();
                            inc.last_observed = stamp.clone();
                            inc.detail = format!(
                                "Alerte maintenue jusqu’au passage strictement {} {recovery}.",
                                if matches!(rule.operator.as_str(), "gt" | "gte") {
                                    "sous"
                                } else {
                                    "au-dessus de"
                                }
                            );
                            continue;
                        }
                    }
                    let inc = &mut self.automate.incidents[idx];
                    inc.active = false;
                    inc.evaluation = "Retour sous le seuil".to_owned();
                    inc.value = Some(evaluated);
                    inc.last_observed = stamp.clone();
                    inc.run_id = run_id.clone();
                    inc.detail =
                        "Le dernier relevé exploitable ne satisfait plus la condition d’alerte."
                            .to_owned();
                    inc.history.push(LifecycleEvent {
                        at: stamp.clone(),
                        action: "Résolution automatique".to_owned(),
                        reason: "Le relevé exploitable ne satisfait plus la condition.".to_owned(),
                    });
                }
                continue;
            }

            let contributors: Vec<String> = m
                .rows
                .iter()
                .filter_map(|&row| self.table.rows().get(row).map(|r| r[0].clone()))
                .collect();
            let unit = if rule.evaluation_mode == "percent" {
                "% de variation"
            } else {
                m.unit
            };
            let detail = format!(
                "{} · {} · seuil {} {} · échantillon {}",
                m.label, rule.evaluation_mode, rule.operator, rule.threshold, m.sample
            );

            if let Some(idx) = prev_idx {
                let inc = &mut self.automate.incidents[idx];
                let old: BTreeSet<&str> = inc.contributor_ids.iter().map(String::as_str).collect();
                let added: Vec<String> = contributors
                    .iter()
                    .filter(|id| !old.contains(id.as_str()))
                    .cloned()
                    .collect();
                inc.occurrences += 1;
                inc.last_observed = stamp.clone();
                inc.run_id = run_id.clone();
                inc.evaluation = "Déclenchée".to_owned();
                inc.new_contributor_count = Some(added.len());
                inc.new_contributor_ids = added.into_iter().take(500).collect();
                inc.contributor_ids = contributors;
                inc.value = Some(evaluated);
                inc.unit = unit.to_owned();
                inc.detail = detail;
            } else {
                let inc_id = team::guid()?;
                let new_count = contributors.len();
                self.automate.incidents.push(AlertIncident {
                    id: inc_id,
                    rule_id: rule.id.clone(),
                    rule_fingerprint: fp,
                    name: rule.name.clone(),
                    source_key: source_key.clone(),
                    source_label: source_label.clone(),
                    run_id: run_id.clone(),
                    first_observed: stamp.clone(),
                    last_observed: stamp.clone(),
                    active: true,
                    acknowledged: false,
                    snoozed_until: None,
                    value: Some(evaluated),
                    unit: unit.to_owned(),
                    detail,
                    evaluation: "Déclenchée".to_owned(),
                    occurrences: 1,
                    new_contributor_ids: contributors.iter().take(500).cloned().collect(),
                    contributor_ids: contributors,
                    new_contributor_count: Some(new_count),
                    history: vec![LifecycleEvent {
                        at: stamp.clone(),
                        action: "Ouverture".to_owned(),
                        reason: "Condition vérifiée sur le relevé.".to_owned(),
                    }],
                });
            }
        }

        Ok(Value::Array(
            self.automate.incidents.iter().map(incident_json).collect(),
        ))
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
    fn automation_save_validates_schedule_and_recipe_and_tick_never_runs_external() {
        let mut d = demo();
        let initial = d.automate("automation.get", &json!({}), 1).unwrap();
        assert_eq!(initial["suspended"], false);
        assert!(initial["next"].is_null());

        // Reject bad time format and invalid recipe head.
        assert_eq!(
            d.automate("automation.save", &json!({ "fixedTimes": "9h00" }), 1)
                .unwrap_err(),
            ERR_TIMES_FMT
        );
        assert_eq!(
            d.automate(
                "automation.save",
                &json!({ "steps": [{ "kind": "quality", "condition": "always", "minimumRows": 0, "enabled": true }] }),
                1
            )
            .unwrap_err(),
            ERR_RECIPE_HEAD
        );

        let saved = d
            .automate(
                "automation.save",
                &json!({
                    "scheduledExtraction": true,
                    "fixedTimes": "09:30;14:00",
                    "weekDays": "1,2,3,4,5"
                }),
                1,
            )
            .unwrap();
        assert_eq!(saved["next"], "2024-03-01T09:30:00");

        let tick = d.automate("automation.tick", &json!({}), 1).unwrap();
        assert_eq!(tick["skipped"], true);
    }

    #[test]
    fn alerts_rules_validation_and_effective_evaluation_on_demo_table() {
        let mut d = demo();
        let id = "11111111111111111111111111111111";

        // Reject invalid recovery threshold (must be strictly below threshold for gt).
        assert_eq!(
            d.automate(
                "alerts.rules",
                &json!({
                    "rules": [{
                        "id": id,
                        "name": "Actifs élevés",
                        "metricKey": "active",
                        "operator": "gt",
                        "evaluationMode": "value",
                        "threshold": 10,
                        "recoveryThreshold": 10,
                        "consecutiveSamples": 1,
                        "minimumSample": 1,
                        "requireComplete": true,
                        "enabled": true
                    }]
                }),
                1
            )
            .unwrap_err(),
            ERR_RULE_RECOVERY
        );

        // Save valid rule triggering on active > 10 (demo has 40 active tickets).
        let rules = d
            .automate(
                "alerts.rules",
                &json!({
                    "rules": [{
                        "id": id,
                        "name": "Actifs élevés",
                        "metricKey": "active",
                        "operator": "gt",
                        "evaluationMode": "value",
                        "threshold": 10,
                        "recoveryThreshold": 5,
                        "consecutiveSamples": 1,
                        "minimumSample": 1,
                        "requireComplete": true,
                        "enabled": true
                    }]
                }),
                1,
            )
            .unwrap();
        assert_eq!(rules.as_array().unwrap().len(), 1);

        let incidents = d.automate("alerts.evaluate", &json!({}), 1).unwrap();
        let arr = incidents.as_array().unwrap();
        assert_eq!(arr.len(), 1);
        assert_eq!(arr[0]["active"], true);
        assert_eq!(arr[0]["value"], 40.0);
        assert_eq!(arr[0]["contributorIds"].as_array().unwrap().len(), 40);

        // Recipe executes quality + alerts safely without disk writes.
        let recipe = d.automate("automation.recipe", &json!({}), 1).unwrap();
        assert_eq!(recipe["simulated"], true);
        assert!(recipe["outputs"].as_array().unwrap().len() >= 3);
    }
}
