use super::*;
use glpi_pilot::copies::lists::mapping::norm;

pub(in crate::ui::original::records_cache::personal) fn audience(row: &[Value]) -> &'static str {
    let private = |s: &str| matches!(s, "prive" | "privee" | "private" | "internal");
    let visibility = norm(at(row, 5));
    if visibility == "ambigue" {
        "Visibilité à vérifier"
    } else if private(&visibility) || at(row, 4).split(['\r', '\n']).any(|s| private(&norm(s))) {
        "Privé"
    } else {
        ""
    }
}

fn display(raw: &Value, index: usize, timeline: bool, changed: &BTreeSet<&str>) -> Local<Value> {
    let row = array(raw)?;
    let mut values = Vec::with_capacity(row.len());
    let mut truncated = Vec::new();
    for (column, cell) in row.iter().enumerate() {
        let text = cell.as_str().ok_or(BAD)?;
        if text.len() <= 12_000 {
            values.push(cell.clone());
            continue;
        }
        let (preview, short) = clip([text], 12_000);
        if short {
            truncated.push(column)
        }
        values.push(Value::String(preview));
    }
    let occurred = if timeline {
        dates::occurrence(at(row, 1)).map(|(_, stamp)| stamp)
    } else {
        None
    };
    let withheld = if timeline { audience(row) } else { "" };
    // Fingerprints describe complete untrimmed cells, not the clipped values.
    let highlighted =
        !changed.is_empty() && changed.contains(crate::hash(team::wire(raw, false)?).as_str());
    Ok(
        json!({"index":index,"values":values,"truncatedColumns":truncated,
        "occurredAt":occurred,"changed":highlighted,"withheld":withheld}),
    )
}

pub(super) fn section(
    a: &Value,
    sections: &[Value],
    read_at: &Value,
    changes: &Value,
) -> Local<Value> {
    let index = number(
        a,
        "sectionIndex",
        0,
        0,
        sections.len().saturating_sub(1) as i64,
    )? as usize;
    let section = sections.get(index).ok_or("Aucune rubrique collectée.")?;
    let data = &section["data"];
    let rows = array(&data["rows"])?;
    let timeline = section["kind"] == "timeline";
    let mut page = number(a, "page", 0, 0, 100000)? as usize;
    let size = number(a, "pageSize", 50, 1, 100)? as usize;
    let search = text(a, "search")?;
    let kind = text(a, "type")?.to_lowercase();
    let author = text(a, "author")?;
    let from = dates::bound(a, "from")?;
    let to = dates::bound(a, "to")?;
    if matches!((from,to),(Some(f),Some(t)) if f>t) {
        return Err("La fin du filtre précède son début.");
    }
    let focus = number(
        a,
        "focusRowIndex",
        -1,
        -1,
        rows.len().saturating_sub(1) as i64,
    )?;
    let mut types = Vec::new();
    let mut unreadable = 0usize;
    let mut indices = Vec::new();
    for (i, raw) in rows.iter().enumerate() {
        let row = array(raw)?;
        if timeline {
            if !row.is_empty() && types.len() < 100 {
                let name = at(row, 0);
                if !types.contains(&name) {
                    types.push(name)
                }
            }
            if (!kind.is_empty() && at(row, 0).to_lowercase() != kind)
                || (!author.is_empty() && !contains(at(row, 2), author))
            {
                continue;
            }
            // Invalid dates count only inside the type and author selection.
            // Free-text matching is applied after date filtering.
            if from.is_some() || to.is_some() {
                let Some((date, _)) = dates::occurrence(at(row, 1)) else {
                    unreadable += 1;
                    continue;
                };
                if from.is_some_and(|f| date < f) || to.is_some_and(|t| date > t) {
                    continue;
                }
            }
        }
        if !search.is_empty()
            && !row
                .iter()
                .filter_map(Value::as_str)
                .any(|s| contains(s, search))
        {
            continue;
        }
        if i as i64 == focus {
            page = indices.len() / size
        }
        indices.push(i);
    }
    let key = ["tabKey", "name", "kind"]
        .into_iter()
        .filter_map(|k| section[k].as_str())
        .filter(|s| !s.trim().is_empty())
        .collect::<Vec<_>>()
        .join(" · ");
    let changed = changes["newOrChangedRows"][key.as_str()]
        .as_array()
        .into_iter()
        .flatten()
        .filter_map(Value::as_str)
        .collect::<BTreeSet<_>>();
    let total = indices.len();
    let anchor = if timeline && a["publicGuide"] == true && a["anchorSection"] == key {
        guide::locate(data, &indices, a["anchorMark"].as_str().unwrap_or_default())?
    } else {
        None
    };
    if a["resumeAnchor"] == true
        && let Some(i) = anchor
    {
        page = indices.binary_search(&i).map_err(|_| BAD)? / size;
    }
    let mut visible = indices
        .iter()
        .copied()
        .skip(page * size)
        .take(size)
        .map(|i| display(&rows[i], i, timeline, &changed))
        .collect::<Local<Vec<_>>>()?;
    let guide = if timeline && a["publicGuide"] == true {
        guide::project(
            data,
            &indices,
            &mut visible,
            !search.is_empty()
                || !kind.is_empty()
                || !author.is_empty()
                || from.is_some()
                || to.is_some(),
        )?
    } else {
        Value::Null
    };
    let mut result = json!({"sectionIndex":index,"key":key,"readAt":read_at,
        "name":section["name"],"kind":section["kind"],"headers":data["headers"],"total":total,
        "page":page,"pageSize":size,"unreadableDates":unreadable,"complete":data["complete"],
        "warnings":data["warnings"],"previousReadAt":changes["previousReadAt"],
        "changedRowsComplete":changes["rowComparisonComplete"]==true,"types":types,"rows":visible});
    if !guide.is_null() {
        result["guide"] = guide;
        result["guide"]["anchor"] = json!(anchor);
    }
    Ok(result)
}
