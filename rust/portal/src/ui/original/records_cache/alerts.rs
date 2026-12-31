//! The Windows profile owns a single alert journal. The review state stays
//! local. Only a new, eligible source observation can advance a rule.
use super::*;
use chrono::{DateTime, FixedOffset};
use demo::tableaux::Source;
use serde::{Deserialize, Serialize};
use std::collections::{HashMap, HashSet};
use std::sync::Arc;

mod evaluate;
mod measures;
pub(super) use measures::Metric;
// A historical observation is never allowed to advance a live alert rule.
pub(super) fn observed(
    source: Source<'_>,
    settings: &Value,
    now: Time,
    role: Role,
    detail: bool,
) -> Local<Vec<Metric>> {
    let context = Context {
        source: Some(source),
        role,
        settings,
        now,
        session: &Value::Null,
        revision: 0,
    };
    let names = HashSet::from(["total", "active", "overdue", "high"]);
    measures::survey(&context, (!detail).then_some(&names), detail)
}
mod storage;
#[cfg(test)]
mod tests;
// Internal command, never added to OPS or accepted from the WebView.
const AFTER_COLLECTION: &str = "post-collection";
pub(in crate::ui::original) use storage::{Book, routine_health};

pub(in crate::ui::original) const OPS: &[&str] = &[
    "alerts.get",
    "alerts.measures",
    "alerts.rules",
    "alerts.evaluate",
    "alerts.rows",
    "alerts.acknowledge",
    "alerts.snooze",
    "alerts.resolve",
];
const BAD: &str = "Le journal d’alertes n’est pas lisible. Il est conservé sans modification.";
const LIMIT: &str = "Le journal d’alertes dépasse 32 Mio.";
const INVALID: &str =
    "Une règle d’alerte possède un nom, une mesure, un seuil ou un échantillon invalide.";
const RECOVER: &str = "Choisissez entre 1 et 20 relevés. Le seuil de retour doit être strictement du côté normal du seuil de déclenchement.";
const MANY: &str = "Conservez au maximum 50 règles d’alerte.";
const UNAVAILABLE: &str = "Indéterminée";
type Time = DateTime<FixedOffset>;

fn number(v: f64) -> Value {
    if v.fract() == 0. && v.abs() < 9_007_199_254_740_992. {
        json!(v as i64)
    } else {
        json!(v)
    }
}
fn stamp(now: Time) -> String {
    let base = now.format("%Y-%m-%dT%H:%M:%S").to_string();
    let fraction = format!("{:07}", now.timestamp_subsec_nanos() / 100);
    let fraction = fraction.trim_end_matches('0');
    format!(
        "{base}{}{}{}",
        if fraction.is_empty() { "" } else { "." },
        fraction,
        now.offset()
    )
}
fn at(v: &str) -> Local<Time> {
    Time::parse_from_rfc3339(v).map_err(|_| BAD)
}
fn dec(v: f64) -> String {
    if v == 0. || (1e-4..1e17).contains(&v.abs()) {
        return v.to_string();
    }
    let raw = format!("{v:E}");
    if let Some((mantissa, exp)) = raw.split_once('E') {
        return format!("{mantissa}E{:+03}", exp.parse::<i32>().unwrap_or_default());
    }
    raw
}
fn display(v: f64) -> String {
    let fixed = format!("{:.2}", v.abs());
    let (whole, decimal) = fixed.split_once('.').unwrap_or((&fixed, "00"));
    let mut label = String::new();
    if v.is_sign_negative() {
        label.push('-');
    }
    for (i, c) in whole.chars().enumerate() {
        if i != 0 && (whole.len() - i).is_multiple_of(3) {
            label.push('\u{202f}');
        }
        label.push(c);
    }
    format!("{label},{decimal}")
}
fn hash(data: impl AsRef<[u8]>) -> String {
    crate::hash(data).to_ascii_uppercase()
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
struct Rule {
    id: String,
    name: String,
    enabled: bool,
    metric_key: String,
    operator: String,
    evaluation_mode: String,
    threshold: f64,
    recovery_threshold: Option<f64>,
    consecutive_samples: i32,
    minimum_sample: i32,
    require_complete: bool,
}
impl Default for Rule {
    fn default() -> Self {
        Self {
            id: String::new(),
            name: "Nouvelle alerte".into(),
            enabled: true,
            metric_key: "overdue".into(),
            operator: "gt".into(),
            evaluation_mode: "value".into(),
            threshold: 0.,
            recovery_threshold: None,
            consecutive_samples: 1,
            minimum_sample: 1,
            require_complete: true,
        }
    }
}
impl Rule {
    fn validate(&self) -> Local<()> {
        if self.id.len() != 32
            || !self.id.bytes().all(|b| b.is_ascii_hexdigit())
            || [&self.name, &self.metric_key]
                .iter()
                .any(|s| s.trim().is_empty() || s.encode_utf16().count() > 120)
            || !matches!(self.operator.as_str(), "gt" | "gte" | "lt" | "lte")
            || !matches!(self.evaluation_mode.as_str(), "value" | "delta" | "percent")
            || !self.threshold.is_finite()
            || self.threshold.abs() > 1e12
            || !(0..=1_000_000).contains(&self.minimum_sample)
        {
            return Err(INVALID);
        }
        if !(1..=20).contains(&self.consecutive_samples)
            || self.recovery_threshold.is_some_and(|v| {
                !v.is_finite()
                    || v.abs() > 1e12
                    || if self.upper() {
                        v >= self.threshold
                    } else {
                        v <= self.threshold
                    }
            })
        {
            return Err(RECOVER);
        }
        Ok(())
    }
    fn upper(&self) -> bool {
        matches!(self.operator.as_str(), "gt" | "gte")
    }
    fn fingerprint(&self) -> Local<String> {
        // The legacy discriminator omitted both optional fields. Preserve the
        // exact property order and .NET escaping, including the numeric format.
        let mut v = json!({"MetricKey":self.metric_key,"Operator":self.operator,"Threshold":number(self.threshold),
            "MinimumSample":self.minimum_sample,"RequireComplete":self.require_complete,"EvaluationMode":self.evaluation_mode});
        if self.recovery_threshold.is_some() || self.consecutive_samples != 1 {
            v["RecoveryThreshold"] = self.recovery_threshold.map_or(Value::Null, number);
            v["ConsecutiveSamples"] = json!(self.consecutive_samples);
        }
        let mut text = String::from_utf8(team::wire(&v, false)?).map_err(|_| BAD)?;
        for (field, val) in [
            ("Threshold", Some(self.threshold)),
            ("RecoveryThreshold", self.recovery_threshold),
        ] {
            if let Some(n) = val {
                text = text.replace(
                    &format!("\"{field}\":{}", number(n)),
                    &format!("\"{field}\":{}", dec(n)),
                );
            }
        }
        Ok(hash(text))
    }
    fn view(&self) -> Value {
        let mut result = json!(self);
        result["threshold"] = number(self.threshold);
        result["recoveryThreshold"] = self.recovery_threshold.map_or(Value::Null, number);
        result
    }
}
#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct Incident {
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
    occurrences: u64,
    contributor_ids: Vec<String>,
    new_contributor_ids: Vec<String>,
    contributors_truncated: bool,
    new_contributor_count: Option<usize>,
    history: Vec<Value>,
    #[serde(skip)]
    rows: Arc<[usize]>,
}
impl Incident {
    fn state(&self, now: Time) -> &str {
        if !self.active || self.evaluation == UNAVAILABLE {
            return &self.evaluation;
        }
        if self
            .snoozed_until
            .as_ref()
            .and_then(|s| at(s).ok())
            .is_some_and(|t| t > now)
        {
            "Reportée"
        } else if self.acknowledged {
            "Prise en compte"
        } else {
            "À traiter"
        }
    }
    fn view(&self, now: Time) -> Value {
        let mut result = json!(self);
        result["value"] = self.value.map_or(Value::Null, number);
        result["contributorsLabel"] = json!(self.new_contributor_count.map_or_else(
            || "Comparaison indisponible".to_string(),
            |n| format!("{n} nouveau(x)")
        ));
        result["state"] = json!(self.state(now));
        result["displayValue"] = json!(self.value.map_or_else(
            || "Indisponible".to_string(),
            |v| format!("{} {}", display(v), self.unit)
        ));
        result
    }
    fn push(&mut self, when: &str, action: &str, reason: &str) {
        self.history
            .push(json!({"at":when,"action":action,"reason":reason}));
        self.history.drain(..self.history.len().saturating_sub(100));
    }
}
#[derive(Clone, Serialize, Deserialize)]
struct Observation {
    rule: String,
    scope: String,
    run: String,
    comparison: String,
    at: String,
    value: f64,
    streak: i32,
}
#[derive(Clone, Serialize, Deserialize)]
struct Notice {
    scope: String,
    run: String,
    at: String,
    label: String,
    analyses: Vec<Value>,
}
#[derive(Clone, Default, Serialize, Deserialize)]
struct Journal {
    rules: Vec<Rule>,
    incidents: Vec<Incident>,
    observations: Vec<Observation>,
    notices: Vec<Notice>,
}
struct Context<'a> {
    role: Role,
    revision: u64,
    now: Time,
    settings: &'a Value,
    session: &'a Value,
    source: Option<Source<'a>>,
}
struct Answer {
    value: Value,
    save: bool,
    event: Option<Value>,
}
fn text<'a>(a: &'a Value, key: &str, max: usize, error: &'static str) -> Local<&'a str> {
    if a[key].is_null() {
        return Ok("");
    }
    a[key]
        .as_str()
        .filter(|s| s.encode_utf16().count() <= max)
        .ok_or(error)
}
fn id(a: &Value) -> Local<&str> {
    text(a, "id", 80, "Champ texte invalide : id")
}
impl Journal {
    fn save_rules(&mut self, a: &Value) -> Local<Value> {
        let input = a
            .get("rules")
            .ok_or("The given key was not present in the dictionary.")?;
        if input.is_null() {
            return Err("Données absentes ou illisibles.");
        }
        let list = input.as_array().ok_or(INVALID)?;
        if list.len() > 50 {
            return Err(MANY);
        }
        let mut next = Vec::new();
        let mut fingerprints = BTreeMap::new();
        for row in list {
            let mut r: Rule = serde_json::from_value(row.clone()).map_err(|_| INVALID)?;
            if row.get("id").is_none() {
                r.id = team::guid()?;
            }
            r.validate()?;
            if r.enabled {
                fingerprints.insert(r.id.clone(), r.fingerprint()?);
            }
            next.push(r);
        }
        if next.iter().map(|r| &r.id).collect::<HashSet<_>>().len() != next.len() {
            return Err("Les identifiants d’alertes doivent être uniques.");
        }
        for i in self.incidents.iter_mut().filter(|i| i.active) {
            if fingerprints.get(&i.rule_id) != Some(&i.rule_fingerprint) {
                i.active = false;
                i.evaluation = "Règle retirée ou modifiée".into();
            }
        }
        self.rules = next;
        Ok(Value::Array(self.rules.iter().map(Rule::view).collect()))
    }

    fn mutate(&mut self, op: &str, a: &Value, now: Time) -> Local<bool> {
        let key = id(a)?;
        let (action, reason, until) = match op {
            "alerts.acknowledge" => ("Prise en compte", "Action locale".to_owned(), None),
            "alerts.resolve" => {
                let reason = text(a, "reason", 2000, "Champ texte invalide : reason")?.trim();
                if !(3..=1000).contains(&reason.encode_utf16().count()) {
                    return Err("Précisez un motif de résolution entre 3 et 1 000 caractères.");
                }
                ("Résolution manuelle", reason.to_owned(), None)
            }
            "alerts.snooze" => {
                let minutes = a
                    .get("minutes")
                    .map_or(Some(60), Value::as_i64)
                    .filter(|m| (5..=10080).contains(m))
                    .ok_or("Valeur numérique hors limites : minutes")?;
                let until = now
                    .checked_add_signed(chrono::TimeDelta::minutes(minutes))
                    .ok_or(BAD)?;
                let reason = format!(
                    "{}.{:07}{}",
                    until.format("%Y-%m-%dT%H:%M:%S"),
                    until.timestamp_subsec_nanos() / 100,
                    until.offset()
                );
                ("Report", reason, Some(stamp(until)))
            }
            _ => return Err(BAD),
        };
        let Some(index) = self.incidents.iter().position(|i| i.id == key) else {
            return Ok(false);
        };
        // The C# manual mutation deep-copies the journal via JSON. Row indices
        // have JsonIgnore, including on the other incidents.
        for item in &mut self.incidents {
            item.rows = Arc::default();
        }
        let i = &mut self.incidents[index];
        match op {
            "alerts.acknowledge" => i.acknowledged = true,
            "alerts.snooze" => i.snoozed_until = until,
            _ => {
                i.active = false;
                i.evaluation = "Résolue localement".into();
            }
        }
        i.push(&stamp(now), action, &reason);
        Ok(true)
    }
    fn request(
        &mut self,
        ctx: &Context<'_>,
        op: &str,
        a: &Value,
        create: impl FnMut() -> Local<String>,
    ) -> Local<Answer> {
        if ctx.role == Role::User {
            return Err(personal::DENIED);
        }
        let mut event = None;
        let mut save = false;
        let value = match op {
            "alerts.get" => {
                let mut incidents = self.incidents.iter().collect::<Vec<_>>();
                incidents.sort_by_cached_key(|i| std::cmp::Reverse(at(&i.last_observed).ok()));
                let notices = self
                    .notices
                    .iter()
                    .map(|n| json!({"at":n.at,"sourceLabel":n.label,"analyses":n.analyses}))
                    .collect::<Vec<_>>();
                json!({"rules":self.rules.iter().map(Rule::view).collect::<Vec<_>>(),
                    "incidents":incidents.into_iter().map(|i|i.view(ctx.now)).collect::<Vec<_>>(),"notices":notices,"health":storage::health(ctx)})
            }
            "alerts.measures" => Value::Array(
                measures::all(ctx, None)?
                    .iter()
                    .map(measures::Metric::view)
                    .collect(),
            ),
            "alerts.rules" => {
                save = true;
                self.save_rules(a)?
            }
            "alerts.evaluate" | AFTER_COLLECTION => {
                if ctx.source.is_some()
                    && ctx.session["historical"] != true
                    && ctx.session["cachedSource"] != true
                    && ctx.session["fileSource"] != true
                    && ctx.session["testMode"] != true
                    && matches!(ctx.session["sourceKind"].as_str(), Some("browser" | "glpi"))
                {
                    let opened = self.evaluate(ctx, create)?;
                    save = !self.rules.is_empty();
                    event = Some(
                        json!({"opened":opened,"active":self.incidents.iter().filter(|i|i.active).count(),"simulated":false}),
                    );
                }
                if op == AFTER_COLLECTION {
                    Value::Null
                } else {
                    Value::Array(self.incidents.iter().map(|i| i.view(ctx.now)).collect())
                }
            }
            "alerts.rows" => {
                if ctx.source.is_none() {
                    return Err("Chargez un relevé ou la démonstration pour ouvrir cet espace.");
                }
                if self.incidents.is_empty() {
                    return Err("Alerte introuvable.");
                }
                let key = id(a)?;
                let row = self
                    .incidents
                    .iter()
                    .find(|i| i.id == key)
                    .ok_or("Alerte introuvable.")?;
                if row.run_id != evaluate::run(ctx)? {
                    return Err("Chargez le relevé associé à cette alerte.");
                }
                json!({"rows":row.rows.as_ref(),"revision":ctx.revision,"contributors":row.contributor_ids,"added":row.new_contributor_ids})
            }
            "alerts.acknowledge" | "alerts.snooze" | "alerts.resolve" => {
                save = self.mutate(op, a, ctx.now)?;
                json!({"saved":true})
            }
            _ => return Err(BAD),
        };
        Ok(Answer { value, save, event })
    }
}
