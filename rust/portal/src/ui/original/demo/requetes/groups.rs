//! Build the baseline population before filtering. The denominator of a
//! percentage belongs to a group, including when no row remains in it.
use super::*;
#[derive(Default)]
struct Bucket {
    path: Vec<String>,
    selected: Vec<usize>,
    population: usize,
    unknown: usize,
}
struct Distribution<'a> {
    def: &'a QueryDef,
    rows: &'a [Vec<String>],
    headers: &'a [String],
    at: NaiveDateTime,
}
impl Distribution<'_> {
    fn values(&self, index: usize, field: &str, bucket: &str) -> Vec<(u8, String)> {
        let row = &self.rows[index];
        let value = resolve_field(field, row, self.headers, self.def, self.at, &mut Vec::new());
        let raw = value.as_ref().map_or_else(String::new, |v| v.text());
        let empty = || vec![(0, "Non renseigné (cellule vide)".to_owned())];
        if raw.trim().is_empty() {
            return empty();
        }
        if bucket != "none" {
            let Some(dt) = self
                .def
                .mapping
                .as_ref()
                .and_then(|m| m.date(&raw))
                .or_else(|| value.as_ref()?.date())
            else {
                return vec![(1, "Date illisible".to_owned())];
            };
            let label = match bucket {
                "day" => dt.format("%Y-%m-%d").to_string(),
                "week" => format!("{}-S{:02}", dt.iso_week().year(), dt.iso_week().week()),
                "month" => dt.format("%Y-%m").to_string(),
                "quarter" => format!("{}-T{}", dt.year(), (dt.month() - 1) / 3 + 1),
                "year" => dt.year().to_string(),
                _ => String::new(),
            };
            return vec![(2, label)];
        }
        if field == "role:assignee"
            && let Some(mapping) = &self.def.mapping
        {
            let names = mapping.names("assignee", &raw);
            if names.is_empty() {
                return empty();
            }
            return names.into_iter().map(|name| (3, name)).collect();
        }
        vec![(3, raw.trim().to_owned())]
    }
    fn level(
        &self,
        levels: &[(&str, &str)],
        base: &[usize],
        kept: &BTreeSet<usize>,
        unknown: &BTreeSet<usize>,
    ) -> Local<Vec<Group>> {
        let mut keys = BTreeMap::new();
        let mut buckets: Vec<Bucket> = Vec::new();
        let mut count = 0;
        for &row in base {
            let mut paths = vec![Vec::<(u8, String)>::new()];
            for &(field, bucket) in levels {
                let values = self.values(row, field, bucket);
                if paths.len().saturating_mul(values.len()) > 128 {
                    return Err(
                        "Un ticket produit plus de 128 combinaisons de regroupement ; réduisez les niveaux à valeurs multiples.",
                    );
                }
                let mut next = Vec::new();
                for path in paths {
                    for item in &values {
                        let mut p = path.clone();
                        p.push(item.clone());
                        next.push(p);
                    }
                }
                paths = next;
            }
            count += paths.len();
            if count > 2_000_000 {
                return Err(
                    "Le regroupement dépasse deux millions de contributions ; réduisez le périmètre ou les niveaux.",
                );
            }
            for path in paths {
                let key: Vec<_> = path.iter().map(|(k, s)| (*k, s.to_uppercase())).collect();
                let slot = *keys.entry(key).or_insert_with(|| {
                    buckets.push(Bucket::default());
                    buckets.len() - 1
                });
                let b = &mut buckets[slot];
                b.population += 1;
                if unknown.contains(&row) {
                    b.unknown += 1;
                }
                if b.path.is_empty() && (kept.contains(&row) || self.def.aggregate == "percent") {
                    b.path = path.into_iter().map(|(_, s)| s).collect();
                }
                if kept.contains(&row) {
                    b.selected.push(row);
                }
            }
        }
        let mut out = Vec::new();
        for b in buckets {
            if b.path.is_empty() {
                continue;
            }
            let mut g = make_group(
                b.path,
                b.selected,
                self.def,
                self.rows,
                self.headers,
                self.at,
                b.population,
            );
            g.denominator = b.population;
            g.label = g.path.join(" › ");
            g.missing_sample += b.unknown;
            if matches!(self.def.aggregate.as_str(), "count" | "percent") {
                g.sample = b.population;
                if self.def.aggregate == "count" {
                    g.unit = self.def.grain.to_string();
                }
            }
            out.push(g);
        }
        Ok(out)
    }
}
pub(super) fn grouped(
    def: &QueryDef,
    rows: &[Vec<String>],
    headers: &[String],
    at: NaiveDateTime,
    base: &[usize],
    retained: &[usize],
    unknown: &BTreeSet<usize>,
) -> Local<(Vec<Group>, Vec<Group>)> {
    let d = Distribution {
        def,
        rows,
        headers,
        at,
    };
    let levels: Vec<_> = [
        (&def.group_by, &def.group_date_bucket),
        (&def.group_by_secondary, &def.secondary_date_bucket),
        (&def.group_by_tertiary, &def.tertiary_date_bucket),
    ]
    .into_iter()
    .filter(|(k, _)| !k.is_empty())
    .map(|(k, v)| (k.as_str(), v.as_str()))
    .collect();
    let kept = retained.iter().copied().collect();
    let mut groups = d.level(&levels, base, &kept, unknown)?;
    groups.sort_by(|a, b| {
        b.value
            .partial_cmp(&a.value)
            .unwrap_or(std::cmp::Ordering::Equal)
            .then_with(|| a.label.to_uppercase().cmp(&b.label.to_uppercase()))
    });
    let mut hierarchy = groups.clone();
    for depth in 1..levels.len() {
        hierarchy.extend(d.level(&levels[..depth], base, &kept, unknown)?);
    }
    Ok((groups, hierarchy))
}

#[cfg(test)]
mod tests {
    use super::super::super::correspondance::State as Mapping;
    use super::*;
    #[test]
    fn each_group_keeps_its_own_denominator_and_prefixes_follow_leaf_results() {
        let text = "ID;Statut;Titre;Technicien\n1;Nouveau;Visible;A | B\n2;Nouveau;Masqué;A\n3;Clos;Masqué;C";
        let table = super::super::super::List::csv(text).unwrap();
        let mapping =
            Mapping::restored(&json!({"columnMappings":{"assignee":"Technicien"}})).unwrap();
        assert_eq!(mapping.names("assignee", "A|B"), ["A|B"]);
        let session = json!({"complete":true,"date":"2026-03-19T23:10:00+00:00"});
        let mut state = State::original();
        let mut query = state.library()[0].clone();
        query["aggregate"] = "percent".into();
        query["groupBy"] = "role:status".into();
        query["groupBySecondary"] = "role:assignee".into();
        query["conditions"] = json!([{"field":"role:title","operator":"equals","value":"Visible"}]);
        let run = state
            .with_source(
                Some(&table),
                &mapping,
                &session,
                "queries.preview",
                &json!({"revision":9,"query":query}),
                9,
            )
            .unwrap();
        let key = json!({"revision":9,"runId":run["runId"],"hierarchy":true});
        let page = state
            .with_source(Some(&table), &mapping, &session, "queries.results", &key, 9)
            .unwrap();
        let rows = page["rows"].as_array().unwrap();
        assert_eq!(rows.len(), 5);
        assert_eq!(rows[0]["label"], "Nouveau › B");
        assert_eq!(rows[0]["value"].as_f64(), Some(100.0));
        assert_eq!(rows[1]["label"], "Nouveau › A");
        assert_eq!(rows[1]["value"].as_f64(), Some(50.0));
        assert_eq!(rows[1]["denominator"], 2);
        assert_eq!(rows[2]["label"], "Clos › C");
        assert_eq!(rows[2]["value"].as_f64(), Some(0.0));
        assert_eq!(rows[2]["contributions"], 0);
        assert_eq!(rows[3]["label"], "Nouveau");
        assert_eq!(rows[4]["label"], "Clos");
        let mut changed = state.library().to_vec();
        changed[0]["name"] = "Changement du second poste".into();
        state.refresh(Some(changed)).unwrap();
        assert_eq!(
            state.with_source(Some(&table), &mapping, &session, "queries.results", &key, 9),
            Err(STALE_RUN)
        );
    }
}
