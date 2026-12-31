//! Value-bearing acquisition report. Only summary() is suitable for the
//! session, the normal diagnostics and the archive. Keep the report private
//! to the active source. Neither command accepts a page-supplied path.
use super::{Local, PROFILE, Role, grid};
use crate::ui::{lists::differences, original::demo::correspondance::State as Mapping};
use chrono::{DateTime, Datelike, Utc};
use glpi_pilot::{
    copies::lists::{List, mapping},
    ticket::normalize_id,
};
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

const MAX_ENTRIES: usize = 80;
const MAX_BYTES: usize = 8 << 20;
const INVALID: &str =
    "Le fichier de diagnostic des cellules est invalide ou dépasse les limites autorisées.";
const WRONG_RUN: &str = "Ce diagnostic appartient à une autre collecte.";
const NO_REPORT: &str = "Ce relevé ne possède pas de diagnostic détaillé des écarts.";
const MISSING: &str = "Le diagnostic détaillé n’est plus disponible sur ce poste. Une nouvelle collecte capture les éventuels écarts.";
const NONE: &str = "Aucun diagnostic détaillé enregistré pour ce relevé. Une nouvelle collecte capture les éventuels écarts.";
const INVALID_CELL: &str = "Les coordonnées ou la catégorie du diagnostic sont invalides.";

pub(super) fn authorize(args: &Value, revision: u64, role: Role) -> Local<()> {
    if role == Role::User {
        return Err(PROFILE);
    }
    if args["revision"].as_u64() != Some(revision) {
        return Err(grid::REVISION);
    }
    Ok(())
}

pub(in crate::ui::original) fn absent(
    args: &Value,
    revision: u64,
    role: Role,
    named: bool,
    export: bool,
) -> Local<Value> {
    authorize(args, revision, role)?;
    if export {
        return Err(if named { MISSING } else { NO_REPORT });
    }
    Ok(json!({"available":false,"reason":if named{MISSING}else{NONE}}))
}

#[derive(Clone, Copy, Default)]
pub(in crate::ui::original) struct Cell<'a> {
    pub ticket_id: &'a str,
    pub display_row: usize,
    pub csv_row: usize,
    pub display_column: usize,
    pub csv_column: usize,
    pub display_header: &'a str,
    pub csv_header: &'a str,
    pub role: &'a str,
    pub raw_display: &'a str,
    pub raw_csv: &'a str,
    pub category: &'a str,
    pub display_cell_missing: bool,
    pub csv_cell_missing: bool,
}

fn field(key: &str) -> (&'static str, &'static str) {
    mapping::ROLES
        .iter()
        .find(|r| r.key == key)
        .map_or(("other", "Champ libre"), |r| {
            (r.key.as_str(), r.label.as_str())
        })
}
fn phase_label(phase: &str) -> Local<&'static str> {
    match phase {
        "initial" => Ok("Avant le téléchargement"),
        "final" => Ok("Après le téléchargement"),
        _ => Err(INVALID_CELL),
    }
}
fn category_label(category: &str) -> Local<&'static str> {
    match category {
        "controls" => Ok("Caractère de contrôle C1 présent"),
        "empty" => Ok("Valeur vide d’un seul côté"),
        "date" => Ok("Dates ou heures différentes"),
        "missing-cell" => Ok("Cellule absente d’un côté"),
        "other" => Ok("Valeurs différentes"),
        _ => Err(INVALID_CELL),
    }
}

#[derive(Clone)]
pub(in crate::ui::original) struct Report {
    name: String,
    run: String,
    stamp: String,
    total: i32,
    entries: Vec<Value>,
}
impl Report {
    pub(in crate::ui::original) fn new(run_id: &str, started_at: &str) -> Local<Self> {
        if !matches!(run_id.len(), 8 | 32) || !run_id.bytes().all(|c| c.is_ascii_hexdigit()) {
            return Err("L’identifiant de collecte du diagnostic est invalide.");
        }
        let run = run_id.to_ascii_lowercase();
        let at = DateTime::parse_from_rfc3339(started_at).map_err(|_| INVALID)?;
        let utc = at.with_timezone(&Utc);
        if !(1..=9999).contains(&utc.year())
            || !(1..=9999).contains(&at.year())
            || at.offset().local_minus_utc().unsigned_abs() > 14 * 3600
            || at.timestamp_subsec_nanos() >= 1_000_000_000
        {
            return Err(INVALID);
        }
        // DateTimeOffset carries 100 ns ticks. Keep the original offset for
        // display, but always use UTC and milliseconds in the generated name.
        let name = format!(
            "GLPI-differences-{}-{run}.json",
            utc.format("%Y%m%d-%H%M%S%3f")
        );
        let ticks = format!("{:07}", at.timestamp_subsec_nanos() / 100);
        let fraction = ticks.trim_end_matches('0');
        let dot = if fraction.is_empty() { "" } else { "." };
        let stamp = format!(
            "{}{dot}{fraction}{}",
            at.format("%Y-%m-%dT%H:%M:%S"),
            at.format("%:z")
        );
        Ok(Self {
            name,
            run,
            stamp,
            total: 0,
            entries: vec![],
        })
    }
    pub(in crate::ui::original) fn name(&self) -> &str {
        &self.name
    }
    pub(in crate::ui::original) fn summary(&self) -> Value {
        json!({"divergenceReportName":if self.total==0{""}else{self.name()},
            "divergenceReportCount":self.entries.len(),"divergenceTotalCount":self.total})
    }
    pub(in crate::ui::original) fn add(&mut self, phase: &str, cell: Cell<'_>) -> Local<()> {
        let label = phase_label(phase)?;
        category_label(cell.category)?;
        if [
            cell.display_row,
            cell.display_column,
            cell.csv_row,
            cell.csv_column,
        ]
        .into_iter()
        .any(|n| i32::try_from(n).is_err())
        {
            return Err(INVALID_CELL);
        }
        self.total = self.total.saturating_add(1);
        if self.entries.len() >= MAX_ENTRIES {
            return Ok(());
        }
        let mut row = differences::entry(
            cell.ticket_id,
            differences::Cell {
                row: cell.display_row,
                col: cell.display_column,
                name: cell.display_header,
                value: Some(cell.raw_display),
            },
            differences::Cell {
                row: cell.csv_row,
                col: cell.csv_column,
                name: cell.csv_header,
                value: Some(cell.raw_csv),
            },
            field(cell.role),
            cell.category,
        );
        row["phase"] = json!(phase);
        row["phaseLabel"] = json!(label);
        row["displayCellMissing"] = json!(cell.display_cell_missing);
        row["csvCellMissing"] = json!(cell.csv_cell_missing);
        self.entries.push(row);
        Ok(())
    }
    fn document(&self) -> Value {
        let truncated = self.entries.len() < self.total as usize
            || self.entries.iter().any(|entry| {
                [
                    "displayTruncated",
                    "csvTruncated",
                    "metadataTruncated",
                    "analysisTruncated",
                ]
                .iter()
                .any(|k| entry[*k] == true)
            });
        json!({"version":1,"runId":self.run,"startedAt":self.stamp,"entries":self.entries,
            "count":self.entries.len(),"totalCount":self.total,"truncated":truncated,
            "positionUnit":differences::POSITION,"note":differences::NOTE})
    }
    fn check(&self, args: &Value, revision: u64, active_run_id: &str, role: Role) -> Local<()> {
        authorize(args, revision, role)?;
        if self.run != active_run_id {
            return Err(WRONG_RUN);
        }
        Ok(())
    }
    pub(in crate::ui::original) fn read(
        &self,
        args: &Value,
        revision: u64,
        active_run_id: &str,
        role: Role,
    ) -> Local<Value> {
        self.check(args, revision, active_run_id, role)?;
        if self.total == 0 {
            return absent(args, revision, role, false, false);
        }
        Ok(json!({"available":true,"fileName":self.name(),"document":self.document()}))
    }
    pub(in crate::ui::original) fn export(
        &self,
        args: &Value,
        revision: u64,
        active_run_id: &str,
        role: Role,
    ) -> Local<Vec<u8>> {
        self.check(args, revision, active_run_id, role)?;
        if self.total == 0 {
            return Err(NO_REPORT);
        }
        let mut text = String::new();
        indented(&self.document(), 0, &mut text);
        let bytes = text.into_bytes();
        if bytes.len() > MAX_BYTES {
            return Err(INVALID);
        }
        Ok(bytes)
    }
    // The caller supplies bytes from the protected per-profile store. Validate
    // both the canonical name and payload before anything can reach the GUI.
    pub(in crate::ui::original) fn restore(name: &str, bytes: &[u8]) -> Local<Self> {
        if !(2..=MAX_BYTES).contains(&bytes.len()) {
            return Err(INVALID);
        }
        let mut doc: Value = serde_json::from_slice(bytes).map_err(|_| INVALID)?;
        only(
            &doc,
            &[
                "version",
                "runId",
                "startedAt",
                "entries",
                "count",
                "totalCount",
                "truncated",
                "positionUnit",
                "note",
            ],
        )?;
        if doc["version"] != 1 {
            return Err(INVALID);
        }
        let run = doc["runId"].as_str().ok_or(INVALID)?;
        let mut report =
            Self::new(run, doc["startedAt"].as_str().ok_or(INVALID)?).map_err(|_| INVALID)?;
        if report.name() != name || report.run != run {
            return Err(INVALID);
        }
        report.total = number(&doc["totalCount"])? as i32;
        let entries = doc["entries"].as_array_mut().ok_or(INVALID)?;
        if entries.len() > MAX_ENTRIES || entries.len() > report.total as usize {
            return Err(INVALID);
        }
        for entry in entries.iter_mut() {
            validate(entry)?;
        }
        report.entries = std::mem::take(entries);
        Ok(report)
    }
}

// The .NET export uses System.Text.Json with its default encoder and
// WriteIndented on Windows: two spaces, CRLF, and \uXXXX (upper-case, UTF-16
// units) for everything outside printable ASCII and for " & ' + < > `.
fn quoted(value: &str, out: &mut String) {
    out.push('"');
    for c in value.chars() {
        match c {
            '\\' => out.push_str("\\\\"),
            '\u{8}' => out.push_str("\\b"),
            '\t' => out.push_str("\\t"),
            '\n' => out.push_str("\\n"),
            '\u{c}' => out.push_str("\\f"),
            '\r' => out.push_str("\\r"),
            ' '..='~' if !matches!(c, '"' | '&' | '\'' | '+' | '<' | '>' | '`') => out.push(c),
            _ => {
                let mut units = [0u16; 2];
                for unit in c.encode_utf16(&mut units) {
                    out.push_str(&format!("\\u{unit:04X}"));
                }
            }
        }
    }
    out.push('"');
}
fn indented(value: &Value, depth: usize, out: &mut String) {
    let line = |out: &mut String, depth: usize| {
        out.push_str("\r\n");
        out.push_str(&"  ".repeat(depth));
    };
    match value {
        Value::String(text) => quoted(text, out),
        Value::Array(items) if !items.is_empty() => {
            out.push('[');
            for (i, item) in items.iter().enumerate() {
                if i > 0 {
                    out.push(',');
                }
                line(out, depth + 1);
                indented(item, depth + 1, out);
            }
            line(out, depth);
            out.push(']');
        }
        Value::Object(members) if !members.is_empty() => {
            out.push('{');
            for (i, (key, item)) in members.iter().enumerate() {
                if i > 0 {
                    out.push(',');
                }
                line(out, depth + 1);
                quoted(key, out);
                out.push_str(": ");
                indented(item, depth + 1, out);
            }
            line(out, depth);
            out.push('}');
        }
        other => out.push_str(&other.to_string()),
    }
}
fn only(v: &Value, known: &[&str]) -> Local<()> {
    let object = v.as_object().ok_or(INVALID)?;
    if object.keys().any(|key| !known.contains(&key.as_str())) {
        return Err(INVALID);
    }
    Ok(())
}
fn number(v: &Value) -> Local<usize> {
    v.as_u64()
        .filter(|n| *n <= i32::MAX as u64)
        .map(|n| n as usize)
        .ok_or(INVALID)
}
fn text(v: &Value, max: usize) -> Local<&str> {
    v.as_str()
        .filter(|s| s.encode_utf16().count() <= max)
        .ok_or(INVALID)
}
fn validate(entry: &mut Value) -> Local<()> {
    only(
        entry,
        &[
            "phase",
            "phaseLabel",
            "ticketId",
            "displayRow",
            "csvRow",
            "displayColumn",
            "csvColumn",
            "displayHeader",
            "csvHeader",
            "role",
            "roleLabel",
            "category",
            "categoryLabel",
            "rawDisplay",
            "rawCsv",
            "displayLength",
            "csvLength",
            "displayTruncated",
            "csvTruncated",
            "metadataTruncated",
            "displayCellMissing",
            "csvCellMissing",
            "firstDifferenceOffset",
            "analysisTruncated",
            "displayWindowStart",
            "csvWindowStart",
            "displayWindow",
            "csvWindow",
            "displayCodePoints",
            "csvCodePoints",
            "hints",
        ],
    )?;
    let phase = phase_label(text(&entry["phase"], 7)?).map_err(|_| INVALID)?;
    let category = category_label(text(&entry["category"], 12)?).map_err(|_| INVALID)?;
    let role = text(&entry["role"], 64)?;
    let (key, label) = field(role);
    if role != key {
        return Err(INVALID);
    }
    // The .NET properties below are computed, never trusted file content.
    entry["phaseLabel"] = json!(phase);
    entry["categoryLabel"] = json!(category);
    entry["roleLabel"] = json!(label);
    text(&entry["ticketId"], 128)?;
    for key in ["displayRow", "displayColumn", "csvRow", "csvColumn"] {
        number(&entry[key])?;
    }
    for key in ["displayHeader", "csvHeader"] {
        text(&entry[key], 512)?;
    }
    for key in [
        "metadataTruncated",
        "displayCellMissing",
        "csvCellMissing",
        "analysisTruncated",
    ] {
        entry[key].as_bool().ok_or(INVALID)?;
    }
    let mut longest = 0;
    for (side, raw) in [("display", "rawDisplay"), ("csv", "rawCsv")] {
        let len = number(&entry[format!("{side}Length")])?;
        longest = longest.max(len);
        let prefix = text(&entry[raw], 4096)?.encode_utf16().count();
        let short = entry[format!("{side}Truncated")].as_bool().ok_or(INVALID)?;
        let start = number(&entry[format!("{side}WindowStart")])?;
        let width = text(&entry[format!("{side}Window")], 160)?
            .encode_utf16()
            .count();
        if prefix > len || short != (prefix < len) || start > len || width > len - start {
            return Err(INVALID);
        }
        let points = entry[format!("{side}CodePoints")]
            .as_array()
            .filter(|v| v.len() <= 24)
            .ok_or(INVALID)?;
        for point in points {
            only(point, &["offset", "code"])?;
            let code = text(&point["code"], 8)?.strip_prefix("U+").ok_or(INVALID)?;
            if number(&point["offset"])? >= len
                || !(4..=6).contains(&code.len())
                || !code
                    .bytes()
                    .all(|c| c.is_ascii_digit() || matches!(c, b'A'..=b'F'))
            {
                return Err(INVALID);
            }
        }
    }
    if !entry["firstDifferenceOffset"].is_null()
        && number(&entry["firstDifferenceOffset"])? > longest
    {
        return Err(INVALID);
    }
    for hint in entry["hints"]
        .as_array()
        .filter(|v| v.len() <= 8)
        .ok_or(INVALID)?
    {
        text(hint, 512)?;
    }
    Ok(())
}

// Keep C1 controls (particularly NEL, which is also whitespace) visible.
fn comparable(value: &str) -> String {
    value
        .split(|c: char| c.is_whitespace() && c != '\u{85}')
        .filter(|s| !s.is_empty())
        .collect::<Vec<_>>()
        .join(" ")
}
fn category(
    left: Option<&str>,
    right: Option<&str>,
    role: &str,
    dates: &Mapping,
) -> Option<&'static str> {
    let (Some(a), Some(b)) = (left, right) else {
        return Some("missing-cell");
    };
    if a == b {
        return None;
    }
    let a = comparable(a);
    let b = comparable(b);
    if a == b {
        return None;
    }
    if a.chars()
        .chain(b.chars())
        .any(|c| ('\u{80}'..='\u{9f}').contains(&c))
    {
        return Some("controls");
    }
    if let Some(prefix) = a.strip_suffix('…').or_else(|| a.strip_suffix("...")) {
        let prefix = prefix.trim_end_matches(' ');
        if !prefix.is_empty() && b.len() > prefix.len() && b.starts_with(prefix) {
            return None;
        }
    }
    if a.contains('"') && a.replace('"', "''") == b {
        return None;
    }
    if a.is_empty() || b.is_empty() {
        return Some("empty");
    }
    if matches!(
        role,
        "created" | "updated" | "resolved" | "closed" | "due" | "satisfaction-invited"
    ) && let (Some(x), Some(y)) = (dates.date(&a), dates.date(&b))
    {
        return (x != y).then_some("date");
    }
    Some("other")
}

// A label suffixed by the spreadsheet reader, such as "Titre (2)", does
// not prove which of two identically named fields was shown in GLPI.
fn columns(headers: &[String]) -> BTreeMap<String, Vec<usize>> {
    let names = headers.iter().map(|h| mapping::norm(h)).collect::<Vec<_>>();
    let mut result = BTreeMap::<String, Vec<usize>>::new();
    for (i, h) in headers.iter().enumerate() {
        let base = h
            .strip_suffix(')')
            .and_then(|s| s.rsplit_once(" ("))
            .filter(|(_, n)| {
                !n.starts_with('0')
                    && *n != "1"
                    && !n.is_empty()
                    && n.bytes().all(|c| c.is_ascii_digit())
            })
            .map(|(s, _)| mapping::norm(s))
            .filter(|s| names.contains(s));
        result
            .entry(base.unwrap_or_else(|| names[i].clone()))
            .or_default()
            .push(i);
    }
    result
}
const ID_COLUMN: &str = "Rapprochement d’identifiants indisponible : la colonne ID doit être présente et non ambiguë dans la liste et dans l’export.";
const BAD_ID: &str =
    "Rapprochement indisponible : l’échantillon visible contient un identifiant illisible.";
const AMBIGUOUS: &str = "Rapprochement des valeurs indisponible : plusieurs en-têtes se confondent après normalisation. Le diagnostic indique les positions concernées sans recopier les en-têtes.";
const UNMATCHED: &str = "Des identifiants de la liste affichée manquent dans l’export.";
impl Report {
    /// Narrow acquisition comparison, not proof of completeness. Neither
    /// list carries trusted rich-text conversion evidence. Never infer that
    /// literal HTML and the corresponding visible text are equivalent.
    pub(in crate::ui::original) fn sample(
        &mut self,
        phase: &str,
        visible: &List,
        csv: &List,
        mapping: &Mapping,
    ) -> Local<()> {
        phase_label(phase)?;
        let shown = mapping.bindings(&visible.headers);
        let downloaded = mapping.bindings(&csv.headers);
        let id = |roles: &[mapping::Binding]| {
            roles
                .iter()
                .find(|r| r.key == "id")
                .and_then(|r| r.index)
                .ok_or(ID_COLUMN)
        };
        let left = id(&shown)?;
        let right = id(&downloaded)?;
        let mut sample = BTreeSet::new();
        for row in visible
            .rows()
            .iter()
            .step_by((visible.rows().len() / 25).max(1))
        {
            sample.insert(normalize_id(row.get(left).ok_or(BAD_ID)?).ok_or(BAD_ID)?);
            if sample.len() == 25 {
                break;
            }
        }
        if sample.is_empty() {
            return Err("La liste affichée ne fournit aucun identifiant à rapprocher.");
        }
        let mut source = BTreeMap::new();
        for (i, row) in visible.rows().iter().enumerate() {
            if let Some(key) = row.get(left).and_then(|s| normalize_id(s))
                && sample.contains(&key)
            {
                source.entry(key).or_insert(i);
            }
            if source.len() == sample.len() {
                break;
            }
        }
        let mut found = Vec::new();
        for (j, row) in csv.rows().iter().enumerate() {
            if let Some(key) = row.get(right).and_then(|s| normalize_id(s))
                && let Some(i) = source.remove(&key)
            {
                found.push((key, i, j));
            }
            if source.is_empty() {
                break;
            }
        }
        if found.len() != sample.len() {
            return Err(UNMATCHED);
        }
        let mut pairs = Vec::new();
        let other = columns(&csv.headers);
        for (label, list) in columns(&visible.headers) {
            let Some(matches) = other.get(&label) else {
                continue;
            };
            if list.as_slice() == [left] {
                continue;
            }
            if list.len() != 1 || matches.len() != 1 {
                return Err(AMBIGUOUS);
            }
            let (a, b) = (list[0], matches[0]);
            let role = shown
                .iter()
                .find(|r| {
                    r.index == Some(a)
                        && downloaded
                            .iter()
                            .any(|d| d.key == r.key && d.index == Some(b))
                })
                .map_or("other", |r| r.key);
            pairs.push((a, b, role));
        }
        pairs.sort_unstable_by_key(|p| p.0);
        let dates = mapping.quality_dates();
        for (id, i, j) in found {
            for &(a, b, role) in &pairs {
                let x = visible.rows()[i].get(a).map(String::as_str);
                let y = csv.rows()[j].get(b).map(String::as_str);
                if let Some(kind) = category(x, y, role, &dates) {
                    self.add(
                        phase,
                        Cell {
                            ticket_id: &id,
                            display_row: i,
                            csv_row: j,
                            display_column: a,
                            csv_column: b,
                            display_header: &visible.headers[a],
                            csv_header: &csv.headers[b],
                            role,
                            raw_display: x.unwrap_or_default(),
                            raw_csv: y.unwrap_or_default(),
                            category: kind,
                            display_cell_missing: x.is_none(),
                            csv_cell_missing: y.is_none(),
                        },
                    )?;
                }
            }
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const RUN: &str = "abcdef12";
    fn report() -> Report {
        Report::new("ABCDEF12", "2026-01-02T00:02:03.4700+02:00").unwrap()
    }
    fn args() -> Value {
        json!({"revision":5})
    }
    fn list(names: &[&str], rows: Vec<Vec<String>>) -> List {
        List::from_snapshot(names.iter().map(|s| s.to_string()).collect(), rows).unwrap()
    }
    #[test]
    fn sample_tracks_first_csv_match_visible_order_and_identity_before_any_value() {
        let names = ["ID", "Titre", "Statut"];
        let left = list(
            &names,
            vec![
                vec!["001".into(), "Partiel…".into(), "Ouvert".into()],
                vec!["2".into(), "Visible".into(), "Clos".into()],
            ],
        );
        let bad = list(
            &names,
            vec![vec!["1".into(), "Modifié".into(), "Ouvert".into()]],
        );
        let right = list(
            &["Statut", "ID", "Titre"],
            vec![
                vec!["Actif".into(), "2".into(), "CSV".into()],
                vec!["Ouvert".into(), "1".into(), "Partiel complet".into()],
            ],
        );
        let mut r = report();
        let map = Mapping::default();
        assert_eq!(r.sample("initial", &left, &bad, &map), Err(UNMATCHED));
        assert_eq!(r.total, 0);
        r.sample("initial", &left, &right, &map).unwrap();
        assert_eq!(r.total, 2);
        let x = &r.entries[0];
        assert_eq!(x["phaseLabel"], "Avant le téléchargement");
        assert_eq!(x["ticketId"], "2");
        assert_eq!(x["displayRow"], 1);
        assert_eq!(x["csvRow"], 0);
        assert_eq!(x["displayColumn"], 1);
        assert_eq!(x["csvColumn"], 2);
        assert_eq!(x["rawDisplay"], "Visible");
        assert_eq!(x["rawCsv"], "CSV");
        assert_eq!(r.entries[1]["displayColumn"], 2);
        assert!(!r.summary().to_string().contains("Visible"));
        let ambiguous = list(&["ID", "Titre", "Titre (2)"], left.rows().to_vec());
        assert_eq!(r.sample("final", &ambiguous, &right, &map), Err(AMBIGUOUS));
        assert_eq!(r.total, 2);
    }
    #[test]
    fn native_sample_stops_at_twenty_five_distinct_ids() {
        let names = ["ID", "Titre"];
        let make = |text: &str| {
            list(
                &names,
                (1..=53)
                    .map(|id| vec![id.to_string(), text.into()])
                    .collect(),
            )
        };
        let mut r = report();
        r.sample("final", &make("A"), &make("B"), &Mapping::default())
            .unwrap();
        assert_eq!(r.total, 25);
        assert_eq!(r.entries[24]["displayRow"], 48);
        assert_eq!(r.entries[24]["ticketId"], "49");
    }
    #[test]
    fn native_equivalences_do_not_erase_c1_empty_missing_or_unproven_markup() {
        let m = Mapping::default();
        let compare = |x, y| category(Some(x), Some(y), "title", &m);
        assert_eq!(compare("A\u{a0}\tB", " A   B "), None);
        assert_eq!(compare("A\u{85}", "A"), Some("controls"));
        assert_eq!(compare("A…", "ABC"), None);
        assert_eq!(compare("A...", "A"), Some("other"));
        assert_eq!(compare("\"abc\"", "''abc''"), None);
        assert_eq!(compare("''abc''", "\"abc\""), Some("other"));
        assert_eq!(compare("<b>abc</b>", "abc"), Some("other"));
        assert_eq!(compare("", " A "), Some("empty"));
        assert_eq!(category(None, Some(""), "title", &m), Some("missing-cell"));
        assert_eq!(
            category(Some("2026-01-02"), Some("2026-01-03"), "updated", &m),
            Some("date")
        );
    }
    #[test]
    fn first_and_final_keep_utf16_windows_even_beyond_the_value_prefix() {
        let a = format!("{}🚉{}", "z".repeat(4095), "a".repeat(180));
        let b = format!("{}🚗{}", "z".repeat(4095), "b".repeat(180));
        let mut r = report();
        r.add(
            "initial",
            Cell {
                ticket_id: &"x".repeat(129),
                raw_display: &a,
                raw_csv: &b,
                category: "other",
                ..Default::default()
            },
        )
        .unwrap();
        let entry = &r.entries[0];
        assert_eq!(entry["firstDifferenceOffset"], 4096);
        assert_eq!(entry["rawDisplay"].as_str().unwrap().len(), 4095);
        assert_eq!(entry["displayWindowStart"], 4048);
        assert_eq!(
            entry["displayCodePoints"][5],
            json!({"offset":4095,"code":"U+1F689"})
        );
        assert_eq!(entry["metadataTruncated"], true);
        r.add(
            "final",
            Cell {
                category: "missing-cell",
                display_cell_missing: true,
                ..Default::default()
            },
        )
        .unwrap();
        assert_eq!(r.entries[1]["displayCellMissing"], true);
        assert_eq!(r.entries[1]["firstDifferenceOffset"], Value::Null);
        let huge = "a".repeat((1 << 20) + 1);
        r.add(
            "final",
            Cell {
                category: "other",
                raw_display: &huge,
                raw_csv: &format!("{huge}x"),
                ..Default::default()
            },
        )
        .unwrap();
        assert_eq!(r.entries[2]["analysisTruncated"], true);
        assert_eq!(r.entries[2]["firstDifferenceOffset"], Value::Null);
        assert_eq!(r.document()["truncated"], true);
        for _ in 0..79 {
            r.add(
                "final",
                Cell {
                    category: "other",
                    ..Default::default()
                },
            )
            .unwrap();
        }
        assert_eq!(r.summary()["divergenceTotalCount"], 82);
        assert_eq!(r.summary()["divergenceReportCount"], 80);
        assert_eq!(
            r.summary()["divergenceReportName"],
            "GLPI-differences-20260101-220203470-abcdef12.json"
        );
        assert!(r.add("x", Cell::default()).is_err());
        assert_eq!(r.total, 82);
    }
    #[test]
    fn export_bytes_follow_the_dotnet_indented_writer() {
        let mut text = String::new();
        indented(
            &json!({"a":"é+<\u{1F600}\"\\\n\u{7f}/","b":[],"c":{},"d":[1,true,null]}),
            0,
            &mut text,
        );
        assert_eq!(
            text,
            "{\r\n  \"a\": \"\\u00E9\\u002B\\u003C\\uD83D\\uDE00\\u0022\\\\\\n\\u007F/\",\r\n  \"b\": [],\r\n  \"c\": {},\r\n  \"d\": [\r\n    1,\r\n    true,\r\n    null\r\n  ]\r\n}"
        );
        let mut r = report();
        r.add(
            "final",
            Cell {
                category: "empty",
                raw_display: "privé",
                ..Default::default()
            },
        )
        .unwrap();
        let raw = r.export(&args(), 5, RUN, Role::Tech).unwrap();
        assert!(raw.is_ascii() && raw.starts_with(b"{\r\n  \"version\": 1,\r\n"));
        let text = String::from_utf8(raw).unwrap();
        assert!(text.contains("\"rawDisplay\": \"priv\\u00E9\""));
        assert!(!text.replace("\r\n", "").contains('\n'));
    }
    #[test]
    fn only_a_current_technical_profile_and_matching_run_can_read_or_export() {
        let mut r = report();
        r.add(
            "final",
            Cell {
                category: "empty",
                raw_display: "privé",
                ..Default::default()
            },
        )
        .unwrap();
        let a = args();
        let stale = json!({"revision":4});
        for (request, id, role, reason) in [
            (&a, RUN, Role::User, PROFILE),
            (&a, "deadbeef", Role::Tech, WRONG_RUN),
            (&stale, "deadbeef", Role::Admin, grid::REVISION),
        ] {
            assert_eq!(r.read(request, 5, id, role), Err(reason));
            assert_eq!(r.export(request, 5, id, role), Err(reason));
        }
        let raw = r.export(&a, 5, RUN, Role::Tech).unwrap();
        let read = r.read(&a, 5, RUN, Role::Admin).unwrap();
        assert_eq!(
            read["document"],
            serde_json::from_slice::<Value>(&raw).unwrap()
        );
        let restored = Report::restore(r.name(), &raw).unwrap();
        assert_eq!(restored.read(&a, 5, RUN, Role::Tech).unwrap(), read);
        assert_eq!(
            absent(&a, 5, Role::Tech, true, false).unwrap()["reason"],
            MISSING
        );
        assert!(Report::restore("../name.json", &raw).is_err());
        assert!(Report::restore(r.name(), &vec![0; MAX_BYTES + 1]).is_err());
        for (key, value) in [
            ("rawDisplay", json!("a".repeat(4097))),
            ("displayLength", json!(0)),
            ("csvWindowStart", json!(1)),
            ("role", json!("bogus")),
            ("category", json!("")),
            ("displayRow", json!(-1)),
            ("displayTruncated", json!(true)),
            ("unknown", json!(true)),
            ("hints", json!(vec!["a"; 9])),
            ("displayCodePoints", json!([{"offset":0,"code":"U+00ff"}])),
        ] {
            let mut doc = read["document"].clone();
            doc["entries"][0][key] = value;
            assert!(
                Report::restore(r.name(), &serde_json::to_vec(&doc).unwrap()).is_err(),
                "{key}"
            );
        }
    }
}
