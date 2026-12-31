use super::*;
const INVALID_ROW: &str = "Les lignes du classeur dépassent les limites ou sont ambiguës.";
const INVALID_CELL: &str = "Une adresse de cellule du classeur est invalide ou dupliquée.";
const TOO_LONG: &str = "Le texte du document dépasse quatre millions de caractères. Répartissez-le en plusieurs fichiers.";
const LIMIT_UNITS: usize = 900;
fn units(s: &str) -> usize {
    s.encode_utf16().count()
}
fn address(col: usize, row: usize) -> Result<String> {
    if col >= 16384 {
        return Err("La ligne dépasse les colonnes d’un classeur Excel.");
    }
    let mut n = col + 1;
    let mut s = String::new();
    while n > 0 {
        n -= 1;
        s.insert(0, (b'A' + (n % 26) as u8) as char);
        n /= 26;
    }
    Ok(format!("{s}{row}"))
}
struct Cell {
    at: String,
    text: String,
    length: usize,
}
fn collect(row: Node<'_, '_>, number: usize, values: &mut Cells) -> Result<Vec<Cell>> {
    let mut cells = Vec::new();
    let mut used = BTreeSet::new();
    let mut next = 0;
    let mut chars = 0;
    for cell in row.children().filter(|n| n.has_tag_name((S, "c"))) {
        let at = match cell.attribute("r") {
            None => address(next, number)?,
            Some(s) => s.to_owned(),
        };
        let col = book::address(&at, number).map_err(|_| INVALID_CELL)?;
        if col >= 16384 || at != address(col, number)? || !used.insert(col) {
            return Err(INVALID_CELL);
        }
        next = col + 1;
        let value = values.value(cell)?;
        let size = units(&value);
        if size > CHARS {
            return Err("Une cellule du classeur est trop longue.");
        }
        let length = size + at.len() + 3;
        chars += length;
        if chars > CHARS {
            return Err("Une ligne du classeur dépasse les limites de lecture.");
        }
        if !value.trim().is_empty() {
            let text = format!("{at} : {value}");
            cells.push(Cell { at, text, length });
        }
    }
    Ok(cells)
}
fn locator(a: &str, b: &str) -> String {
    if a == b {
        a.to_owned()
    } else {
        format!("{a}:{b}")
    }
}
#[derive(Default)]
struct Group {
    body: String,
    first: String,
    last: String,
    context: Option<(String, String)>,
    repeated: bool,
    decided: bool,
}
impl Group {
    fn flush(&mut self, out: &mut Workbook, title: &str) -> Result<()> {
        if self.body.is_empty() {
            return Ok(());
        }
        let mut location = format!("{title} · {}", locator(&self.first, &self.last));
        if self.repeated
            && let Some((range, _)) = &self.context
        {
            location.push_str(" · contexte ");
            location.push_str(range);
        }
        let body = std::mem::take(&mut self.body)
            .replace("\r\n", "\n")
            .replace('\r', "\n");
        let body = body.trim();
        out.characters += units(body);
        if out.characters > CHARS {
            return Err(TOO_LONG);
        }
        if out.sections.len() >= 10000 {
            return Err(
                "Le document dépasse dix mille passages. Répartissez-le en plusieurs fichiers.",
            );
        }
        out.sections.push((location, body.into()));
        self.repeated = false;
        Ok(())
    }
    fn add(&mut self, out: &mut Workbook, title: &str, cells: &[Cell]) -> Result<()> {
        for cell in cells {
            if !self.body.is_empty() && units(&self.body) + cell.length + 3 > LIMIT_UNITS {
                self.flush(out, title)?;
            }
            if self.body.is_empty() {
                self.first.clone_from(&cell.at);
                if let Some((_, body)) = &self.context
                    && units(body) + cell.length < LIMIT_UNITS
                {
                    self.body.push_str(body);
                    self.body.push('\n');
                    self.repeated = true;
                }
            } else {
                self.body.push('\n');
            }
            self.body.push_str(&cell.text);
            self.last.clone_from(&cell.at);
            if units(&self.body) >= LIMIT_UNITS {
                self.flush(out, title)?;
            }
        }
        // Repeat the first short source row only in subsequent sections. Its
        // original cells and coordinates remain identifiable as context.
        if !self.decided && !cells.is_empty() {
            self.decided = true;
            if cells.iter().map(|c| c.length + 1).sum::<usize>() <= 350 {
                self.context = Some((
                    locator(&cells[0].at, &cells[cells.len() - 1].at),
                    cells
                        .iter()
                        .map(|c| c.text.as_str())
                        .collect::<Vec<_>>()
                        .join("\n"),
                ));
            }
        }
        Ok(())
    }
}
pub(super) fn visit(
    out: &mut Workbook,
    values: &mut Cells,
    title: &str,
    sheet: Node<'_, '_>,
) -> Result<()> {
    let mut group = Group::default();
    let mut previous = 0;
    for (i, row) in sheet
        .descendants()
        .filter(|n| n.has_tag_name((S, "row")))
        .enumerate()
    {
        let number = match row.attribute("r") {
            Some(s) => s.trim().parse::<usize>().map_err(|_| INVALID_ROW)?,
            None => previous + 1,
        };
        if i >= 200000 || number <= previous || number > 1_048_576 {
            return Err(INVALID_ROW);
        }
        previous = number;
        let cells = collect(row, number, values)?;
        group.add(out, title, &cells)?;
    }
    group.flush(out, title)
}
