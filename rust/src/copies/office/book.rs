use super::*;
use std::sync::LazyLock;
pub(super) fn address(s: &str, number: usize) -> Result<usize> {
    let n = s.bytes().take_while(u8::is_ascii_uppercase).count();
    if !(1..=3).contains(&n) || s[n..].parse().ok() != Some(number) {
        return Err(BOOK);
    }
    Ok(s[..n]
        .bytes()
        .fold(0usize, |x, b| x * 26 + (b - b'A' + 1) as usize)
        - 1)
}
fn hidden(n: Node<'_, '_>, field: &str) -> bool {
    matches!(n.attribute("hidden"), Some("1" | "true"))
        || n.attribute(field).and_then(|v| v.parse::<f64>().ok()) == Some(0.0)
}
pub(super) fn decode(s: &str) -> Result<String> {
    static RUN: LazyLock<regex::Regex> =
        LazyLock::new(|| regex::Regex::new(r"(?i)_x([a-f0-9]{4})_").unwrap());
    if !s.contains("_x") && !s.contains("_X") {
        return Ok(s.to_owned());
    }
    let mut units = Vec::new();
    let mut start = 0;
    for m in RUN.captures_iter(s) {
        let range = m.get(0).ok_or(BOOK)?.range();
        units.extend(s[start..range.start].encode_utf16());
        units.push(u16::from_str_radix(&m[1], 16).map_err(|_| BOOK)?);
        start = range.end;
    }
    units.extend(s[start..].encode_utf16());
    String::from_utf16(&units).map_err(|_| BOOK)
}
fn value(
    cell: Node<'_, '_>,
    kind: &str,
    ns: &str,
    strings: &[String],
    formulas: &mut bool,
) -> Result<String> {
    let mut text = String::new();
    if cell.descendants().any(|c| c.has_tag_name((ns, "f"))) {
        *formulas = true;
        return Ok(text);
    }
    for n in cell.descendants().filter(Node::is_element) {
        let include = match kind {
            "inlineStr" | "shared" => {
                n.has_tag_name((ns, "t"))
                    && n.parent().is_some_and(|p| {
                        p.has_tag_name((ns, "r")) || p.has_tag_name((ns, "is")) || p == cell
                    })
            }
            _ => n.has_tag_name((ns, "v")) && n.parent() == Some(cell),
        };
        if include {
            text.push_str(n.text().unwrap_or_default());
            if text.len() > 4 * MAX_CELL {
                return Err(TOO_LARGE);
            }
        }
    }
    if kind == "s" {
        strings
            .get(text.parse::<usize>().map_err(|_| BOOK)?)
            .cloned()
            .ok_or(BOOK)
    } else {
        decode(&text)
    }
}
pub(super) fn read(bytes: &[u8]) -> Result<Table> {
    read_table(bytes, None, 0).map(|(table, _, _)| table)
}

type VisibleSheets = (Vec<(String, String)>, usize, bool);
fn visible(zip: &mut Archive<'_>) -> Result<VisibleSheets> {
    let xml = part(zip, "xl/workbook.xml", MIB)?;
    let workbook = document(&xml)?;
    let root = workbook.root_element();
    let ns = root.tag_name().namespace().ok_or(BOOK)?;
    if !matches!(ns, S | "http://purl.oclc.org/ooxml/spreadsheetml/main")
        || !root.has_tag_name((ns, "workbook"))
    {
        return Err(BOOK);
    }
    let xml = part(zip, "xl/_rels/workbook.xml.rels", MIB)?;
    let rel = document(&xml)?;
    let mut names = BTreeSet::new();
    let mut choices = Vec::new();
    let mut count = 0;
    for sheet in root
        .children()
        .find(|n| n.has_tag_name((ns, "sheets")))
        .ok_or(BOOK)?
        .children()
        .filter(|n| n.has_tag_name((ns, "sheet")))
    {
        count += 1;
        if count > 1024 {
            return Err(TOO_LARGE);
        }
        if !matches!(sheet.attribute("state"), None | Some("visible")) {
            continue;
        }
        let name = sheet
            .attribute("name")
            .filter(|s| !s.trim().is_empty() && s.encode_utf16().count() <= 128)
            .ok_or(BOOK)?;
        if !names.insert(name.to_lowercase()) {
            return Err(BOOK);
        }
        choices.push((name.to_owned(), worksheet(sheet, &rel)?));
    }
    if choices.is_empty() {
        return Err(BOOK);
    }
    Ok((choices, count, ns == S))
}

pub(in crate::copies) fn sheet_names(bytes: &[u8]) -> Result<Vec<String>> {
    if bytes.len() > LIMIT {
        return Err(TOO_LARGE);
    }
    let mut zip = package(bytes)?;
    Ok(visible(&mut zip)?
        .0
        .into_iter()
        .map(|(name, _)| name)
        .collect())
}

/// Only the explicit ticket importer may consume the scalar cache of a formula.
/// The generic file redactor keeps discarding all formulas and cached results.
pub(in crate::copies) fn read_table(
    bytes: &[u8],
    name: Option<&str>,
    header: usize,
) -> Result<(Table, usize, bool)> {
    if bytes.len() > LIMIT || header > 1_048_576 {
        return Err(TOO_LARGE);
    }
    let mut zip = package(bytes)?;
    let (sheets, count, standard) = visible(&mut zip)?;
    let ns = if standard {
        S
    } else {
        "http://purl.oclc.org/ooxml/spreadsheetml/main"
    };
    let (_, path) = sheets
        .into_iter()
        .find(|(n, _)| name.is_none_or(|key| key == n))
        .ok_or(BOOK)?;
    let mut missing = 0;
    let mut notices = vec![
        "Excel est lu en valeurs brutes. Les dates peuvent apparaître en numéros. La copie exclut mise en forme, macros, liens actifs et commentaires.",
    ];
    if count > 1 && name.is_none() {
        notices.push("Seule la première feuille visible est reprise. Toutes les autres feuilles sont exclues.")
    }
    let mut formulas = false;
    let shared = shared_strings(&mut zip, ns, &mut formulas)?;
    let xml = part(&mut zip, &path, 64 * MIB)?;
    let doc = document(&xml)?;
    let sheet = doc.root_element();
    if !sheet.has_tag_name((ns, "worksheet")) {
        return Err(BOOK);
    }
    let mut omit = [false; 256];
    let mut any_hidden = false;
    let mut data = None;
    for n in sheet.descendants().filter(Node::is_element) {
        if n.has_tag_name((ns, "sheetFormatPr"))
            && matches!(n.attribute("zeroHeight"), Some("1" | "true"))
        {
            return Err(BOOK);
        }
        if n.has_tag_name((ns, "col")) && hidden(n, "width") {
            let min = n
                .attribute("min")
                .and_then(|s| s.parse::<usize>().ok())
                .ok_or(BOOK)?;
            let max = n
                .attribute("max")
                .and_then(|s| s.parse::<usize>().ok())
                .ok_or(BOOK)?;
            if data.is_some() || min == 0 || min > max || max > 16384 {
                return Err(BOOK);
            }
            if min <= 256 {
                omit[min - 1..max.min(256)].fill(true)
            }
            any_hidden = true;
        }
        if n.has_tag_name((ns, "sheetData"))
            && n.parent() == Some(sheet)
            && data.replace(n).is_some()
        {
            return Err(BOOK);
        }
    }
    let mut rows = Rows::default();
    let mut last = 0;
    let mut scanned = 0;
    for row in data
        .ok_or(BOOK)?
        .children()
        .filter(|n| n.has_tag_name((ns, "row")))
    {
        let number = match row.attribute("r") {
            None => last + 1,
            Some(s) => s.parse::<usize>().map_err(|_| BOOK)?,
        };
        if number <= last || number > 1_048_576 {
            return Err(BOOK);
        }
        last = number;
        if number < header {
            continue;
        }
        if header > 0 && rows.data.is_empty() && (number != header || hidden(row, "ht")) {
            return Err(BOOK);
        }
        if hidden(row, "ht") {
            any_hidden = true;
            continue;
        }
        let mut fields = Vec::new();
        for cell in row.children().filter(|n| n.has_tag_name((ns, "c"))) {
            scanned += 1;
            let col = match cell.attribute("r") {
                None => fields.len(),
                Some(s) => address(s, number)?,
            };
            if col < fields.len() {
                return Err(BOOK);
            }
            if col >= 256 || scanned > 1_000_000 {
                return Err(TOO_LARGE);
            }
            fields.resize(col, String::new());
            fields.push(if omit[col] {
                String::new()
            } else if name.is_some() && cell.children().any(|c| c.has_tag_name((ns, "f"))) {
                let cached = cell
                    .children()
                    .find(|c| c.has_tag_name((ns, "v")))
                    .and_then(|v| v.text());
                match cached {
                    Some(v) if !v.is_empty() => decode(v)?,
                    _ => {
                        missing += 1;
                        String::new()
                    }
                }
            } else {
                value(
                    cell,
                    cell.attribute("t").unwrap_or("n"),
                    ns,
                    &shared,
                    &mut formulas,
                )?
            });
        }
        let visible = fields
            .into_iter()
            .enumerate()
            .filter_map(|(i, v)| (!omit[i]).then_some(v))
            .collect::<Vec<_>>();
        if visible.iter().any(|s| !s.is_empty()) {
            rows.push(visible)?
        }
    }
    if formulas {
        notices.push("Les formules et leurs résultats en cache sont exclus. Les cellules correspondantes restent vides.")
    }
    if any_hidden {
        notices.push("Les lignes et les colonnes masquées sont exclues.")
    }
    Ok((Table::from_rows(rows, true, notices)?, missing, any_hidden))
}

fn worksheet(sheet: Node<'_, '_>, rel: &Document<'_>) -> Result<String> {
    let id = sheet
        .attribute((R, "id"))
        .or_else(|| {
            sheet.attribute((
                "http://purl.oclc.org/ooxml/officeDocument/relationships",
                "id",
            ))
        })
        .filter(|s| !s.is_empty())
        .ok_or(BOOK)?;
    let mut links = rel
        .root_element()
        .children()
        .filter(|n| n.has_tag_name((P, "Relationship")) && n.attribute("Id") == Some(id));
    let link = links.next().ok_or(BOOK)?;
    if links.next().is_some()
        || !matches!(link.attribute("TargetMode"), None | Some("Internal"))
        || !matches!(
            link.attribute("Type"),
            Some(
                "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"
                    | "http://purl.oclc.org/ooxml/officeDocument/relationships/worksheet"
            )
        )
    {
        return Err(BOOK);
    }
    let target = link.attribute("Target").ok_or(BOOK)?;
    let path = target
        .strip_prefix('/')
        .map_or_else(|| format!("xl/{target}"), str::to_owned);
    if !regex::Regex::new(r"\Axl/worksheets/[\p{L}\d_.-]+\.xml\z")
        .unwrap()
        .is_match(&path)
    {
        return Err(BOOK);
    }

    Ok(path)
}
fn shared_strings(zip: &mut Archive<'_>, ns: &str, formulas: &mut bool) -> Result<Vec<String>> {
    let mut shared = vec![];
    if zip
        .file_names()
        .flatten()
        .any(|s| s == "xl/sharedStrings.xml")
    {
        let xml = part(zip, "xl/sharedStrings.xml", 32 * MIB)?;
        let doc = document(&xml)?;
        let mut size = 0;
        for node in doc.descendants().filter(|n| n.has_tag_name((ns, "si"))) {
            let text = value(node, "shared", ns, &[], formulas)?;
            let units = text.encode_utf16().count();
            size += units;
            if units > MAX_CELL || size > LIMIT || shared.len() >= 1_000_000 {
                return Err(TOO_LARGE);
            }
            shared.push(text)
        }
    }

    Ok(shared)
}
pub(crate) struct ParameterSheet {
    pub name: String,
    pub rows: Vec<Vec<String>>,
    pub hidden: BTreeSet<usize>,
}
pub(crate) fn parameters(bytes: &[u8]) -> Result<Vec<ParameterSheet>> {
    let mut zip = package(bytes)?;
    let xml = part(&mut zip, "xl/workbook.xml", MIB)?;
    let workbook = document(&xml)?;
    if !workbook.root_element().has_tag_name((S, "workbook")) {
        return Err(BOOK);
    }
    let rel = part(&mut zip, "xl/_rels/workbook.xml.rels", MIB)?;
    let rel = document(&rel)?;
    let mut formulas = false;
    let shared = shared_strings(&mut zip, S, &mut formulas)?;
    let mut sheets = Vec::new();
    let mut names = BTreeSet::new();
    let mut total = 0;
    for sheet in workbook.descendants().filter(|n| {
        n.has_tag_name((S, "sheet")) && matches!(n.attribute("state"), None | Some("visible"))
    }) {
        let name = sheet
            .attribute("name")
            .filter(|s| !s.trim().is_empty())
            .ok_or(BOOK)?;
        if !names.insert(name.to_lowercase()) {
            return Err(BOOK);
        }
        if !matches!(
            crate::context::plain(name).as_str(),
            "parametrage" | "parametres" | "parameters"
        ) {
            continue;
        }
        if sheets.len() >= 4 {
            break;
        }
        let path = worksheet(sheet, &rel)?;
        let source = part(&mut zip, &path, 32 * MIB)?;
        let doc = document(&source)?;
        let root = doc.root_element();
        if !root.has_tag_name((S, "worksheet")) {
            return Err(BOOK);
        }
        let mut rows: Vec<Vec<String>> = Vec::new();
        let mut hidden_rows = BTreeSet::new();
        let data = root
            .children()
            .find(|c| c.has_tag_name((S, "sheetData")))
            .ok_or(BOOK)?;
        for row in data.children().filter(|c| c.has_tag_name((S, "row"))) {
            let number = row
                .attribute("r")
                .and_then(|n| n.parse::<usize>().ok())
                .ok_or(BOOK)?;
            if number > 8192 {
                break;
            }
            if number <= rows.len() {
                return Err(BOOK);
            }
            if hidden(row, "ht") {
                hidden_rows.insert(number);
            }
            rows.resize_with(number, Vec::new);
            let fields = rows.last_mut().ok_or(BOOK)?;
            for cell in row.children().filter(|c| c.has_tag_name((S, "c"))) {
                let col = address(cell.attribute("r").ok_or(BOOK)?, number)?;
                if col >= 32 {
                    continue;
                }
                if col < fields.len() {
                    return Err(BOOK);
                }
                fields.resize_with(col, String::new);
                let raw = value(
                    cell,
                    cell.attribute("t").unwrap_or("n"),
                    S,
                    &shared,
                    &mut formulas,
                )?;
                if formulas {
                    return Err(
                        "Le paramétrage contient une formule. Choisissez un classeur de valeurs.",
                    );
                }
                total += raw.len();
                if total > LIMIT {
                    return Err(TOO_LARGE);
                }
                fields.push(raw);
            }
        }
        sheets.push(ParameterSheet {
            name: name.into(),
            rows,
            hidden: hidden_rows,
        });
    }
    Ok(sheets)
}
