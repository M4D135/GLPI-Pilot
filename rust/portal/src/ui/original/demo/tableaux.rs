//! Tableaux des relevés locaux et de simulation. Une disposition appartient à une seule session.
//! Les modèles de rubriques viennent de la sonde 6.3.1, jamais les résultats des indicateurs.
pub(in crate::ui::original) mod boards;
mod catalogue;
mod chronology;
mod indicateurs;
#[cfg(test)]
mod layouts;
pub(super) use indicateurs::{UNSUP, filtered as query_filtered};
mod matrices;
mod meteo;
pub(in crate::ui::original) mod participation;
pub(in crate::ui::original) mod saved;
mod slides;
mod source;
pub(in crate::ui::original) mod weather;
use super::{BAD, Demo, Local, team};
pub(in crate::ui::original) use indicateurs::page as analytics_page;
use indicateurs::{Run, calculate, filtered, filters, indices, scope_for};
pub(super) use indicateurs::{page as query_page, row_metric};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
pub(in crate::ui::original) use source::Source;
use std::collections::{BTreeMap, BTreeSet};
use std::sync::LazyLock;

pub(in crate::ui::original) const OPS: &[&str] = &[
    "dashboard.get",
    "dashboard.history",
    "dashboard.data",
    "dashboard.rows",
    "dashboard.layout.get",
    "dashboard.layout.save",
    "dashboard.layout.undo",
    "dashboard.layout.redo",
    "dashboard.board.create",
    "dashboard.business.copy",
    "dashboard.business.reset",
    "dashboard.presentation.get",
    "dashboard.presentation.save",
    "dashboard.selection.remember",
    "dashboard.layout.import",
    "dashboard.layout.export",
    "dashboard.layout.append",
    "dashboard.copyIds",
    "dashboard.weatherSelection.save",
    "dashboard.weatherSelection.remove",
];
const INVALID: &str = "Disposition de tableau invalide ou trop volumineuse.";
pub(in crate::ui::original) fn check_access(
    role: glpi_pilot::permissions::Role,
    op: &str,
) -> Local<()> {
    if role == glpi_pilot::permissions::Role::User && !glpi_pilot::permissions::user_operation(op) {
        return Err("Cette opération nécessite le profil Technicien ou Administrateur.");
    }
    Ok(())
}
pub(in crate::ui::original) fn widget_details(op: &str, a: &Value) -> bool {
    matches!(
        a["kind"].as_str(),
        Some("participation" | "matrix" | "oldest" | "timeline")
    ) && matches!(
        op,
        "dashboard.data" | "dashboard.rows" | "dashboard.copyIds"
    )
}

pub(in crate::ui::original) fn inactive(a: &Value, rev: u64) -> &'static str {
    if a["revision"] != rev {
        slides::REV
    } else {
        slides::NO_RUN
    }
}

const STALE: &str = "Le tableau a changé. Recalculez les indicateurs.";
const MISSING: &str = "Tableau de bord introuvable.";
const MAX: usize = 2 * 1024 * 1024;
static MODELS: LazyLock<Vec<Value>> = LazyLock::new(|| {
    serde_json::from_str(include_str!("../../../../../parity/boards-models.json"))
        .expect("modèles 6.3.1")
});
#[derive(Default, Clone)]
pub(in crate::ui::original) struct State {
    journals: BTreeMap<String, Journal>,
    run: Option<Run>,
    report: Value,
}
#[derive(Default, Clone)]
struct Journal {
    undo: Vec<Value>,
    redo: Vec<Value>,
    expected: String,
}
fn copy_ids<'a>(ids: impl Iterator<Item = &'a str>) -> Local<Value> {
    let (mut text, mut used, mut count, mut missing) = (String::new(), 0usize, 0usize, 0usize);
    for id in ids.map(str::trim) {
        if id.is_empty() {
            missing += 1;
            continue;
        }
        let len = id.encode_utf16().count();
        if used + len + 1 > 2_000_000 {
            return Err(
                "Cette liste est trop longue pour la copie. Exportez le périmètre pour conserver tous les identifiants.",
            );
        }
        if count > 0 {
            text.push(';');
            used += 1;
        }
        text.push_str(id);
        used += len;
        count += 1;
    }
    if count == 0 {
        return Err("Aucun identifiant renseigné à copier dans cette sélection.");
    }
    Ok(
        json!({"copied":true,"occurrences":count+missing,"count":count,"missing":missing,"_text":text}),
    )
}
fn array(v: &Value) -> Local<&[Value]> {
    v.as_array().map(Vec::as_slice).ok_or(INVALID)
}
fn list(v: &Value) -> Local<&[Value]> {
    if v.is_null() { Ok(&[]) } else { array(v) }
}
fn text(v: &Value, max: usize) -> Local<&str> {
    let s = v.as_str().ok_or(INVALID)?;
    if s.trim().is_empty() || s.encode_utf16().count() > max || s.chars().any(char::is_control) {
        return Err(INVALID);
    }
    Ok(s)
}
fn key(v: &Value) -> Local<&str> {
    text(v, 96)
}
fn num(v: &Value, d: usize, max: usize) -> Local<usize> {
    if v.is_null() {
        return Ok(d);
    }
    v.as_u64()
        .and_then(|n| usize::try_from(n).ok())
        .filter(|n| *n <= max)
        .ok_or(INVALID)
}
fn hash(v: &Value) -> Local<String> {
    let data = serde_json::to_vec(v).map_err(|_| INVALID)?;
    if data.len() > MAX {
        return Err(INVALID);
    }
    Ok(format!("{:X}", Sha256::digest(data)))
}
fn group(a: &Value) -> Local<String> {
    if a.get("personal").is_some_and(|p| !p.is_boolean()) {
        return Err(INVALID);
    }
    match a
        .get("businessView")
        .map_or(Some(""), Value::as_str)
        .ok_or(INVALID)?
    {
        "" => Ok(if a["personal"] == true
            || a["technicianKey"].as_str().is_some_and(|k| !k.is_empty())
        {
            "personalLayout"
        } else {
            "layout"
        }
        .into()),
        view => {
            let id = format!("business-{view}");
            MODELS
                .iter()
                .find(|m| m["id"] == id)
                .map(|_| id)
                .ok_or(MISSING)
        }
    }
}
fn layout(s: &Value, g: &str) -> Local<Value> {
    layout_for(s, g, None)
}
fn layout_for(s: &Value, g: &str, data: Option<&Source<'_>>) -> Local<Value> {
    let d = &s["dashboard"];
    if !g.starts_with("business-") {
        return Ok(d[g].clone());
    }
    let b = list(&d["business"]["boardOverrides"])?
        .iter()
        .chain(MODELS.iter())
        .find(|b| b["id"] == g)
        .ok_or(MISSING)?;
    let mut l = d["layout"].clone();
    l["activeBoardId"] = json!(g);
    l["boards"] = if g == "business-weather" {
        json!([weather::board_for(s, data)?])
    } else if matches!(g, "business-participants" | "business-followup")
        && !list(&d["business"]["boardOverrides"])?
            .iter()
            .any(|o| o["id"] == g)
    {
        json!([participation::board_for(s, b)?])
    } else {
        json!([b])
    };
    Ok(l)
}
fn board<'a>(l: &'a Value, a: &Value) -> Local<&'a Value> {
    let id = match a.get("boardId") {
        None => key(&l["activeBoardId"])?,
        Some(v) if v == "" => key(&l["activeBoardId"])?,
        Some(v) => key(v)?,
    };
    array(&l["boards"])?
        .iter()
        .find(|b| b["id"] == id)
        .ok_or(MISSING)
}
pub(super) fn check_deck(b: &Value, deck: &Value) -> Local<()> {
    slides::normalized(b, deck).map(|_| ())
}
fn check_selection(a: &Value) -> Local<()> {
    saved::normalized(a).map(|_| ())
}
pub(in crate::ui::original) fn validate(l: &Value) -> Local<()> {
    let bs = array(&l["boards"])?;
    if l["version"] != 1 || !(1..=12).contains(&bs.len()) {
        return Err("La disposition doit contenir de 1 à 12 tableaux de bord, au format 1.");
    }
    boards::check_layout(l)?;
    let mut ids = BTreeSet::new();
    for b in bs {
        if !ids.insert(key(&b["id"])?)
            || array(&b["widgets"])?.len()
                > if b["id"] == "business-workspace" {
                    120
                } else {
                    60
                }
        {
            return Err(INVALID);
        }
        text(&b["name"], 120)?;
        filters(&b["filters"])?;
        filters(&b["comparisonFilters"])?;
        if !b["savedSelection"].is_null() {
            check_selection(&b["savedSelection"])?
        }
        let mut ws = BTreeSet::new();
        for w in array(&b["widgets"])? {
            if !ws.insert(key(&w["id"])?)
                || !matches!(
                    key(&w["kind"])?,
                    "metric"
                        | "distribution"
                        | "note"
                        | "weather"
                        | "timeline"
                        | "attention"
                        | "oldest"
                        | "participation"
                        | "sites"
                        | "quality"
                        | "matrix"
                        | "histogram"
                        | "boxplot"
                        | "scatter"
                        | "map"
                        | "history"
                )
            {
                return Err(INVALID);
            }
            filters(&w["filters"])?;
            meteo::validate_widget(w)?;
            participation::validate_widget(w)?;
        }
        check_deck(b, &b["presentation"])?;
    }
    if !ids.contains(key(&l["activeBoardId"])?) {
        return Err(MISSING);
    }
    hash(l)?;
    Ok(())
}
// Presentation and slide references live inside a board. Only a
// colliding board ID changes during import, never its widget IDs.
fn append(mut l: Value, imported: &Value) -> Local<(Value, Value)> {
    validate(&l)?;
    validate(imported)?;
    let current = array(&l["boards"])?;
    if current.len() + array(&imported["boards"])?.len() > 12 {
        return Err(
            "L’ajout dépasserait la limite de 12 tableaux. Libérez une place ou importez moins de tableaux.",
        );
    }
    let mut ids: BTreeSet<_> = current
        .iter()
        .map(|b| b["id"].as_str().unwrap_or_default().to_owned())
        .collect();
    let mut names: BTreeSet<_> = current
        .iter()
        .map(|b| b["name"].as_str().unwrap_or_default().to_lowercase())
        .collect();
    let mut additions = vec![];
    for old in array(&imported["boards"])? {
        let mut b = old.clone();
        let original = text(&old["name"], 120)?;
        let mut id = key(&old["id"])?.to_owned();
        while !ids.insert(id.clone()) {
            id = team::guid()?;
        }
        let mut name = original.to_owned();
        let mut suffix_number = 1;
        while !names.insert(name.to_lowercase()) {
            let suffix = if suffix_number == 1 {
                " (importé)".to_owned()
            } else {
                format!(" (importé {suffix_number})")
            };
            suffix_number += 1;
            name = original.to_owned();
            while name.encode_utf16().count() + suffix.encode_utf16().count() > 120 {
                name.pop();
            }
            name = format!("{}{suffix}", name.trim_end());
        }
        b["name"] = json!(name);
        b["id"] = json!(id);
        additions.push(json!({"sourceId":old["id"],"id":id,"originalName":original,"name":name,"widgetCount":array(&old["widgets"])?.len()}));
        if old["id"] == imported["activeBoardId"] {
            l["activeBoardId"] = json!(id);
        }
        l["boards"].as_array_mut().ok_or(INVALID)?.push(b);
    }
    validate(&l)?;
    Ok((l, json!(additions)))
}
fn store(s: &mut Value, g: &str, l: &Value) -> Local<()> {
    if g.starts_with("business-") {
        if array(&l["boards"])?.len() != 1 || l["boards"][0]["id"] != g {
            return Err(INVALID);
        }
        let items = s["dashboard"]["business"]["boardOverrides"]
            .as_array_mut()
            .ok_or(INVALID)?;
        items.retain(|b| b["id"] != g);
        items.push(l["boards"][0].clone());
    } else {
        s["dashboard"][g] = l.clone()
    }
    Ok(())
}

impl State {
    pub(in crate::ui::original) fn invalidate_business(&mut self) {
        self.journals.retain(|key, _| !key.starts_with("business-"));
        self.run = None;
        self.report = Value::Null;
    }
    fn journal(&mut self, g: &str, before: &Value) -> Local<&mut Journal> {
        let j = self.journals.entry(g.to_owned()).or_default();
        let digest = hash(before)?;
        if j.expected != digest {
            *j = Journal {
                expected: digest,
                ..Default::default()
            }
        }
        Ok(j)
    }
    fn change(
        &mut self,
        s: &mut Value,
        g: &str,
        old: Value,
        next: Value,
        kind: &str,
    ) -> Local<Value> {
        validate(&next)?;
        let digest = hash(&next)?;
        let j = self.journal(g, &old)?;
        if kind != "save" || next != old {
            store(s, g, &next)?;
            match kind {
                "undo" => {
                    j.undo.pop();
                    j.redo.push(old);
                }
                "redo" => {
                    j.redo.pop();
                    j.undo.push(old);
                }
                "replace" => {
                    j.undo.clear();
                    j.redo.clear();
                }
                _ => {
                    j.undo.push(old);
                    if j.undo.len() > 20 {
                        j.undo.remove(0);
                    }
                    j.redo.clear();
                }
            }
            j.expected = digest;
        }
        let result = json!({"saved":true,"boardId":next["activeBoardId"],"undo":j.undo.len(),"redo":j.redo.len()});
        self.run = None;
        Ok(result)
    }
}
pub(in crate::ui::original) fn import(s: &Value, a: &Value, data: &[u8]) -> Local<Value> {
    let g = group(a)?;
    if g.starts_with("business-") {
        return Err(
            "Importez une disposition dans Tableaux personnalisés. Les paramètres du classeur se reprennent depuis Paramètres du pilotage.",
        );
    }
    if data.len() > MAX {
        return Err("Disposition limitée à 2 Mio.");
    }
    let old = layout(s, &g)?;
    let l: Value = serde_json::from_slice(data.strip_prefix(&[239, 187, 191]).unwrap_or(data))
        .map_err(|_| INVALID)?;
    if l.is_null() {
        return Err("Disposition vide.");
    }
    validate(&l)?;
    let existing = array(&old["boards"])?.len();
    let incoming = array(&l["boards"])?.len();
    let (ok, added, reason) = if existing + incoming > 12 {
        (
            false,
            json!([]),
            format!(
                "L’ajout dépasserait 12 tableaux ({existing} existants + {incoming} importés)."
            ),
        )
    } else {
        match append(old.clone(), &l) {
            Ok((_, add)) => (true, add, String::new()),
            Err(e) => (false, json!([]), e.to_owned()),
        }
    };
    Ok(
        json!({"preview":true,"layout":l,"baseFingerprint":hash(&old)?,"existingBoards":array(&old["boards"])?.len(),"canAppend":ok,"addedBoards":added,"appendReason":reason}),
    )
}
pub(in crate::ui::original) fn export(s: &Value, a: &Value) -> Local<Vec<u8>> {
    let l = layout(s, &group(a)?)?;
    validate(&l)?;
    serde_json::to_vec(&l).map_err(|_| INVALID)
}
impl Demo {
    pub(super) fn report_view(&self, a: &Value, s: &Value, rev: u64) -> Local<&Value> {
        let r = self
            .tableaux
            .run
            .as_ref()
            .filter(|r| r.revision == rev && a["revision"] == rev && a["runId"] == r.id)
            .ok_or(STALE)?;
        if hash(&layout_for(s, &r.group, Some(&Source::exercise(self)))?)? != r.digest
            || self.tableaux.report["queries"] != hash(&json!(self.query_library()))?
        {
            return Err(STALE);
        }
        Ok(&self.tableaux.report)
    }
    pub(super) fn add_query_widget(&mut self, a: &Value, s: &mut Value) -> Local<Value> {
        let q = self
            .query_library()
            .iter()
            .find(|q| q["id"] == a["queryId"])
            .ok_or("Requête introuvable.")?;
        let args = boards::widget_args(a, q)?;
        self.tableaux.arrange("queries.widget.add", &args, s, None)
    }
    pub(in crate::ui::original) fn tableaux(
        &mut self,
        op: &str,
        a: &Value,
        s: &mut Value,
        rev: u64,
    ) -> Local<Value> {
        let mut state = std::mem::take(&mut self.tableaux);
        let result = state.dispatch(&Source::exercise(self), op, a, s, rev);
        self.tableaux = state;
        result
    }
}
impl State {
    pub(in crate::ui::original) fn dispatch(
        &mut self,
        data: &Source<'_>,
        op: &str,
        a: &Value,
        s: &mut Value,
        rev: u64,
    ) -> Local<Value> {
        let presentation = matches!(
            op,
            "dashboard.presentation.get" | "dashboard.presentation.save"
        );
        let thresholds = data.demo.is_none()
            && matches!(
                op,
                "dashboard.weatherSelection.save" | "dashboard.weatherSelection.remove"
            );
        let catalog = op == "dashboard.catalog";
        let details = widget_details(op, a);
        if (presentation || thresholds || catalog || details) && a["revision"] != rev {
            return Err(slides::REV);
        }
        if a.get("revision").is_some_and(|r| r != rev) {
            return Err(STALE);
        }
        if op == "dashboard.business.bootstrap" {
            return weather::bootstrap(s, rev, Some(data));
        }
        if matches!(
            op,
            "dashboard.rows"
                | "dashboard.catalog"
                | "dashboard.data"
                | "dashboard.history"
                | "dashboard.copyIds"
                | "dashboard.weatherSelection.save"
                | "dashboard.weatherSelection.remove"
                | "dashboard.presentation.get"
                | "dashboard.presentation.save"
        ) {
            let run = self
                .run
                .as_ref()
                .filter(|r| r.revision == rev && a["revision"] == rev && r.id == a["runId"])
                .ok_or(if presentation || thresholds || catalog || details {
                    slides::NO_RUN
                } else {
                    STALE
                })?;
            let g = run.group.clone();
            let mut l = layout_for(s, &g, Some(data))?;
            if hash(&l)? != run.digest {
                return Err(if thresholds {
                    "La configuration du widget a changé. Recalculez le tableau avant d’enregistrer ses seuils."
                } else {
                    STALE
                });
            }
            if catalog {
                if self.report["queries"] != hash(&json!(data.queries))? {
                    return Err(STALE);
                }
                return Ok(self.report["catalog"].clone());
            }
            let b = l["boards"]
                .as_array_mut()
                .ok_or(INVALID)?
                .iter_mut()
                .find(|b| b["id"] == run.board)
                .ok_or(MISSING)?;
            if matches!(
                op,
                "dashboard.weatherSelection.save" | "dashboard.weatherSelection.remove"
            ) {
                run.weather.update(b, a, op.ends_with(".remove"))?;
                self.change(s, &g, layout_for(s, &g, Some(data))?, l, "replace")?;
                self.run = None;
                return Ok(json!({"saved":true,"settings":s,"revision":rev}));
            }
            if op == "dashboard.history" {
                // The exercise never queries a real snapshot collection.
                let visible = array(&b["widgets"])?.iter().filter(|w| {
                    w["hidden"] != true
                        && (w["kind"] == "history"
                            || w["kind"] == "metric" && w["showMiniHistory"] == true)
                });
                return Ok(
                    json!({"runId":run.id,"revision":rev,"widgets":visible.map(|w|json!({"id":w["id"],"history":null,"comparison":null})).collect::<Vec<_>>()}),
                );
            }
            if presentation {
                let current = slides::normalized(b, &b["presentation"])?;
                let expected = slides::fingerprint(&current)?;
                if op == "dashboard.presentation.get" {
                    return Ok(json!({"revision":rev,"deck":current,"fingerprint":expected}));
                }
                if a["baseFingerprint"] != expected {
                    return Err(slides::CHANGED);
                }
                let deck = slides::normalized(b, a.get("deck").ok_or(slides::MISSING_DECK)?)?;
                let fingerprint = slides::fingerprint(&deck)?;
                b["presentation"] = deck.clone();
                let digest = hash(&l)?;
                store(s, &g, &l)?;
                self.journals.remove(&g);
                self.run.as_mut().ok_or(STALE)?.digest = digest;
                return Ok(
                    json!({"revision":rev,"deck":deck,"fingerprint":fingerprint,"settings":s}),
                );
            }
            if details && matches!(a["kind"].as_str(), Some("oldest" | "timeline")) {
                return chronology::details(data, run, b, op, a);
            }
            if details && a["kind"] == "matrix" {
                return matrices::details(data, run, op, a);
            }
            if details {
                return participation::details(data, run, b, op, a);
            }
            let rows = run.scope(a)?;
            if op == "dashboard.data" {
                return data.series_page(rows, a);
            }
            let selected = indices(data, rows, a)?;
            if op == "dashboard.copyIds" {
                data.require(0)?;
                return copy_ids(selected.iter().map(|&i| data.cell(i, 0)));
            }
            return indicateurs::page(data.table, &selected, a, rev);
        }
        if op == "dashboard.selection.get" {
            return saved::read(a, s);
        }
        if op == "dashboard.selection.remember" {
            let reply = saved::remember(a, s, rev)?;
            if reply["saved"] == true {
                self.run = None;
                self.journals.remove(&saved::target_group(a)?);
            }
            return Ok(reply);
        }
        if boards::handles(op) {
            return self.arrange(op, a, s, Some(data));
        }
        let g = group(a)?;
        let old = layout_for(s, &g, Some(data))?;
        match op {
            "dashboard.get" => {
                let b = board(&old, a)?;
                let focus = scope_for(data, a)?;
                let mut common = list(&b["filters"])?.to_vec();
                common.extend_from_slice(list(&a["crossFilters"])?);
                let rows = filtered(data, &focus, &Value::Array(common.clone()))?;
                let j = self.journal(&g, &old)?;
                let history = json!({"undo":j.undo.len(),"redo":j.redo.len()});
                let id = team::guid()?;
                let mut run = Run::new(
                    id,
                    g.clone(),
                    rev,
                    key(&b["id"])?.to_owned(),
                    hash(&old)?,
                    rows,
                );
                let mut result = calculate(data, &mut run, b, a, &common, &focus)?;
                self.report = json!({"name":b["name"],"board":b,"widgets":result["widgets"],"catalog":result["catalog"],"queries":hash(&json!(data.queries))?});
                result["baseFingerprint"] = json!(hash(&old)?);
                result["layout"] = old;
                result["layoutHistory"] = history;
                self.run = Some(run);
                Ok(result)
            }
            _ => Err(INVALID),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn exercise() -> (Demo, Value) {
        let settings = super::super::super::preferences::defaults();
        let d = Demo::at(
            settings.clone(),
            super::super::time("01/03/2024 16:00").unwrap(),
        )
        .unwrap();
        (d, settings)
    }
    #[test]
    fn thresholds_and_copy_match_the_640_methods() {
        let cases: Value =
            serde_json::from_str(include_str!("../../../../../parity/weather-selection.json"))
                .unwrap();
        let (mut d, mut s) = exercise();
        let args = json!({"businessView":"weather"});
        let mut layout = layout(&s, "business-weather").unwrap();
        let widgets = layout["boards"][0]["widgets"].as_array_mut().unwrap();
        let mut volume = widgets
            .iter()
            .find(|w| w["presentation"] == "weather-volume" && w["sourceKey"] == "active")
            .unwrap()
            .clone();
        volume["id"] = json!("volume");
        *widgets = vec![volume];
        store(&mut s, "business-weather", &layout).unwrap();
        for case in cases["cases"].as_array().unwrap() {
            let run = d.tableaux("dashboard.get", &args, &mut s, 12).unwrap();
            let op = if case["remove"] == true {
                "dashboard.weatherSelection.remove"
            } else {
                "dashboard.weatherSelection.save"
            };
            let mut request = case["request"].clone();
            request["runId"] = run["runId"].clone();
            request["revision"] = json!(12);
            let before = s.clone();
            let result = d.tableaux(op, &request, &mut s, 12);
            assert_eq!(
                json!(result.as_ref().err().copied().unwrap_or("")),
                case["error"],
                "{request}"
            );
            if result.is_err() {
                assert_eq!(s, before);
            } else {
                assert_eq!(d.tableaux(op, &request, &mut s, 12), Err(STALE));
            }
            let widget = &s["dashboard"]["business"]["boardOverrides"][0]["widgets"][0];
            assert_eq!(
                widget["selectionThresholds"].as_array().unwrap().len(),
                case["selections"]
            );
            assert_eq!(!widget["weatherThresholdPolicy"].is_null(), case["widget"]);
        }
        for case in cases["copies"].as_array().unwrap() {
            let ids = case["rows"]
                .as_array()
                .unwrap()
                .iter()
                .map(|s| s.as_str().unwrap());
            match copy_ids(ids) {
                Ok(mut r) => {
                    assert_eq!(
                        r.as_object_mut().unwrap().remove("_text").unwrap(),
                        case["text"]
                    );
                    assert_eq!(r, case["result"]);
                }
                Err(e) => assert_eq!(e, case["error"]),
            }
        }
        assert!(copy_ids(["𐐷".repeat(1_000_000).as_str()].into_iter()).is_err());
    }
    #[test]
    fn selection_wins_over_widget_and_stale_edits_do_not_commit() {
        let (mut d, mut s) = exercise();
        let get = json!({"businessView":"weather"});
        let subset = json!({"businessView":"weather","crossFilters":[{"kind":"metric","sourceKey":"active"}]});
        let read =
            |d: &mut Demo, s: &mut Value, a: &Value| d.tableaux("dashboard.get", a, s, 5).unwrap();
        let widget = |r: &Value| {
            r["widgets"]
                .as_array()
                .unwrap()
                .iter()
                .find(|v| {
                    v["settings"]["sourceKey"] == "active"
                        && v["weatherSelection"]["canEdit"] == true
                })
                .unwrap()
                .clone()
        };
        let first = read(&mut d, &mut s, &get);
        let id = widget(&first)["id"].clone();
        let save = "dashboard.weatherSelection.save";
        let remove = "dashboard.weatherSelection.remove";
        let mut req = json!({"runId":first["runId"],"revision":5,"widgetId":id,"unit":"percent","denominatorKey":"selection-active","mode":"widget","warningValue":50,"criticalValue":100});
        let before = s.clone();
        assert_eq!(d.tableaux(save, &req, &mut s, 6), Err(STALE));
        assert_eq!(s, before);
        d.tableaux(save, &req, &mut s, 5).unwrap();
        let second = read(&mut d, &mut s, &get);
        let global = widget(&second);
        assert_eq!(
            global["weatherSelection"]["evaluation"]["evaluatedValue"],
            100.0
        );
        assert_eq!(global["content"]["volumeWeather"]["state"], "watch");
        req["runId"] = second["runId"].clone();
        req["mode"] = json!("selection");
        req["warningValue"] = json!(100);
        req["selectionKey"] = json!("forged");
        d.tableaux(save, &req, &mut s, 5).unwrap();
        let current = read(&mut d, &mut s, &get);
        assert_eq!(widget(&current)["content"]["volumeWeather"]["state"], "sun");
        let filtered = read(&mut d, &mut s, &subset);
        assert_eq!(
            widget(&filtered)["weatherSelection"]["evaluation"]["mode"],
            "widget"
        );
        req["runId"] = current["runId"].clone();
        let before = s.clone();
        assert_eq!(d.tableaux(remove, &req, &mut s, 5), Err(STALE));
        assert_eq!(before, s);
        let back = read(&mut d, &mut s, &get);
        req["runId"] = back["runId"].clone();
        d.tableaux(remove, &req, &mut s, 5).unwrap();
        let back = read(&mut d, &mut s, &get);
        assert_eq!(
            widget(&back)["weatherSelection"]["evaluation"]["mode"],
            "widget"
        );
        let empty = read(
            &mut d,
            &mut s,
            &json!({"businessView":"weather","crossFilters":[{"kind":"metric","sourceKey":"closed"}]}),
        );
        assert!(widget(&empty)["weatherSelection"]["evaluation"]["evaluatedValue"].is_null());
        assert_eq!(
            widget(&empty)["content"]["volumeWeather"]["state"],
            "unknown"
        );
    }
    #[test]
    fn stock_and_bucket_rows_match_631_on_full_and_subset() {
        let (mut d, mut s) = exercise();
        let reference: Value =
            serde_json::from_str(include_str!("../../../../../parity/boards-gui.json")).unwrap();
        let run = d
            .tableaux(
                "dashboard.get",
                &json!({"businessView":"workspace"}),
                &mut s,
                9,
            )
            .unwrap();
        let shown = array(&run["snapshot"]["metrics"]).unwrap();
        assert_eq!(array(&reference["full"]["metrics"]).unwrap().len(), 16);
        assert_eq!(array(&reference["full"]["distributions"]).unwrap().len(), 6);
        for m in array(&reference["full"]["metrics"]).unwrap() {
            let actual = shown.iter().find(|r| r["key"] == m["key"]).unwrap();
            assert_eq!(actual["value"].as_f64(), m["value"].as_f64());
        }
        for name in ["full", "subset"] {
            let expected = &reference[name];
            // The pinned second calculation selects even zero-based row indices.
            let rows: Vec<_> = (0..60).filter(|i| name == "full" || i % 2 == 0).collect();
            d.tableaux.run = Some(Run::new(
                "trial".into(),
                "layout".into(),
                9,
                s["dashboard"]["layout"]["activeBoardId"]
                    .as_str()
                    .unwrap()
                    .into(),
                hash(&s["dashboard"]["layout"]).unwrap(),
                rows,
            ));
            for m in array(&expected["metrics"]).unwrap() {
                let a = json!({"runId":"trial","revision":9,"kind":"metric","key":m["key"],"limit":100});
                let page = d.tableaux("dashboard.rows", &a, &mut s, 9).unwrap();
                let actual: Vec<_> = array(&page["rows"])
                    .unwrap()
                    .iter()
                    .map(|r| r["index"].clone())
                    .collect();
                assert_eq!(json!(actual), m["rows"], "{name} {}", m["key"]);
                assert_eq!(
                    page["total"].as_u64().unwrap() as f64,
                    m["value"].as_f64().unwrap()
                );
            }
            for dist in array(&expected["distributions"]).unwrap() {
                let mut a = json!({"runId":"trial","revision":9,"kind":"distribution","key":dist["key"],"limit":100});
                let data = d.tableaux("dashboard.data", &a, &mut s, 9).unwrap();
                assert_eq!(
                    data["total"],
                    array(&dist["buckets"]).unwrap().len(),
                    "{}",
                    dist["key"]
                );
                for b in array(&dist["buckets"]).unwrap() {
                    a["label"] = b["label"].clone();
                    let page = d.tableaux("dashboard.rows", &a, &mut s, 9).unwrap();
                    let actual: Vec<_> = array(&page["rows"])
                        .unwrap()
                        .iter()
                        .map(|r| r["index"].clone())
                        .collect();
                    assert_eq!(
                        json!(actual),
                        b["rows"],
                        "{name} {} {}",
                        a["key"],
                        a["label"]
                    );
                }
            }
        }
    }
    #[test]
    fn bootstrap_loads_real_workspace_and_filters_exact_groups() {
        let (mut d, mut s) = exercise();
        let info = d
            .tableaux("dashboard.business.bootstrap", &json!({}), &mut s, 7)
            .unwrap();
        assert_eq!(info["hasSource"], true);
        let name = info["groups"][0].as_str().unwrap();
        let count = d
            .table
            .rows()
            .iter()
            .filter(|r| r[14].lines().any(|g| g.trim() == name))
            .count();
        assert!((1..60).contains(&count));
        let q = json!({"businessView":"workspace","focusKeys":[format!("group:{name}")],"crossFilters":[],"technicianKey":""});
        let run = d.tableaux("dashboard.get", &q, &mut s, 7).unwrap();
        assert_eq!(run["snapshot"]["rowCount"], count);
        assert!(
            run["widgets"]
                .as_array()
                .unwrap()
                .iter()
                .any(|w| w["available"] == true)
        );
        assert!(
            d.tableaux(
                "dashboard.get",
                &json!({"focusKeys":["group:inconnu"]}),
                &mut s,
                7
            )
            .is_err()
        );
    }
    #[test]
    fn scopes_are_bounded_by_technician_filters_and_live_revision() {
        let (mut d, mut s) = exercise();
        let a = json!({"technicianKey":"ALEX EXEMPLE","crossFilters":[{"kind":"date","sourceKey":"created","value":"2024-02-01","value2":"2024-03-01"}]});
        let run = d.tableaux("dashboard.get", &a, &mut s, 7).unwrap();
        assert_eq!(run["snapshot"]["rowCount"], 10);
        let mut page = json!({"revision":7,"runId":run["runId"],"kind":"scope","limit":2,"offset":1,"columnOffset":20});
        let result = d.tableaux("dashboard.rows", &page, &mut s, 7).unwrap();
        assert_eq!(result["rows"][0]["index"], 6);
        assert_eq!(array(&result["columns"]).unwrap().len(), 3);
        assert!(d.tableaux("dashboard.rows", &page, &mut s, 8).is_err());
        page["kind"] = json!("record");
        page["rowIndex"] = json!(2);
        assert!(d.tableaux("dashboard.rows", &page, &mut s, 7).is_err());
        d.tableaux("dashboard.get", &json!({}), &mut s, 7).unwrap();
        page["kind"] = json!("scope");
        assert!(d.tableaux("dashboard.rows", &page, &mut s, 7).is_err());
        assert!(
            d.tableaux(
                "dashboard.get",
                &json!({"crossFilters":[{"kind":"metric","sourceKey":"introuvable"}]}),
                &mut s,
                7
            )
            .is_err()
        );
    }
    #[test]
    fn journals_are_separate_and_import_remaps_ids_without_replacing() {
        let (mut d, mut s) = exercise();
        let a = json!({});
        let raw = export(&s, &a).unwrap();
        let old = import(&s, &a, &raw).unwrap();
        let before = s.clone();
        assert!(old["canAppend"] == true);
        let result = d
            .tableaux("dashboard.layout.append", &old, &mut s, 7)
            .unwrap();
        assert_eq!(result["added"], 1);
        assert_ne!(result["boardId"], old["layout"]["activeBoardId"]);
        assert!(
            d.tableaux("dashboard.layout.append", &old, &mut s, 7)
                .is_err()
        );
        assert!(
            d.tableaux(
                "dashboard.layout.undo",
                &json!({"personal":true}),
                &mut s,
                7
            )
            .is_err()
        );
        d.tableaux("dashboard.layout.undo", &a, &mut s, 7).unwrap();
        assert_eq!(s, before);
        d.tableaux("dashboard.layout.redo", &a, &mut s, 7).unwrap();
        d.tableaux("dashboard.layout.undo", &a, &mut s, 7).unwrap();
        d.tableaux(
            "dashboard.board.create",
            &json!({"name":"Nouveau","preset":"empty"}),
            &mut s,
            7,
        )
        .unwrap();
        assert!(d.tableaux("dashboard.layout.redo", &a, &mut s, 7).is_err());
        let mut invalid = old["layout"].clone();
        invalid["boards"][0]["widgets"][1]["id"] = invalid["boards"][0]["widgets"][0]["id"].clone();
        assert!(import(&s, &a, &serde_json::to_vec(&invalid).unwrap()).is_err());
    }
    #[test]
    fn presentation_rejects_stale_and_missing_widgets_and_resets_business_board() {
        let (mut d, mut s) = exercise();
        let a = json!({"businessView":"groups"});
        let run = d.tableaux("dashboard.get", &a, &mut s, 7).unwrap();
        let mut ask = json!({"runId":run["runId"],"revision":7});
        let p = d
            .tableaux("dashboard.presentation.get", &ask, &mut s, 7)
            .unwrap();
        ask["baseFingerprint"] = p["fingerprint"].clone();
        ask["deck"] = json!({"version":1,"slides":[{"id":"s","title":"File","items":[{"id":"x","widgetId":"unknown","x":0,"y":0,"width":200,"height":120}]}]});
        assert!(
            d.tableaux("dashboard.presentation.save", &ask, &mut s, 7)
                .is_err()
        );
        ask["deck"]["slides"][0]["items"][0]["widgetId"] = run["widgets"][0]["id"].clone();
        d.tableaux("dashboard.presentation.save", &ask, &mut s, 7)
            .unwrap();
        assert!(
            d.tableaux("dashboard.presentation.save", &ask, &mut s, 7)
                .is_err()
        );
        d.tableaux("dashboard.business.copy", &a, &mut s, 7)
            .unwrap();
        d.tableaux("dashboard.business.reset", &a, &mut s, 7)
            .unwrap();
        let l = d.tableaux("dashboard.layout.get", &a, &mut s, 7).unwrap();
        assert!(l["boards"][0]["presentation"].is_null());
    }
}
