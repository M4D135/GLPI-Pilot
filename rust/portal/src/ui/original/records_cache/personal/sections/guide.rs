//! Optional reader tools. Work on the whole authorized section, never the
//! page alone. Do not copy contents, authors or inferred visibility to the guide.
use super::*;
use chrono::NaiveDate;

fn native(data: &Value) -> bool {
    data["headers"].as_array().is_some_and(|headers| {
        headers.len() >= 6
            && [
                "Type",
                "Date",
                "Auteur",
                "Contenu",
                "Informations",
                "Visibilité",
            ]
            .iter()
            .zip(headers)
            .all(|(label, h)| h == *label)
            && !headers[6..].iter().any(|h| {
                h.as_str()
                    .is_some_and(|v| v.trim().to_lowercase() == "visibilité")
            })
    })
}

fn public(row: &[Value]) -> bool {
    matches!(at(row, 0), "Suivi" | "Solution")
        && at(row, 5) == "Publique"
        && page::audience(row).is_empty()
        && !at(row, 3).trim().is_empty()
}

// Signed day differences on calendar dates, avoiding DST artifacts. Only
// display a gap on a complete unfiltered reading with known public dates.
pub(super) fn project(
    data: &Value,
    indices: &[usize],
    page_rows: &mut [Value],
    filtered: bool,
) -> Local<Value> {
    if !native(data) {
        return Ok(Value::Null);
    }
    let rows = array(&data["rows"])?;
    let mut dated = Vec::new();
    let mut no_date = false;
    let mut uncertain = false;
    for &i in indices {
        let row = array(rows.get(i).ok_or(BAD)?)?;
        if !matches!(at(row, 0), "Suivi" | "Solution") {
            continue;
        }
        if !public(row) {
            if page::audience(row) != "Privé" {
                uncertain = true;
            }
            continue;
        }
        let Some((day, stamp)) = dates::occurrence(at(row, 1)) else {
            no_date = true;
            continue;
        };
        let stamp = stamp.get(..19).ok_or(BAD)?.to_owned();
        dated.push((day, stamp, i));
    }
    dated.sort_unstable();
    let complete = data["complete"] == true
        && !filtered
        && !no_date
        && !uncertain
        && data["warnings"].as_array().is_some_and(Vec::is_empty);
    let mut gaps = Vec::new();
    let mut previous: Option<NaiveDate> = None;
    for (day, _, i) in &dated {
        if complete && let Some(before) = previous {
            let empty = (*day - before).num_days() - 1;
            if empty >= 1 {
                gaps.push((*i, empty));
            }
        }
        previous = Some(*day);
    }
    let last = dated
        .last()
        .filter(|(_, stamp, _)| {
            !no_date && dated.iter().rev().nth(1).is_none_or(|(_, t, _)| t != stamp)
        })
        .map(|(_, _, i)| *i);
    for entry in page_rows {
        let i = entry["index"].as_u64().ok_or(BAD)? as usize;
        if let Some((_, n)) = gaps.iter().find(|(j, _)| *j == i) {
            entry["quietDays"] = json!(n);
        }
        let raw = rows.get(i).ok_or(BAD)?;
        if public(array(raw)?) {
            entry["publicMark"] = json!(fingerprint(raw)?);
        }
    }
    Ok(json!({"complete":complete,"last":last,"partial":!complete}))
}

/// Index is not evidence. Find the exact public row again after prepended
/// events, and fail closed on missing, reclassified or duplicated content.
pub(super) fn locate(data: &Value, indices: &[usize], mark: &str) -> Local<Option<usize>> {
    if mark.len() != 64 || !mark.bytes().all(|b| b.is_ascii_hexdigit()) || !native(data) {
        return Ok(None);
    }
    let mut found = None;
    for (i, raw) in array(&data["rows"])?.iter().enumerate() {
        if public(array(raw)?) && fingerprint(raw)? == mark {
            if found.is_some() {
                return Ok(None);
            }
            found = Some(i);
        }
    }
    Ok(found.filter(|i| indices.binary_search(i).is_ok()))
}

pub(super) fn fingerprint(raw: &Value) -> Local<String> {
    Ok(crate::hash(team::wire(raw, false)?))
}

#[cfg(test)]
mod tests {
    use super::*;
    fn event(day: &str, visibility: &str) -> Value {
        json!(["Suivi", day, "A", "Observation", "", visibility])
    }
    fn section() -> Value {
        json!({"headers":["Type","Date","Auteur","Contenu","Informations","Visibilité"],
        "complete":true,"warnings":[],
        "rows":[event("02/02/2026","Publique"),event("10/01/2026","Privée"),event("01/01/2026","Publique")]})
    }
    #[test]
    fn guide_uses_real_calendar_gaps_and_explicit_public_rows_only() {
        let mut data = section();
        let mut visible = [json!({"index":0}), json!({"index":1})];
        let got = project(&data, &[0, 1, 2], &mut visible, false).unwrap();
        assert_eq!(got["last"], 0);
        assert_eq!(visible[0]["quietDays"], 31);
        assert!(visible[1].get("publicMark").is_none());
        let mark = visible[0]["publicMark"].clone();
        assert!(mark.is_string());
        data["rows"]
            .as_array_mut()
            .unwrap()
            .insert(0, event("26/02/2026", "Publique"));
        let mut moved = [json!({"index":1})];
        let got = project(&data, &[0, 1, 2, 3], &mut moved, false).unwrap();
        assert_eq!(got["last"], 0);
        assert_eq!(moved[0]["publicMark"], mark);
        data["rows"][1][3] = json!("révision");
        assert_ne!(fingerprint(&data["rows"][1]).unwrap(), mark);
    }
    #[test]
    fn guide_no_inference_for_missing_dates_conflicting_flags_or_scope() {
        for flag in ["", "Ambiguë", "Inconnue", "Publique"] {
            let mut data = section();
            data["rows"][0][5] = json!(flag);
            if flag == "Publique" {
                data["rows"][0][4] = json!("Info\nPrivé");
            }
            let mut target = [json!({"index":0})];
            let got = project(&data, &[0, 1, 2], &mut target, false).unwrap();
            assert!(target[0].get("publicMark").is_none());
            assert_eq!(got["last"], 2);
        }
        let mut data = section();
        data["rows"][0][1] = json!("date inconnue");
        let got = project(&data, &[0, 1, 2], &mut [], false).unwrap();
        assert_eq!(got["complete"], false);
        assert!(got["last"].is_null());
        for case in 0..4 {
            let mut data = section();
            match case {
                0 => data["complete"] = json!(false),
                1 => data["warnings"] = json!(["détail partiel"]),
                2 => data["rows"][1][5] = json!("Ambiguë"),
                _ => (),
            }
            let mut target = [json!({"index":0})];
            let got = project(&data, &[0, 1, 2], &mut target, case == 3).unwrap();
            assert_eq!(got["complete"], false);
            assert!(target[0].get("quietDays").is_none());
        }
    }
    #[test]
    fn guide_marker_follows_only_unambiguous_accessible_public_contents() {
        let mut data = section();
        let mark = fingerprint(&data["rows"][2]).unwrap();
        data["rows"]
            .as_array_mut()
            .unwrap()
            .insert(0, event("26/02/2026", "Publique"));
        assert_eq!(locate(&data, &[0, 1, 2, 3], &mark).unwrap(), Some(3));
        assert_eq!(locate(&data, &[0, 1, 2], &mark).unwrap(), None);
        data["rows"][0] = data["rows"][3].clone();
        assert_eq!(locate(&data, &[1, 2, 3], &mark).unwrap(), None);
        for i in [0, 3] {
            data["rows"][i][5] = json!("Privée");
        }
        assert_eq!(locate(&data, &[0, 1, 2, 3], &mark).unwrap(), None);
    }
    #[test]
    fn guide_whole_section_spans_more_than_two_pages() {
        let mut data = section();
        data["rows"] = json!(vec![event("01/01/2026", "Publique"); 152]);
        data["rows"][151] = event("02/02/2026", "Publique");
        let args = json!({"publicGuide":true,"pageSize":50});
        let sections = [json!({"kind":"timeline","data":data})];
        let got = page::section(&args, &sections, &Value::Null, &Value::Null).unwrap();
        assert_eq!(got["guide"]["last"], 151);
        assert_eq!(got["rows"].as_array().unwrap().len(), 50);
        let got = page::section(
            &json!({"publicGuide":true,"focusRowIndex":151}),
            &sections,
            &Value::Null,
            &Value::Null,
        )
        .unwrap();
        assert_eq!(got["page"], 3);
        assert_eq!(got["rows"][1]["quietDays"], 31);
        let legacy = page::section(&json!({}), &sections, &Value::Null, &Value::Null).unwrap();
        assert!(legacy.get("guide").is_none() && legacy["rows"][0].get("publicMark").is_none());
    }
}
