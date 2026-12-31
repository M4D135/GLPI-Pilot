//! Native 6.4 snapshot output. The public preview and both sides of widget
//! impact analysis must use identical aggregate and missing-value semantics.
mod filters;
use super::*;

pub(super) const TOO_LONG: &str = "Un champ calculé produit plus de 100 000 caractères. Réduisez les concaténations de cette requête.";

pub(super) fn aggregate(
    def: &QueryDef,
    indices: &[usize],
    rows: &[Vec<String>],
    headers: &[String],
    at: NaiveDateTime,
    base: usize,
) -> AggOutcome {
    let key = def.aggregate.as_str();
    let mut contributions = Vec::new();
    let mut values = Vec::new();
    let mut distinct = HashSet::new();
    let (mut sum, mut correction) = (0.0_f64, 0.0_f64);
    if matches!(key, "count" | "percent") {
        contributions.extend_from_slice(indices);
    } else {
        for &i in indices {
            let Some(cell) = resolve_field(
                &def.aggregate_field,
                &rows[i],
                headers,
                def,
                at,
                &mut Vec::new(),
            ) else {
                continue;
            };
            if key == "distinct" {
                let items = def.values(&def.aggregate_field, &cell.text());
                if items.is_empty() {
                    continue;
                }
                distinct.extend(items.iter().map(|name| name.to_uppercase()));
            } else {
                let Some(v) = def.source_number(&cell) else {
                    continue;
                };
                values.push(v);
                let next = sum + v;
                correction += if sum.abs() >= v.abs() {
                    (sum - next) + v
                } else {
                    (v - next) + sum
                };
                sum = next;
            }
            contributions.push(i)
        }
    }
    let value = match key {
        "count" => Some(indices.len() as f64),
        "percent" => (base != 0).then(|| 100.0 * indices.len() as f64 / base as f64),
        "distinct" => Some(distinct.len() as f64),
        _ if values.is_empty() => None,
        "sum" => Some(sum + correction),
        "average" => Some((sum + correction) / values.len() as f64),
        "min" => values.iter().copied().reduce(f64::min),
        "max" => values.iter().copied().reduce(f64::max),
        "median" => percentile_value(&values, 50.0),
        "percentile" => percentile_value(&values, def.percentile),
        _ => None,
    }
    .filter(|n| n.is_finite());
    let field = def
        .aggregate_field
        .strip_prefix("calc:")
        .and_then(|k| def.computed_fields.iter().find(|f| f.key == k));
    let unit = match key {
        "count" => def.grain,
        "percent" => "%",
        "distinct" => "valeurs distinctes",
        _ => match field {
            Some(f) if !f.unit.is_empty() => f.unit.as_str(),
            Some(f) if matches!(f.function.as_str(), "days-between" | "age-days") => "jours",
            Some(f) if f.function == "length" => "caractères",
            _ => "valeur",
        },
    };
    let sample = if matches!(key, "count" | "percent") {
        base
    } else {
        contributions.len()
    };
    AggOutcome {
        value,
        unit: unit.to_owned(),
        sample,
        contributions,
        denominator: base,
        available: true,
        message: String::new(),
    }
}
pub(super) fn unexplained(row: usize, message: String) -> Value {
    json!({"row":row,"withinBase":false,"decision":"unknown","logic":"","steps":[],"conditions":[],"message":message})
}
fn n0(n: usize) -> String {
    let raw = n.to_string();
    let mut out = String::new();
    for (i, c) in raw.char_indices() {
        if i > 0 && (raw.len() - i).is_multiple_of(3) {
            out.push('\u{202f}')
        }
        out.push(c)
    }
    out
}
impl ResultData {
    fn unavailable(def: &QueryDef, message: String) -> Self {
        Self {
            available: false,
            message,
            metric_value: None,
            metric_unit: if def.aggregate == "percent" {
                "%"
            } else {
                def.grain
            }
            .to_owned(),
            metric_sample: 0,
            unknown_rows: 0,
            rows: vec![],
            groups: vec![],
            hierarchy: vec![],
            base_len: 0,
            invalid: 0,
            excluded: 0,
            contributions: 0,
        }
    }
    fn sample(&self) -> Option<usize> {
        self.available.then_some(self.metric_sample)
    }
    fn missing(&self) -> usize {
        self.rows.len().saturating_sub(self.contributions)
    }
    fn describe(&self) -> String {
        let mut m = format!(
            "{} ligne(s) retenue(s) sur {}.",
            n0(self.rows.len()),
            n0(self.base_len)
        );
        if self.invalid > 0 {
            m.push_str(&format!(" {} ligne(s) avec une valeur numérique/date absente ou illisible, dont {} non retenue(s).",n0(self.invalid),n0(self.excluded)))
        }
        if self.missing() > 0 {
            m.push_str(&format!(
                " {} valeur(s) absente(s) ou illisible(s) exclue(s) de l’agrégat.",
                n0(self.missing())
            ))
        }
        if self.metric_value.is_none() {
            m.push_str(" Agrégat non calculable sur cet échantillon.")
        }
        m
    }
    fn explanation(&self, def: &QueryDef, instant: &str, complete: bool) -> Local<String> {
        if !self.available {
            return Ok(self.message.clone());
        }
        let mut text = format!(
            "Base : {} ({} lignes du périmètre). {} Calculé au {instant}. ",
            def.base_label(),
            n0(self.base_len),
            def.base_note(instant)
        );
        if def.conditions.is_empty() {
            text.push_str("Aucune condition supplémentaire. ")
        } else {
            let logic = parse_logic(
                &def.condition_expression,
                def.conditions.len(),
                &def.match_mode,
            )?;
            text.push_str(&format!("Logique : {}. Une ligne n’est retenue que si l’expression est vraie. Les valeurs illisibles donnent un résultat indéterminé ; NON ne les transforme pas en valeurs vraies. ",logic.describe()));
        }
        text.push_str(
            "Comparaisons textuelles littérales, insensibles à la casse, espaces de bord ignorés. ",
        );
        if !complete {
            text.push_str(
                "Le relevé source est incomplet ou son exhaustivité n’est pas confirmée. ",
            )
        }
        if self.invalid > 0 {
            text.push_str(&format!("{} ligne(s) avec un nombre ou une date absent/illisible dans une condition ; {} de ces lignes non retenue(s). ",n0(self.invalid),n0(self.excluded)));
            if self.invalid > self.excluded {
                text.push_str(&format!(
                    "{} retenue(s) grâce à une autre condition OU vraie. ",
                    n0(self.invalid - self.excluded)
                ))
            }
        }
        match def.aggregate.as_str(){
            "count"=>text.push_str("Comptage des lignes retenues."),
            "percent"=>text.push_str("Part des lignes retenues sur la population de base avant conditions ; les valeurs de condition illisibles restent dans ce dénominateur."),
            "distinct"=>text.push_str("Valeurs distinctes non vides, insensibles à la casse ; toutes les lignes contributrices sont conservées."),
            "median"=>text.push_str("Médiane par interpolation linéaire des nombres finis uniquement (rang (n−1) × 0,5)."),
            "percentile"=>text.push_str(&format!("Percentile P{} par interpolation linéaire des nombres finis (rang (n−1) × P/100).",def.percentile.to_string().replace('.',","))),
            _=>text.push_str("Agrégat sur les nombres finis uniquement : virgule ou point décimal, milliers séparés par espaces ; aucune conversion implicite d’unité."),
        }
        if self.missing() > 0 {
            text.push_str(&format!(
                " {} valeur(s) d’agrégat absente(s) ou illisible(s), exclue(s).",
                n0(self.missing())
            ))
        }
        if self.metric_value.is_none() {
            text.push_str(" Aucune valeur calculable sur cet échantillon ; un résultat absent reste indisponible.")
        }
        Ok(text)
    }
}
impl View<'_> {
    pub(super) fn metric(&self, def: &QueryDef, d: &ResultData) -> Local<Value> {
        let at = self
            .stamp
            .ok_or(BAD)?
            .format("%d/%m/%Y %H:%M:%S %:z")
            .to_string();
        let explanation = super::super::tableaux::participation::clip(
            &d.explanation(def, &at, self.session["complete"] == true)?,
            4000,
        );
        let label = if d.available {
            def.name.clone()
        } else {
            def.name
                .replace(char::REPLACEMENT_CHARACTER, " ")
                .trim()
                .to_owned()
        };
        Ok(
            json!({"key":format!("query:{}",def.id),"label":label,"value":d.metric_value,"unit":d.metric_unit,"explanation":explanation,
          "count":d.contributions,"sample":d.sample(),"missingSample":d.available.then_some(d.unknown_rows+d.missing()),"tone":"normal","volumeWeather":null}),
        )
    }
    pub(super) fn evaluate(
        &self,
        def: &mut QueryDef,
        params: &BTreeMap<String, String>,
        scope: Option<&[usize]>,
    ) -> Local<ResultData> {
        let table = self.table.ok_or(EMPTY)?;
        if self.mapping.is_none() {
            return evaluate_query(def, params, table.rows(), &table.headers, self.opened);
        }
        def.offset = *self.stamp.ok_or(BAD)?.offset();
        if let Err(message) = self.prepare(def, params, self.opened, scope) {
            return Ok(ResultData::unavailable(def, message));
        }
        match evaluate_query(def, params, table.rows(), &table.headers, self.opened) {
            Ok(mut result) => {
                result.message = result.describe();
                Ok(result)
            }
            Err(e) => Ok(ResultData::unavailable(def, e.to_owned())),
        }
    }
    pub(super) fn impacts(&self, before: &QueryDef, after: &QueryDef) -> Local<Vec<Value>> {
        let board_settings = &self.session["queryDashboard"];
        let metric = format!("query:{}", after.id);
        let distribution = format!("query-group:{}", after.id);
        let mut out = Vec::new();
        let source = self.source(self.opened)?;
        for (personal, name) in [(false, "layout"), (true, "personalLayout")] {
            let mut cache: HashMap<String, (Value, Value, String)> = HashMap::new();
            let scope = std::cell::OnceCell::new();
            for board in array(&board_settings[name]["boards"]) {
                for widget in array(&board["widgets"]) {
                    if widget["sourceKey"] != metric && widget["sourceKey"] != distribution {
                        continue;
                    }
                    let board_filters = &board["filters"];
                    let widget_filters = &widget["filters"];
                    let grouped = widget["kind"] == "distribution";
                    let top = widget["topCount"].as_u64().unwrap_or(10) as usize;
                    let signature =
                        serde_json::to_string(&(board_filters, widget_filters, grouped, top))
                            .map_err(|_| BAD)?;
                    let (prior, next, error) = cache.entry(signature).or_insert_with(|| {
                        let side = |definition: &QueryDef| -> Result<Value, String> {
                            let root = scope
                                .get_or_init(|| filters::root(&source, board_settings, personal));
                            let rows = root.as_ref().map_err(|e| e.to_string())?;
                            self.assess(
                                &source,
                                rows,
                                definition,
                                [board_filters, widget_filters],
                                grouped.then_some(top),
                            )
                        };
                        match side(before) {
                            Err(e) => (Value::Null, Value::Null, e),
                            Ok(old) => match side(after) {
                                Ok(new) => (old, new, String::new()),
                                Err(e) => (old, Value::Null, e),
                            },
                        }
                    });
                    let title = widget["title"]
                        .as_str()
                        .filter(|s| !s.is_empty())
                        .unwrap_or(&before.name);
                    out.push(json!({"personal":personal,"board":board["name"],"title":title,"hidden":widget["hidden"]==true,
                        "filters":array(board_filters).len()+array(widget_filters).len(),"prior":prior,"next":next,"error":error}));
                }
            }
        }
        Ok(out)
    }
}
fn array(v: &Value) -> &[Value] {
    v.as_array().map_or(&[], Vec::as_slice)
}
