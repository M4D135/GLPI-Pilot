//! Bind once before walking the candidate population, including when it is empty.
//! Fields use the profile's import rules, whereas explicit bounds are query literals.
use super::*;

impl QueryDef {
    fn check_field(
        &self,
        headers: &[String],
        key: &str,
        seen: &mut HashSet<String>,
    ) -> Result<(), String> {
        if !seen.insert(key.to_owned()) {
            return Ok(());
        }
        if let Some(role) = key.strip_prefix("role:") {
            if self
                .bindings
                .as_ref()
                .and_then(|b| b.get(role))
                .is_none_or(|&i| i >= headers.len())
            {
                return Err(format!(
                    "Le champ « {} » est absent, ambigu ou ne correspond plus à la colonne configurée.",
                    self.label(key)
                ));
            }
        } else if let Some(name) = key.strip_prefix("column:") {
            let count = headers.iter().filter(|h| h.as_str() == name).count();
            if count != 1 {
                return Err(format!(
                    "La colonne exacte « {name} » est {}.",
                    if count == 0 {
                        "absente"
                    } else {
                        "présente plusieurs fois"
                    }
                ));
            }
        } else {
            let f = self
                .computed_fields
                .iter()
                .find(|f| Some(f.key.as_str()) == key.strip_prefix("calc:"))
                .ok_or_else(|| format!("Champ calculé non défini : {key}"))?;
            self.check_field(headers, &f.field, seen)?;
            if !f.other_field.is_empty() {
                self.check_field(headers, &f.other_field, seen)?
            }
        }
        Ok(())
    }
    fn literal_date(&self, text: &str) -> Option<NaiveDateTime> {
        self.literals
            .as_ref()
            .map_or_else(|| parse_date(text), |m| m.date_at(text, self.offset))
    }
    pub(super) fn check_inputs(
        &self,
        headers: &[String],
        params: &BTreeMap<String, String>,
    ) -> Result<(), String> {
        let mut seen = HashSet::new();
        for c in &self.conditions {
            let op = c.operator.as_str();
            let mut bounds = vec![];
            if !matches!(op, "empty" | "not-empty") {
                let operands = [(&c.value_source, &c.value), (&c.value2_source, &c.value2)];
                let n = if op.ends_with("-between") || op.ends_with("-outside") {
                    2
                } else {
                    1
                };
                for &(kind, key) in &operands[..n] {
                    let raw = match kind.as_str() {
                        "field" => {
                            self.check_field(headers, key, &mut seen)?;
                            continue;
                        }
                        "parameter" => {
                            let p = self.parameters.iter().find(|p| &p.key == key).ok_or(BAD)?;
                            let v = params.get(key).unwrap_or(&p.default_value).trim();
                            if v.is_empty() || utf16_len(v) > 500 {
                                return Err(format!(
                                    "Renseignez le paramètre « {} » avant le calcul.",
                                    if p.label.is_empty() { key } else { &p.label }
                                ));
                            }
                            if !valid_text(v, 500, false, true)
                                || p.typ == "number" && parse_number(v).is_none()
                                || p.typ == "date" && self.literal_date(v).is_none()
                            {
                                return Err(format!(
                                    "La valeur du paramètre « {key} » ne correspond pas à son type « {} ».",
                                    p.typ
                                ));
                            }
                            v
                        }
                        _ => key.trim(),
                    };
                    bounds.push(raw);
                }
            }
            self.check_field(headers, &c.field, &mut seen)?;
            for raw in &bounds {
                if op.starts_with("number-") && parse_number(raw).is_none() {
                    return Err("Une borne numérique est illisible.".into());
                }
                if op.starts_with("date-") && self.literal_date(raw).is_none() {
                    return Err(
                        "Une borne de date est illisible pour la culture configurée.".into(),
                    );
                }
                if matches!(op, "last-days" | "next-days" | "age-at-least")
                    && !parse_number(raw).is_some_and(|n| (0.0..=36500.0).contains(&n))
                {
                    return Err(
                        "Une durée de condition doit être comprise entre 0 et 36 500 jours.".into(),
                    );
                }
            }
            if let [lo, hi] = bounds.as_slice() {
                if op.starts_with("number-") && parse_number(lo) > parse_number(hi) {
                    return Err(
                        "La borne basse de l’intervalle numérique doit précéder la borne haute."
                            .into(),
                    );
                }
                if op.starts_with("date-") && self.literal_date(lo) > self.literal_date(hi) {
                    return Err("La date de début de l’intervalle doit précéder sa fin.".into());
                }
            }
        }
        if !matches!(self.aggregate.as_str(), "count" | "percent") {
            self.check_field(headers, &self.aggregate_field, &mut seen)?
        }
        for key in [
            &self.group_by,
            &self.group_by_secondary,
            &self.group_by_tertiary,
        ] {
            if !key.is_empty() {
                self.check_field(headers, key, &mut seen)?
            }
        }
        Ok(())
    }
    pub(super) fn source_date(&self, text: &str) -> Option<NaiveDateTime> {
        match &self.mapping {
            Some(m) => m.date_at(text, self.offset),
            None => parse_date(text),
        }
    }
    pub(super) fn source_number(&self, cell: &Cell) -> Option<f64> {
        match (&self.mapping, cell) {
            (Some(m), Cell::Txt(raw)) => m.source_number(raw),
            _ => cell.number().filter(|n| n.is_finite()),
        }
    }
    pub(super) fn values(&self, field: &str, raw: &str) -> Vec<String> {
        if field == "role:assignee"
            && let Some(m) = &self.mapping
        {
            return m.query_members(raw);
        }
        if raw.is_empty() {
            vec![]
        } else {
            vec![raw.to_owned()]
        }
    }
    pub(super) fn test_condition(
        &self,
        c: &ConditionDef,
        row: &[String],
        headers: &[String],
        at: NaiveDateTime,
        params: &BTreeMap<String, String>,
    ) -> Option<bool> {
        let op = c.operator.as_str();
        let left = resolve_field(&c.field, row, headers, self, at, &mut Vec::new());
        let bound = |second: bool| {
            let (kind, key) = if second {
                (&c.value2_source, &c.value2)
            } else {
                (&c.value_source, &c.value)
            };
            resolve_operand(kind, key, row, headers, self, at, params)
        };
        let number = |second: bool| {
            let cell = bound(second)?;
            let kind = if second {
                &c.value2_source
            } else {
                &c.value_source
            };
            if kind == "field" {
                self.source_number(&cell)
            } else {
                cell.number()
            }
        };
        if op.starts_with("number-") {
            let val = self.source_number(left.as_ref()?)?;
            let lo = number(false)?;
            return Some(match op {
                "number-eq" => val == lo,
                "number-gt" => val > lo,
                "number-gte" => val >= lo,
                "number-lt" => val < lo,
                "number-lte" => val <= lo,
                "number-between" | "number-outside" => interval(val, lo, number(true)?, op)?,
                _ => return None,
            });
        }
        if op.starts_with("date-") || matches!(op, "last-days" | "next-days" | "age-at-least") {
            let date = self.source_date(&left?.text())?;
            if !op.starts_with("date-") {
                let n = number(false)?;
                if !(0.0..=36500.0).contains(&n) {
                    return None;
                }
                let age = (at - date).num_milliseconds() as f64 / 86_400_000.0;
                return Some(match op {
                    "last-days" => (0.0..=n).contains(&age),
                    "next-days" => (-n..=0.0).contains(&age),
                    _ => age >= n,
                });
            }
            let instant = |second: bool| {
                let text = bound(second)?.text();
                let kind = if second {
                    &c.value2_source
                } else {
                    &c.value_source
                };
                if kind == "field" {
                    self.source_date(&text)
                } else {
                    self.literal_date(&text)
                }
            };
            let lo = instant(false)?;
            return match op {
                "date-before" => Some(date < lo),
                "date-after" => Some(date > lo),
                _ => interval(date, lo, instant(true)?, op),
            };
        }
        let items = self.values(&c.field, &left.map_or_else(String::new, |v| v.text()));
        match op {
            "empty" => return Some(items.is_empty()),
            "not-empty" => return Some(!items.is_empty()),
            _ => {}
        }
        let rhs = bound(false)?.text();
        let compared = if c.value_source == "field" {
            let other = self.values(&c.value, &rhs);
            if items.is_empty() || other.is_empty() {
                return None;
            }
            other
        } else {
            vec![rhs]
        };
        if matches!(op, "in" | "not-in") {
            let set: HashSet<_> = compared
                .iter()
                .flat_map(|x| x.split([';', '\r', '\n']))
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .map(str::to_uppercase)
                .collect();
            if set.is_empty() {
                return None;
            }
            return Some(items.iter().any(|v| set.contains(&v.to_uppercase())) != (op == "not-in"));
        }
        let targets: Vec<_> = compared.iter().map(|s| s.to_uppercase()).collect();
        let hit = items.iter().any(|item| {
            let s = item.to_uppercase();
            targets.iter().any(|t| match op {
                "equals" | "not-equals" => s == *t,
                "contains" | "not-contains" => s.contains(t.as_str()),
                "starts-with" => s.starts_with(t.as_str()),
                "ends-with" => s.ends_with(t.as_str()),
                _ => false,
            })
        });
        Some(hit != matches!(op, "not-equals" | "not-contains"))
    }
}
fn interval<T: PartialOrd>(v: T, a: T, b: T, op: &str) -> Option<bool> {
    if a > b {
        return None;
    }
    Some((a <= v && v <= b) != op.ends_with("-outside"))
}
