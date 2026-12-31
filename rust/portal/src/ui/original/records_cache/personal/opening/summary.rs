//! Projection of a verified TicketDetailResult for the original ticket view.
//! Only observed fields are reported. A detail is neither refreshed nor
//! persisted by reading a summary.
use super::super::sections::clip;
use super::*;
use chrono::{NaiveDateTime, Timelike};
use glpi_pilot::{copies::lists::mapping::norm, ticket::treatment::contains};
use std::collections::BTreeMap;

mod insights;
pub(in crate::ui::original::records_cache::personal) use insights::report;
mod observations;
pub(in crate::ui::original) use observations::observations;
#[cfg(test)]
mod tests;

fn text<'a>(v: &'a Value, k: &str) -> &'a str {
    v[k].as_str().unwrap_or_default()
}
fn list<'a>(v: &'a Value, k: &str) -> &'a [Value] {
    v[k].as_array().map_or(&[], Vec::as_slice)
}
fn at(row: &[Value], i: usize) -> &str {
    row.get(i).and_then(Value::as_str).unwrap_or_default()
}

fn local(when: DateTime<FixedOffset>) -> Local<NaiveDateTime> {
    crate::schedule::local_time(when.timestamp())
        .and_then(|v| v.with_nanosecond(when.timestamp_subsec_nanos()))
        .ok_or(BAD)
}

fn date(raw: &str) -> Option<NaiveDateTime> {
    glpi_pilot::history::parse_date(raw)
        .or_else(|| local(DateTime::parse_from_rfc3339(raw.trim()).ok()?).ok())
}

pub(in crate::ui::original) fn section_key(section: &Value) -> String {
    ["tabKey", "name", "kind"]
        .into_iter()
        .map(|k| text(section, k))
        .filter(|s| !s.trim().is_empty())
        .collect::<Vec<_>>()
        .join(" · ")
}

pub(in crate::ui::original) fn row_fingerprint(row: &Value) -> Local<String> {
    Ok(crate::hash(team::wire(row, false)?))
}

// Keep the first occurrence of a group and the first row at equal timestamps.
// Fields mentioning a deadline are displayed separately from task evidence.
pub(in crate::ui::original) fn treatment_summary(detail: &Value) -> Local<Vec<[String; 2]>> {
    let read = local(instant(&detail["readAt"]).ok_or(BAD)?)?;
    let sections = list(detail, "sections");
    let pending = list(detail, "tabs")
        .iter()
        .filter(|v| v["loaded"] != true)
        .count();
    let mut result = vec![
        [
            "Lecture".to_owned(),
            read.format("%d/%m/%Y %H:%M:%S").to_string(),
        ],
        [
            "Couverture".to_owned(),
            format!(
                "{} sections lues ; {pending} onglets non lus. L’exhaustivité du ticket n’est pas confirmée.",
                sections.len()
            ),
        ],
    ];
    let mut counts = Vec::<(&str, usize)>::new();
    let mut groups = BTreeMap::new();
    let kinds = ["Suivi", "Tâche", "Solution", "Validation"];
    let mut last: [Option<(NaiveDateTime, &[Value])>; 4] = [None; 4];
    for s in sections.iter().filter(|s| s["kind"] == "timeline") {
        for raw in list(&s["data"], "rows") {
            let row = raw.as_array().ok_or(BAD)?;
            let name = row.first().and_then(Value::as_str).unwrap_or("Type absent");
            let index = *groups.entry(name).or_insert_with(|| {
                counts.push((name, 0));
                counts.len() - 1
            });
            counts[index].1 += 1;
            if row.len() < 4 {
                continue;
            }
            let Some(time) = date(at(row, 1)) else {
                continue;
            };
            for (slot, kind) in last.iter_mut().zip(kinds) {
                if contains(name, kind) && slot.as_ref().is_none_or(|(prior, _)| time > *prior) {
                    *slot = Some((time, row));
                }
            }
        }
    }
    for (name, count) in counts {
        result.push([format!("{name} · entrées lues"), count.to_string()]);
    }
    for (kind, entry) in kinds.into_iter().zip(last) {
        if let Some((_, row)) = entry {
            result.push([
                format!("{kind} · dernière entrée datée lue"),
                format!("{} · {}\n{}", at(row, 1), at(row, 2), at(row, 3)),
            ]);
        }
    }
    let fields = sections
        .iter()
        .filter(|s| s["kind"] == "fields")
        .flat_map(|s| list(&s["data"], "rows"))
        .filter_map(Value::as_array)
        .filter(|row| {
            row.len() >= 2
                && ["attente", "validation", "échéance"]
                    .iter()
                    .any(|name| contains(at(row, 0), name))
        });
    for row in fields.take(20) {
        result.push([format!("{} · champ lu", at(row, 0)), at(row, 1).to_owned()]);
    }
    result.extend(insights::summary(detail, read)?);
    Ok(result)
}

fn unread(detail: &Value, changes: &Value) -> Local<Value> {
    if changes["previousReadAt"].is_null() {
        return Ok(Value::Null);
    }
    let mut total = 0usize;
    // Keep only the first 20 by date, stable across equal dates and sections.
    let mut first = BTreeMap::new();
    for s in list(detail, "sections")
        .iter()
        .filter(|s| matches!(s["kind"].as_str(), Some("timeline" | "fields")))
    {
        let key = section_key(s);
        let hashes = list(&changes["newOrChangedRows"], &key)
            .iter()
            .filter_map(Value::as_str)
            .collect::<BTreeSet<_>>();
        if hashes.is_empty() {
            continue;
        }
        for (index, raw) in list(&s["data"], "rows").iter().enumerate() {
            let row = raw.as_array().ok_or(BAD)?;
            if row.len() < 2 || !hashes.contains(row_fingerprint(raw)?.as_str()) {
                continue;
            }
            let label = norm(at(row, 0));
            let (time, label, message) = if s["kind"] == "timeline"
                && row.len() >= 4
                && (label.contains("suivi") || label.contains("followup"))
            {
                (
                    date(at(row, 1)).unwrap_or(NaiveDateTime::MIN),
                    "Suivi".to_owned(),
                    clip([at(row, 1), " · ", at(row, 3)], 200).0,
                )
            } else if s["kind"] == "fields"
                && ["priorit", "echeance", "due date", "temps de resolution"]
                    .iter()
                    .any(|&k| label.contains(k))
            {
                (
                    NaiveDateTime::MAX,
                    clip([at(row, 0)], 80).0,
                    clip([at(row, 1)], 120).0,
                )
            } else {
                continue;
            };
            total += 1;
            first.insert(
                (time, total),
                json!({"key":key,"index":index,"label":label,"text":message}),
            );
            if first.len() > 20 {
                first.pop_last();
            }
        }
    }
    Ok(json!({"count":total,"rows":first.into_values().collect::<Vec<_>>()}))
}

pub(in crate::ui::original::records_cache::personal) fn change_view(
    changes: &Value,
) -> Local<Value> {
    if changes.is_null() {
        return Ok(Value::Null);
    }
    let added = list(changes, "addedSections");
    let changed = list(changes, "changedSections");
    let missing = list(changes, "missingSections");
    let summary = if changes["previousReadAt"].is_null() {
        "Première lecture mémorisée.".to_owned()
    } else {
        let at = local(instant(&changes["previousReadAt"]).ok_or(BAD)?)?;
        format!(
            "Depuis le {} : {} rubrique(s) nouvelle(s), {} modifiée(s), {} non relue(s).",
            at.format("%d/%m à %H:%M"),
            added.len(),
            changed.len(),
            missing.len()
        )
    };
    Ok(
        json!({"previousReadAt":changes["previousReadAt"],"summary":summary,
        "addedSections":added,"changedSections":changed,"missingSections":missing,
        "rowComparisonComplete":changes["rowComparisonComplete"]!=false}),
    )
}

pub(super) fn populate(result: &mut Value, detail: &Value, changes: &Value) -> Local<()> {
    let summary = treatment_summary(detail)?
        .into_iter()
        .map(|pair| {
            pair.map(|s| {
                if s.len() <= 12_000 {
                    s
                } else {
                    clip([s.as_str()], 12_000).0
                }
            })
        })
        .collect::<Vec<_>>();
    let tabs = list(detail, "tabs")
        .iter()
        .map(|tab| select(tab, &["key", "name", "category", "loaded", "isActive"]))
        .collect::<Vec<_>>();
    let sections=list(detail,"sections").iter().enumerate().map(|(index,s)|{
        let data=&s["data"];
        json!({"index":index,"key":section_key(s),"name":s["name"],"kind":s["kind"],"tabKey":text(s,"tabKey"),
            "tabName":text(s,"tabName"),"rows":list(data,"rows").len(),"complete":data["complete"],"readAt":data["extractedAt"]})
    }).collect::<Vec<_>>();
    let unread = unread(detail, changes)?;
    let changes = change_view(changes)?;
    result["title"] = detail["title"].clone();
    result["warnings"] = json!(list(detail, "warnings"));
    result["summary"] = json!(summary);
    result["tabs"] = Value::Array(tabs);
    result["sections"] = Value::Array(sections);
    result["changes"] = changes;
    result["unread"] = unread;
    Ok(())
}
