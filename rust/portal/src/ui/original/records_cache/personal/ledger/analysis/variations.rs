//! Explain only the last comparable transition. Statistics need four counts,
//! not the contributor lists for every metric for every day in the archive.
use super::*;
use crate::ui::original::records_cache::alerts::{self, Metric};

fn observe(doc: &Doc, work: &Work<'_>, detail: bool) -> Local<Vec<Metric>> {
    let data = &doc.data;
    let table =
        List::from_snapshot(data.headers.clone(), data.rows.clone()).map_err(|_| TOO_LARGE)?;
    let opened = crate::schedule::local_time(doc.at.timestamp()).ok_or(BROKEN)?;
    let mut source = demo::tableaux::Source::local(&table, &Value::Null, "", opened, &doc.map);
    let mut queries = demo::requetes::State::original();
    if detail {
        if data.queries.is_some() {
            queries.refresh(data.queries.clone())?;
        }
        source.queries = queries.library();
    }
    let settings =
        json!({"dashboard":data.dashboard.as_ref().unwrap_or(&work.settings["dashboard"])});
    alerts::observed(source, &settings, doc.at, work.role, detail)
}

struct Tickets<'a> {
    ids: Vec<String>,
    unique: HashSet<String>,
    values: &'a [Metric],
}
impl<'a> Tickets<'a> {
    fn from(doc: &Doc, values: &'a [Metric]) -> Local<Self> {
        let id = *doc.cols.get("id").ok_or(BROKEN)?;
        let ids = doc
            .data
            .rows
            .iter()
            .map(|row| normalize_id(row.get(id)?))
            .collect::<Option<Vec<String>>>()
            .ok_or(BROKEN)?;
        let unique = ids.iter().cloned().collect::<HashSet<_>>();
        if unique.len() != ids.len() {
            return Err(BROKEN);
        }
        Ok(Self {
            ids,
            unique,
            values,
        })
    }
    fn members(&self, metric: &Metric) -> Local<HashSet<&str>> {
        metric
            .rows
            .iter()
            .map(|&i| self.ids.get(i).map(String::as_str).ok_or(BROKEN))
            .collect()
    }
    fn delta(&self, after: &Tickets<'_>, report: &mut Report) -> Local<()> {
        for current in after.values {
            let Some(previous) = self.values.iter().find(|m| m.key == current.key) else {
                continue;
            };
            let (Some(a), Some(b)) = (previous.value, current.value) else {
                continue;
            };
            let old = self.members(previous)?;
            let new = after.members(current)?;
            let entered = new.difference(&old).count();
            let left = old.difference(&new).count();
            let changed = new
                .difference(&old)
                .filter(|&&id| self.unique.contains(id))
                .count()
                + old
                    .difference(&new)
                    .filter(|&&id| after.unique.contains(id))
                    .count();
            let exact = matches!(current.unit.as_str(), "tickets" | "lignes")
                && b == new.len() as f64
                && a == old.len() as f64;
            let note = if exact {
                format!(
                    "Décomposition exacte : +{entered} contributeurs −{left}; {changed} changements de cohorte parmi les tickets communs. Le vieillissement calendaire participe aux seuils."
                )
            } else {
                "Agrégat non additif : valeurs recalculées sur chaque échantillon. Les changements de contributeurs sont affichés sans attribuer artificiellement l’écart à chaque ticket.".into()
            };
            report.variations.push(
                json!({"metric":current.key,"label":current.label,"before":a,"after":b,
                "enteredContributors":entered,"leftContributors":left,"changedContributors":changed,
                "explainedDelta":exact.then_some(entered as i64-left as i64),"note":note}),
            );
        }
        Ok(())
    }
}
pub(super) fn calculate(
    work: &Work<'_>,
    docs: &mut [Doc],
    cadence: i64,
    report: &mut Report,
) -> Local<()> {
    let last = docs.len().checked_sub(1).ok_or(BROKEN)?;
    let mut start = last;
    while start > 0
        && comparable(&docs[start - 1].meta, &docs[start].meta)
        && interval_within(docs[start - 1].at, docs[start].at, cadence)
    {
        start -= 1;
    }
    let explain = report
        .movements
        .last()
        .is_some_and(|v| v["comparable"] == true);
    let mut pair = Vec::new();
    for (i, doc) in docs.iter_mut().enumerate().skip(start) {
        let detail = explain && i + 1 >= last;
        if !detail && doc.meta["state"] != "Comparable" {
            continue;
        }
        let metrics = observe(doc, work, detail)?;
        doc.counters = Value::Object(
            metrics
                .iter()
                .filter(|v| matches!(v.key.as_str(), "total" | "active" | "overdue" | "high"))
                .map(|v| (v.key.clone(), json!(v.value)))
                .collect(),
        );
        if detail {
            pair.push(metrics);
        }
    }
    if let [a, b] = &pair[..] {
        let previous = Tickets::from(&docs[last - 1], a)?;
        let current = Tickets::from(&docs[last], b)?;
        previous.delta(&current, report)?;
    }
    Ok(())
}
