use super::demo::correspondance::State as Mapping;
use glpi_pilot::copies::lists::List;
use serde_json::{Value, json};
use std::collections::BTreeSet;

const BAD: &str = "Arguments invalides.";
const UNSUPPORTED: &str = "Opération non prise en charge dans cette source.";
const WRITE: &str = "Écriture non prise en charge dans cette source.";
const CONTEXT: &str = "Contexte non pris en charge dans cette source.";
pub(super) const REVISION: &str = "Le relevé a changé. Actualisez cet écran avant de poursuivre.";

pub(super) fn call(
    table: &mut List,
    session: &Value,
    op: &str,
    args: &Value,
) -> Result<Value, &'static str> {
    mapped(table, session, op, args, &Mapping::default())
}
mod return_to;

pub(super) fn mapped(
    table: &mut List,
    session: &Value,
    op: &str,
    args: &Value,
    mapping: &Mapping,
) -> Result<Value, &'static str> {
    mapped_in(table, session, op, args, mapping, None)
}

pub(super) fn mapped_in(
    table: &mut List,
    session: &Value,
    op: &str,
    args: &Value,
    mapping: &Mapping,
    scope: Option<&str>,
) -> Result<Value, &'static str> {
    if session["loaded"] != true
        || !(session["demo"] == true
            || (session["sourceKind"] == "browser"
                && session["provenance"]["scopeVerified"] == true
                && session["complete"] == true)
            || session["fileSource"] == true
            || session["cachedSource"] == true
            || session["testMode"] == true)
        || !session["revision"].is_u64()
        || !args.is_object()
    {
        return Err(CONTEXT);
    }
    if (args.get("revision").is_some()
        || op == "records.cell"
        || ["indices", "transform", "locateRow", "rows", "returnTo"]
            .iter()
            .any(|k| args.get(k).is_some()))
        && args["revision"] != session["revision"]
    {
        return Err(REVISION);
    }
    match op {
        "records.list" => list(table, session, args, mapping, scope),
        "records.cell" => cell(table, args, session, mapping),
        "records.basket" => basket(table, args, session),
        "records.columns" => columns(table, session, args),
        "records.views" => Ok(Value::Array(vec![])),
        "records.schema" => schema(args),
        _ => Err(UNSUPPORTED),
    }
}

fn num(value: &Value) -> Option<usize> {
    usize::try_from(value.as_u64()?).ok()
}
fn get_usize(args: &Value, key: &str, default: usize) -> Result<usize, &'static str> {
    match args.get(key) {
        None => Ok(default),
        Some(value) => num(value).ok_or(BAD),
    }
}

fn get_bool(args: &Value, key: &str, default: bool) -> Result<bool, &'static str> {
    match args.get(key) {
        None => Ok(default),
        Some(value) => value.as_bool().ok_or(BAD),
    }
}

fn parse_indices(args: &Value, key: &str) -> Result<Option<Vec<usize>>, &'static str> {
    let Some(value) = args.get(key) else {
        return Ok(None);
    };
    if value.is_null() {
        return Ok(None);
    }
    let Some(array) = value.as_array() else {
        return Err(BAD);
    };
    if array.len() > 1_000_000 {
        return Err("Sélection de lignes invalide.");
    }
    array
        .iter()
        .map(num)
        .collect::<Option<Vec<_>>>()
        .map(Some)
        .ok_or(BAD)
}

fn same(x: &str, y: &str) -> bool {
    use glpi_pilot::ticket::treatment::contains;
    let (x, y) = (x.trim(), y.trim());
    contains(x, y) && contains(y, x)
        || (x
            .parse::<u64>()
            .ok()
            .is_some_and(|n| y.parse::<u64>() == Ok(n)))
}

fn ordered<T: PartialOrd>(a: Option<T>, b: Option<T>, desc: bool) -> std::cmp::Ordering {
    use std::cmp::Ordering;
    match (a, b) {
        (Some(a), Some(b)) => {
            let cmp = a.partial_cmp(&b).unwrap_or(Ordering::Equal);
            if desc { cmp.reverse() } else { cmp }
        }
        (Some(_), None) => Ordering::Less,
        (None, Some(_)) => Ordering::Greater,
        _ => Ordering::Equal,
    }
}

pub(super) fn transform(args: &Value, count: usize) -> Result<Value, &'static str> {
    const LIMIT: &str = "La vue accepte 12 filtres et 4 niveaux de tri.";
    const FILTER: &str = "Un filtre de colonne est invalide.";
    const SORT: &str = "Un niveau de tri est invalide ou répété.";
    let Some(value) = args.get("transform") else {
        return Ok(json!({"filters":[],"sorts":[]}));
    };
    if !value.is_object() {
        return Err(BAD);
    }
    let steps = |key: &str, n: usize| -> Result<&[Value], &'static str> {
        match value.get(key) {
            None => Ok(&[]),
            Some(Value::Array(rows)) if rows.len() <= n => Ok(rows),
            _ => Err(LIMIT),
        }
    };
    let (filters, sorts) = (steps("filters", 12)?, steps("sorts", 4)?);
    let column = |rule: &Value, message: &'static str| {
        if !rule.is_object() {
            return Err(message);
        }
        get_usize(rule, "column", 0)
            .ok()
            .filter(|c| *c < count)
            .ok_or(message)
    };
    let mut predicates = Vec::new();
    for rule in filters {
        let col = column(rule, FILTER)?;
        let text = rule
            .get("value")
            .map_or(Some(""), Value::as_str)
            .filter(|s| s.encode_utf16().count() <= 2000)
            .ok_or(FILTER)?;
        let op = rule
            .get("operator")
            .map_or(Some("contains"), Value::as_str)
            .ok_or(FILTER)?;
        if !matches!(
            op,
            "contains"
                | "not-contains"
                | "eq"
                | "ne"
                | "empty"
                | "not-empty"
                | "gt"
                | "lt"
                | "before"
                | "after"
        ) {
            return Err(FILTER);
        }
        predicates.push(json!({"column":col,"operator":op,"value":text}));
    }
    let mut keys = BTreeSet::new();
    let mut order = Vec::new();
    for rule in sorts {
        let col = column(rule, SORT)?;
        let desc = get_bool(rule, "descending", false)?;
        let kind = rule
            .get("type")
            .map_or(Some("text"), Value::as_str)
            .ok_or(SORT)?;
        if !matches!(kind, "number" | "date" | "text") || !keys.insert(col) {
            return Err(SORT);
        }
        order.push(json!({"column":col,"descending":desc,"type":kind}));
    }
    Ok(json!({"filters":predicates,"sorts":order}))
}
fn transform_mapped(
    table: &List,
    indices: &mut Vec<usize>,
    args: &Value,
    mapping: &Mapping,
) -> Result<(), &'static str> {
    use glpi_pilot::ticket::treatment::contains;
    let status = args
        .get("statusScope")
        .map_or(Some("all"), Value::as_str)
        .ok_or(BAD)?;
    if !matches!(status, "all" | "active" | "completed" | "unknown") {
        return Err("Périmètre de statut inconnu.");
    }
    if status != "all" {
        let column = mapping.indices(&table.headers).get("status").copied();
        indices.retain(|&i| {
            let code = column.and_then(|k| table.rows()[i].get(k)).map_or(0, |v| {
                crate::signals::status(mapping.normalize("status", v))
            });
            let state = match code {
                1..=4 => "active",
                5 | 6 => "completed",
                _ => "unknown",
            };
            status == state
        });
    }
    if args.get("transform").is_none() {
        return Ok(());
    }
    let value = transform(args, table.headers.len())?;
    let filters = value["filters"].as_array().ok_or(BAD)?;
    let sorts = value["sorts"].as_array().ok_or(BAD)?;
    for rule in filters {
        let col = num(&rule["column"]).ok_or(BAD)?;
        let text = rule["value"].as_str().ok_or(BAD)?;
        let op = rule["operator"].as_str().ok_or(BAD)?;
        indices.retain(|&i| {
            let x = &table.rows()[i][col];
            match op {
                "contains" | "not-contains" => contains(x, text) == (op == "contains"),
                "eq" | "ne" => same(x, text) == (op == "eq"),
                "empty" | "not-empty" => x.trim().is_empty() == (op == "empty"),
                "gt" | "lt" => mapping
                    .preview_number(x)
                    .zip(mapping.preview_number(text))
                    .is_some_and(|(x, y)| if op == "gt" { x > y } else { x < y }),
                _ => mapping
                    .date(x)
                    .zip(mapping.date(text))
                    .is_some_and(|(x, y)| if op == "before" { x < y } else { x > y }),
            }
        });
    }
    if !sorts.is_empty() {
        indices.sort_unstable()
    }
    for rule in sorts.iter().rev() {
        let col = num(&rule["column"]).ok_or(BAD)?;
        let desc = rule["descending"].as_bool().ok_or(BAD)?;
        let kind = rule["type"].as_str().ok_or(BAD)?;
        indices.sort_by(|&a, &b| {
            let x = &table.rows()[a][col];
            let y = &table.rows()[b][col];
            match kind {
                "number" => ordered(mapping.preview_number(x), mapping.preview_number(y), desc),
                "date" => ordered(mapping.date(x), mapping.date(y), desc),
                _ => ordered(
                    (!x.trim().is_empty()).then(|| x.to_lowercase()),
                    (!y.trim().is_empty()).then(|| y.to_lowercase()),
                    desc,
                ),
            }
        })
    }
    Ok(())
}

pub(super) fn scope(
    table: &List,
    args: &Value,
    basket_only: bool,
) -> Result<Vec<usize>, &'static str> {
    let mut out: Vec<usize> = match parse_indices(args, "indices")? {
        Some(values) => {
            if values.iter().any(|i| *i >= table.rows().len()) {
                return Err("Sélection de lignes invalide.");
            }
            let mut seen = BTreeSet::new();
            values.into_iter().filter(|i| seen.insert(*i)).collect()
        }
        None => (0..table.rows().len()).collect(),
    };
    if basket_only {
        let basket = table.basket();
        out.retain(|i| basket.contains(i));
    }
    Ok(out)
}

fn number_rows(table: &List, args: &Value, mapping: &Mapping) -> Result<Value, &'static str> {
    let Some(value) = args.get("numbers") else {
        return Ok(Value::Null);
    };
    let mut wanted: BTreeSet<_> = value
        .as_array()
        .ok_or(BAD)?
        .iter()
        .map(Value::as_str)
        .collect::<Option<_>>()
        .ok_or(BAD)?;
    let Some(id) = mapping.indices(&table.headers).get("id").copied() else {
        return Ok(json!({}));
    };
    let mut map = serde_json::Map::new();
    for (i, row) in table.rows().iter().enumerate() {
        if wanted.is_empty() {
            break;
        }
        if let Some(key) = row.get(id).and_then(|v| glpi_pilot::ticket::parse(v))
            && wanted.remove(key.as_str())
        {
            map.insert(key, Value::from(i));
        }
    }
    Ok(Value::Object(map))
}
pub(super) fn full_date(raw: &str, mapping: &Mapping) -> bool {
    let s = raw.trim();
    if s.encode_utf16().count() > 40 {
        return false;
    }
    let mut fields = s.splitn(3, ['-', '/', '.']);
    let (Some(a), Some(b), Some(c)) = (fields.next(), fields.next(), fields.next()) else {
        return false;
    };
    let end = c.bytes().take_while(u8::is_ascii_digit).count();
    let small = 1..=2;
    if !(small.contains(&b.len())
        && (a.len() == 4 && small.contains(&end) || small.contains(&a.len()) && end == 4))
    {
        return false;
    }
    mapping.date(s).is_some()
        || (s.contains('.') && mapping.date(&s.replacen('.', "/", 2)).is_some())
}
pub(super) fn detect<'a>(values: impl Iterator<Item = &'a str>, mapping: &Mapping) -> &'static str {
    let (mut seen, mut numbers, mut dates) = (0, 0, 0);
    for value in values.map(str::trim).filter(|v| !v.is_empty()).take(200) {
        seen += 1;
        if mapping.preview_number(value).is_some() {
            numbers += 1
        } else if full_date(value, mapping) {
            dates += 1
        }
    }
    if seen == 0 {
        "text"
    } else if numbers * 10 >= seen * 9 {
        "number"
    } else if dates * 10 >= seen * 9 {
        "date"
    } else {
        "text"
    }
}
fn column_types(table: &List, mapping: &Mapping) -> Vec<&'static str> {
    (0..table.headers.len())
        .map(|column| detect(table.rows().iter().map(|r| r[column].as_str()), mapping))
        .collect()
}
fn default_columns(table: &List) -> Vec<Value> {
    (0..table.headers.len())
        .map(|i| {
            json!({"sourceIndex": i, "displayIndex": i, "visible": true, "width": 165.0, "autoWidth": false})
        })
        .collect()
}

pub(super) fn selected_rows(
    table: &List,
    args: &Value,
    mapping: &Mapping,
) -> Result<Vec<usize>, &'static str> {
    if get_bool(args, "mine", false)? || args.get("locationScope").is_some_and(|s| !s.is_null()) {
        return Err(CONTEXT);
    }
    let search: &str = match args.get("search") {
        None => "",
        Some(value) => value.as_str().ok_or(BAD)?,
    };
    if search.encode_utf16().count() > 4000 {
        return Err("Recherche limitée à 4 000 caractères.");
    }
    let basket_only = get_bool(args, "basketOnly", false)?;
    let found = table
        .search(search, basket_only)?
        .into_iter()
        .collect::<BTreeSet<_>>();
    let mut matches = scope(table, args, basket_only)?;
    matches.retain(|i| found.contains(i));
    transform_mapped(table, &mut matches, args, mapping)?;
    Ok(matches)
}
fn list(
    table: &List,
    session: &Value,
    args: &Value,
    mapping: &Mapping,
    scope: Option<&str>,
) -> Result<Value, &'static str> {
    let mut offset = get_usize(args, "offset", 0)
        .ok()
        .filter(|n| *n <= table.rows().len())
        .ok_or("Valeur numérique hors limites : offset")?;
    let limit = get_usize(args, "limit", 100)
        .ok()
        .filter(|n| (1..=500).contains(n))
        .ok_or("Valeur numérique hors limites : limit")?;
    let matches = selected_rows(table, args, mapping)?;
    let focus = match args.get("locateRow") {
        None => Value::Null,
        Some(raw) => {
            if args.get("returnTo").is_some() {
                return Err(BAD);
            }
            let row = num(raw)
                .filter(|n| *n < table.rows().len())
                .ok_or("La ligne du ticket n’existe plus.")?;
            matches
                .iter()
                .position(|&i| i == row)
                .map_or_else(|| Value::from(-1), Value::from)
        }
    };
    let remembering = get_bool(args, "rememberPosition", false)?;
    let mut return_to = Value::Null;
    let numbers = if args.get("returnTo").is_some() {
        if !remembering {
            return Err(BAD);
        }
        let (state, numbers) = return_to::locate(table, mapping, args, &matches, limit, scope)?;
        offset = num(&state["offset"]).unwrap_or(0);
        return_to = state;
        numbers
    } else {
        number_rows(table, args, mapping)?
    };
    let keys = if session["sourceKind"] == "browser" && session["historical"] != true {
        let home = session["installation"].as_str().ok_or(CONTEXT)?;
        Some((
            super::records_cache::history::key_prefix(home),
            mapping.indices(&table.headers).get("id").copied(),
        ))
    } else {
        None
    };
    let page: Vec<Value> = matches
        .iter()
        .skip(offset)
        .take(limit)
        .map(|&i| {
            let cells: Vec<String> = table.rows()[i].iter().map(|c| trunc(c)).collect();
            let demo=session["demo"]==true;
            let key=keys.as_ref().and_then(|(prefix,id)|super::records_cache::history::key(prefix,&table.rows()[i],*id)).unwrap_or_default();
            json!({"index": i, "key":key, "cache": {"autoRead":false,"hasContent":demo,"readAt":if demo{&session["date"]}else{&Value::Null}}, "location": Value::Null, "cells": cells})
        })
        .collect();
    let mut result = json!({
        "columnTypes": column_types(table,mapping),
        "numberRows": numbers,
        "locationsAvailable": false,
        "correctionAllowed": false,
        "focusPosition": focus,
        "revision": session["revision"],
        "headers": table.headers,
        "rows": page,
        "total": matches.len(),
        "sourceTotal": table.rows().len(),
        "offset": offset,
        "limit": limit,
        "complete": session["complete"],
        "columns": default_columns(table),
        "session": session.clone()
    });
    if remembering {
        result["returnScope"] = json!(scope);
        if !return_to.is_null() {
            result["returnTo"] = return_to;
        }
        if scope.is_some() {
            return_to::mark(table, mapping, &mut result)?;
        }
    }
    Ok(result)
}

fn trunc(value: &str) -> String {
    // Match the serialized 2,000 UTF-16 code units, even if the boundary
    // separates a pair (System.Text.Json replaces an isolated surrogate).
    let mut units = 0;
    for (i, c) in value.char_indices() {
        units += c.len_utf16();
        if units > 2000 {
            let mut out = value[..i].to_owned();
            if units == 2001 && c.len_utf16() == 2 {
                out.push(char::REPLACEMENT_CHARACTER);
            }
            out.push('…');
            return out;
        }
    }
    value.to_owned()
}

fn cell(
    table: &List,
    args: &Value,
    session: &Value,
    mapping: &Mapping,
) -> Result<Value, &'static str> {
    let index = |k: &str, n: usize, err: &'static str| {
        get_usize(args, k, 0).ok().filter(|v| *v < n).ok_or(err)
    };
    let row = index(
        "row",
        table.rows().len(),
        "Valeur numérique hors limites : row",
    )?;
    let column = index(
        "column",
        table.headers.len(),
        "Valeur numérique hors limites : column",
    )?;
    let raw = table.rows()[row].get(column).map_or("", String::as_str);
    let role = mapping
        .indices(&table.headers)
        .into_iter()
        .find(|&(_, i)| i == column)
        .map_or("text", |(role, _)| role);
    Ok(json!({
        "row": row,
        "column": column,
        "header": table.headers[column],
        "role": role,
        "raw": raw,
        "interpreted": mapping.interpret(role,raw,&session["date"]),
        "date":session["date"],
        "historical": session["historical"]==true
    }))
}

fn basket(table: &mut List, args: &Value, session: &Value) -> Result<Value, &'static str> {
    let clear = get_bool(args, "clear", false)?;
    if let Some(chosen) = args.get("rows") {
        let err = if session["testMode"] == true || session["demo"] == true {
            "Le panier de simulation accepte 10 000 lignes présentes dans le fichier."
        } else {
            "Le panier accepte 10 000 lignes présentes dans le fichier."
        };
        let chosen = chosen.as_array().ok_or("Données absentes ou illisibles.")?;
        if chosen.len() > 10_000 {
            return Err(err);
        }
        let rows = chosen
            .iter()
            .map(|n| num(n).ok_or(err))
            .collect::<Result<Vec<_>, _>>()?;
        table.add(&rows).map_err(|_| err)?;
    }
    if clear {
        table.clear();
    }
    Ok(json!({
        "count": table.basket().len(),
        "rows": table.basket().iter().copied().collect::<Vec<_>>()
    }))
}

fn columns(table: &List, session: &Value, args: &Value) -> Result<Value, &'static str> {
    if args.get("columns").is_some() {
        return Err(WRITE);
    }
    let families: Vec<Value> = table
        .headers
        .iter()
        .enumerate()
        .map(
            |(i, header)| json!({"index": i, "family": super::super::lists::column_family(header)}),
        )
        .collect();
    Ok(json!({
        "revision": session["revision"],
        "columns": default_columns(table),
        "families": families
    }))
}

fn schema(args: &Value) -> Result<Value, &'static str> {
    if args
        .get("accept")
        .is_some_and(|value| value.as_bool().unwrap_or(false))
    {
        return Err(WRITE);
    }
    Ok(json!({"available": false}))
}

#[cfg(test)]
mod tests {
    use super::*;
    use chrono::NaiveDate;
    use glpi_pilot::copies::lists::demo;

    #[test]
    fn demo_filters_sort_basket_and_stale_mutations() {
        let (mut table, session) = setup();
        let data=call(&mut table,&session,"records.list",&json!({"revision":7,"statusScope":"active","transform":{"filters":[{"column":1,"operator":"contains","value":"imprimante"}],"sorts":[{"column":0,"type":"number","descending":true}]}})).unwrap();
        assert_eq!(data["total"], 10);
        assert_eq!(data["rows"][0]["cells"][0], "55");
        assert_eq!(
            call(
                &mut table,
                &session,
                "records.list",
                &json!({"statusScope":"completed"})
            )
            .unwrap()["total"],
            20
        );
        for bad in [
            json!({"rows":[1]}),
            json!({"revision":6,"rows":[1]}),
            json!({"revision":7,"rows":[1],"clear":"non"}),
        ] {
            assert!(call(&mut table, &session, "records.basket", &bad).is_err());
            assert!(table.basket().is_empty())
        }
    }
    fn setup() -> (List, Value) {
        let exercise = demo::create(NaiveDate::from_ymd_opt(2026, 3, 1).unwrap()).unwrap();
        (
            exercise.table,
            json!({"loaded": true, "demo": true, "revision": 7}),
        )
    }

    #[test]
    fn list_paginates_searches_numbers_and_locates() {
        let (mut table, session) = setup();
        let first = call(
            &mut table,
            &session,
            "records.list",
            &json!({"limit": 2, "offset": 0, "revision": 7}),
        )
        .unwrap();
        assert_eq!(first["rows"].as_array().unwrap().len(), 2);
        assert_eq!(first["total"], 60);
        assert_eq!(first["sourceTotal"], 60);
        assert_eq!(first["headers"][0], "ID");
        let found = call(
            &mut table,
            &session,
            "records.list",
            &json!({"search": "imprimante", "limit": 500}),
        )
        .unwrap();
        assert!(found["total"].as_u64().unwrap() > 0);
        assert!(found["total"].as_u64().unwrap() < 60);
        let probe = call(
            &mut table,
            &session,
            "records.list",
            &json!({"revision":7,"numbers": ["1", "999"], "locateRow": 5, "limit": 1}),
        )
        .unwrap();
        assert_eq!(probe["numberRows"]["1"], 0);
        assert_eq!(probe["focusPosition"], 5);
    }

    #[test]
    fn list_rejects_transform_context_and_revision_mismatch() {
        let (mut table, session) = setup();
        assert!(call(
            &mut table,
            &session,
            "records.list",
            &json!({"revision":7,"transform": {"filters": [{"column": 0, "operator": "unhandled", "value": "1"}], "sorts": []}})
        )
        .is_err());
        assert!(
            call(
                &mut table,
                &session,
                "records.list",
                &json!({"revision": 6})
            )
            .is_err()
        );
        assert!(call(&mut table, &session, "records.list", &json!({"mine": true})).is_err());
    }

    #[test]
    fn original_640_cells_coordinates_values_and_roles() {
        let data: Value =
            serde_json::from_str(include_str!("../../../../parity/cells-640.json")).unwrap();
        let roles = data["roles"].as_array().unwrap();
        assert_eq!(roles.len(), 12);
        for case in roles {
            let headers: Vec<String> = serde_json::from_value(case["headers"].clone()).unwrap();
            let table = List::from_snapshot(headers, vec![]).unwrap();
            let map = if case["target"] == "" {
                json!({})
            } else {
                json!({"id":case["target"]})
            };
            let mut state = Mapping::restored(&json!({"columnMappings":map})).unwrap();
            let resolved = state.request(&table, "mapping.get", &json!({}), 7).unwrap();
            // The core-only Cells.cs projection contains the five fields of
            // DashboardColumn's constructor. The application session fixture
            // separately compares the computed StateLabel on all 33 roles.
            let mut columns = resolved["roles"].clone();
            for role in columns.as_array_mut().unwrap() {
                let label = role.as_object_mut().unwrap().remove("stateLabel").unwrap();
                assert!(label.as_str().is_some_and(|s| !s.is_empty()));
            }
            assert_eq!(columns, case["roles"], "{case}");
        }
        let rows = [
            [
                "31",
                "Essai",
                "Nouveau",
                "2026-01-02",
                "Bleu;Bleu;Vert",
                "🎫",
            ],
            [
                "32",
                "",
                "Clos",
                "2026-03-03T11:08:00Z",
                "Nord<br>Sud",
                "Test",
            ],
            ["33", "Suite", "En attente", "invalide", "N/A", ""],
        ];
        let mut table = List::from_snapshot(
            serde_json::from_value(roles[0]["headers"].clone()).unwrap(),
            rows.iter()
                .map(|r| r.iter().map(|s| s.to_string()).collect())
                .collect(),
        )
        .unwrap();
        let session = json!({"loaded":true,"fileSource":true,"revision":7,"date":"1970-01-01T00:00:00+00:00"});
        let cases = data["cells"].as_array().unwrap();
        assert_eq!(cases.len(), 27);
        for c in cases {
            let actual = call(&mut table, &session, "records.cell", &c["request"]);
            if c["error"] == "" {
                assert_eq!(actual.unwrap(), c["answer"], "{c}")
            } else {
                assert_eq!(actual.unwrap_err(), c["error"].as_str().unwrap(), "{c}")
            }
        }
        for (n, end) in [(1998, "🎫…"), (1999, "�…"), (2000, "…")] {
            let prefix = "a".repeat(n);
            assert_eq!(trunc(&format!("{prefix}🎫z")), format!("{prefix}{end}"));
        }
        assert_eq!(trunc(&"🎫".repeat(1000)), "🎫".repeat(1000));
    }
    #[test]
    fn cell_interprets_and_checks_bounds() {
        let (mut table, session) = setup();
        let id = call(
            &mut table,
            &session,
            "records.cell",
            &json!({"row": 0, "column": 0, "revision": 7}),
        )
        .unwrap();
        assert_eq!(id["header"], "ID");
        assert_eq!(id["raw"], "1");
        assert_eq!(id["role"], "id");
        let date = call(
            &mut table,
            &session,
            "records.cell",
            &json!({"revision":7,"row": 0, "column": 3}),
        )
        .unwrap();
        assert_ne!(date["interpreted"], "Date non interprétable");
        assert_eq!(date["interpreted"].as_str().unwrap().len(), 19);
        assert!(
            call(
                &mut table,
                &session,
                "records.cell",
                &json!({"revision":7,"row": 60, "column": 0})
            )
            .is_err()
        );
    }

    #[test]
    fn basket_columns_views_schema_and_demo_gate() {
        let (mut table, session) = setup();
        let added = call(
            &mut table,
            &session,
            "records.basket",
            &json!({"rows": [2, 0, 2], "revision": 7}),
        )
        .unwrap();
        assert_eq!(added, json!({"count": 2, "rows": [0, 2]}));
        let only = call(
            &mut table,
            &session,
            "records.list",
            &json!({"basketOnly": true, "limit": 500}),
        )
        .unwrap();
        assert_eq!(only["total"], 2);
        assert!(
            call(
                &mut table,
                &session,
                "records.basket",
                &json!({"revision":7,"rows": [999]})
            )
            .is_err()
        );
        assert_eq!(
            call(
                &mut table,
                &session,
                "records.basket",
                &json!({"clear": true})
            )
            .unwrap(),
            json!({"count": 0, "rows": []})
        );
        let columns = call(&mut table, &session, "records.columns", &json!({})).unwrap();
        assert_eq!(columns["columns"].as_array().unwrap().len(), 23);
        assert_eq!(columns["columns"][1]["sourceIndex"], 1);
        assert_eq!(columns["columns"][1]["width"].as_f64(), Some(165.0));
        assert_eq!(columns["families"].as_array().unwrap().len(), 23);
        assert_eq!(
            call(&mut table, &session, "records.views", &json!({})).unwrap(),
            json!([])
        );
        assert_eq!(
            call(&mut table, &session, "records.schema", &json!({})).unwrap(),
            json!({"available": false})
        );
        assert!(
            call(
                &mut table,
                &session,
                "records.columns",
                &json!({"columns": []})
            )
            .is_err()
        );
        assert!(
            call(
                &mut table,
                &session,
                "records.schema",
                &json!({"accept": true})
            )
            .is_err()
        );
        assert!(call(&mut table, &session, "records.unknown", &json!({})).is_err());
        let inactive = json!({"loaded": true, "demo": false, "revision": 7});
        assert!(call(&mut table, &inactive, "records.views", &json!({})).is_err());
    }
}
