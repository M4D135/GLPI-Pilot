use super::*;
use measures::Metric;

const NO_HISTORY: &str =
    "Variation indisponible : aucun relevé antérieur comparable, ou base de pourcentage nulle.";
const PARTIAL: &str = "Relevé incomplet ou périmètre non confirmé : état précédent conservé.";
const NO_MEASURE: &str = "Mesure indisponible : état précédent conservé.";
const SMALL: &str = "Échantillon inférieur au minimum : état précédent conservé.";

pub(super) fn run(ctx: &Context<'_>) -> Local<String> {
    let s = ctx.session;
    if let Some(id) = s["provenance"]["runId"]
        .as_str()
        .filter(|id| !id.is_empty() && id.len() <= 128)
    {
        return Ok(id.to_owned());
    }
    // Browser captures without a public runId are identified by their source,
    // timestamp and scope. No ticket, UI revision or current clock is used.
    let date = s["date"]
        .as_str()
        .or_else(|| s["loadedAt"].as_str())
        .ok_or(BAD)?;
    at(date)?;
    Ok(
        crate::hash(json!([date, s["source"], s["provenance"]["scopeFingerprint"]]).to_string())
            [..32]
            .to_owned(),
    )
}
fn source(s: &Value) -> (String, String) {
    let p = &s["provenance"];
    let valid = |raw: &Value| {
        url::Url::parse(raw.as_str()?).ok().filter(|u| {
            matches!(u.scheme(), "http" | "https")
                && u.has_host()
                && u.username().is_empty()
                && u.password().is_none()
        })
    };
    let path = |u: &url::Url| format!("{}{}", u.origin().ascii_serialization(), u.path());
    let label = valid(&s["source"]).as_ref().map(path).unwrap_or_default();
    if p["searchVerified"] == true
        && let Some(url) = valid(&p["requestedUrl"])
    {
        let mut pairs = url
            .query()
            .unwrap_or("")
            .split('&')
            .filter(|raw| {
                if raw.is_empty() {
                    return false;
                }
                let Some((name, _)) = url::form_urlencoded::parse(raw.as_bytes()).next() else {
                    return false;
                };
                !matches!(
                    name.to_ascii_lowercase().as_str(),
                    "start"
                        | "code"
                        | "state"
                        | "session_state"
                        | "access_token"
                        | "id_token"
                        | "refresh_token"
                        | "samlresponse"
                        | "samlrequest"
                        | "relaystate"
                        | "wresult"
                        | "wctx"
                        | "client_secret"
                )
            })
            .collect::<Vec<_>>();
        pairs.sort_unstable();
        let base = hash(format!("{}?{}", path(&url), pairs.join("&")));
        return (
            hash(format!(
                "{}|{}",
                base,
                p["scopeFingerprint"].as_str().unwrap_or("")
            )),
            label,
        );
    }
    (
        format!(
            "local:{}|{}",
            label,
            p["originalFileName"].as_str().unwrap_or("")
        ),
        label,
    )
}
fn scope(ctx: &Context<'_>, data: &Source<'_>) -> Local<String> {
    let p = &ctx.session["provenance"];
    if ctx.session["complete"] != true || p["searchVerified"] != true || p["scopeVerified"] != true
    {
        return Ok(String::new());
    }
    let d = &ctx.settings["dashboard"];
    let keys = [
        "numberCulture",
        "sourceTimeZone",
        "multiValueSeparators",
        "valueDictionaries",
        "dueHorizonHours",
        "satisfactionScale",
        "dateCulture",
        "staleDays",
        "oldDays",
        "dueSoonHours",
        "weather",
        "assignmentCountingMode",
        "priorityRules",
        "columnMappings",
    ];
    let values = keys.into_iter().map(|name| &d[name]).collect::<Vec<_>>();
    let schema = hash(team::wire(&data.table.headers, false)?);
    let interpretation = hash(team::wire(
        &(3, values, data.queries, &ctx.settings["cities"]),
        false,
    )?);
    Ok(format!(
        "{}:{schema}:{interpretation}",
        p["scopeFingerprint"].as_str().unwrap_or("")
    ))
}
impl Incident {
    fn contributions(&mut self, source: &Source<'_>, m: &Metric) {
        let Some(id) = source.mapped[0] else {
            self.new_contributor_count = None;
            self.contributor_ids.clear();
            self.new_contributor_ids.clear();
            self.contributors_truncated = false;
            return;
        };
        let old = self
            .contributor_ids
            .iter()
            .map(String::as_str)
            .collect::<HashSet<_>>();
        let mut seen = HashSet::new();
        let mut ids = Vec::new();
        self.new_contributor_ids.clear();
        let mut count = 0;
        for index in m.rows.iter() {
            let Some(row) = source.table.rows().get(*index) else {
                continue;
            };
            let Some(value) = row.get(id).map(|s| s.trim()).filter(|s| !s.is_empty()) else {
                continue;
            };
            if !seen.insert(value) {
                continue;
            }
            if ids.len() < 20_000 {
                ids.push(value.to_owned())
            }
            if !old.contains(value) {
                count += 1;
                if count <= 500 {
                    self.new_contributor_ids.push(value.to_owned())
                }
            }
        }
        self.new_contributor_count = (!self.contributors_truncated).then_some(count);
        self.contributors_truncated = seen.len() > 20_000;
        self.contributor_ids = ids;
    }
}

impl Journal {
    pub(super) fn evaluate(
        &mut self,
        ctx: &Context<'_>,
        mut create: impl FnMut() -> Local<String>,
    ) -> Local<usize> {
        let data = ctx.source.as_ref().ok_or(BAD)?;
        let s = ctx.session;
        if self.rules.is_empty() || s["provenance"]["sourceKind"] == "demo" {
            return Ok(0);
        }
        let date = s["date"]
            .as_str()
            .or_else(|| s["loadedAt"].as_str())
            .ok_or(BAD)?;
        let when = at(date)?;
        let run = run(ctx)?;
        let (source, label) = source(s);
        let scope = scope(ctx, data)?;
        let expected = s["expectedTotal"]
            .as_u64()
            .is_none_or(|n| n == data.table.rows().len() as u64);
        let wanted = self
            .rules
            .iter()
            .filter(|r| r.enabled)
            .map(|r| r.metric_key.as_str())
            .collect::<HashSet<_>>();
        let metrics = measures::all(ctx, Some(&wanted))?;
        let mut suspended = Vec::new();
        let mut opened = 0;
        for rule in self.rules.iter().filter(|r| r.enabled) {
            let fingerprint = rule.fingerprint()?;
            let matches = |i: &Incident| {
                i.source_key == source && i.rule_id == rule.id && i.rule_fingerprint == fingerprint
            };
            if self.incidents.iter().any(|i| matches(i) && i.run_id == run) {
                continue;
            }
            let previous = self.incidents.iter().rposition(|i| i.active && matches(i));
            let metric = metrics.iter().find(|m| m.key == rule.metric_key);
            let comparison = format!("{scope}:{fingerprint}");
            let prior = self.observations.iter().rposition(|item| {
                item.rule == rule.id && item.scope == source && item.comparison == comparison
            });
            let baseline = prior.map(|index| &self.observations[index]);
            if let Some(old) = baseline
                && (old.run == run || at(&old.at)? >= when)
            {
                continue;
            }
            let actual = metric.and_then(|m| m.value).filter(|v| v.is_finite());
            let mut reason = if rule.require_complete && (scope.is_empty() || !expected) {
                Some(PARTIAL)
            } else if actual.is_none() {
                Some(NO_MEASURE)
            } else if metric.is_some_and(|m| m.sample < rule.minimum_sample as usize) {
                Some(SMALL)
            } else {
                None
            };
            let measured = if rule.evaluation_mode == "value" {
                actual
            } else if let (Some(raw), Some(old)) = (actual, baseline)
                && !scope.is_empty()
            {
                let delta = raw - old.value;
                if rule.evaluation_mode == "delta" {
                    Some(delta)
                } else if old.value != 0. {
                    Some(100. * delta / old.value.abs())
                } else {
                    None
                }
            } else {
                None
            };
            let streak = baseline.map_or(0, |o| o.streak);
            let observe = reason.is_none()
                && (!scope.is_empty()
                    || rule.consecutive_samples > 1 && rule.evaluation_mode == "value");
            if observe {
                self.observations.push(Observation {
                    rule: rule.id.clone(),
                    scope: source.clone(),
                    run: run.clone(),
                    comparison,
                    at: date.into(),
                    value: actual.ok_or(BAD)?,
                    streak: 0,
                });
            }
            if reason.is_none() && measured.is_none_or(|v| !v.is_finite()) {
                reason = Some(NO_HISTORY)
            }
            if let Some(reason) = reason {
                suspended.push(json!({"ruleId":rule.id,"name":rule.name,"reason":reason}));
                if let Some(index) = prior {
                    self.observations[index].streak = 0
                }
                if let Some(index) = previous {
                    let i = &mut self.incidents[index];
                    i.evaluation = UNAVAILABLE.into();
                    i.detail = reason.into();
                    i.last_observed = date.into();
                    i.run_id = run.clone();
                    i.rows = Arc::default();
                }
                continue;
            }
            let metric = metric.ok_or(BAD)?;
            let value = measured.ok_or(BAD)?;
            let triggered = match rule.operator.as_str() {
                "gt" => value > rule.threshold,
                "gte" => value >= rule.threshold,
                "lt" => value < rule.threshold,
                "lte" => value <= rule.threshold,
                _ => return Err(INVALID),
            };
            if triggered && previous.is_none() && observe && streak + 1 < rule.consecutive_samples {
                self.observations.last_mut().ok_or(BAD)?.streak = streak + 1;
                continue;
            }
            if !triggered {
                if let Some(index) = previous {
                    let i = &mut self.incidents[index];
                    i.value = Some(value);
                    i.run_id = run.clone();
                    i.last_observed = date.into();
                    i.rows = metric.rows.clone();
                    if let Some(r) = rule.recovery_threshold
                        && if rule.upper() { value >= r } else { value <= r }
                    {
                        i.evaluation = "En attente de retour à la normale".into();
                        i.detail = format!(
                            "Alerte maintenue jusqu’au passage strictement {} {}.",
                            if rule.upper() { "sous" } else { "au-dessus de" },
                            dec(r).replace('.', ",")
                        );
                    } else {
                        i.active = false;
                        i.evaluation = "Retour sous le seuil".into();
                        i.push(
                            date,
                            "Résolution automatique",
                            "Le relevé exploitable ne satisfait plus la condition.",
                        );
                        i.detail="Le dernier relevé exploitable ne satisfait plus la condition d’alerte.".into();
                    }
                }
                continue;
            }
            let i = if let Some(index) = previous {
                &mut self.incidents[index]
            } else {
                let mut incident = Incident {
                    id: create()?,
                    rule_id: rule.id.clone(),
                    rule_fingerprint: fingerprint,
                    name: rule.name.clone(),
                    source_key: source.clone(),
                    source_label: label.clone(),
                    first_observed: date.into(),
                    active: true,
                    ..Default::default()
                };
                incident.push(date, "Ouverture", "Condition vérifiée sur le relevé.");
                self.incidents.push(incident);
                opened += 1;
                self.incidents.last_mut().ok_or(BAD)?
            };
            i.occurrences = i.occurrences.checked_add(1).ok_or(BAD)?;
            i.last_observed = date.into();
            i.run_id = run.clone();
            i.evaluation = "Déclenchée".into();
            i.contributions(data, metric);
            i.value = Some(value);
            i.unit = if rule.evaluation_mode == "percent" {
                "% de variation".into()
            } else {
                metric.unit.clone()
            };
            i.rows = metric.rows.clone();
            i.detail = format!(
                "{} · {} · seuil {} {} · échantillon {}",
                metric.label,
                rule.evaluation_mode,
                rule.operator,
                dec(rule.threshold),
                metric.sample
            );
        }
        if !suspended.is_empty() {
            if let Some(index) = self
                .notices
                .iter()
                .position(|n| n.scope == source && n.run == run && n.at == date)
            {
                suspended.extend(self.notices.remove(index).analyses);
            }
            let mut seen = HashSet::new();
            suspended.retain(|v| seen.insert(v["ruleId"].clone()));
            suspended.truncate(50);
            self.notices.push(Notice {
                scope: source,
                run,
                at: date.into(),
                label,
                analyses: suspended,
            });
            self.notices
                .sort_by_cached_key(|n| std::cmp::Reverse(at(&n.at).ok()));
            self.notices.truncate(100);
        }
        // Keep the latest two observations per interpretation. Stable order
        // is significant for tied observations and incident history.
        self.observations.sort_by_cached_key(|o| at(&o.at).ok());
        let mut groups = HashMap::new();
        self.observations.reverse();
        self.observations.retain(|o| {
            let n = groups
                .entry((o.rule.clone(), o.scope.clone(), o.comparison.clone()))
                .or_insert(0);
            *n += 1;
            *n <= 2
        });
        self.observations.truncate(5000);
        self.observations.reverse();
        self.incidents
            .sort_by_cached_key(|i| std::cmp::Reverse((i.active, at(&i.last_observed).ok())));
        self.incidents.truncate(1000);
        self.incidents
            .sort_by_cached_key(|i| at(&i.first_observed).ok());
        Ok(opened)
    }
}
