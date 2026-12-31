//! Workbook evidence for local guides. This reader deliberately differs from
//! the table exporter: visit all sheets with labels, include cached values only,
//! and carry locations and warnings with the resulting text.
use super::*;
use std::collections::BTreeMap;
mod rows;
mod values;
const CHARS: usize = 4_000_000;
const INVALID: &str = "Le document contient une structure ou des valeurs illisibles. Enregistrez-le de nouveau dans son application d’origine.";
const NAME: &str = "Le nom d’une feuille du classeur est invalide.";
const TARGET: &str = "Une feuille du classeur n’est pas un composant interne reconnu.";
const LINK: &str = "Le chemin d’une feuille du classeur est invalide.";
const MISSING: &str = "Une feuille du classeur est absente.";
const COMPONENT: &str = "Un composant interne du document Office est absent.";
const SHARED: &str = "Les textes partagés du classeur dépassent les limites d’import.";

#[derive(Default)]
pub struct Workbook {
    pub sheets: usize,
    pub warnings: Vec<String>,
    pub sections: Vec<(String, String)>,
    characters: usize,
}
#[derive(Default)]
struct Cells {
    shared: Vec<String>,
    styles: Vec<i32>,
    formats: BTreeMap<i32, String>,
    epoch: bool,
    formulas: usize,
    missing: usize,
}
fn has(zip: &Archive<'_>, name: &str) -> bool {
    zip.file_names().flatten().any(|entry| entry == name)
}
fn named<'a, 'input: 'a>(node: Node<'a, 'input>, tag: &str) -> Option<Node<'a, 'input>> {
    node.children().find(|n| n.has_tag_name((S, tag)))
}
fn rich(n: Node<'_, '_>) -> Result<String> {
    let s = n
        .descendants()
        .filter(|v| v.has_tag_name((S, "t")))
        .filter_map(|v| v.text())
        .collect::<String>();
    book::decode(&s)
}
fn attributes(zip: &mut Archive<'_>, epoch: bool) -> Result<Cells> {
    let mut values = Cells {
        epoch,
        ..Default::default()
    };
    if has(zip, "xl/sharedStrings.xml") {
        let xml = part(zip, "xl/sharedStrings.xml", 64 * MIB)?;
        let source = document(&xml)?;
        let mut chars = 0;
        for entry in source.descendants().filter(|n| n.has_tag_name((S, "si"))) {
            let text = rich(entry)?;
            chars += text.encode_utf16().count();
            if chars > CHARS || values.shared.len() >= 200000 {
                return Err(SHARED);
            }
            values.shared.push(text);
        }
    }
    if has(zip, "xl/styles.xml") {
        let xml = part(zip, "xl/styles.xml", 16 * MIB)?;
        let doc = document(&xml)?;
        for style in doc.descendants().filter(|n| n.has_tag_name((S, "numFmt"))) {
            if let Some(id) = style
                .attribute("numFmtId")
                .and_then(|s| s.parse::<i32>().ok())
            {
                values
                    .formats
                    .insert(id, style.attribute("formatCode").unwrap_or_default().into());
            }
        }
        if let Some(source) = named(doc.root_element(), "cellXfs") {
            for style in source.children().filter(|n| n.has_tag_name((S, "xf"))) {
                values.styles.push(
                    style
                        .attribute("numFmtId")
                        .unwrap_or("0")
                        .parse()
                        .map_err(|_| INVALID)?,
                );
            }
        }
    }
    Ok(values)
}

fn path(sheet: Node<'_, '_>, rels: &Document<'_>) -> Result<String> {
    let id = sheet.attribute((R, "id")).ok_or(TARGET)?;
    let mut links = rels
        .descendants()
        .filter(|n| n.has_tag_name((P, "Relationship")) && n.attribute("Id") == Some(id));
    let target = links.next().ok_or(TARGET)?;
    if links.next().is_some() || !matches!(target.attribute("TargetMode"), None | Some("Internal"))
    {
        return Err(TARGET);
    }
    let raw = target.attribute("Target").ok_or(LINK)?;
    let name = if raw.starts_with('/') {
        raw.trim_start_matches('/').to_owned()
    } else {
        format!("xl/{raw}")
    };
    if !name.starts_with("xl/worksheets/")
        || name.contains(['\\', ':'])
        || name.split('/').any(|p| matches!(p, "." | ".."))
    {
        return Err(LINK);
    }
    Ok(name)
}
pub fn workbook(bytes: &[u8]) -> Result<Workbook> {
    let mut zip = package(bytes)?;
    if !has(&zip, "xl/workbook.xml") {
        return Err(COMPONENT);
    }
    let source = part(&mut zip, "xl/workbook.xml", 4 * MIB)?;
    let book = document(&source)?;
    let root = book.root_element();
    if !root.has_tag_name((S, "workbook")) {
        return Err("Le fichier n’est pas un classeur XLSX reconnu.");
    }
    let sheets = root
        .descendants()
        .filter(|n| n.has_tag_name((S, "sheet")))
        .take(101)
        .collect::<Vec<_>>();
    if !(1..=100).contains(&sheets.len()) {
        return Err("Le classeur doit contenir entre une et cent feuilles.");
    }
    let mut names = BTreeSet::new();
    if sheets
        .iter()
        .any(|s| !names.insert(s.attribute("name").unwrap_or_default().to_lowercase()))
    {
        return Err("Le classeur contient des noms de feuilles ambigus.");
    }
    if !has(&zip, "xl/_rels/workbook.xml.rels") {
        return Err(COMPONENT);
    }
    let xml = part(&mut zip, "xl/_rels/workbook.xml.rels", 4 * MIB)?;
    let relations = document(&xml)?;
    let epoch = matches!(
        named(root, "workbookPr").and_then(|n| n.attribute("date1904")),
        Some("1" | "true")
    );
    let mut cells = attributes(&mut zip, epoch)?;
    let mut result = Workbook {
        sheets: sheets.len(),
        ..Default::default()
    };
    let mut hidden = 0;
    let mut remaining = 128 * MIB;
    for sheet in sheets {
        let name = sheet.attribute("name").unwrap_or_default();
        if name.trim().is_empty()
            || name.encode_utf16().count() > 120
            || name.chars().any(char::is_control)
        {
            return Err(NAME);
        }
        let path = path(sheet, &relations)?;
        let masked = matches!(sheet.attribute("state"), Some("hidden" | "veryHidden"));
        hidden += usize::from(masked);
        if !has(&zip, &path) {
            return Err(MISSING);
        }
        let xml = part(&mut zip, &path, remaining)?;
        remaining -= xml.len();
        let data = document(&xml)?;
        let sheet = data.root_element();
        if !sheet.has_tag_name((S, "worksheet")) {
            return Err("Une feuille du classeur possède une structure illisible.");
        }
        let title = format!(
            "Feuille « {name} »{}",
            if masked { " (masquée)" } else { "" }
        );
        rows::visit(&mut result, &mut cells, &title, sheet)?;
    }
    if result.sections.is_empty() {
        return Err("Le document ne contient aucun texte ou valeur lisible à indexer.");
    }
    if cells.formulas > 0 {
        result.warnings.push(format!(
            "{} formule(s) : seules les valeurs enregistrées ont été lues, sans recalcul.",
            cells.formulas
        ));
    }
    if cells.missing > 0 {
        result.warnings.push(format!("{} formule(s) sans résultat enregistré : leurs valeurs restent inconnues. Recalculez puis enregistrez le classeur dans Excel pour les fournir.",cells.missing));
    }
    if hidden > 0 {
        result.warnings.push(format!(
            "{hidden} feuille(s) masquée(s) sont incluses et identifiées dans les passages."
        ));
    }
    if zip
        .file_names()
        .flatten()
        .any(|s| s.starts_with("xl/externalLinks/"))
    {
        result
            .warnings
            .push("Les liens externes du classeur n’ont pas été ouverts.".into());
    }
    Ok(result)
}
