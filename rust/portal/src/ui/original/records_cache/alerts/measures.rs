//! DashboardService.Calculate on the entire current source. Only keep row
//! vectors for the metrics actually named in a rule, never for the catalogue.
use super::*;
use crate::signals::status;
use chrono::{Datelike, NaiveDateTime as Date};
use demo::tableaux::participation::is_missing;
mod facts;
use facts::{Record, elapsed, range};

pub(in crate::ui::original::records_cache) struct Metric {
    pub key: String,
    pub label: String,
    pub value: Option<f64>,
    pub unit: String,
    pub sample: usize,
    pub rows: Arc<[usize]>,
}
impl Metric {
    pub(super) fn view(&self) -> Value {
        json!({"key":self.key,"label":self.label,"value":self.value.map(number),"unit":self.unit})
    }
}
struct Survey<'a> {
    values: Vec<Metric>,
    grain: &'static str,
    records: &'a [Record],
    keep_rows: bool,
    bases: HashSet<&'a str>,
    wanted: Option<&'a HashSet<&'a str>>,
}
impl Survey<'_> {
    fn needs(&self, k: &str) -> bool {
        self.bases.contains(k)
            || self.wanted.is_none_or(|keys| {
                keys.contains(k) || keys.iter().any(|key| key.strip_suffix("-share") == Some(k))
            })
    }
    fn add(
        &mut self,
        key: &str,
        label: &str,
        value: Option<f64>,
        unit: &str,
        sample: usize,
        rows: Vec<usize>,
    ) {
        if self.needs(key) {
            self.values.push(Metric {
                key: key.into(),
                label: label.into(),
                value,
                unit: unit.into(),
                sample,
                rows: if self.keep_rows || self.bases.contains(key) {
                    rows.into()
                } else {
                    Arc::default()
                },
            });
        }
    }
    fn count(
        &mut self,
        key: &str,
        label: &str,
        available: bool,
        sample: usize,
        filter: impl Fn(&Record) -> bool,
    ) {
        if !self.needs(key) {
            return;
        }
        let mut rows = Vec::new();
        let value = available.then(|| {
            let matches = self.records.iter().enumerate().filter(|(_, r)| filter(r));
            if !self.keep_rows && !self.bases.contains(key) {
                matches.count() as f64
            } else {
                rows.extend(matches.map(|(i, _)| i));
                rows.len() as f64
            }
        });
        self.add(key, label, value, self.grain, sample, rows)
    }
    fn share(&mut self, key: &str, label: &str, sample: usize, available: bool) {
        let Some(metric) = self.values.iter().find(|m| m.key == key) else {
            return;
        };
        let name = format!("{key}-share");
        if !self.needs(&name) {
            return;
        }
        let value = metric
            .value
            .filter(|_| sample > 0 && available)
            .map(|v| 100. * v / sample as f64);
        self.values.push(Metric {
            key: name,
            label: label.into(),
            sample,
            unit: "%".into(),
            value,
            rows: if value.is_some() {
                metric.rows.clone()
            } else {
                Arc::default()
            },
        });
    }
    fn durations(
        &mut self,
        key: &str,
        label: &str,
        unit: &str,
        select: impl Fn(&Record) -> Option<f64>,
    ) {
        if self
            .wanted
            .is_some_and(|set| !set.iter().any(|k| k.starts_with(key)))
        {
            return;
        }
        let (rows, mut values): (Vec<_>, Vec<_>) = self
            .records
            .iter()
            .enumerate()
            .filter_map(|(i, r)| Some((i, select(r)?)))
            .unzip();
        let count = values.len();
        values.sort_by(f64::total_cmp);
        // Source series are unbounded positive values. DashboardService uses
        // an incremental average to avoid overflowing the sum.
        let mean = (count > 0).then(|| {
            if key.starts_with("source-") {
                values
                    .iter()
                    .enumerate()
                    .fold(0., |avg, (i, &v)| avg + (v - avg) / (i + 1) as f64)
            } else {
                values.iter().sum::<f64>() / count as f64
            }
        });
        let percentile = |p: f64| {
            if count == 0 {
                return None;
            }
            let rank = (count - 1) as f64 * p;
            let low = values[rank.floor() as usize];
            Some(low + (values[rank.ceil() as usize] - low) * rank.fract())
        };
        let rows: Arc<[usize]> = if self.keep_rows {
            rows.into()
        } else {
            Arc::default()
        };
        for (suffix, name, value) in [
            ("mean", "moyenne", mean),
            ("median", "médiane", percentile(0.5)),
            ("p90", "90e percentile", percentile(0.9)),
            ("max", "maximum", values.last().copied()),
        ] {
            let field = format!("{key}-{suffix}");
            if self.needs(&field) {
                self.values.push(Metric {
                    key: field,
                    label: format!("{label} · {name}"),
                    unit: unit.into(),
                    value,
                    sample: count,
                    rows: rows.clone(),
                });
            }
        }
    }
}

pub(super) fn all(ctx: &Context<'_>, wanted: Option<&HashSet<&str>>) -> Local<Vec<Metric>> {
    survey(ctx, wanted, wanted.is_some())
}
pub(super) fn survey(
    ctx: &Context<'_>,
    wanted: Option<&HashSet<&str>>,
    keep_rows: bool,
) -> Local<Vec<Metric>> {
    let Some(source) = &ctx.source else {
        return Ok(vec![]);
    };
    let (records, columns) = facts::collect(source, ctx.settings, ctx.now)?;
    let now = source.opened;
    let has = |k: &str| columns.contains_key(k);
    let sample = |predicate: fn(&Record) -> bool| records.iter().filter(|r| predicate(r)).count();
    let n = records.len();
    let active = sample(Record::active);
    let known = sample(|r| r.status != 0);
    let done = sample(Record::done);
    let classified = has("status") && (n == 0 || known > 0);
    let ids = sample(|r| r.id.is_some());
    let mut groups = HashMap::<u64, Vec<usize>>::new();
    let mut order = Vec::new();
    for (i, r) in records.iter().enumerate() {
        if let Some(id) = r.id {
            let g = groups.entry(id).or_default();
            if g.is_empty() {
                order.push(id)
            }
            g.push(i);
        }
    }
    let grain = if has("id") && groups.len() == n {
        "tickets"
    } else {
        "lignes"
    };
    let requested = |q: &Value| {
        wanted.is_none_or(|keys| {
            q["id"]
                .as_str()
                .is_some_and(|id| keys.contains(format!("query:{id}").as_str()))
        })
    };
    // A query bound to a rule can depend on a base metric to which no rule
    // is bound. Retain those row numbers just long enough for the aggregate.
    let bases = source
        .queries
        .iter()
        .filter(|q| requested(q))
        .map(|q| q["baseProbe"].as_str().unwrap_or("total"))
        .collect();
    let mut v = Survey {
        bases,
        grain,
        records: &records,
        wanted,
        keep_rows,
        values: Vec::new(),
    };
    v.count("total", "Relevé", true, n, |_| true);
    v.add(
        "unique",
        "Identifiants distincts",
        has("id").then_some(groups.len() as f64),
        "identifiants",
        ids,
        vec![],
    );
    let duplicates = order
        .into_iter()
        .filter_map(|id| groups.remove(&id))
        .filter(|g| g.len() > 1)
        .flatten()
        .collect::<Vec<_>>();
    v.add(
        "duplicate",
        "Lignes avec ID répété",
        has("id").then_some(duplicates.len() as f64),
        grain,
        n,
        duplicates,
    );
    v.count("missing-id", "Sans ID exploitable", has("id"), n, |r| {
        r.id.is_none()
    });
    v.count("active", "Actifs", classified, known, Record::active);
    v.count("new", "Nouveaux", classified, known, |r| r.status == 1);
    v.count("processing", "En cours", classified, known, |r| {
        matches!(r.status, 2 | 3)
    });
    v.count("pending", "En attente", classified, known, |r| {
        r.status == 4
    });
    v.count("resolved", "Résolus", classified, known, |r| r.status == 5);
    v.count("closed", "Clos", classified, known, |r| r.status == 6);
    v.count(
        "unknown-status",
        "Statuts non classés",
        has("status"),
        n,
        |r| r.status == 0,
    );
    v.add(
        "completed-share",
        "Part résolue ou close",
        (classified && known > 0).then(|| 100. * done as f64 / known as f64),
        "%",
        known,
        records
            .iter()
            .enumerate()
            .filter_map(|(i, r)| r.done().then_some(i))
            .collect(),
    );
    let valid = |key: &str, sample: usize| classified && has(key) && (active == 0 || sample > 0);
    let priorities = sample(|r| r.active() && r.priority != 0);
    let priorities_ok = valid("priority", priorities);
    v.count(
        "high",
        "Priorités hautes actives",
        priorities_ok,
        priorities,
        Record::high,
    );
    v.count(
        "major",
        "Priorités majeures actives",
        priorities_ok,
        priorities,
        |r| r.active() && r.priority == 6,
    );
    for (k, name, code) in [
        ("urgency", "Urgences hautes actives", 0),
        ("impact", "Impacts hauts actifs", 1),
    ] {
        let size = records
            .iter()
            .filter(|r| r.active() && r.level[code] != 0)
            .count();
        v.count(&format!("high-{k}"), name, valid(k, size), size, |r| {
            r.active() && r.level[code] >= 4
        });
    }
    v.count(
        "with-solution",
        "Solution renseignée",
        has("solution"),
        n,
        |r| r.solution,
    );
    v.count(
        "completed-no-solution",
        "Terminés sans solution visible",
        classified && has("solution"),
        done,
        |r| r.done() && !r.solution,
    );
    let both = classified && has("assignee") && has("group");
    let label = match (has("assignee"), has("group")) {
        (true, true) => "Sans affectation",
        (true, false) => "Sans technicien renseigné",
        _ => "Sans groupe renseigné",
    };
    v.count(
        "unassigned",
        label,
        classified && (has("assignee") || has("group")),
        active,
        Record::unassigned,
    );
    let due = sample(|r| r.active() && r.due.is_some());
    let due_ok = valid("due", due);
    let dated = sample(|r| r.active() && r.created.is_some());
    let updated = sample(|r| r.active() && r.updated.is_some());
    let old = source.days(true);
    let stale = source.days(false);
    let soon = ctx.settings["dashboard"]["dueSoonHours"]
        .as_i64()
        .unwrap_or(24)
        .clamp(1, 87600);
    let overdue = |r: &Record| r.active() && r.status != 4 && r.due.is_some_and(|t| t < now);
    let late = |r: &Record| r.active() && r.updated.is_some_and(|t| (now - t).num_days() >= stale);
    let aged = |r: &Record| r.active() && r.created.is_some_and(|t| (now - t).num_days() >= old);
    v.count("overdue", "Échéance dépassée", due_ok, due, overdue);
    v.count(
        "overdue-pending",
        "Échéance passée, en attente",
        due_ok,
        due,
        |r| r.status == 4 && r.due.is_some_and(|t| t < now),
    );
    v.count(
        "soon",
        &format!("À échéance sous {soon} h"),
        due_ok,
        due,
        |r| {
            r.active()
                && r.due
                    .is_some_and(|t| t >= now && t - now <= chrono::TimeDelta::hours(soon))
        },
    );
    v.count(
        "stale",
        &format!("Sans modification ≥ {stale} j"),
        valid("updated", updated),
        updated,
        late,
    );
    v.count(
        "old",
        &format!("Ouverts depuis ≥ {old} j"),
        valid("created", dated),
        dated,
        aged,
    );
    v.durations("age", "Âge des actifs", "j", |r| {
        elapsed(now, r.created, r.active())
    });
    v.durations("resolution", "Délai ouverture → résolution", "h", |r| {
        range(r.created, r.resolved)
    });
    v.durations("closure", "Délai ouverture → clôture", "h", |r| {
        range(r.created, r.closed)
    });
    for (k, label) in [
        ("created", "Créés"),
        ("resolved", "Résolutions datées"),
        ("closed", "Clôtures datées"),
    ] {
        for days in [7, 30] {
            v.count(
                &format!("{k}-{days}"),
                &format!("{label} sur {days} j"),
                has(k),
                n,
                |r| {
                    let t = match k {
                        "created" => r.created,
                        "resolved" => r.resolved,
                        _ => r.closed,
                    };
                    t.is_some_and(|t| now - t <= chrono::TimeDelta::days(days))
                },
            );
        }
    }
    v.share(
        "active",
        "Part active des statuts reconnus",
        known,
        classified,
    );
    v.share("pending", "Part des actifs en attente", active, classified);
    v.share(
        "unassigned",
        "Part des actifs sans affectation",
        active,
        both,
    );
    v.share("overdue", "Part des échéances dépassées", due, due_ok);
    v.share(
        "high",
        "Part des actifs en priorité haute",
        priorities,
        priorities_ok,
    );
    v.count(
        "without-technician",
        "Actifs sans technicien",
        classified && has("assignee"),
        active,
        |r| r.active() && r.tech == 0,
    );
    v.count(
        "without-group",
        "Actifs sans groupe",
        classified && has("group"),
        active,
        |r| r.active() && r.groups == 0,
    );
    v.share(
        "without-technician",
        "Part des actifs sans technicien",
        active,
        classified && has("assignee"),
    );
    v.share(
        "without-group",
        "Part des actifs sans groupe",
        active,
        classified && has("group"),
    );
    v.count(
        "multi-technician",
        "Actifs avec plusieurs techniciens",
        classified && has("assignee"),
        active,
        |r| r.active() && r.tech > 1,
    );
    v.count(
        "active-multiple-groups",
        "Actifs avec plusieurs groupes",
        classified && has("group"),
        active,
        |r| r.active() && r.groups > 1,
    );
    v.count(
        "active-no-author",
        "Actifs sans rédacteur visible",
        classified && has("followupAuthor") && has("taskAuthor"),
        active,
        |r| r.active() && !r.author,
    );
    let new = sample(|r| r.status == 1);
    v.count(
        "new-unassigned",
        "Nouveaux sans affectation",
        both,
        new,
        |r| r.status == 1 && r.unassigned(),
    );
    v.count(
        "active-no-due",
        "Actifs sans échéance renseignée",
        classified && has("due"),
        active,
        |r| r.active() && r.no_due,
    );
    v.count("due-today", "Échéances aujourd’hui", due_ok, due, |r| {
        r.active() && r.due.is_some_and(|t| t.date() == now.date())
    });
    v.count("due-tomorrow", "Échéances demain", due_ok, due, |r| {
        r.active()
            && r.due
                .is_some_and(|t| Some(t.date()) == now.date().succ_opt())
    });
    let days = i64::from(7 - now.weekday().num_days_from_monday());
    v.count(
        "due-week",
        "Échéances d’ici la fin de semaine",
        due_ok,
        due,
        |r| {
            r.active()
                && r.due
                    .is_some_and(|t| t >= now && (t.date() - now.date()).num_days() < days)
        },
    );
    let joint = sample(|r| r.active() && r.priority != 0 && r.due.is_some());
    v.count(
        "high-overdue",
        "Hautes priorités à échéance dépassée",
        has("priority") && valid("due", joint),
        joint,
        |r| r.high() && overdue(r),
    );
    let joint = sample(|r| r.active() && r.priority != 0 && r.updated.is_some());
    v.count(
        "high-stale",
        "Hautes priorités sans modification récente",
        has("priority") && valid("updated", joint),
        joint,
        |r| r.high() && late(r),
    );
    v.count(
        "missing-category",
        "Catégorie non renseignée",
        has("category"),
        n,
        |r| !r.category,
    );
    v.count(
        "missing-requester",
        "Demandeur non renseigné",
        has("requester"),
        n,
        |r| !r.requester,
    );
    let dates = sample(|r| r.dated);
    let past = sample(|r| r.history);
    let pairs = sample(|r| r.pairs);
    let historical = ["created", "updated", "resolved", "closed"]
        .into_iter()
        .any(has);
    let compare = has("created") && (has("updated") || has("resolved") || has("closed"))
        || has("resolved") && has("closed");
    v.count(
        "invalid-dates",
        "Lignes avec une date illisible",
        (historical || has("due")) && (n == 0 || dates > 0),
        dates,
        |r| r.invalid,
    );
    v.count(
        "future-dates",
        "Dates historiques dans le futur",
        historical && (n == 0 || past > 0),
        past,
        |r| r.future,
    );
    v.count(
        "inconsistent-dates",
        "Chronologies incohérentes",
        compare && (n == 0 || pairs > 0),
        pairs,
        |r| r.inconsistent,
    );
    v.durations("inactivity", "Depuis la dernière modification", "j", |r| {
        elapsed(now, r.updated, r.active())
    });
    v.durations(
        "resolution-closure",
        "Délai résolution → clôture",
        "h",
        |r| range(r.resolved, r.closed),
    );
    let types = sample(|r| r.active() && r.kind != 0);
    v.count(
        "active-incidents",
        "Incidents actifs",
        valid("type", types),
        types,
        |r| r.active() && r.kind == 1,
    );
    v.count(
        "active-requests",
        "Demandes actives",
        valid("type", types),
        types,
        |r| r.active() && r.kind == 2,
    );
    let pending = sample(|r| r.status == 4);
    let known_pending = sample(|r| r.status == 4 && r.created.is_some());
    v.count(
        "pending-old",
        "En attente · tickets anciens",
        classified && has("created") && (pending == 0 || known_pending > 0),
        known_pending,
        |r| r.status == 4 && aged(r),
    );
    let known_pending = sample(|r| r.status == 4 && r.updated.is_some());
    v.count(
        "pending-stale",
        "En attente · sans modification récente",
        classified && has("updated") && (pending == 0 || known_pending > 0),
        known_pending,
        |r| r.status == 4 && late(r),
    );
    let fresh = sample(|r| r.status == 1 && r.updated.is_some());
    v.count(
        "new-stale",
        "Nouveaux · sans modification récente",
        classified && has("updated") && (new == 0 || fresh > 0),
        fresh,
        |r| r.status == 1 && late(r),
    );
    v.count(
        "high-without-technician",
        "Hautes priorités sans technicien",
        priorities_ok && has("assignee"),
        priorities,
        |r| r.high() && r.tech == 0,
    );
    v.count(
        "overdue-without-technician",
        "Retards sans technicien",
        due_ok && has("assignee"),
        due,
        |r| overdue(r) && r.tech == 0,
    );
    v.count(
        "group-only",
        "Actifs affectés à un groupe seul",
        both,
        active,
        |r| r.active() && r.tech == 0 && r.group,
    );
    let planned = sample(|r| r.status == 3);
    let known_planned = sample(|r| r.status == 3 && r.due.is_some());
    v.count(
        "planned-overdue",
        "Planifiés à échéance dépassée",
        classified && has("due") && (planned == 0 || known_planned > 0),
        known_planned,
        |r| r.status == 3 && overdue(r),
    );
    v.count(
        "old-without-technician",
        "Tickets anciens sans technicien",
        valid("created", dated) && has("assignee"),
        dated,
        |r| aged(r) && r.tech == 0,
    );
    v.count(
        "active-no-category",
        "Actifs sans catégorie",
        classified && has("category"),
        active,
        |r| r.active() && !r.category,
    );
    let waiting = sample(|r| r.status == 5);
    let resolved = sample(Record::resolved);
    v.count(
        "resolved-aging",
        "Résolus · clôture à suivre",
        classified && has("resolved") && (waiting == 0 || resolved > 0),
        resolved,
        |r| r.resolved() && r.resolved.is_some_and(|t| (now - t).num_days() >= stale),
    );
    v.count(
        "resolved-no-date",
        "Résolus sans date de résolution",
        classified && has("resolved"),
        waiting,
        |r| r.status == 5 && r.no_resolution,
    );
    v.durations(
        "resolved-waiting",
        "Résolus · depuis la résolution",
        "j",
        |r| elapsed(now, r.resolved, r.resolved()),
    );
    let incident = sample(|r| r.active() && r.kind == 1);
    let rated = sample(|r| r.active() && r.kind == 1 && r.priority != 0);
    v.count(
        "high-incidents",
        "Incidents actifs en priorité haute",
        valid("type", types) && has("priority") && (incident == 0 || rated > 0),
        rated,
        |r| r.kind == 1 && r.high(),
    );
    v.durations("source-age", "Âge déclaré · source", "j", |r| {
        r.reported[0]
    });
    v.durations(
        "source-group-count",
        "Nombre de groupes · source",
        "groupes",
        |r| r.reported[1],
    );
    v.durations(
        "source-author-count",
        "Nombre de rédacteurs · source",
        "rédacteurs",
        |r| r.reported[2],
    );
    if ctx.settings["dashboard"]["priorityRules"]
        .as_object()
        .is_some_and(|p| !p.is_empty())
        && has("priority")
        && has("urgency")
        && has("impact")
    {
        let valid = sample(|r| r.mismatch.is_some());
        v.count(
            "priority-rule-mismatch",
            "Écarts à la matrice de priorité locale",
            true,
            valid,
            |r| r.mismatch == Some(true),
        );
    } else {
        v.add(
            "priority-rule-mismatch",
            "Écarts à la matrice de priorité locale",
            None,
            "lignes",
            0,
            vec![],
        );
    }
    let scale = ctx.settings["dashboard"]["satisfactionScale"]
        .as_f64()
        .unwrap_or(5.);
    let (indices, scores): (Vec<_>, Vec<_>) = records
        .iter()
        .enumerate()
        .filter_map(|(i, r)| Some((i, r.score?)))
        .unzip();
    let size = scores.len();
    let invitations = sample(|r| r.invited);
    let responses = indices
        .iter()
        .copied()
        .filter(|&i| records[i].invited)
        .collect::<Vec<_>>();
    v.add(
        "satisfaction-score",
        "Satisfaction moyenne",
        (size > 0).then(|| scores.iter().sum::<f64>() / size as f64),
        &format!("sur {}", dec(scale).replace('.', ",")),
        size,
        indices.clone(),
    );
    v.add(
        "satisfaction-responses",
        "Réponses de satisfaction",
        has("satisfaction").then_some(size as f64),
        "réponses",
        n,
        indices.clone(),
    );
    v.add(
        "satisfaction-coverage",
        "Couverture de satisfaction du relevé",
        (has("satisfaction") && n > 0).then(|| 100. * size as f64 / n as f64),
        "%",
        n,
        indices,
    );
    v.add(
        "satisfaction-response-rate",
        "Réponse aux enquêtes envoyées",
        (has("satisfaction") && invitations > 0)
            .then(|| 100. * responses.len() as f64 / invitations as f64),
        "%",
        invitations,
        responses,
    );
    for q in source.queries.iter().filter(|q| requested(q)) {
        let Some(id) = q["id"].as_str() else { continue };
        let key = format!("query:{id}");
        let label = q["name"].as_str().unwrap_or_default();
        let base = q["baseProbe"].as_str().unwrap_or("total");
        let value = v
            .values
            .iter()
            .find(|m| m.key == base && m.value.is_some())
            .and_then(|m| {
                demo::requetes::alert_metric(source, q, &m.rows, grain, *ctx.now.offset())
            });
        if let Some(metric) = value {
            v.add(
                &key,
                label,
                metric.value,
                &metric.unit,
                metric.sample,
                metric.rows,
            );
        } else {
            // Unavailable queries still appear in the 6.4 catalogue. They
            // suspend a rule, never turn a missing column into a zero.
            let fallback = if q["aggregate"] == "percent" {
                "%"
            } else {
                grain
            };
            v.add(&key, label, None, fallback, n, vec![]);
        }
    }
    if !keep_rows {
        for metric in &mut v.values {
            metric.rows = Arc::default();
        }
    }
    if let Some(keys) = wanted {
        v.values.retain(|m| keys.contains(m.key.as_str()));
    }
    Ok(v.values)
}
