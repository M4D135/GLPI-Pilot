//! Widget and board filters are independently resolved against the same
//! technician population. A query-based filter uses its own side of the change.
use super::super::super::tableaux::{Source, query_filtered};
use super::*;
use glpi_pilot::context::technician_display;

pub(super) fn root(data: &Source<'_>, dashboard: &Value, personal: bool) -> Local<Vec<usize>> {
    if !personal {
        return Ok((0..data.table.rows().len()).collect());
    }
    let selected =
        technician_display(dashboard["personalTechnician"].as_str().unwrap_or("")).to_uppercase();
    if selected.is_empty() {
        return Err("Identité personnelle à choisir.");
    }
    let map = data.mapping.ok_or(BAD)?;
    let Some(assignee) = data.mapped[7] else {
        if map
            .bindings(&data.table.headers)
            .iter()
            .any(|b| b.key == "assignee" && b.state == "ambiguous")
        {
            return Err(
                "Plusieurs colonnes peuvent désigner le technicien attribué. Choisissez la correspondance dans Réglages → Dashboard.",
            );
        }
        return Err(
            "La colonne du technicien attribué est absente ou non reconnue. Ajoutez-la au relevé ou choisissez sa correspondance dans Réglages → Dashboard.",
        );
    };
    Ok(data
        .table
        .rows()
        .iter()
        .enumerate()
        .filter_map(|(i, row)| {
            let raw = map.query_value("assignee", &row[assignee]);
            map.query_members(raw)
                .iter()
                .any(|person| technician_display(person).to_uppercase() == selected)
                .then_some(i)
        })
        .collect())
}
fn error(kind: &str, key: &str) -> String {
    match kind {
        "distribution" => format!("Répartition du filtre indisponible : {key}"),
        "matrix-row" => format!("Tableau croisé du filtre indisponible : {key}"),
        "date" => format!("Le champ de date du filtre est absent : {key}"),
        _ => format!(
            "Filtre indisponible : {key}. Vérifiez les colonnes nécessaires ou retirez ce filtre."
        ),
    }
}
fn selected(label: &str, f: &Value) -> bool {
    let v = array(&f["values"]);
    let same = |s: &Value| {
        s.as_str()
            .is_some_and(|s| s.to_uppercase() == label.to_uppercase())
    };
    if v.is_empty() {
        same(&f["value"])
    } else {
        v.iter().any(same)
    }
}
fn date_filter(
    data: &Source<'_>,
    rows: &[usize],
    f: &Value,
    key: &str,
    offset: chrono::FixedOffset,
) -> Result<Vec<usize>, String> {
    let map = data.mapping.ok_or(BAD)?;
    let col = match key {
        "created" => 4,
        "updated" => 3,
        "resolved" => 20,
        "closed" => 15,
        "due" => 21,
        _ => return Err(BAD.into()),
    };
    let j = data.mapped[col].ok_or_else(|| error("date", key))?;
    let date = |s: &Value| {
        s.as_str()
            .and_then(|v| chrono::NaiveDate::parse_from_str(v, "%Y-%m-%d").ok())
            .ok_or(BAD)
    };
    let (start, end) = (date(&f["value"])?, date(&f["value2"])?);
    if start > end {
        return Err(BAD.to_string());
    }
    Ok(rows
        .iter()
        .copied()
        .filter(|&i| {
            let raw = map.query_value(key, &data.table.rows()[i][j]);
            map.date_at(raw, offset).is_some_and(|dt| {
                (key == "due" || dt <= data.opened)
                    && ((start..=end).contains(&dt.date()) != (f["exclude"] == true))
            })
        })
        .collect())
}
impl View<'_> {
    pub(super) fn assess(
        &self,
        data: &Source<'_>,
        rows: &[usize],
        definition: &QueryDef,
        [board, widget]: [&Value; 2],
        top: Option<usize>,
    ) -> Result<Value, String> {
        let mut filtered = self.filtered(data, rows, definition, board)?;
        if !array(widget).is_empty() {
            let allowed: HashSet<_> = self
                .filtered(data, rows, definition, widget)?
                .into_iter()
                .collect();
            filtered.retain(|i| allowed.contains(i))
        }
        let mut q = definition.clone();
        q.cohort = None;
        let defaults = q.default_parameters();
        let result = self.evaluate(&mut q, &defaults, Some(&filtered))?;
        let absent = top.is_some() && q.group_by.is_empty();
        let groups = top.map(|n| {
            result
                .groups
                .iter()
                .take(n)
                .map(|g| {
                    json!({
                      "label":g.label,"value":g.value,"unit":g.unit,"sample":g.sample
                    })
                })
                .collect::<Vec<_>>()
        });
        let message = if absent {
            "Regroupement absent de cette version."
        } else {
            &result.message
        };
        Ok(json!({
           "available":result.available&&!absent, "value":result.metric_value,
           "unit":result.metric_unit, "sample":result.sample(), "rows":result.rows.len(),
           "message":message, "groups":groups
        }))
    }

    fn dependent(
        &self,
        data: &Source<'_>,
        rows: &[usize],
        definition: &QueryDef,
        f: &Value,
        id: &str,
    ) -> Result<Vec<usize>, String> {
        let kind = f["kind"].as_str().ok_or(BAD)?;
        let key = f["sourceKey"].as_str().ok_or(BAD)?;
        let fail = || error(kind, key);
        let mut def = if id == definition.id {
            definition.clone()
        } else {
            let stored = self
                .requetes
                .library()
                .iter()
                .find(|q| q["id"] == id)
                .ok_or_else(fail)?;
            parse_query(stored)?
        };
        def.cohort = None;
        let defaults = def.default_parameters();
        let result = self.evaluate(&mut def, &defaults, Some(rows))?;
        if !result.available {
            return Err(fail());
        }
        if kind == "distribution" {
            if def.group_by.is_empty() {
                return Err(fail());
            }
            Ok(result
                .groups
                .into_iter()
                .filter(|g| selected(&g.label, f))
                .flat_map(|g| g.rows)
                .collect())
        } else {
            if result.metric_value.is_none() {
                return Err(fail());
            }
            if matches!(def.aggregate.as_str(), "count" | "percent") {
                return Ok(result.rows);
            }
            Ok(aggregate(
                &def,
                &result.rows,
                data.table.rows(),
                &data.table.headers,
                self.opened,
                result.base_len,
            )
            .contributions)
        }
    }
    fn filtered(
        &self,
        data: &Source<'_>,
        rows: &[usize],
        definition: &QueryDef,
        filters: &Value,
    ) -> Result<Vec<usize>, String> {
        let specs = array(filters);
        if specs.len() > 12 || (!filters.is_null() && !filters.is_array()) {
            return Err(BAD.into());
        }
        let mut scope = rows.to_vec();
        for f in specs {
            let kind = f["kind"].as_str().ok_or(BAD)?;
            let key = f["sourceKey"].as_str().ok_or(BAD)?;
            let mut negative = f["exclude"] == true;
            let allowed = if kind == "date" {
                // Missing or implausible dates do not reappear under exclusion.
                negative = false;
                date_filter(data, rows, f, key, definition.offset)?
            } else if let Some(id) = match kind {
                "metric" => key.strip_prefix("query:"),
                "distribution" => key.strip_prefix("query-group:"),
                _ => None,
            } {
                self.dependent(data, rows, definition, f, id)?
            } else if kind == "metric" && array(&catalog()["bases"]).iter().any(|b| b["key"] == key)
            {
                let mut base = definition.clone();
                base.cohort = None;
                base.base_probe = key.into();
                base.conditions.clear();
                base.aggregate = "count".into();
                base.group_by.clear();
                base.group_by_secondary.clear();
                base.group_by_tertiary.clear();
                self.prepare(&mut base, &BTreeMap::new(), self.opened, Some(rows))
                    .map_err(|_| error(kind, key))?;
                base.cohort.ok_or(BAD)?
            } else {
                negative = false;
                query_filtered(data, rows, &json!([f])).map_err(|_| error(kind, key))?
            };
            let allowed: HashSet<_> = allowed.into_iter().collect();
            scope.retain(|i| allowed.contains(i) != negative);
        }
        Ok(scope)
    }
}
