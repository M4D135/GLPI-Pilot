//! Executable subset of SavedQuery. Reject any unimplemented expression,
//! grouping or parameter instead of evaluating a weaker predicate.
use crate::{
    analytics::*,
    conversations::Entry,
    signals::{METRICS, Sample},
};
use serde::{Deserialize, Serialize};
use std::collections::HashSet;
pub const MAX: usize = 2 * 1024 * 1024;
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Pack {
    pub version: u8,
    pub name: String,
    pub description: String,
    pub exported_at: String,
    pub queries: Vec<Query>,
}
impl Pack {
    pub fn check(&self) -> Result<()> {
        if self.version != 1
            || self.queries.is_empty()
            || !text(&self.name, 120)
            || self.description.encode_utf16().count() > 2000
            || chrono::DateTime::parse_from_rfc3339(&self.exported_at).is_err()
        {
            return Err(INVALID);
        }
        validate(&self.queries)?;
        bytes(self, MAX)?;
        Ok(())
    }
    pub fn preview(
        self,
        before: &[Query],
        mut id: impl FnMut() -> Result<String>,
    ) -> Result<(Vec<Query>, [usize; 3])> {
        self.check()?;
        let mut merged = before.to_vec();
        let mut n = [0; 3];
        for mut q in self.queries {
            if let Some(old) = merged.iter().find(|old| old.id.eq_ignore_ascii_case(&q.id)) {
                if old == &q {
                    n[1] += 1;
                    continue;
                }
                q.id = id()?;
                q.name.push_str(" · import");
                while q.name.encode_utf16().count() > 120 {
                    q.name.pop();
                }
                n[2] += 1;
            }
            merged.push(q);
            n[0] += 1;
        }
        validate(&merged)?;
        Ok((merged, n))
    }
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Query {
    pub id: String,
    pub name: String,
    description: String,
    category: String,
    pub base_probe: String,
    #[serde(rename = "Match")]
    mode: String,
    pub aggregate: String,
    aggregate_field: String,
    group_by: String,
    favorite: bool,
    condition_expression: String,
    parameters: Vec<()>,
    computed_fields: Vec<()>,
    group_by_secondary: String,
    group_by_tertiary: String,
    group_date_bucket: String,
    secondary_date_bucket: String,
    tertiary_date_bucket: String,
    percentile: f64,
    conditions: Vec<Condition>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
struct Condition {
    field: String,
    operator: String,
    value: String,
    value2: String,
    value_source: String,
    value2_source: String,
}
pub fn validate(qs: &[Query]) -> Result<()> {
    if qs.len() > 128 {
        return Err("128 requêtes au maximum.");
    }
    let mut ids = HashSet::new();
    for q in qs {
        if !ids.insert(q.id.to_ascii_lowercase()) {
            return Err("Requête en double.");
        }
        q.check()?;
    }
    bytes(&qs, MAX)?;
    Ok(())
}
pub struct Answer {
    pub rows: Vec<usize>,
    pub base: usize,
    pub value: Option<f64>,
}
impl Query {
    pub fn create(
        id: String,
        name: &str,
        probe: &str,
        aggregate: &str,
        title: &str,
    ) -> Result<Self> {
        let conditions = if title.is_empty() {
            vec![]
        } else {
            vec![Condition {
                field: "role:title".into(),
                operator: "contains".into(),
                value: title.into(),
                value2: String::new(),
                value_source: "literal".into(),
                value2_source: "literal".into(),
            }]
        };
        let q = Self {
            id,
            name: name.into(),
            description: String::new(),
            category: "Personnalisées".into(),
            base_probe: probe.into(),
            mode: "all".into(),
            aggregate: aggregate.into(),
            aggregate_field: String::new(),
            group_by: String::new(),
            favorite: false,
            condition_expression: String::new(),
            parameters: vec![],
            computed_fields: vec![],
            group_by_secondary: String::new(),
            group_by_tertiary: String::new(),
            group_date_bucket: "none".into(),
            secondary_date_bucket: "none".into(),
            tertiary_date_bucket: "none".into(),
            percentile: 90.,
            conditions,
        };
        q.check()?;
        Ok(q)
    }
    fn check(&self) -> Result<()> {
        if !guid(&self.id)
            || !text(&self.name, 120)
            || self.description.encode_utf16().count() > 1200
            || self.category.encode_utf16().count() > 80
            || !METRICS[..8].iter().any(|m| m.0 == self.base_probe)
            || !matches!(self.mode.as_str(), "all" | "any")
            || !matches!(self.aggregate.as_str(), "count" | "percent")
            || [
                &self.group_date_bucket,
                &self.secondary_date_bucket,
                &self.tertiary_date_bucket,
            ]
            .iter()
            .any(|s| s.as_str() != "none")
            || [
                &self.group_by,
                &self.group_by_secondary,
                &self.group_by_tertiary,
                &self.condition_expression,
                &self.aggregate_field,
            ]
            .iter()
            .any(|s| !s.is_empty())
            || !self.parameters.is_empty()
            || !self.computed_fields.is_empty()
            || !(0.0..=100.0).contains(&self.percentile)
            || self.conditions.len() > 20
            || self.conditions.iter().any(|c| {
                !matches!(c.field.as_str(), "role:title" | "role:status")
                    || !matches!(c.operator.as_str(), "contains" | "equals")
                    || c.value_source != "literal"
                    || c.value2_source != "literal"
                    || !c.value2.is_empty()
                    || !text(&c.value, 500)
            })
        {
            return Err(
                "Requête non valide ou filtre non pris en charge. Aucun élargissement de la recherche.",
            );
        }
        Ok(())
    }
    pub fn evaluate(&self, sample: &Sample, entries: &[Entry]) -> Result<Answer> {
        self.check()?;
        let base = sample.cohort(&self.base_probe)?;
        if self.conditions.iter().any(|c| c.field == "role:status") {
            sample.cohort("unknown-status")?;
        }
        let terms: Vec<_> = self
            .conditions
            .iter()
            .map(|c| (c, c.value.to_lowercase()))
            .collect();
        let mut rows = Vec::new();
        for &idx in base {
            let row = entries.get(idx).ok_or(STALE)?;
            let mut tests = terms.iter().map(|(c, term)| {
                let s = if c.field == "role:title" {
                    &row.title
                } else {
                    &row.status
                }
                .to_lowercase();
                if c.operator == "contains" {
                    s.contains(term)
                } else {
                    s == *term
                }
            });
            if terms.is_empty()
                || if self.mode == "all" {
                    tests.all(|b| b)
                } else {
                    tests.any(|b| b)
                }
            {
                rows.push(idx);
            }
        }
        let value = if self.aggregate == "percent" {
            rate(rows.len(), base.len() as u64)
        } else {
            Some(rows.len() as f64)
        };
        Ok(Answer {
            rows,
            base: base.len(),
            value,
        })
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    const ID: &str = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    fn fixture() -> Value {
        serde_json::from_str(include_str!("../../parity/analytics.json")).unwrap()
    }
    #[test]
    fn reference_631_pack_and_probes() {
        let f = fixture();
        let pack: Pack = serde_json::from_value(f["pack"].clone()).unwrap();
        let q: Query = serde_json::from_value(f["query"].clone()).unwrap();
        let before = [q.clone()];
        let (after, c) = pack
            .clone()
            .preview(&before, || Ok("c".repeat(32)))
            .unwrap();
        assert_eq!(c[0], f["Added"]);
        assert_eq!(c[2], f["Conflicts"]);
        assert_eq!(
            json!(after.iter().skip(1).map(|q| &q.name).collect::<Vec<_>>()),
            f["Names"]
        );
        let same = Pack {
            queries: before.to_vec(),
            ..pack
        };
        assert_eq!(
            same.preview(&before, || unreachable!()).unwrap().1[1],
            f["Identical"]
        );
        assert_eq!(validate(&[q.clone(), q.clone()]).is_ok(), f["duplicate"]);
        for p in f["probes"].as_array().unwrap() {
            let mut q = q.clone();
            q.base_probe = p["p"].as_str().unwrap().into();
            assert_eq!(q.check().is_ok(), p["ok"]);
        }
    }
    #[test]
    fn predicates_percent_and_missing_data() {
        let rows = [
            Entry::new(4, "Écran bleu", "", "Nouveau").unwrap(),
            Entry::new(5, "Wifi", "", "En attente").unwrap(),
        ];
        let sample =
            |ok, has| Sample::new(1, ok, has, rows.iter().map(|x| (x.id, x.status.as_str())));
        let mut q = Query::create(ID.into(), "Pannes", "active", "percent", "éCrAn").unwrap();
        let a = q.evaluate(&sample(true, true), &rows).unwrap();
        assert_eq!((a.rows, a.value, a.base), (vec![0], Some(50.), 2));
        assert!(q.evaluate(&sample(false, true), &rows).is_err());
        assert!(q.evaluate(&sample(true, false), &rows).is_err());
        q.base_probe = "closed".into();
        assert_eq!(q.evaluate(&sample(true, true), &rows).unwrap().value, None);
        q.conditions[0].value_source = "parameter".into();
        assert!(q.evaluate(&sample(true, true), &rows).is_err());
    }
    #[test]
    fn bom_crlf_unknown_fields_and_limits() {
        let mut v = fixture()["pack"].clone();
        let b = format!("\u{feff}{}\r\n", v);
        parse::<Pack>(b.as_bytes(), MAX).unwrap().check().unwrap();
        assert!(parse::<Pack>(b.as_bytes(), 5).is_err());
        v["Queries"][0]["Conditions"] = json!([{"Field":"missing"}]);
        assert!(parse::<Pack>(v.to_string().as_bytes(), MAX).is_err());
        let mut p: Pack = serde_json::from_value(fixture()["pack"].clone()).unwrap();
        p.queries[0].group_by = "role:title".into();
        assert!(p.check().is_err());
        assert!(Query::create(ID.into(), &"😀".repeat(61), "total", "count", "").is_err());
    }
}
