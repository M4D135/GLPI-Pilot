//! The embedded definitions and vocabulary are data from the published library.
//! Selections, preview values and rows are calculated from the current source.
use super::super::{List, correspondance::State as Mapping, tableaux::Source};
use super::*;
use glpi_pilot::copies::lists::mapping::ROLES as ALL_ROLES;
use std::sync::LazyLock;

static DEFINITIONS: LazyLock<Value> = LazyLock::new(|| {
    serde_json::from_str(include_str!("catalog-640.json")).expect("catalogue des requêtes")
});
pub(super) fn catalog() -> &'static Value {
    &DEFINITIONS["catalog"]
}
pub(super) fn defaults() -> Vec<Value> {
    DEFINITIONS["templates"]
        .as_array()
        .expect("modèles")
        .iter()
        .map(|q| {
            let mut row = DEFINITIONS["common"].clone();
            row.as_object_mut()
                .expect("champs")
                .extend(q.as_object().expect("modèle").clone());
            row
        })
        .collect()
}
pub(super) fn fields(headers: &[String], a: &Value, rev: u64) -> Local<Value> {
    let needle = text_arg(a, "search", 200)?.unwrap_or("").to_lowercase();
    let offset = int_arg(a, "offset", 0, 0, 1_000_000)? as usize;
    let mut seen = BTreeMap::new();
    for h in headers {
        *seen.entry(h).or_insert(0) += 1;
    }
    let roles = ALL_ROLES
        .iter()
        .map(|r| (format!("role:{}", r.key), format!("{} · rôle", r.label)));
    let exact = headers
        .iter()
        .filter(|h| seen[h] == 1)
        .map(|h| (format!("column:{h}"), format!("{h} · colonne exacte")))
        .filter(|(k, _)| valid_field(k, false));
    let choices: Vec<_> = roles
        .chain(exact)
        .filter(|(k, s)| {
            needle.is_empty()
                || k.to_lowercase().contains(&needle)
                || s.to_lowercase().contains(&needle)
        })
        .map(|(key, label)| json!({"key":key,"label":label}))
        .collect();
    let total = choices.len();
    let page: Vec<_> = choices.into_iter().skip(offset).take(512).collect();
    Ok(json!({"revision":rev,"total":total,"offset":offset,"fields":page}))
}

impl View<'_> {
    pub(super) fn source(&self, at: NaiveDateTime) -> Local<Source<'_>> {
        Ok(Source::local(
            self.table.ok_or(EMPTY)?,
            self.session,
            "",
            at,
            self.mapping.ok_or(EMPTY)?,
        ))
    }
    pub(super) fn bind(&self, def: &mut QueryDef, at: NaiveDateTime) -> Local<()> {
        let Some(mapping) = self.mapping else {
            return Ok(());
        };
        let source = self.source(at)?;
        let key = &def.base_probe;
        if !source.supports(key) {
            return Err("La base de cette requête est indisponible sur ce relevé.");
        }
        let mut cohort = Vec::new();
        for i in 0..source.table.rows().len() {
            if source.local_metric(i, key)? {
                cohort.push(i);
            }
        }
        def.grain = source.grain();
        def.mapping = Some(mapping.clone());
        def.bindings = Some(mapping.indices(&source.table.headers));
        def.cohort = Some(cohort);
        Ok(())
    }
}

impl State {
    pub(in crate::ui::original) fn original() -> Self {
        Self {
            preview: None,
            queries: defaults(),
            run: None,
        }
    }
    pub(in crate::ui::original) fn library(&self) -> &[Value] {
        &self.queries
    }
    // Reload on every command under the profile lock. A peer can replace the
    // stored library without changing the revision in our window.
    pub(in crate::ui::original) fn refresh(&mut self, values: Option<Vec<Value>>) -> Local<()> {
        let loaded = values.unwrap_or_else(defaults);
        if self.queries == loaded {
            return Ok(());
        }
        let mut ids = BTreeSet::new();
        if loaded.len() > MAX_QUERIES {
            return Err(BAD);
        }
        for q in &loaded {
            let def = parse_query(q)?;
            validate_query(&def)?;
            if !ids.insert(def.id.to_ascii_lowercase()) {
                return Err(BAD);
            }
        }
        self.preview = None;
        self.queries = loaded;
        self.run = None;
        Ok(())
    }
    pub(in crate::ui::original) fn with_source(
        &mut self,
        table: Option<&List>,
        mapping: &Mapping,
        session: &Value,
        op: &str,
        a: &Value,
        rev: u64,
    ) -> Local<Value> {
        let stamp = if session["historical"] == true {
            chrono::DateTime::parse_from_rfc3339(session["date"].as_str().ok_or(EMPTY)?)
                .map_err(|_| EMPTY)?
        } else {
            // Use one instant even during the repeated hour at the end of DST.
            let utc: chrono::DateTime<chrono::Utc> = std::time::SystemTime::now().into();
            let local = crate::schedule::local_time(utc.timestamp()).ok_or(BAD)?;
            let seconds =
                i32::try_from(local.and_utc().timestamp() - utc.timestamp()).map_err(|_| BAD)?;
            let offset = chrono::FixedOffset::east_opt(seconds).ok_or(BAD)?;
            utc.with_timezone(&offset)
        };
        let mut view = View {
            requetes: self,
            table,
            mapping: Some(mapping),
            session,
            opened: stamp.naive_local(),
            stamp: Some(stamp),
        };
        view.dispatch(op, a, rev)
    }
}

fn verdict(value: Option<bool>) -> &'static str {
    match value {
        Some(true) => "Vrai",
        Some(false) => "Faux",
        None => "Indéterminé",
    }
}
impl Node {
    fn trace(&self, values: &[Option<bool>], steps: &mut Vec<String>) {
        match self {
            Node::Leaf(_) => return,
            Node::Not(child) => child.trace(values, steps),
            Node::All(children) | Node::Any(children) => {
                for child in children {
                    child.trace(values, steps)
                }
            }
        }
        steps.push(format!(
            "{} → {}",
            self.describe(),
            verdict(self.evaluate(values))
        ));
    }
}
impl QueryDef {
    fn label<'a>(&'a self, key: &'a str) -> &'a str {
        if let Some(role) = key.strip_prefix("role:") {
            return ALL_ROLES
                .iter()
                .find(|r| r.key == role)
                .map_or(role, |r| r.label.as_str());
        }
        if let Some(calc) = key.strip_prefix("calc:") {
            return self
                .computed_fields
                .iter()
                .find(|c| c.key == calc)
                .map_or(calc, |c| c.label.as_str());
        }
        key.strip_prefix("column:").unwrap_or(key)
    }
    pub(super) fn explain(
        &self,
        table: &List,
        row: usize,
        run: &Run,
        within: bool,
        logic: &Node,
        values: &[Option<bool>],
    ) -> Value {
        let text = |key: &str| {
            resolve_field(
                key,
                &table.rows()[row],
                &table.headers,
                self,
                run.calculated,
                &mut Vec::new(),
            )
            .map_or_else(String::new, |v| v.text())
        };
        let operand = |kind: &str, key: &str| match kind {
            "field" => format!("{} = {}", self.label(key), text(key)),
            "parameter" => format!(
                "${} = {}",
                key,
                run.parameters.get(key).map_or("", |s| s.trim())
            ),
            _ => key.trim().to_owned(),
        };
        let conditions:Vec<Value>=self.conditions.iter().enumerate().map(|(i,c)|{
            let mut comparison=operand(&c.value_source,&c.value);
            if c.operator.ends_with("between")||c.operator.ends_with("outside"){
                comparison.push_str(" … ");
                comparison.push_str(&operand(&c.value2_source,&c.value2));
            }
            let explanation=if values[i].is_some(){"Comparaison évaluée sur la valeur du relevé."}else{
                "Valeur absente, illisible, calcul impossible ou intervalle invalide ; aucun zéro n’est inventé."
            };
            json!({"number":i+1,"field":self.label(&c.field),"operator":c.operator,
                "value":text(&c.field),"comparison":comparison,"decision":verdict(values[i]),"explanation":explanation})
        }).collect();
        let mut steps = Vec::new();
        logic.trace(values, &mut steps);
        let (decision, message) = match (within, logic.evaluate(values)) {
            (false, _) => (
                "false",
                "Ce ticket est hors du périmètre de départ de la requête. Les conditions ci-dessous sont expliquées à titre de contrôle.",
            ),
            (_, Some(true)) => (
                "true",
                "Ce ticket est retenu : l’expression logique est vraie.",
            ),
            (_, Some(false)) => (
                "false",
                "Ce ticket n’est pas retenu : l’expression logique est fausse.",
            ),
            (_, None) => (
                "unknown",
                "Ce ticket n’est pas retenu : les informations disponibles ne permettent pas de décider.",
            ),
        };
        json!({"row":row,"withinBase":within,"decision":decision,"logic":logic.describe(),"steps":steps,"message":message,"conditions":conditions})
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    fn compare(a: &Value, b: &Value, loc: &str) {
        match (a, b) {
            (Value::Number(x), Value::Number(y)) => assert_eq!(x.as_f64(), y.as_f64(), "{loc}"),
            (Value::Object(x), Value::Object(y)) => {
                assert_eq!(x.len(), y.len(), "{loc} keys {:?} {:?}", x.keys(), y.keys());
                for (key, v) in y {
                    compare(
                        x.get(key).unwrap_or_else(|| panic!("{loc} missing {key}")),
                        v,
                        &format!("{loc}.{key}"),
                    );
                }
            }
            (Value::Array(x), Value::Array(y)) => {
                assert_eq!(x.len(), y.len(), "{loc}");
                for (i, (a, b)) in x.iter().zip(y).enumerate() {
                    compare(a, b, &format!("{loc}.{i}"));
                }
            }
            _ => assert_eq!(a, b, "{loc}"),
        }
    }

    #[test]
    fn published_library_and_original_query_session_with_and_without_a_source() {
        let cases: Vec<Value> = serde_json::from_str(include_str!(
            "../../../../../../parity/queries-session.json"
        ))
        .unwrap();
        assert_eq!(cases.len(), 2);
        let mapping = Mapping::default();
        for case in cases {
            let loaded = case["loaded"] == true;
            let source = loaded.then(|| {
                let headers: Vec<String> = serde_json::from_value(case["headers"].clone()).unwrap();
                // Raw, duplicate header as observed before import disambiguation.
                let mut unique = headers.clone();
                unique[7] = "Site.2".into();
                let mut data = List::from_snapshot(
                    unique,
                    serde_json::from_value(case["rows"].clone()).unwrap(),
                )
                .unwrap();
                data.headers = headers;
                data
            });
            let session = json!({"date":"2026-10-22T09:00:00+00:00","complete":true});
            let mut state = State::original();
            let mut rev = 0;
            let mut current = Value::Null;
            let mut reload = State::original();
            if !loaded {
                assert_eq!(case["templates"].as_array().unwrap().len(), 80);
                for q in case["templates"].as_array().unwrap() {
                    let actual = state
                        .with_source(
                            None,
                            &mapping,
                            &session,
                            "queries.get",
                            &json!({"id":q["id"]}),
                            0,
                        )
                        .unwrap();
                    compare(&actual, q, "template");
                }
            }
            for (i, c) in case["calls"].as_array().unwrap().iter().enumerate() {
                let op = c["op"].as_str().unwrap();
                let name = format!("{loaded} {i} {op}");
                let mut input = c["input"].clone();
                if input["runId"] == "current" {
                    input["runId"] = current.clone();
                }
                let result =
                    state.with_source(source.as_ref(), &mapping, &session, op, &input, rev);
                let mut events = vec![];
                match result {
                    Ok(mut val) => {
                        assert_eq!(c["error"], "", "{name}");
                        if op == "queries.preview" {
                            current = val["runId"].clone();
                            assert!(guid_id(current.as_str().unwrap()));
                            val["runId"] = "current".into();
                            let stamp = chrono::DateTime::parse_from_rfc3339(
                                val["calculatedAt"].as_str().unwrap(),
                            )
                            .unwrap();
                            let stamp = stamp.format("%d/%m/%Y %H:%M:%S %:z").to_string();
                            let detail = val["metric"]["explanation"].as_str().unwrap();
                            assert!(detail.contains(&stamp));
                            val["metric"]["explanation"] =
                                detail.replace(&stamp, "{instant}").into();
                            val["calculatedAt"] = "checked".into();
                        }
                        if matches!(op, "queries.save" | "queries.delete") {
                            reload.refresh(Some(state.library().to_vec())).unwrap();
                            assert_eq!(reload.library(), state.library());
                            rev = revision(op, rev).unwrap();
                            events.extend_from_slice(changes(op));
                        }
                        compare(&val, &c["answer"], &name);
                    }
                    Err(e) => assert_eq!(c["error"], e, "{name}"),
                }
                assert_eq!(c["delta"], rev, "{name}");
                assert_eq!(c["events"], json!(events), "{name}");
            }
        }
    }
}
