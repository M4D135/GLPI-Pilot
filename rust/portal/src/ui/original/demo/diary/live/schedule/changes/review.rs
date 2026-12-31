//! CalendarCheckAsync checks a whole batch, not just the visible week.
//! Include cancellations and invalid recurrence times in the preview.
use super::*;

fn confirm(row: &Value) -> bool {
    matches!(row["severity"].as_str(), Some("warning" | "danger"))
}
pub(in crate::ui::original) fn fingerprint(issues: &[Value]) -> Local<String> {
    let mut list = Vec::new();
    for row in issues.iter().filter(|row| confirm(row)) {
        let mut keys = row["occurrenceKeys"]
            .as_array()
            .ok_or(INVALID)?
            .iter()
            .map(|k| k.as_str().ok_or(INVALID))
            .collect::<Local<Vec<_>>>()?;
        let order = keys.join("|");
        keys.sort_by(|x, y| x.encode_utf16().cmp(y.encode_utf16()));
        list.push((order,json!({"kind":row["kind"],"severity":row["severity"],"message":row["message"],
            "participantKey":row["participantKey"],"keys":keys,"startUtc":row["startUtc"],"endUtc":row["endUtc"]})));
    }
    list.sort_by_cached_key(|(name, v)| {
        let units = |s: &str| s.encode_utf16().collect::<Vec<_>>();
        (
            units(v["kind"].as_str().unwrap_or_default()),
            units(v["participantKey"].as_str().unwrap_or_default()),
            units(name),
        )
    });
    let wire = list.into_iter().map(|(_, v)| v).collect::<Vec<_>>();
    // System.Text.Json writes a typed DateTimeOffset with a literal '+'.
    // The string encoder escapes '+' in every other field, including messages.
    let mut encoded = String::from("[");
    for (index, row) in wire.iter().enumerate() {
        if index > 0 {
            encoded.push(',');
        }
        let mut body = String::from_utf8(team::wire(row, false)?).map_err(|_| INVALID)?;
        for name in ["startUtc", "endUtc"] {
            if let Some(stamp) = row[name].as_str() {
                DateTime::parse_from_rfc3339(stamp).map_err(|_| INVALID)?;
                let key = format!("\"{name}\":\"{stamp}\"");
                body = body.replace(&key.replace('+', "\\u002B"), &key);
            }
        }
        encoded.push_str(&body);
    }
    encoded.push(']');
    Ok(crate::hash(encoded).to_ascii_uppercase())
}

fn period(edits: &[Edit], now: Instant) -> Local<Range> {
    let mut recurring = false;
    let mut starts = Vec::new();
    for edit in edits {
        let v = &edit.value;
        if !v.valid(false) {
            return Err(INVALID);
        }
        recurring |= v.recurrence.is_some();
        starts.push(calendar::parse_local(&v.start_local)?);
        for x in v.exceptions.iter().filter_map(|x| x.replacement.as_ref()) {
            starts.push(calendar::parse_local(&x.start_local)?)
        }
    }
    let mut from = starts.iter().copied().min().ok_or(INVALID)?;
    if recurring {
        from = from.max(now.date_naive().and_time(NaiveTime::MIN) - TimeDelta::days(31))
    }
    let last = starts.into_iter().max().ok_or(INVALID)?.max(from);
    let mut to = last + TimeDelta::days(32);
    if recurring {
        to = to.max(from + TimeDelta::days(366))
    }
    if to - from > TimeDelta::days(732) {
        return Err(
            "Ce lot couvre plus de deux ans. Déplacez les interventions par période plus courte.",
        );
    }
    Range::new(
        from.date() - TimeDelta::days(1),
        to.date() + TimeDelta::days(1),
        chrono_tz::UTC,
    )
}

impl Transaction<'_> {
    pub(super) fn participants(&self, edits: &[Edit]) -> Local<Vec<(u64, team::Item)>> {
        let keys = edits
            .iter()
            .flat_map(|e| {
                std::iter::once(&e.value).chain(
                    e.value
                        .exceptions
                        .iter()
                        .filter_map(|x| x.replacement.as_deref()),
                )
            })
            .flat_map(|i| i.participant_keys.iter().map(String::as_str))
            .collect::<BTreeSet<_>>();
        if keys.is_empty() {
            return Ok(Vec::new());
        }
        let mut window = period(edits, self.view.now)?;
        window.name = self.view.zone.to_owned();
        resources::participants(
            self.cache,
            keys,
            self.view.resources(&window)?,
            self.author,
            &window.name,
        )
    }

    pub(super) fn review(&self, edits: &[Edit]) -> Local<Value> {
        self.review_excluding(edits, &BTreeSet::new())
    }

    pub(super) fn review_excluding(
        &self,
        edits: &[Edit],
        removed: &BTreeSet<&str>,
    ) -> Local<Value> {
        let ctx = &self.view;
        let window = period(edits, ctx.now)?;
        let ids = edits
            .iter()
            .map(|e| e.value.id.as_str())
            .collect::<BTreeSet<_>>();
        let source = ctx
            .plan
            .visits
            .iter()
            .filter(|v| !ids.contains(v.id.as_str()) && !removed.contains(v.id.as_str()))
            .chain(edits.iter().map(|e| &e.value));
        let mut invalid = Vec::new();
        let mut all = ctx.plan.expand_checked(&window, source, &mut invalid)?;
        let mut tour_issues = Vec::new();
        if let Some(tours) = ctx.tours {
            let (mut stops, mut alerts) = tours.book.calendar_stops(
                window.start,
                window.end,
                zone(ctx.zone)?.name(),
                ctx.catalog,
                &tours.home,
                &tours.places,
            )?;
            tours.scheduled.append(
                window.start,
                window.end,
                ctx.catalog,
                &mut stops,
                &mut alerts,
            )?;
            if all.len() + stops.len() > 25_000 {
                return Err(LIMIT);
            }
            for record in stops {
                let time = |k: &str| {
                    record[k]
                        .as_str()
                        .and_then(|s| s.parse::<Instant>().ok())
                        .ok_or(INVALID)
                };
                all.push(Event {
                    key: record["key"].as_str().ok_or(INVALID)?.to_owned(),
                    start: time("startUtc")?,
                    end: time("endUtc")?,
                    record,
                });
            }
            tour_issues = alerts;
        }
        let edited = all
            .iter()
            .filter(|r| {
                r.record["interventionId"]
                    .as_str()
                    .is_some_and(|id| ids.contains(id))
            })
            .collect::<Vec<_>>();
        let keys = edited
            .iter()
            .map(|e| e.key.as_str())
            .collect::<BTreeSet<_>>();
        let mut resources = window;
        resources.name = ctx.zone.to_owned();
        let mut problems = issues::contextual(ctx, &all, &ctx.resources(&resources)?)?;
        problems.retain(|p| {
            p["occurrenceKeys"].as_array().is_some_and(|lines| {
                lines
                    .iter()
                    .any(|id| id.as_str().is_some_and(|k| keys.contains(k)))
            })
        });
        for alert in tour_issues {
            let p = alert["participantKey"].as_str().ok_or(INVALID)?;
            let time = |k: &str| {
                alert[k]
                    .as_str()
                    .and_then(|s| s.parse::<Instant>().ok())
                    .ok_or(INVALID)
            };
            let start = time("startUtc")?;
            let end = time("endUtc")?;
            if edited
                .iter()
                .any(|e| e.contains("participantKeys", p) && e.start < end && e.end > start)
            {
                problems.push(alert)
            }
        }
        problems.extend(
            invalid
                .into_iter()
                .filter(|(v, _)| ids.contains(v.id.as_str()))
                .map(|(_, issue)| issue),
        );
        let changes=edits.iter().flat_map(|edit|edit.value.exceptions.iter()).map(|e|json!({
            "originalStartLocal":e.original_start_local,"cancelled":e.cancelled,
            "start":e.replacement.as_ref().map(|r|&r.start_local),"end":e.replacement.as_ref().map(|r|&r.end_local)
        })).collect::<Vec<_>>();
        Ok(
            json!({"requiresCorrection":problems.iter().any(|p|p["kind"]=="invalid-occurrence"||p["kind"]=="tour-time-invalid"),
            "requiresConfirmation":problems.iter().any(confirm),"conflictFingerprint":fingerprint(&problems)?,
            "issues":problems,"exceptions":changes,"occurrences":edited.iter().map(|e|&e.record).collect::<Vec<_>>(),
            "checkedFrom":resources.from.to_string(),"checkedTo":resources.to.to_string()}),
        )
    }
}
