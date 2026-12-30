mod records;
use super::*;
use std::fmt::Write as _;
use std::io::{self, Seek, SeekFrom, Write};
use zip::{CompressionMethod, ZipWriter, write::SimpleFileOptions};
const TYPES: &str = "application/vnd.openxmlformats-officedocument.";
const LARGE: &str = "La copie Office dépasse les limites de taille.";
#[derive(Default)]
struct Buffer(Cursor<Vec<u8>>);
impl Seek for Buffer {
    fn seek(&mut self, position: SeekFrom) -> io::Result<u64> {
        self.0.seek(position)
    }
}
impl Write for Buffer {
    fn write(&mut self, b: &[u8]) -> io::Result<usize> {
        if self.0.position().saturating_add(b.len() as u64) > 64 * 1024 * 1024 {
            return Err(io::Error::other(LARGE));
        }
        self.0.write(b)
    }
    fn flush(&mut self) -> io::Result<()> {
        self.0.flush()
    }
}
fn start(zip: &mut ZipWriter<Buffer>, name: &str) -> Result<()> {
    zip.start_file(
        name,
        SimpleFileOptions::default().compression_method(CompressionMethod::Deflated),
    )
    .map_err(|_| LARGE)
}
fn push(zip: &mut ZipWriter<Buffer>, xml: &str) -> Result<()> {
    zip.write_all(xml.as_bytes()).map_err(|_| LARGE)
}
fn text(value: &str, excel: bool) -> String {
    use std::sync::LazyLock;
    static EXCEL: LazyLock<regex::Regex> =
        LazyLock::new(|| regex::Regex::new(r"(?i)_([x][a-f0-9]{4}_)").unwrap());
    let mut value = value
        .replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
        .replace('\r', "&#xD;");
    if excel && value.contains('_') {
        value = EXCEL.replace_all(&value, "_x005F_$1").into_owned()
    }
    value
}
fn letters(i: usize) -> String {
    let mut name = String::new();
    if i >= 26 {
        name.push((b'A' + (i / 26 - 1) as u8) as char)
    }
    name.push((b'A' + (i % 26) as u8) as char);
    name
}
fn paragraph(out: &mut String, value: &str) {
    out.push_str(r#"<w:p><w:r><w:t xml:space="preserve">"#);
    out.push_str(&text(value, false));
    out.push_str("</w:t></w:r></w:p>")
}
pub(in crate::copies) fn export(table: &Table, plan: &Plan) -> Result<Vec<u8>> {
    let excel = plan.format == "xlsx";
    let (main, mime) = if excel {
        ("xl/workbook.xml", "spreadsheetml.sheet.main+xml")
    } else {
        ("word/document.xml", "wordprocessingml.document.main+xml")
    };
    let mut zip = ZipWriter::new(Buffer::default());
    let extra = if excel {
        format!(
            r#"<Override PartName="/xl/worksheets/sheet1.xml" ContentType="{TYPES}spreadsheetml.worksheet+xml"/>"#
        )
    } else {
        String::new()
    };
    start(&mut zip, "[Content_Types].xml")?;
    push(
        &mut zip,
        &format!(
            r#"<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/{main}" ContentType="{TYPES}{mime}"/>{extra}</Types>"#
        ),
    )?;
    start(&mut zip, "_rels/.rels")?;
    push(
        &mut zip,
        &format!(
            r#"<Relationships xmlns="{P}"><Relationship Id="rId1" Type="{R}/officeDocument" Target="{main}"/></Relationships>"#
        ),
    )?;
    if excel {
        start(&mut zip, main)?;
        push(
            &mut zip,
            &format!(
                r#"<workbook xmlns="{S}" xmlns:r="{R}"><sheets><sheet name="Données" sheetId="1" r:id="rId1"/></sheets></workbook>"#
            ),
        )?;
        start(&mut zip, "xl/_rels/workbook.xml.rels")?;
        push(
            &mut zip,
            &format!(
                r#"<Relationships xmlns="{P}"><Relationship Id="rId1" Type="{R}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>"#
            ),
        )?;
        start(&mut zip, "xl/worksheets/sheet1.xml")?;
        push(&mut zip, &format!(r#"<worksheet xmlns="{S}"><sheetData>"#))?;
    } else {
        start(&mut zip, main)?;
        push(&mut zip, &format!(r#"<w:document xmlns:w="{W}"><w:body>"#))?;
    }
    let mut units = 0;
    let mut xml_bytes = 0;
    let mut labels: Vec<String> = Vec::new();
    let head = table.tabular.then_some(&table.headers);
    for (i, source) in head.into_iter().chain(table.rows.iter()).enumerate() {
        let header = table.tabular && i == 0;
        let row = table.render(source, plan, header, 256)?;
        let mut output = String::new();
        if excel {
            let number = i + 1;
            let _ = write!(output, r#"<row r="{number}">"#);
            for (j, v) in row.iter().enumerate() {
                units += v.encode_utf16().count();
                let _ = write!(
                    output,
                    r#"<c r="{}{number}" t="inlineStr"><is><t xml:space="preserve">{}</t></is></c>"#,
                    letters(j),
                    text(v, true)
                );
            }
            output.push_str("</row>");
        } else if !table.tabular {
            units += row[0].encode_utf16().count();
            paragraph(&mut output, &row[0]);
        } else if header {
            labels = row.iter().map(|s| flat(s)).collect();
            if table.count() == 0 {
                for label in &labels {
                    paragraph(&mut output, label)
                }
            }
        } else {
            paragraph(&mut output, &format!("Ligne {i}"));
            for (name, value) in labels.iter().zip(row) {
                units += name.encode_utf16().count() + 3 + value.encode_utf16().count();
                if units > 2 * LIMIT {
                    return Err(LARGE);
                }
                paragraph(&mut output, &format!("{name} : {}", flat(&value)));
            }
            paragraph(&mut output, "")
        }
        xml_bytes += output.len();
        if units > 2 * LIMIT || xml_bytes > 128 * MIB {
            return Err(LARGE);
        }
        push(&mut zip, &output)?;
    }
    push(
        &mut zip,
        if excel {
            "</sheetData></worksheet>"
        } else {
            "</w:body></w:document>"
        },
    )?;
    Ok(zip.finish().map_err(|_| LARGE)?.0.into_inner())
}
