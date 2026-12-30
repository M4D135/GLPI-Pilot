//! Local comparison of a displayed table with an independently loaded CSV.
//! Private values stay in this temporary report, outside operational logging.
use super::{List, Local, Overrides, mapping, team};
use chrono::{DateTime, Utc};
use serde_json::{Value, json};
use std::collections::BTreeMap;

const BAD: &str = "Les deux listes doivent fournir les mêmes numéros de ticket, uniques, et des colonnes communes.";
const INVALID: &str =
    "Le fichier de diagnostic des cellules est invalide ou dépasse les limites autorisées.";
const MAX: usize = 80;
const ANALYSIS: usize = 1 << 20;
const LIMIT: usize = 8 << 20;
// Messages kept verbatim for compatibility with the reference JSON.
const HINTS: [&str; 8] = [
    "Un contrôle C1 est présent. Un problème d’encodage est une piste à examiner ; aucune conversion automatique n’a été appliquée.",
    "Une notation ressemblant à du HTML est présente. Elle peut être du contenu littéral ; aucune équivalence avec le rendu n’est supposée.",
    "Des retours à la ligne, tabulations ou espaces particuliers sont présents. Leur présence ne suffit pas à expliquer l’écart restant.",
    "Des points de suspension sont présents. Ils peuvent appartenir au texte ; une troncature n’est pas démontrée.",
    "Les deux valeurs sont des dates interprétables différentes selon la règle configurée ; le rapport ne choisit pas laquelle est correcte.",
    "Les coordonnées existent dans les en-têtes, mais une ligne ne fournit pas cette cellule. Une cellule absente reste distincte d’une valeur vide.",
    "La recherche de la première différence a atteint sa limite. Les longueurs et les préfixes restent disponibles, sans position exacte certifiée.",
    "Les valeurs diffèrent après les équivalences autorisées. Le rapport ne permet pas à lui seul d’attribuer cet écart au format ou à une modification du ticket.",
];
pub(in crate::ui) const POSITION: &str = "Indices de lignes et de colonnes à partir de 0 ; positions du texte en unités UTF-16, à partir de 0.";
pub(in crate::ui) const NOTE: &str = "Valeurs de la liste et du CSV conservées dans ce fichier local dédié. Les pistes décrivent les caractères observés ; elles ne prouvent ni la cause de l’écart ni une correction à appliquer. Les équivalences déjà reconnues ne figurent pas dans ce rapport.";
fn cut(units: &[u16], n: usize) -> usize {
    let i = n.min(units.len());
    if matches!(units.get(i), Some(0xdc00..=0xdfff)) {
        i - 1
    } else {
        i
    }
}
fn prefix(value: &str, n: usize) -> String {
    let units = value.encode_utf16().take(n + 1).collect::<Vec<_>>();
    String::from_utf16_lossy(&units[..cut(&units, n)])
}
struct Side {
    raw: String,
    len: usize,
    short: bool,
    start: usize,
    window: String,
    codes: Vec<Value>,
}
fn side(units: &[u16], at: usize) -> Side {
    let len = units.len();
    let stop = cut(units, 4096);
    let at = at.min(len);
    let start = cut(units, at.saturating_sub(48));
    let end = cut(units, start + 160);
    let mut i = cut(units, at.saturating_sub(6));
    let codes = char::decode_utf16(units[i..].iter().copied())
        .take(24)
        .map(|c| {
            let c = c.expect("UTF-16 from a Rust string at a character boundary");
            let v = json!({"offset":i,"code":format!("U+{:04X}",c as u32)});
            i += c.len_utf16();
            v
        })
        .collect();
    Side {
        raw: String::from_utf16_lossy(&units[..stop]),
        len,
        short: stop < len,
        start,
        window: String::from_utf16_lossy(&units[start..end]),
        codes,
    }
}
fn controls(s: &str) -> bool {
    s.chars().any(|c| ('\u{80}'..='\u{9f}').contains(&c))
}
fn hints(kind: &str, a: &Side, b: &Side, capped: bool) -> Vec<&'static str> {
    let values = [&a.raw, &b.raw, &a.window, &b.window];
    let flags = [
        kind == "controls" || values.iter().any(|s| controls(s)),
        values.iter().any(|s| s.contains('<') && s.contains('>')),
        values
            .iter()
            .any(|s| s.contains(['\r', '\n', '\t', '\u{a0}', '\u{202f}'])),
        values.iter().any(|s| s.contains('…') || s.ends_with("...")),
        kind == "date",
        kind == "missing-cell",
        capped,
    ];
    let mut out: Vec<_> = flags
        .into_iter()
        .zip(HINTS)
        .filter_map(|(flag, message)| flag.then_some(message))
        .collect();
    if out.is_empty() {
        out.push(HINTS[7])
    }
    out
}
pub(in crate::ui) struct Cell<'a> {
    pub(in crate::ui) row: usize,
    pub(in crate::ui) col: usize,
    pub(in crate::ui) name: &'a str,
    pub(in crate::ui) value: Option<&'a str>,
}
pub(in crate::ui) fn entry(
    id: &str,
    x: Cell<'_>,
    y: Cell<'_>,
    role: (&str, &str),
    kind: &str,
) -> Value {
    let left = x
        .value
        .unwrap_or_default()
        .encode_utf16()
        .collect::<Vec<_>>();
    let right = y
        .value
        .unwrap_or_default()
        .encode_utf16()
        .collect::<Vec<_>>();
    let common = left.len().min(right.len());
    let difference = left
        .iter()
        .zip(&right)
        .take(ANALYSIS)
        .position(|(a, b)| a != b);
    let capped = difference.is_none() && common > ANALYSIS;
    let offset = difference.or((!capped && left.len() != right.len()).then_some(common));
    let a = side(&left, offset.unwrap_or_default());
    let b = side(&right, offset.unwrap_or_default());
    let title = match kind {
        "controls" => "Caractère de contrôle C1 présent",
        "empty" => "Valeur vide d’un seul côté",
        "date" => "Dates ou heures différentes",
        "missing-cell" => "Cellule absente d’un côté",
        _ => "Valeurs différentes",
    };
    let field = prefix(x.name, 512);
    let other = prefix(y.name, 512);
    let ticket = prefix(id, 128);
    let mut record = json!({
        "phase":"final","phaseLabel":"Après le téléchargement","ticketId":ticket,
        "displayRow":x.row,"csvRow":y.row,"displayColumn":x.col,"csvColumn":y.col,
        "displayHeader":field,"csvHeader":other,"role":role.0,"roleLabel":role.1,
        "category":kind,"categoryLabel":title,"rawDisplay":a.raw,"rawCsv":b.raw,
        "displayLength":a.len,"csvLength":b.len,"displayTruncated":a.short,"csvTruncated":b.short,
        "metadataTruncated":field!=x.name||other!=y.name||ticket!=id
    });
    let text = json!({
        "displayCellMissing":x.value.is_none(),"csvCellMissing":y.value.is_none(),
        "firstDifferenceOffset":offset,"analysisTruncated":capped,
        "displayWindowStart":a.start,"csvWindowStart":b.start,"displayWindow":a.window,"csvWindow":b.window,
        "displayCodePoints":a.codes,"csvCodePoints":b.codes,"hints":hints(kind,&a,&b,capped)
    });
    if let (Value::Object(target), Value::Object(extra)) = (&mut record, text) {
        target.extend(extra)
    }
    record
}
fn ids<'a>(list: &'a List, map: &[mapping::Binding]) -> Local<(usize, BTreeMap<&'a str, usize>)> {
    let index = map
        .iter()
        .find(|r| r.key == "id")
        .and_then(|r| r.index)
        .ok_or(BAD)?;
    let mut result = BTreeMap::new();
    for (n, row) in list.rows().iter().enumerate() {
        let id = row.get(index).ok_or(BAD)?.trim();
        if id.len() > 20
            || !id.bytes().all(|c| c.is_ascii_digit())
            || id.parse::<u64>().unwrap_or_default() == 0
            || result.insert(id, n).is_some()
        {
            return Err(BAD);
        }
    }
    Ok((index, result))
}
fn category(left: Option<&str>, right: Option<&str>) -> &'static str {
    let (Some(a), Some(b)) = (left, right) else {
        return "missing-cell";
    };
    if controls(a) || controls(b) {
        "controls"
    } else if a.is_empty() || b.is_empty() {
        "empty"
    } else {
        "other"
    }
}
pub(super) struct Report {
    run: String,
    stamp: DateTime<Utc>,
    total: usize,
    entries: Vec<Value>,
    columns: usize,
    rows: usize,
}
impl Report {
    fn push(&mut self, make: impl FnOnce() -> Value) {
        self.total += 1;
        if self.entries.len() < MAX {
            self.entries.push(make())
        }
    }
    pub(super) fn compare(display: &List, map: &Overrides, csv: &List) -> Local<Self> {
        let fields = mapping::resolve(&display.headers, map);
        let (key, source) = ids(display, &fields)?;
        let (other, lookup) = ids(csv, &mapping::resolve(&csv.headers, &Overrides::new()))?;
        if source.is_empty() || source.keys().ne(lookup.keys()) {
            return Err(BAD);
        }
        let columns: BTreeMap<_, _> = csv
            .headers
            .iter()
            .enumerate()
            .map(|(i, name)| (name, i))
            .collect();
        let pairs = display
            .headers
            .iter()
            .enumerate()
            .filter_map(|(i, name)| {
                let j = *columns.get(name)?;
                if i == key || j == other {
                    return None;
                }
                let role = fields
                    .iter()
                    .find(|f| f.index == Some(i))
                    .map(|r| (r.key, r.label))
                    .unwrap_or(("other", "Champ libre"));
                Some((i, j, role))
            })
            .collect::<Vec<_>>();
        if pairs.is_empty() {
            return Err(BAD);
        }
        let mut report = Self {
            run: team::guid()?,
            stamp: std::time::SystemTime::now().into(),
            total: 0,
            entries: vec![],
            columns: pairs.len(),
            rows: source.len(),
        };
        for (i, row) in display.rows().iter().enumerate() {
            let id = row[key].trim();
            let j = lookup[id];
            let line = &csv.rows()[j];
            for &(a, b, role) in &pairs {
                let x = row.get(a).map(String::as_str);
                let y = line.get(b).map(String::as_str);
                if x != y {
                    report.push(|| {
                        entry(
                            id,
                            Cell {
                                row: i,
                                col: a,
                                name: &display.headers[a],
                                value: x,
                            },
                            Cell {
                                row: j,
                                col: b,
                                name: &csv.headers[b],
                                value: y,
                            },
                            role,
                            category(x, y),
                        )
                    });
                }
            }
        }
        Ok(report)
    }
    pub(super) fn name(&self) -> String {
        format!(
            "GLPI-differences-{}-{}.json",
            self.stamp.format("%Y%m%d-%H%M%S%3f"),
            self.run
        )
    }
    fn document(&self) -> Value {
        let cut = self.entries.len() < self.total
            || self.entries.iter().any(|row| {
                [
                    "displayTruncated",
                    "csvTruncated",
                    "metadataTruncated",
                    "analysisTruncated",
                ]
                .iter()
                .any(|field| row[*field] == true)
            });
        json!({"version":1,"runId":self.run,"startedAt":self.stamp.to_rfc3339_opts(chrono::SecondsFormat::Millis,false),
            "entries":self.entries,"count":self.entries.len(),"totalCount":self.total,"truncated":cut,"positionUnit":POSITION,"note":NOTE})
    }
    pub(super) fn export(&self) -> Local<Vec<u8>> {
        let bytes = serde_json::to_vec_pretty(&self.document()).map_err(|_| INVALID)?;
        if bytes.len() > LIMIT {
            return Err(INVALID);
        }
        Ok(bytes)
    }
    pub(super) fn read(&self, input: &str) -> Local<String> {
        if input.is_empty() {
            let mut lines = vec![format!(
                "{} écart(s) • {} affiché(s) • {} tickets • {} colonnes communes hors numéro. Comparaison exacte des deux listes entières, sans correction automatique.",
                self.total,
                self.entries.len(),
                self.rows,
                self.columns
            )];
            for (n, row) in self.entries.iter().enumerate() {
                lines.push(format!(
                    "{}. Ticket {} • {} • {}",
                    n + 1,
                    row["ticketId"].as_str().ok_or(INVALID)?,
                    row["displayHeader"],
                    row["categoryLabel"].as_str().ok_or(INVALID)?
                ));
            }
            return Ok(lines.join("\r\n"));
        }
        let row = input
            .parse::<usize>()
            .ok()
            .and_then(|n| n.checked_sub(1))
            .and_then(|i| self.entries.get(i))
            .ok_or("Choisissez le numéro d’un écart affiché.")?;
        serde_json::to_string_pretty(row).map_err(|_| INVALID)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn sample() -> Value {
        serde_json::from_str(include_str!("../../../../parity/differences.json")).unwrap()
    }
    #[test]
    fn differences_reference_all_fields_utf16_truncation_and_file() {
        let data = sample();
        let data_read = &data["read"];
        let mut report = Report {
            run: "abcdef12".into(),
            stamp: "2026-10-26T14:00:00+02:00"
                .parse::<DateTime<Utc>>()
                .unwrap(),
            total: 0,
            entries: vec![],
            rows: 6,
            columns: 1,
        };
        let long = format!("{}🚉{}", "z".repeat(4095), "a".repeat(180));
        let other = format!("{}🚗{}", "z".repeat(4095), "b".repeat(180));
        for (row, (x, y, kind)) in [
            ("Bonjour 😀 suite", Some("Bonjour 😃 suite"), "other"),
            ("<a>\u{80}\t…", Some("Espace\u{a0}"), "controls"),
            ("", Some("Valeur"), "empty"),
            ("Date", None, "missing-cell"),
            (long.as_str(), Some(other.as_str()), "other"),
            ("2026-10-26", Some("2026-10-27"), "date"),
        ]
        .into_iter()
        .enumerate()
        {
            let cell = |value| Cell {
                row,
                col: 1,
                name: "Commentaire",
                value,
            };
            report.push(|| {
                entry(
                    &(100 + row).to_string(),
                    cell(Some(x)),
                    cell(y),
                    ("other", "Champ libre"),
                    kind,
                )
            });
        }
        let mut got: Value = serde_json::from_slice(&report.export().unwrap()).unwrap();
        assert_eq!(report.name(), data["name"]);
        assert_eq!(
            got["startedAt"]
                .as_str()
                .unwrap()
                .parse::<DateTime<Utc>>()
                .unwrap(),
            data_read["startedAt"]
                .as_str()
                .unwrap()
                .parse::<DateTime<Utc>>()
                .unwrap()
        );
        got["startedAt"] = data_read["startedAt"].clone();
        for (a, b) in got["entries"]
            .as_array()
            .unwrap()
            .iter()
            .zip(data_read["entries"].as_array().unwrap())
        {
            for (field, v) in b.as_object().unwrap() {
                assert!(a.get(field) == Some(v), "field {field}")
            }
        }
        assert!(got == *data_read);
        let sample = report.entries[0].clone();
        for _ in 6..83 {
            report.push(|| sample.clone())
        }
        assert_eq!(report.total, data["totalCount"].as_u64().unwrap() as usize);
        assert_eq!(
            report.entries.len(),
            data["count"].as_u64().unwrap() as usize
        );
    }
    #[test]
    fn differences_align_unique_ids_columns_and_never_leak_detail_in_summary() {
        let original = List::csv("ID;Titre;Ville\n41;Signal;Paris\n42;Note;Lyon").unwrap();
        let other = List::csv("Titre;ID;Ville\nPrivé;42;Lyon\nSignal;41;Paris").unwrap();
        let report = Report::compare(&original, &Overrides::new(), &other).unwrap();
        assert_eq!(report.total, 1);
        assert!(!report.read("").unwrap().contains("Privé"));
        assert!(report.read("1").unwrap().contains("Privé"));
        assert!(report.read("2").is_err());
        assert_eq!(report.entries[0]["csvRow"], 0);
        assert_eq!(report.entries[0]["displayRow"], 1);
        assert_eq!(report.entries[0]["role"], "title");
        for bad in [
            "ID;Titre\n41;A\n41;B",
            "ID;Titre\n41;A\n99;B",
            "ID;Autre\n41;A\n42;B",
            "ID;Titre\n41;A\n;B",
        ] {
            let csv = List::csv(bad).unwrap();
            assert!(Report::compare(&original, &Overrides::new(), &csv).is_err());
        }
    }
    #[test]
    fn differences_large_unchanged_prefix_does_not_invent_an_offset() {
        let prefix = "a".repeat(ANALYSIS + 1);
        let differing = format!("{prefix}b");
        let cell = |s| Cell {
            row: 0,
            col: 1,
            name: "Note",
            value: Some(s),
        };
        let val = entry(
            "42",
            cell(&prefix),
            cell(&differing),
            ("other", "Champ libre"),
            "other",
        );
        assert_eq!(val["analysisTruncated"], true);
        assert_eq!(val["displayTruncated"], true);
        assert!(val["firstDifferenceOffset"].is_null());
        assert_eq!(val["displayCodePoints"].as_array().unwrap().len(), 24);
    }
}
