//! Bounded value-only copy of an explicitly selected local text file.
pub mod lists;
pub mod office;
mod privacy;
pub mod workbook;
/// Detect sensitive values before considering a local study sentence.
pub fn contains_private_value(s: &str) -> bool {
    privacy::private(s)
}
pub mod public;
type Result<T> = std::result::Result<T, &'static str>;
pub const LIMIT: usize = 16 * 1024 * 1024;
const MAX_CELL: usize = 32767;
const TOO_LARGE: &str = "Limites de la copie dépassées. Maximum 16 Mio en entrée, 100 000 lignes, 256 colonnes, un million de cellules et 32 767 caractères par cellule.";
const BAD: &str =
    "Texte illisible ou tableau mal formé. Vérifiez le séparateur, les guillemets et l’encodage.";
const EMPTY: &str = "Aucune donnée lisible dans cette entrée.";
pub const FORMATS: [&str; 6] = ["csv", "tsv", "txt", "md", "xlsx", "docx"];
pub struct Table {
    pub headers: Vec<String>,
    rows: Vec<Vec<String>>,
    pub suggested: Vec<usize>,
    pub tabular: bool,
    pub warnings: Vec<&'static str>,
}
pub struct Plan {
    pub columns: Vec<usize>,
    pub scrub: bool,
    pub format: String,
}
fn column(i: usize) -> String {
    format!("Colonne {}", i + 1)
}
fn delimiter(body: &str, ext: &str) -> (Option<char>, usize) {
    match ext {
        "tsv" => return (Some('\t'), 0),
        "" | "csv" => {}
        _ => return (None, 0),
    }
    let b = body.as_bytes();
    if b.len() >= 6
        && b[..4].eq_ignore_ascii_case(b"sep=")
        && b"\t;,".contains(&b[4])
        && b"\r\n".contains(&b[5])
    {
        return (
            Some(b[4] as char),
            if b[5..].starts_with(b"\r\n") { 7 } else { 6 },
        );
    }
    let mut counts = [0usize; 3];
    let mut quote = false;
    for c in b {
        if *c == b'"' {
            quote = !quote
        }
        if quote {
            continue;
        }
        if *c == b'\n' || *c == b'\r' {
            break;
        }
        if let Some(i) = b"\t;,".iter().position(|v| v == c) {
            counts[i] += 1
        }
    }
    let best = *counts.iter().max().unwrap();
    if best == 0 {
        return ((ext == "csv").then_some(';'), 0);
    }
    let sep = b"\t;,"[counts.iter().position(|n| *n == best).unwrap()] as char;
    if ext.is_empty() && sep != '\t' {
        let next = body.split_once(['\r', '\n']).map(|(line, rest)| {
            let rest = if b[line.len()] == b'\r' {
                rest.strip_prefix('\n').unwrap_or(rest)
            } else {
                rest
            };
            rest.split(['\r', '\n']).next().unwrap_or("")
        });
        if next.is_none_or(|s| s.matches(sep).count() != best) {
            return (None, 0);
        }
    }
    (Some(sep), 0)
}
#[derive(Default)]
struct Rows {
    data: Vec<Vec<String>>,
    width: usize,
    units: usize,
}
impl Rows {
    fn push(&mut self, row: Vec<String>) -> Result<()> {
        self.width = self.width.max(row.len());
        if self.width > 256
            || self.data.len() > 100_000
            || (self.data.len() + 1) * self.width > 1_000_000
        {
            return Err(TOO_LARGE);
        }
        for v in &row {
            let units = v.encode_utf16().count();
            self.units += units;
            if units > MAX_CELL || self.units > LIMIT {
                return Err(TOO_LARGE);
            }
            if v.chars().any(|c|matches!(c,'\0'..='\u{8}'|'\u{b}'|'\u{c}'|'\u{e}'..='\u{1f}'|'\u{fffe}'|'\u{ffff}')){return Err(BAD)}
        }
        self.data.push(row);
        Ok(())
    }
    fn read(&mut self, input: &str, sep: Option<char>, keep_quoted_empty: bool) -> Result<()> {
        let mut chars = input.chars().peekable();
        let mut value = String::new();
        let mut fields = Vec::new();
        let (mut inside, mut closed) = (false, false);
        while let Some(c) = chars.next() {
            if inside {
                if c != '"' {
                    value.push(c)
                } else if chars.next_if_eq(&'"').is_some() {
                    value.push('"')
                } else {
                    inside = false;
                    closed = true
                }
            } else if matches!(c, '\n' | '\r') || Some(c) == sep {
                if fields.len() >= 256 {
                    return Err(TOO_LARGE);
                }
                fields.push(std::mem::take(&mut value));
                let quoted = closed;
                closed = false;
                if Some(c) != sep {
                    if (keep_quoted_empty && quoted)
                        || sep.is_none()
                        || fields.len() > 1
                        || !fields[0].is_empty()
                    {
                        self.push(std::mem::take(&mut fields))?
                    }
                    fields.clear();
                    if c == '\r' {
                        chars.next_if_eq(&'\n');
                    }
                }
            } else if sep.is_some() && c == '"' && value.is_empty() && !closed {
                inside = true
            } else if closed || sep.is_some() && c == '"' {
                return Err(BAD);
            } else {
                value.push(c)
            }
            if value.len() > 4 * MAX_CELL {
                return Err(TOO_LARGE);
            }
        }
        if inside {
            return Err(BAD);
        }
        if (keep_quoted_empty && closed) || !fields.is_empty() || !value.is_empty() {
            fields.push(value);
            self.push(fields)?;
        }
        Ok(())
    }
}
impl Table {
    pub fn parse(body: &str, ext: &str, legacy: bool) -> Result<Self> {
        if body.encode_utf16().count() > LIMIT {
            return Err(TOO_LARGE);
        }
        let body = if ext.is_empty() {
            body.trim_start_matches('\u{feff}')
        } else {
            body
        };
        if body.trim().is_empty() {
            return Err("Le texte est vide.");
        }
        let (sep, start) = delimiter(body, ext);
        let tabular = sep.is_some();
        let mut rows = Rows::default();
        rows.read(&body[start..], sep, false)?;
        let mut warnings = vec![];
        if legacy {
            warnings.push("Texte lu en Windows-1252. Vérifiez les accents.")
        }
        if tabular && rows.data.iter().any(|row| row.len() != rows.width) {
            warnings
                .push("Lignes de longueurs différentes. Les cases absentes sont laissées vides.")
        }
        Self::from_rows(rows, tabular, warnings)
    }
    fn from_rows(rows: Rows, tabular: bool, mut warnings: Vec<&'static str>) -> Result<Self> {
        let Rows {
            mut data, width, ..
        } = rows;
        if width == 0 {
            return Err(EMPTY);
        }
        if !tabular && data.len() > 100_000 {
            return Err(TOO_LARGE);
        }
        let headers = if tabular {
            warnings.push("La première ligne sert d’en-tête. Les colonnes masquées sont vidées et renommées dans la copie.");
            let mut first = data.remove(0);
            first.resize(width, String::new());
            for (i, v) in first.iter_mut().enumerate() {
                if v.trim().is_empty() {
                    *v = column(i)
                }
            }
            first
        } else {
            vec!["Texte".to_string()]
        };
        warnings.push("La détection des coordonnées et identifiants est indicative. Les noms, adresses et détails indirectement identifiants peuvent subsister dans le texte libre. Vérifiez la copie.");
        let suggested = headers
            .iter()
            .enumerate()
            .filter_map(|(i, h)| {
                (privacy::sensitive(h)
                    || privacy::private(h)
                    || tabular
                        && data
                            .iter()
                            .take(100)
                            .any(|r| r.get(i).is_some_and(|s| privacy::private(s))))
                .then_some(i)
            })
            .collect();
        Ok(Self {
            headers,
            rows: data,
            suggested,
            tabular,
            warnings,
        })
    }
    pub fn count(&self) -> usize {
        self.rows.len()
    }
    pub fn plan(&self, format: &str, columns: Vec<usize>, scrub: bool) -> Result<Plan> {
        if !FORMATS.contains(&format) {
            return Err("Format de sortie non pris en charge.");
        }
        let mut columns = columns;
        columns.sort_unstable();
        if columns.last().is_some_and(|i| *i >= self.headers.len())
            || columns.windows(2).any(|p| p[0] == p[1])
        {
            return Err("La sélection de colonnes est invalide.");
        }
        Ok(Plan {
            columns,
            scrub,
            format: format.to_owned(),
        })
    }
    fn render(
        &self,
        source: &[String],
        plan: &Plan,
        header: bool,
        limit: usize,
    ) -> Result<Vec<String>> {
        (0..self.headers.len().min(limit))
            .map(|i| {
                if plan.columns.binary_search(&i).is_ok() {
                    return Ok(if header { column(i) } else { String::new() });
                }
                let raw = source.get(i).map_or("", String::as_str);
                let value = if plan.scrub {
                    privacy::clean(raw)
                } else {
                    raw.to_owned()
                };
                if value.encode_utf16().count() > MAX_CELL {
                    return Err(TOO_LARGE);
                }
                Ok(value)
            })
            .collect()
    }
    pub fn preview(&self, p: &Plan) -> Result<Vec<Vec<String>>> {
        self.rows
            .iter()
            .take(5)
            .map(|row| self.render(row, p, false, 20))
            .collect()
    }
    pub fn export(&self, plan: &Plan) -> Result<Vec<u8>> {
        let format = plan.format.as_str();
        if matches!(format, "xlsx" | "docx") {
            return office::export(self, plan);
        }
        let mut output = String::new();
        if matches!(format, "csv" | "tsv") {
            output.push('\u{feff}')
        }
        let mut units = 0;
        let head = self.tabular.then_some(&self.headers);
        for (i, source) in head.into_iter().chain(self.rows.iter()).enumerate() {
            let row = self.render(source, plan, self.tabular && i == 0, 256)?;
            if format == "md" {
                output.push_str(if self.tabular { "| " } else { "    " })
            }
            for (j, v) in row.iter().enumerate() {
                units += v.encode_utf16().count();
                if units > 2 * LIMIT {
                    return Err(TOO_LARGE);
                }
                if j > 0 {
                    output.push_str(match format {
                        "csv" => ";",
                        "md" => " | ",
                        _ => "\t",
                    })
                }
                let value = match format {
                    "md" if self.tabular => markdown(&flat(v)),
                    "txt" if self.tabular => flat(v),
                    "md" | "txt" => v.to_owned(),
                    "csv" => quoted(v),
                    "tsv" => quoted(&flat(v)),
                    _ => return Err(BAD),
                };
                output.push_str(&value);
                if output.len() > 4 * LIMIT {
                    return Err("La copie dépasse 64 Mio. Réduisez le document.");
                }
            }
            if format == "md" && self.tabular {
                output.push_str(" |");
                if i == 0 {
                    output.push_str("\r\n|");
                    output.push_str(&" --- |".repeat(row.len()))
                }
            }
            output.push_str("\r\n");
            if output.len() > 4 * LIMIT {
                return Err("La copie dépasse 64 Mio. Réduisez le document.");
            }
        }
        Ok(output.into_bytes())
    }
}
fn flat(s: &str) -> String {
    s.replace("\r\n", " ").replace(['\t', '\r', '\n'], " ")
}
fn markdown(s: &str) -> String {
    use std::fmt::Write;
    let mut out = String::new();
    for c in s.chars() {
        match c {
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '&' => out.push_str("&amp;"),
            '"' => out.push_str("&quot;"),
            '\\' => out.push_str("\\\\"),
            '\''
            | '|'
            | '['
            | ']'
            | '*'
            | '_'
            | '\u{60}'
            | '\u{a0}'..='\u{ff}'
            | '\u{10000}'..='\u{10ffff}' => {
                let _ = write!(out, "&#{};", c as u32);
            }
            _ => out.push(c),
        }
    }
    out
}
fn quoted(value: &str) -> String {
    use std::sync::LazyLock;
    static FORMULA: LazyLock<regex::Regex> =
        LazyLock::new(|| regex::Regex::new(r"^[\s\p{Cc}\p{Cf}]*[=+@＝＋－＠-]").unwrap());
    let prefix = if value.starts_with(['\t', '\n', '\r']) || FORMULA.is_match(value) {
        "'"
    } else {
        ""
    };
    format!("\"{prefix}{}\"", value.replace('"', "\"\""))
}
