use super::super::{classify, time};
use super::Source;
use super::{BAD, INVALID, Local, STALE, Value, array, json, key, list, num, text};
use crate::signals::status;
use chrono::NaiveDate;
use std::collections::BTreeMap;
const METRICS: &[(&str, &str)] = &[
    ("total", "Relevé"),
    ("active", "Actifs"),
    ("new", "Nouveaux"),
    ("processing", "En cours"),
    ("pending", "En attente"),
    ("resolved", "Résolus"),
    ("closed", "Clos"),
    ("unknown-status", "Statuts non classés"),
    ("high", "Priorités hautes actives"),
    ("old", "Ouverts depuis ≥ 30 j"),
    ("stale", "Sans modification ≥ 7 j"),
    ("overdue", "Échéance dépassée"),
    ("overdue-pending", "Échéance passée, en attente"),
    ("unassigned", "Actifs sans affectation"),
    ("active-incidents", "Incidents en cours"),
    ("active-requests", "Demandes en cours"),
    ("without-technician", "Sans technicien"),
    ("without-group", "Sans groupe"),
    ("active-multiple-groups", "Actifs avec plusieurs groupes"),
    ("active-no-author", "Actifs sans rédacteur visible"),
    ("active-no-category", "Actifs sans catégorie"),
    ("missing-category", "Catégorie absente"),
];
const SERIES: &[(&str, &str)] = &[
    ("status", "Statuts"),
    ("priority", "Priorités"),
    ("active-priority", "Priorités des actifs"),
    ("age", "Âge des actifs"),
    ("active-group", "Groupes des actifs"),
    ("active-assignee", "Techniciens des actifs"),
    ("active-category", "Catégories des actifs"),
    ("category", "Catégories"),
    ("type", "Types"),
    ("assignee", "Techniciens"),
    ("group", "Groupes"),
];
const STATUS: [&str; 7] = [
    "Non classé",
    "Nouveau",
    "En cours — attribué",
    "En cours — planifié",
    "En attente",
    "Résolu",
    "Clos",
];
pub(super) const UNSUP: &str = "Indicateur indisponible pour ce relevé.";
const AGES: [&str; 6] = [
    "Moins de 1 j",
    "1 à 6 j",
    "7 à 13 j",
    "14 à 29 j",
    "30 à 89 j",
    "90 j et plus",
];
#[derive(Clone)]
pub(super) struct Run {
    pub id: String,
    pub group: String,
    pub revision: u64,
    pub board: String,
    pub digest: String,
    pub(super) rows: Vec<usize>,
    pub(super) weather: super::meteo::Selection,
    scopes: BTreeMap<String, Vec<usize>>,
}
impl Run {
    pub fn new(
        id: String,
        group: String,
        revision: u64,
        board: String,
        digest: String,
        rows: Vec<usize>,
    ) -> Self {
        Self {
            id,
            group,
            revision,
            board,
            digest,
            rows,
            scopes: BTreeMap::new(),
            weather: Default::default(),
        }
    }
    pub fn scope(&self, a: &Value) -> Local<&[usize]> {
        match a.get("widgetId") {
            None => Ok(&self.rows),
            Some(v) if v == "" => Ok(&self.rows),
            Some(v) => self.scopes.get(key(v)?).map(Vec::as_slice).ok_or(STALE),
        }
    }
}
fn date(v: &Value) -> Local<NaiveDate> {
    NaiveDate::parse_from_str(text(v, 10)?, "%Y-%m-%d").map_err(|_| INVALID)
}
fn column(k: &str) -> Local<usize> {
    match k {
        "created" => Ok(4),
        "updated" => Ok(3),
        "resolved" => Ok(20),
        "closed" => Ok(15),
        "due" => Ok(21),
        _ => Err(UNSUP),
    }
}
pub(super) fn filters(v: &Value) -> Local<()> {
    let fs = list(v)?;
    if fs.len() > 12 {
        return Err(INVALID);
    }
    for f in fs {
        let k = text(&f["sourceKey"], 120)?;
        let kind = key(&f["kind"])?;
        let many = list(&f["values"])?;
        if many.len()
            > if kind == "matrix-row" && k == "group-status" {
                2048
            } else {
                32
            }
            || !many.is_empty() && !matches!(kind, "distribution" | "matrix-row")
        {
            return Err(INVALID);
        }
        for label in many {
            text(label, 2000)?;
        }
        for flag in ["exclude", "includeDescendants"] {
            if f.get(flag).is_some_and(|v| !v.is_boolean()) {
                return Err(INVALID);
            }
        }
        if f["includeDescendants"] == true
            && !(kind == "distribution" && matches!(k, "category" | "active-category"))
        {
            return Err(INVALID);
        }
        match kind {
            "date" => {
                column(k)?;
                if date(&f["value"])? > date(&f["value2"])? {
                    return Err(INVALID);
                }
            }
            "metric" if METRICS.iter().any(|(m, _)| *m == k) => (),
            "distribution" if SERIES.iter().any(|(m, _)| *m == k) => (),
            "matrix-row" if matches!(k, "group-status" | "type-status" | "category-status") => (),
            _ => return Err(UNSUP),
        }
        if matches!(kind, "distribution" | "matrix-row") && many.is_empty() {
            text(&f["value"], 2000)?;
        }
    }
    Ok(())
}
pub(super) fn scope_for(d: &Source, a: &Value) -> Local<Vec<usize>> {
    let mut q = a.clone();
    if let Some(t) = a.get("technicianKey") {
        let name = t.as_str().ok_or(INVALID)?;
        if !name.is_empty() {
            q["technicianKeys"] = json!([name])
        }
    }
    let keys = list(&a["focusKeys"])?;
    if keys.len() > 64 {
        return Err(INVALID);
    }
    let mut groups = std::collections::BTreeSet::new();
    for k in keys {
        let name = text(k, 1200)?
            .strip_prefix("group:")
            .filter(|s| !s.is_empty())
            .ok_or(INVALID)?;
        if !d
            .table
            .rows()
            .iter()
            .enumerate()
            .any(|(i, _)| d.parts(d.cell(i, 14)).any(|x| x.trim() == name))
        {
            return Err("Groupe absent du relevé.");
        }
        groups.insert(name);
    }
    q["focusKeys"] = json!([]);
    let mut rows = d.selected(&q)?;
    if !groups.is_empty() {
        rows.retain(|i| d.parts(d.cell(*i, 14)).any(|x| groups.contains(x.trim())));
    }
    Ok(rows)
}
pub(super) fn metric(d: &Source, i: usize, k: &str) -> Local<bool> {
    if d.demo.is_some() {
        row_metric(&d.table.rows()[i], d.opened, k)
    } else {
        d.local_metric(i, k)
    }
}
pub(in crate::ui::original::demo) fn row_metric(
    r: &[String],
    at: chrono::NaiveDateTime,
    k: &str,
) -> Local<bool> {
    let s = status(&r[2]);
    let [active, high, late, stale, old, waiting] = classify(r, at)?;
    Ok(match k {
        "total" => true,
        "active" => active,
        "new" => s == 1,
        "processing" => s == 2 || s == 3,
        "pending" => waiting,
        "resolved" => s == 5,
        "closed" => s == 6,
        "unknown-status" => s == 0,
        "high" => high,
        "overdue" => late,
        "overdue-pending" => waiting && time(&r[21])? < at,
        "old" => old,
        "stale" => stale,
        "unassigned" => active && r[7].is_empty() && r[14].is_empty(),
        "active-incidents" => active && r[13] == "Incident",
        "active-requests" => active && r[13] == "Demande",
        "without-technician" => active && r[7].is_empty(),
        "without-group" => active && r[14].is_empty(),
        "active-multiple-groups" => active && r[14].lines().count() > 1,
        "active-no-author" => active && r[9].is_empty() && r[10].is_empty(),
        "active-no-category" => active && r[8].is_empty(),
        "missing-category" => r[8].is_empty(),
        _ => return Err(UNSUP),
    })
}
fn label<'a>(d: &'a Source, i: usize, k: &str) -> Local<Option<&'a str>> {
    if (k.starts_with("active-") || k == "age") && !metric(d, i, "active")? {
        return Ok(None);
    }
    let field = match k.trim_start_matches("active-") {
        "status" => 2,
        "priority" => 5,
        "group" => 14,
        "assignee" => 7,
        "category" => 8,
        "type" => 13,
        "age" => 4,
        _ => return Err(UNSUP),
    };
    d.require(field)?;
    let v = match k.trim_start_matches("active-") {
        "status" => STATUS[status(d.cell(i, 2)) as usize],
        "priority" => d.cell(i, 5),
        "group" => d.cell(i, 14),
        "assignee" => d.cell(i, 7),
        "category" => d.cell(i, 8),
        "type" => d.cell(i, 13),
        "age" => {
            AGES[match (d.opened - d.date(i, 4)?).num_days() {
                ..=0 => 0,
                1..=6 => 1,
                7..=13 => 2,
                14..=29 => 3,
                30..=89 => 4,
                _ => 5,
            }]
        }
        _ => return Err(UNSUP),
    };
    Ok(Some(if v.is_empty() { "Non renseigné" } else { v }))
}
fn axes<'a>(d: &'a Source, i: usize, k: &str) -> Local<Vec<&'a str>> {
    let v = label(
        d,
        i,
        match k {
            "group-status" => "group",
            "category-status" => "category",
            "type-status" => "type",
            _ => return Err(UNSUP),
        },
    )?
    .ok_or(BAD)?;
    Ok(if k == "group-status" {
        d.parts(v).collect()
    } else {
        vec![v]
    })
}
fn matches_filter(d: &Source, i: usize, f: &Value) -> Local<bool> {
    let k = key(&f["sourceKey"])?;
    let included = |s: &str| {
        let present = |v: &Value| {
            v.as_str().is_some_and(|v| {
                use glpi_pilot::copies::lists::mapping::category_key;
                let hierarchy = f["includeDescendants"] == true;
                let actual = category_key(s, hierarchy);
                let name = category_key(v, hierarchy);
                actual == name
                    || hierarchy
                        && actual
                            .strip_prefix(&name)
                            .is_some_and(|x| x.starts_with('>'))
            })
        };
        match f["values"].as_array() {
            Some(v) if !v.is_empty() => v.iter().any(present),
            _ => present(&f["value"]),
        }
    };
    let ok = match key(&f["kind"])? {
        "metric" => metric(d, i, k)?,
        "date" => {
            let col = column(k)?;
            d.require(col)?;
            let range = date(&f["value"])?..=date(&f["value2"])?;
            d.date(i, col).is_ok_and(|t| range.contains(&t.date()))
        }
        "distribution" => label(d, i, k)?.is_some_and(included),
        "matrix-row" => axes(d, i, k)?.into_iter().any(included),
        _ => return Err(UNSUP),
    };
    Ok(ok != (f["exclude"] == true))
}
pub(super) fn filtered(d: &Source, rows: &[usize], spec: &Value) -> Local<Vec<usize>> {
    filters(spec)?;
    let mut out = vec![];
    'next: for &i in rows {
        for f in list(spec)? {
            if !matches_filter(d, i, f)? {
                continue 'next;
            }
        }
        out.push(i)
    }
    Ok(out)
}
pub(super) fn indices(d: &Source, rows: &[usize], a: &Value) -> Local<Vec<usize>> {
    let k = a["key"].as_str().unwrap_or("");
    let v = a["label"].as_str().unwrap_or("");
    let kind = a
        .get("kind")
        .map_or(Some("scope"), Value::as_str)
        .ok_or(BAD)?;
    let mut ids = Vec::new();
    if kind == "record" {
        let i = num(&a["rowIndex"], usize::MAX, usize::MAX)?;
        if !rows.contains(&i) {
            return Err(STALE);
        }
        return Ok(vec![i]);
    }
    if kind == "metric" && !METRICS.iter().any(|m| m.0 == k)
        || kind == "distribution" && !SERIES.iter().any(|m| m.0 == k)
    {
        return Err(UNSUP);
    }
    if kind == "oldest" {
        let part = a
            .get("part")
            .map_or(Some("stock"), Value::as_str)
            .ok_or(BAD)?;
        let gs = oldest_groups(d, rows, k == "scope:")?;
        let mut ids = gs.get(k).cloned().ok_or(UNSUP)?;
        match part {
            "stock" | "dated" => (),
            "oldest" => ids.truncate(if k == "scope:" { 10 } else { 5 }),
            "missing" | "future" | "invalid" => ids.clear(),
            _ => return Err(BAD),
        }
        return Ok(ids);
    }
    for &i in rows {
        let yes = match kind {
            "scope" => true,
            "metric" => metric(d, i, k)?,
            "distribution" => label(d, i, k)? == Some(v),
            "matrix" => {
                axes(d, i, k)?.contains(&v) && label(d, i, "status")? == a["columnLabel"].as_str()
            }
            _ => return Err(UNSUP),
        };
        if yes {
            ids.push(i)
        }
    }
    match a.get("sortKey").map_or(Some(""), Value::as_str) {
        Some("requester-site") => {
            ids.sort_by_key(|&i| (d.cell(i, 6).to_lowercase(), d.cell(i, 19).to_lowercase(), i))
        }
        Some("") => (),
        _ => return Err(BAD),
    }
    Ok(ids)
}
fn metric_value(d: &Source, rows: &[usize], k: &str) -> Local<Value> {
    let (_, title) = METRICS.iter().find(|m| m.0 == k).ok_or(UNSUP)?;
    let title = match k {
        "stale" => format!("Sans modification ≥ {} j", d.days(false)),
        "old" => format!("Ouverts depuis ≥ {} j", d.days(true)),
        _ => title.to_string(),
    };
    if !d.supports(k) {
        return Err(UNSUP);
    }
    let mut n = 0;
    let mut active = 0;
    let mut known = 0;
    let mut sample = 0;
    let specific = matches!(k, "high" | "old" | "stale" | "overdue" | "overdue-pending");
    for &i in rows {
        let st = status(d.cell(i, 2));
        active += usize::from(matches!(st, 1..=4));
        known += usize::from(st != 0);
        sample += usize::from(specific && d.eligible(i, k));
        n += usize::from(metric(d, i, k)?)
    }
    let status_required = !matches!(k, "total" | "missing-category" | "unknown-status");
    if (specific && active > 0 && sample == 0)
        || (status_required && !rows.is_empty() && known == 0)
    {
        return Err(UNSUP);
    }
    let (sample, missing) = if specific {
        (sample, active - sample)
    } else if status_required {
        (known, rows.len() - known)
    } else {
        (rows.len(), 0)
    };
    Ok(
        json!({"key":k,"label":title,"value":n,"count":n,"unit":d.grain(),"sample":sample,"missingSample":missing,"tone":"","explanation":format!("{n} tickets sur {} dans le périmètre retenu.",rows.len())}),
    )
}
fn distribution(d: &Source, rows: &[usize], k: &str, top: usize) -> Local<Value> {
    let (_, title) = SERIES.iter().find(|m| m.0 == k).ok_or(UNSUP)?;
    let mut data = BTreeMap::new();
    for &i in rows {
        if let Some(label) = label(d, i, k)? {
            *data.entry(label).or_insert(0usize) += 1
        }
    }
    let mut sorted: Vec<_> = data.into_iter().collect();
    let total: usize = sorted.iter().map(|(_, n)| *n).sum();
    let order: &[&str] = match k {
        "age" => &AGES,
        "status" => &STATUS[1..],
        "priority" | "active-priority" => &[
            "Majeure",
            "Très haute",
            "Haute",
            "Moyenne",
            "Basse",
            "Très basse",
        ],
        _ => &[],
    };
    sorted.sort_by_key(|(name, n)| {
        (
            order.iter().position(|v| v == name).unwrap_or(usize::MAX),
            std::cmp::Reverse(*n),
        )
    });
    let count = sorted.len();
    let buckets:Vec<_>=sorted.into_iter().take(top).map(|(label,n)|json!({"label":label,"count":n,"value":n,"sample":n,"unit":"tickets","missingSample":0,"isAggregate":false})).collect();
    Ok(
        json!({"key":k,"title":title,"available":true,"denominator":total,"positiveTotal":total,"note":"","unique":total,"assignments":total,"shared":0,"grain":d.grain(),"buckets":buckets,"totalBuckets":count,"truncated":count>top}),
    )
}

fn oldest_groups(d: &Source, rows: &[usize], whole: bool) -> Local<BTreeMap<String, Vec<usize>>> {
    let mut groups = BTreeMap::<String, Vec<usize>>::new();
    if whole {
        groups.insert("scope:".into(), vec![]);
    }
    let mut dated = vec![];
    for &i in rows {
        if metric(d, i, "active")? {
            dated.push((d.date(i, 4)?, i));
        }
    }
    dated.sort();
    for (_, i) in dated {
        if whole {
            groups.entry("scope:".into()).or_default().push(i)
        } else {
            for g in axes(d, i, "group-status")? {
                groups.entry(format!("group:{g}")).or_default().push(i)
            }
        }
    }
    Ok(groups)
}
fn oldest(d: &Source, rows: &[usize], k: &str, offset: usize, limit: usize) -> Local<Value> {
    let whole = k == "tickets";
    let top = if whole { 10 } else { 5 };
    let all = oldest_groups(d, rows, whole)?;
    let total = all.len();
    let mut groups = Vec::new();
    let active = indices(d, rows, &json!({"kind":"metric","key":"active"}))?;
    let age = |i: usize| {
        d.date(i, 4)
            .map(|t| (d.opened.date() - t.date()).num_days())
    };
    let max = active
        .iter()
        .map(|&i| age(i))
        .collect::<Local<Vec<_>>>()?
        .into_iter()
        .max()
        .unwrap_or(0);
    for (key, group) in all.into_iter().skip(offset).take(limit) {
        let mut items = vec![];
        for &i in group.iter().take(top) {
            let days = age(i)?;
            items.push(json!({"index":i,"id":d.cell(i,0),"title":d.cell(i,1),"status":d.cell(i,2),"priority":d.cell(i,5),"assignee":d.cell(i,7),
 "openedAt":d.date(i,4)?.to_string().replace(' ',"T"),"ageDays":days,"relativeAge":days as f64/max.max(1) as f64,
 "color":if days>=30{"#ffccbc"}else{"#ebf5fb"}}))
        }
        let label = key.strip_prefix("group:").unwrap_or("Actifs du périmètre");
        let first = items.first().cloned().unwrap_or_default();
        groups.push(json!({"key":key,"label":label,"count":group.len(),"datedCount":group.len(),"unrankedCount":0,
 "missingDateCount":0,"invalidDateCount":0,"futureDateCount":0,"oldestOpenedAt":first["openedAt"],"maximumAgeDays":first["ageDays"],"color":first["color"],"oldest":items}))
    }
    Ok(
        json!({"available":true,"unavailableReason":"","referenceDate":d.opened.date().to_string(),"grain":d.grain(),"topCount":top,
 "count":active.len(),"datedCount":active.len(),"unrankedCount":0,"missingDateCount":0,"invalidDateCount":0,"futureDateCount":0,
 "unknownStatusCount":0,"maximumAgeDays":max,"explanation":"Tickets actifs classés par date d’ouverture.","offset":offset,"limit":limit,"total":total,"groups":groups}),
    )
}
fn matrix(d: &Source, rows: &[usize], k: &str) -> Local<Value> {
    let mut data = BTreeMap::<&str, [usize; 4]>::new();
    for &i in rows {
        if metric(d, i, "active")? {
            let s = status(d.cell(i, 2));
            if (1..=4).contains(&s) {
                for name in axes(d, i, k)? {
                    data.entry(name).or_default()[usize::from(s - 1)] += 1;
                }
            }
        }
    }
    let mut cells = Vec::new();
    let mut totals = Vec::new();
    let mut max = 0;
    for (name, counts) in data {
        let n: usize = counts.iter().sum();
        max = max.max(n);
        totals.push(json!({"label":name,"value":n}));
        for (j, m) in counts.iter().enumerate() {
            cells.push(json!({"rowLabel":name,"columnLabel":STATUS[j+1],"value":m,"count":m}));
        }
    }
    Ok(
        json!({"key":k,"available":true,"unit":"tickets","title":"Statuts des tickets actifs","explanation":"Les tickets multi-groupes apparaissent dans chaque groupe.","total":cells.len(),"cells":cells,"rowTotals":totals,"maximumRowTotal":max}),
    )
}
fn columns(d: &Source) -> Value {
    let mut out = vec![];
    for (i, k) in [
        (0, "id"),
        (1, "title"),
        (2, "status"),
        (3, "updated"),
        (4, "created"),
        (5, "priority"),
        (6, "requester"),
        (7, "assignee"),
        (8, "category"),
        (9, "followup-author"),
        (10, "task-author"),
        (13, "type"),
        (14, "group"),
        (19, "location"),
        (20, "resolved"),
        (21, "due"),
    ] {
        let Some(i) = d.mapped[i] else {
            out.push(json!({"role":k,"label":k,"index":null,"header":"","state":"missing","candidates":[]}));
            continue;
        };
        let h = &d.table.headers[i];
        out.push(
            json!({"role":k,"label":h,"index":i,"header":h,"state":"matched","candidates":[h]}),
        )
    }
    json!(out)
}
fn widget(d: &Source, rows: &[usize], w: &Value) -> Local<Value> {
    let k = w["sourceKey"].as_str().unwrap_or("");
    let top = num(&w["topCount"], 8, 100)?;
    match key(&w["kind"])? {
        "metric" => metric_value(d, rows, k),
        "distribution" => distribution(d, rows, k, top),
        "oldest" => oldest(d, rows, k, 0, top),
        "matrix" => matrix(d, rows, k),
        "note" => Ok(json!({"text":w["note"]})),
        "quality" => Ok(json!({"columns":columns(d),"warnings":[]})),
        "timeline" => {
            let mut days = BTreeMap::<_, [usize; 2]>::new();
            for &i in rows {
                days.entry(d.date(i, 4)?.date()).or_default()[0] += 1;
                if !d.cell(i, 20).is_empty() {
                    days.entry(d.date(i, 20)?.date()).or_default()[1] += 1;
                }
            }
            Ok(json!(days.into_iter().map(|(day,n)|json!({"date":day.to_string(),"created":n[0],"resolved":n[1],"closed":null})).collect::<Vec<_>>()))
        }
        _ => Err(UNSUP),
    }
}
fn summary(d: &Source, rows: &[usize], title: &str) -> Local<Value> {
    let dt = d.opened.to_string().replace(' ', "T");
    let metrics = METRICS
        .iter()
        .filter(|(k, _)| d.supports(k))
        .filter_map(|(k, _)| match metric_value(d, rows, k) {
            Err(UNSUP) => None,
            r => Some(r),
        })
        .collect::<Local<Vec<_>>>()?;
    Ok(
        json!({"calculatedAt":dt,"extractedAt":dt,"rowCount":rows.len(),"expectedTotal":d.demo.is_some().then_some(rows.len()),"complete":d.demo.is_some(),"receptionComplete":d.complete,
 "isFiltered":rows.len()!=d.table.rows().len(),"scopeLabel":title,"sourceRowCount":d.table.rows().len(),"sourceExpectedTotal":d.demo.is_some().then_some(d.table.rows().len()),
 "sourceUrl":"","scope":if d.test{"simulation"}else if d.cached{"cache"}else{"file"},"grain":d.grain(),"columns":columns(d),"metrics":metrics,"warnings":if d.reliable{vec![]}else{vec!["Identifiants absents, invalides ou répétés. Les totaux comptent les lignes sans dédoublonnage."]},
 "weather":{"state":"unknown","title":"Météo non calculée","description":if d.test{"Vue de simulation"}else{"Relevé local"},"signals":[]}}),
    )
}
pub(super) fn calculate(
    d: &Source,
    run: &mut Run,
    b: &Value,
    a: &Value,
    common: &[Value],
    focus: &[usize],
) -> Local<Value> {
    let mut widgets = vec![];
    for w in array(&b["widgets"])? {
        if w["hidden"] == true {
            continue;
        }
        let id = key(&w["id"])?;
        let res = filtered(d, &run.rows, &w["filters"]).and_then(|rows| {
            let k = w["sourceKey"].as_str().unwrap_or("");
            if let Some((kind, query)) = k.split_once(':')
                && matches!(kind, "query" | "query-group")
            {
                let d = d.demo.ok_or(UNSUP)?;
                if !d.query_library().iter().any(|q| q["id"] == query) {
                    return Err(UNSUP);
                }
                return d.query_widget(
                    query,
                    &rows,
                    kind == "query-group",
                    num(&w["topCount"], 8, 100)?,
                );
            }
            Ok((widget(d, &rows, w)?, rows))
        });
        let (content, count, reason) = match res {
            Ok((v, rows)) => {
                let n = rows.len();
                run.scopes.insert(id.to_owned(), rows);
                (v, Some(n), "")
            }
            Err(UNSUP) => (Value::Null, None, UNSUP),
            Err(e) => return Err(e),
        };
        widgets.push(json!({"id":id,"settings":w,"content":content,"available":count.is_some(),"rowCount":count,"scopeLabel":b["name"],"unavailableReason":reason}))
    }
    super::meteo::project(d, run, a, common, &mut widgets)?;
    let summary = |rows: &[usize]| summary(d, rows, b["name"].as_str().unwrap_or_default());
    let comparison = if b["comparisonEnabled"] == true {
        summary(&filtered(d, focus, &b["comparisonFilters"])?)?
    } else {
        Value::Null
    };
    let options = |entries: &[(&str, &str)]| {
        entries
            .iter()
            .map(|(key, label)| json!({"key":key,"label":label,"available":true}))
            .collect::<Vec<_>>()
    };
    let catalog = json!({"metrics":options(METRICS),"distributions":options(SERIES),"matrices":options(&[("type-status","Types"),("category-status","Catégories"),("group-status","Groupes")]),
 "dates":options(&[("created","Date d’ouverture"),("updated","Dernière modification"),("resolved","Résolution"),("due","Échéance")]),
 "oldest":options(&[("tickets","Du périmètre"),("groups","Par groupe")]),"numeric":[],"boxes":[],"scatters":[],"weather":[],"participation":[],"sites":[],
 "kinds":["metric","distribution","matrix","oldest","quality","timeline","note"],"styles":["surface","plain"],"accents":["blue","violet","green","orange","rose"],"presentations":["bars","table","compact"]});
    let roster=d.roster().into_iter().map(|(key,(name,count,active))|json!({"key":key,"name":name,"count":count,"activeCount":active})).collect::<Vec<_>>();
    let snapshot = summary(&run.rows)?;
    Ok(
        json!({"runId":run.id,"revision":run.revision,"boardId":run.board,"businessView":run.group.strip_prefix("business-").unwrap_or(""),
 "technicianKey":a["technicianKey"].as_str().unwrap_or(""),"snapshot":snapshot,"comparison":comparison,"widgets":widgets,"catalog":catalog,
 "commonFilters":common,"savedSelection":b["savedSelection"],"historical":false,"simulation":d.test,"simulationFileReadComplete":d.complete,
 "fileSource":d.demo.is_none()&&!d.test&&!d.cached,"sourceIdentityReliable":d.reliable,"sourceStatusesKnown":d.known,"sourceKey":d.instance,"roster":roster}),
    )
}
fn clipped_cell(text: &str) -> String {
    let mut len = 0;
    for (i, c) in text.char_indices() {
        len += c.len_utf16();
        if len > 1000 {
            return format!("{}…", &text[..i]);
        }
    }
    text.to_owned()
}
pub(in crate::ui::original::demo) fn page(
    table: &super::super::List,
    rows: &[usize],
    a: &Value,
    rev: u64,
) -> Local<Value> {
    let off = num(&a["offset"], 0, usize::MAX)?;
    let limit = num(&a["limit"], 50, 100)?.max(1);
    let col = num(&a["columnOffset"], 0, 16384)?;
    let headers: Vec<_> = table.headers.iter().skip(col).take(20).collect();
    let mut out = vec![];
    for &i in rows.iter().skip(off).take(limit) {
        let r = table.rows().get(i).ok_or(STALE)?;
        let cells: Vec<_> = r
            .iter()
            .skip(col)
            .take(20)
            .map(|s| clipped_cell(s))
            .collect();
        out.push(json!({"index":i,"values":cells}));
    }
    Ok(
        json!({"revision":rev,"total":rows.len(),"offset":off,"limit":limit,"columnOffset":col,"totalColumns":table.headers.len(),"rows":out,"columns":headers,"cellLimit":1000}),
    )
}
impl Source<'_> {
    pub(super) fn series_page(&self, rows: &[usize], a: &Value) -> Local<Value> {
        let offset = num(&a["offset"], 0, usize::MAX)?;
        let limit = num(&a["limit"], 100, 500)?.max(1);
        let k = key(&a["key"])?;
        let (series, field) = match key(&a["kind"])? {
            "oldest" => return oldest(self, rows, k, offset, limit),
            "distribution" => (distribution(self, rows, k, usize::MAX)?, "buckets"),
            "matrix" => (matrix(self, rows, k)?, "cells"),
            _ => return Err(UNSUP),
        };
        let all = array(&series[field])?;
        let items: Vec<_> = all.iter().skip(offset).take(limit).collect();
        Ok(json!({"total":all.len(),"offset":offset,"limit":limit,"rows":items}))
    }
}
