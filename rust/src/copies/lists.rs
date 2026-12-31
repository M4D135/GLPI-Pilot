//! File lists stay distinct from verified portal records and the assistant library.
use super::{BAD, EMPTY, LIMIT, Result, Rows, TOO_LARGE, Table, column};
use std::collections::BTreeSet;
pub mod demo;
pub mod mapping;

const AMBIGUOUS: &str =
    "CSV ambigu. Précisez le séparateur avec une première ligne sep= suivie du séparateur.";
const BASKET: &str = "Le panier accepte 10 000 lignes présentes dans le fichier.";
/// Scalar types supported by the native record workbook. Identifiers remain text.
pub enum ExcelValue {
    Number(f64),
    Date(chrono::NaiveDateTime),
}
pub struct List {
    pub headers: Vec<String>,
    rows: Vec<Vec<String>>,
    basket: BTreeSet<usize>,
}
fn names(headers: &mut [String]) {
    for (i, h) in headers.iter_mut().enumerate() {
        *h = if h.trim().is_empty() {
            column(i)
        } else {
            h.trim().into()
        }
    }
    let reserved = headers
        .iter()
        .map(|s| s.to_uppercase())
        .collect::<BTreeSet<_>>();
    let mut used = BTreeSet::new();
    for h in headers {
        if !used.insert(h.to_uppercase()) {
            for n in 2.. {
                let next = format!("{h} ({n})");
                let key = next.to_uppercase();
                if !reserved.contains(&key) && used.insert(key) {
                    *h = next;
                    break;
                }
            }
        }
    }
}
fn records(body: &str) -> Result<Vec<Vec<String>>> {
    let first =
        body.trim_start_matches(|c: char| c.is_whitespace() || c.is_control() || c == '\u{feff}');
    if first.is_empty()
        || body.contains('\0')
        || [
            "<",
            "%PDF-",
            "{\"",
            "{\r",
            "{\n",
            "[{",
            "MZ",
            "GIF8",
            "PK\u{3}\u{4}",
        ]
        .iter()
        .any(|v| first.starts_with(v))
    {
        return Err(BAD);
    }
    if body.encode_utf16().count() > LIMIT {
        return Err(TOO_LARGE);
    }
    let body = body.trim_start_matches(['\r', '\n']);
    let (directive, start) = super::delimiter(body, "csv");
    let mut found = None;
    let mut one = None;
    let mut multi = false;
    for sep in [';', ',', '\t'] {
        if start > 0 && directive != Some(sep) {
            continue;
        }
        let mut rows = Rows::default();
        if let Err(e) = rows.read(&body[start..], Some(sep), true) {
            if start > 0 || e == TOO_LARGE {
                return Err(e);
            }
            continue;
        }
        let Some(head) = rows.data.first() else {
            continue;
        };
        multi |= head.len() > 1;
        if rows.data.iter().any(|r| r.len() != head.len()) {
            continue;
        }
        if head.len() > 1 {
            if found.replace(rows.data).is_some() {
                return Err(AMBIGUOUS);
            }
        } else if one.is_none() {
            one = Some(rows.data)
        }
    }
    found.or(if multi { None } else { one }).ok_or(BAD)
}
impl List {
    pub fn csv(body: &str) -> Result<Self> {
        let mut data = records(body.strip_prefix('\u{feff}').unwrap_or(body))?;
        let mut headers = data.remove(0);
        if headers.len() > 1
            && headers.last().is_some_and(String::is_empty)
            && data.iter().all(|r| r.last().is_some_and(String::is_empty))
        {
            headers.pop();
            for row in &mut data {
                row.pop();
            }
        }
        Self::new(headers, data)
    }
    pub fn workbook_sheets(bytes: &[u8]) -> Result<Vec<String>> {
        super::office::book::sheet_names(bytes)
    }
    pub fn excel_sheet(bytes: &[u8], name: &str, header: usize) -> Result<(Self, usize, bool)> {
        let (table, missing, hidden) = super::office::book::read_table(bytes, Some(name), header)?;
        Ok((Self::new(table.headers, table.rows)?, missing, hidden))
    }
    pub fn excel(bytes: &[u8]) -> Result<Self> {
        let table = Table::from_workbook(bytes)?;
        Self::new(table.headers, table.rows)
    }
    fn new(mut headers: Vec<String>, mut rows: Vec<Vec<String>>) -> Result<Self> {
        if headers.is_empty() {
            return Err(EMPTY);
        }
        if headers.iter().any(|s| s.encode_utf16().count() > 500) {
            return Err("Un en-tête dépasse 500 caractères.");
        }
        names(&mut headers);
        for row in &mut rows {
            row.resize(headers.len(), String::new())
        }
        Ok(Self {
            headers,
            rows,
            basket: BTreeSet::new(),
        })
    }
    /// Restore the exact rectangular values of a previously parsed list.
    /// Saved baskets and active filters are never imported.
    pub fn from_snapshot(headers: Vec<String>, rows: Vec<Vec<String>>) -> Result<Self> {
        Self::checked_snapshot(headers, rows, 256, 1_000_000)
    }
    /// The local library unifies multiple index schemas. Never use these
    /// wider limits for a user file or an unverified downloaded snapshot.
    pub fn from_library(headers: Vec<String>, rows: Vec<Vec<String>>) -> Result<Self> {
        Self::checked_snapshot(headers, rows, 512, 2_000_000)
    }
    fn checked_snapshot(
        headers: Vec<String>,
        rows: Vec<Vec<String>>,
        columns: usize,
        cells: usize,
    ) -> Result<Self> {
        if headers.is_empty()
            || headers.len() > columns
            || rows.len() > 100_000
            || rows.len().saturating_mul(headers.len()) > cells
            || rows.iter().any(|r| {
                r.len() != headers.len()
                    || r.iter()
                        .any(|v| v.contains('\0') || v.encode_utf16().count() > 32767)
            })
        {
            return Err(BAD);
        }
        let original = headers.clone();
        let data = Self::new(headers, rows)?;
        if data.headers != original {
            return Err(BAD);
        }
        Ok(data)
    }
    pub fn rows(&self) -> &[Vec<String>] {
        &self.rows
    }
    pub fn add(&mut self, rows: &[usize]) -> Result<()> {
        if rows.len() > 10_000 || rows.iter().any(|i| *i >= self.rows.len()) {
            return Err(BASKET);
        }
        let next = self
            .basket
            .iter()
            .chain(rows)
            .copied()
            .collect::<BTreeSet<_>>();
        if next.len() > 10_000 {
            return Err(BASKET);
        }
        self.basket = next;
        Ok(())
    }
    pub fn basket(&self) -> &BTreeSet<usize> {
        &self.basket
    }
    pub fn clear(&mut self) {
        self.basket.clear()
    }
    pub fn search(&self, query: &str, only: bool) -> Result<Vec<usize>> {
        if query.encode_utf16().count() > 4000 {
            return Err("Recherche limitée à 4 000 caractères.");
        }
        let q = query.trim().to_lowercase();
        Ok(self
            .rows
            .iter()
            .enumerate()
            .filter(|(i, row)| {
                (!only || self.basket.contains(i))
                    && (q.is_empty() || row.iter().any(|c| c.to_lowercase().contains(&q)))
            })
            .map(|(i, _)| i)
            .collect())
    }
    pub fn export(&self, indices: &[usize], format: &str) -> Result<Vec<u8>> {
        if !matches!(format, "csv" | "xlsx") || indices.windows(2).any(|p| p[0] >= p[1]) {
            return Err(BAD);
        }
        let table = Table {
            headers: self.headers.clone(),
            rows: indices
                .iter()
                .map(|&i| self.rows.get(i).cloned().ok_or(BAD))
                .collect::<Result<_>>()?,
            warnings: vec![],
            suggested: vec![],
            tabular: true,
        };
        table.export(&table.plan(format, vec![], false)?)
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    #[test]
    fn lists_crlf_blank_reordered_and_filtered_roundtrip() {
        let mut list=List::csv("\u{feff}tech;id;sujet_renommé\r\nLéa;10;\"VPN\r\nHS; \"\"A\"\"\"\r\n\r\nNoé;20;Clavier\r\nSam;30;VPN 2\r\n").unwrap();
        assert_eq!(list.rows().len(), 3);
        assert_eq!(list.headers[0], "tech");
        let matches = mapping::resolve(&list.headers, &Default::default());
        let index = |k| matches.iter().find(|r| r.key == k).unwrap().index;
        assert_eq!(index("id"), Some(1));
        assert_eq!(index("title"), None);
        list.add(&[0, 2, 0]).unwrap();
        assert!(list.add(&[1, 3]).is_err());
        let subset = list.search("vpn", false).unwrap();
        assert_eq!(subset, [0, 2]);
        assert_eq!(list.search("", true).unwrap(), subset);
        let visible = List::excel(&list.export(&subset, "xlsx").unwrap()).unwrap();
        assert_eq!(visible.rows()[1][1], "30");
        list.clear();
        list.add(&[0]).unwrap();
        let subset = list.search("vpn", true).unwrap();
        assert_eq!(subset, [0]);
        let text = String::from_utf8(list.export(&subset, "csv").unwrap()).unwrap();
        let selected = List::csv(&text).unwrap();
        assert_eq!(selected.headers, list.headers);
        assert_eq!(selected.rows(), &list.rows()[..1]);
    }
    #[test]
    fn lists_roles_aliases_namespaces_and_duplicate_resolution() {
        let f: Value = serde_json::from_str(include_str!("../../parity/lists.json")).unwrap();
        assert_eq!(json!(&*mapping::ROLES), f["roles"]);
        for case in f["states"].as_array().unwrap() {
            let headers: Vec<String> = serde_json::from_value(case["headers"].clone()).unwrap();
            let mut cfg = mapping::Overrides::new();
            cfg.insert(
                case["key"].as_str().unwrap().into(),
                case["value"].as_str().unwrap().into(),
            );
            let actual = mapping::resolve(&headers, &cfg)
                .into_iter()
                .map(|c| json!([c.key, c.index, c.header, c.state]))
                .collect::<Vec<_>>();
            assert_eq!(json!(actual), case["result"], "{headers:?}")
        }
    }
    #[test]
    fn lists_basket_and_export_only_selected_rows() {
        let mut l = List::csv("ID;Titre\n41;Avant\n42;=1+2\n43;Après").unwrap();
        l.add(&[1, 2, 1]).unwrap();
        assert!(l.add(&[3, 0]).is_err());
        assert!(l.add(&vec![0; 10001]).is_err());
        assert_eq!(l.search("", true).unwrap(), vec![1, 2]);
        assert_eq!(l.search("APRÈS", true).unwrap(), vec![2]);
        let s = String::from_utf8(l.export(&[1], "csv").unwrap()).unwrap();
        assert!(s.contains("'=1+2") && !s.contains("Avant") && !s.contains("Après"));
        let x = List::excel(&l.export(&[2], "xlsx").unwrap()).unwrap();
        assert_eq!(x.headers, l.headers);
        assert_eq!(x.rows, l.rows[2..]);
        l.clear();
        assert!(l.basket().is_empty());
        assert!(l.export(&[0, 0], "csv").is_err())
    }
}
