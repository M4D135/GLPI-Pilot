//! Open XML packages are read only in memory. No embedded program, external
//! relationship, formula or macro is executed or carried forward to an export.
pub(super) mod book;
mod word;
mod write;
use super::*;
use roxmltree::{Document, Node, ParsingOptions};
use std::collections::BTreeSet;
use std::io::{Cursor, Read};
pub use word::paragraphs;
pub(super) use write::export;
use zip::ZipArchive;
const ARCHIVE: &str = "Archive Office invalide, chiffrée ou trop volumineuse.";
const XML: &str = "Document XML illisible ou trop complexe.";
const BOOK: &str = "Ce classeur n’est pas un XLSX pris en charge. Vérifiez la feuille visible et les limites de taille.";
const S: &str = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
const R: &str = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
const P: &str = "http://schemas.openxmlformats.org/package/2006/relationships";
const W: &str = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
const MIB: usize = 1024 * 1024;
type Archive<'a> = ZipArchive<Cursor<&'a [u8]>>;
fn package(bytes: &[u8]) -> Result<Archive<'_>> {
    if bytes.is_empty() || bytes.len() > 50 * MIB {
        return Err(ARCHIVE);
    }
    let mut zip = ZipArchive::new(Cursor::new(bytes)).map_err(|_| ARCHIVE)?;
    if zip.len() > 2048 || zip.has_overlapping_files().map_err(|_| ARCHIVE)? {
        return Err(ARCHIVE);
    }
    let mut names = BTreeSet::new();
    let mut total = 0u64;
    for i in 0..zip.len() {
        let entry = zip.by_index_raw(i).map_err(|_| ARCHIVE)?;
        let name = entry.name().map_err(|_| ARCHIVE)?;
        if name.len() > 512
            || name.contains(['\\', ':'])
            || name.chars().any(char::is_control)
            || name.starts_with('/')
            || name.split('/').any(|n| matches!(n, ".." | "."))
            || !names.insert(name.to_lowercase())
            || entry.is_symlink()
            || entry.encrypted()
        {
            return Err(ARCHIVE);
        }
        total = total.checked_add(entry.size()).ok_or(ARCHIVE)?;
        if total > 128 * 1024 * 1024 {
            return Err(ARCHIVE);
        }
    }
    Ok(zip)
}
fn part(zip: &mut Archive<'_>, name: &str, max: usize) -> Result<String> {
    let f = zip.by_name(name).map_err(|_| ARCHIVE)?;
    if f.size() > max as u64 {
        return Err(ARCHIVE);
    }
    let size = f.size();
    let mut xml = String::new();
    f.take(size + 1).read_to_string(&mut xml).map_err(|_| XML)?;
    if xml.len() as u64 != size || xml.contains("<!DOCTYPE") {
        return Err(XML);
    }
    Ok(xml)
}
fn document(text: &str) -> Result<Document<'_>> {
    let doc = Document::parse_with_options(
        text,
        ParsingOptions {
            allow_dtd: false,
            nodes_limit: 1_200_000,
            ..Default::default()
        },
    )
    .map_err(|_| XML)?;
    if doc.descendants().any(|n| n.ancestors().nth(42).is_some()) {
        return Err(XML);
    }
    Ok(doc)
}
impl Table {
    pub fn from_workbook(data: &[u8]) -> Result<Self> {
        if data.len() > LIMIT {
            return Err(TOO_LARGE);
        }
        book::read(data).map_err(|e| if e == TOO_LARGE { e } else { BOOK })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;
    use zip::write::SimpleFileOptions;
    fn archive(parts: &[(&str, &str)]) -> Vec<u8> {
        let mut zip = zip::ZipWriter::new(Cursor::new(Vec::new()));
        for (name, xml) in parts {
            zip.start_file(*name, SimpleFileOptions::default()).unwrap();
            zip.write_all(xml.as_bytes()).unwrap();
        }
        zip.finish().unwrap().into_inner()
    }
    #[test]
    fn office_rejects_doctype_ambiguous_names_and_deep_trees() {
        let name = "word/document.xml";
        let valid = format!(
            r#"<w:document xmlns:w="{W}"><w:p><w:r><w:t>abc</w:t></w:r></w:p></w:document>"#
        );
        let dtd = format!("<!DOCTYPE document>{valid}");
        assert!(paragraphs(&archive(&[(name, &dtd)])).is_err());
        assert!(paragraphs(&archive(&[(name, &valid), ("word/DOCUMENT.xml", &valid)])).is_err());
        assert!(paragraphs(&archive(&[(name, &valid), ("../a", "x")])).is_err());
        assert!(document(&format!("{}{}", "<x>".repeat(48), "</x>".repeat(48))).is_err());
        let img = archive(&[(name, &valid), ("word/media/dummy", "")]);
        assert!(paragraphs(&img).unwrap().1);
    }
    #[test]
    fn office_visible_sheet_and_shared_strings() {
        let book = format!(
            r#"<workbook xmlns="{S}" xmlns:r="{R}"><sheets><sheet name="Autre" state="hidden" r:id="r0"/><sheet name="Visible" r:id="r2"/></sheets></workbook>"#
        );
        let links = format!(
            r#"<Relationships xmlns="{P}"><Relationship Id="r2" Type="{R}/worksheet" Target="/xl/worksheets/demo.xml"/></Relationships>"#
        );
        let text = format!(
            r#"<sst xmlns="{S}"><si><r><t>Pro</t></r><r><t>jet</t></r></si><si><t>Exemple</t></si></sst>"#
        );
        let sheet = format!(
            r#"<worksheet xmlns="{S}"><sheetData><row><c t="s"><v>0</v></c></row><row><c t="s"><v>1</v></c></row><row ht="0"><c t="s"><v>1</v></c></row></sheetData></worksheet>"#
        );
        let bytes = archive(&[
            ("xl/workbook.xml", &book),
            ("xl/_rels/workbook.xml.rels", &links),
            ("xl/sharedStrings.xml", &text),
            ("xl/worksheets/demo.xml", &sheet),
        ]);
        let table = Table::from_workbook(&bytes).unwrap();
        assert_eq!(table.headers, ["Projet"]);
        assert_eq!(table.rows, [["Exemple"]]);
        assert_eq!(table.warnings.len(), 5);
    }
}
