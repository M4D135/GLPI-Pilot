//! The native matrix widgets and their detail pages share one scope and the
//! original source indices. Only the group and type matrices use active stock.
use super::indicateurs::STATUS;
use super::participation::{argument, clip, is_missing, members, number, row_page, upper};
use super::*;
use glpi_pilot::copies::lists::mapping::norm;
use std::cmp::Ordering;

#[cfg(test)]
mod session;

const ABSENT: &str = "Matrice absente.";
const UNAVAILABLE: &str = "Les colonnes ou les valeurs nécessaires à ce widget ne sont pas disponibles dans ce périmètre.";
const GROUP_NOTE: &str = concat!(
    "Actifs reconnus. Chaque ticket compte une fois dans chacun de ses groupes distincts ; ",
    "le total des participations peut dépasser le stock de tickets. Les cellules sans groupe forment ",
    "la ligne Sans groupe. Le nombre déclaré de groupes dans la source n’intervient pas."
);

#[derive(Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
enum Kind {
    Category,
    Group,
    TicketType,
}
impl Kind {
    fn parse(k: &str) -> Local<Self> {
        match k {
            "category-status" => Ok(Self::Category),
            "group-status" => Ok(Self::Group),
            "type-status" => Ok(Self::TicketType),
            _ => Err(ABSENT),
        }
    }
    fn column(self) -> usize {
        match self {
            Self::Category => 8,
            Self::Group => 14,
            Self::TicketType => 13,
        }
    }
    fn title(self) -> &'static str {
        match self {
            Self::Category => "Catégories × statuts",
            Self::Group => "Groupes × statuts · actifs",
            Self::TicketType => "Types × statuts · actifs",
        }
    }
    fn explanation(self) -> &'static str {
        match self {
            Self::Group => GROUP_NOTE,
            Self::Category => "Lignes du périmètre. Les valeurs non reconnues restent visibles.",
            Self::TicketType => "Actifs reconnus. Les valeurs non reconnues restent visibles.",
        }
    }
    fn available(self, d: &Source<'_>, rows: &[usize]) -> bool {
        d.mapped[2].is_some()
            && d.mapped[self.column()].is_some()
            && (self == Self::Category
                || rows.is_empty()
                || rows
                    .iter()
                    .any(|&i| crate::signals::status(d.cell(i, 2)) != 0))
    }
    fn labels(self, d: &Source<'_>, i: usize, status: u8) -> Vec<String> {
        if self != Self::Category && !(1..=4).contains(&status) {
            return Vec::new();
        }
        let raw = d.cell(i, self.column()).trim();
        match self {
            Self::Group => {
                let mut groups = members(d, i, 14);
                if groups.is_empty() {
                    groups.push("Sans groupe".into())
                }
                groups
            }
            Self::Category => vec![
                if is_missing(raw) {
                    "Non renseigné"
                } else {
                    raw
                }
                .to_owned(),
            ],
            Self::TicketType => vec![
                match norm(raw).as_str() {
                    "1" | "incident" => "Incident",
                    "2" | "demande" | "request" => "Demande",
                    "" => "Non renseigné",
                    _ => raw,
                }
                .to_owned(),
            ],
        }
    }
}

struct Clause {
    exclude: bool,
    labels: BTreeSet<String>,
}

pub(super) struct Selection(BTreeMap<Kind, Vec<Clause>>);

// Up to 2048 group selections are allowed. Normalize each selected label once,
// and split a row only once per matrix even if several filters refer to it.
pub(super) fn check_filters(d: &Source<'_>, rows: &[usize], spec: &Value) -> Local<Selection> {
    let mut groups = BTreeMap::<Kind, Vec<Clause>>::new();
    for f in list(spec)?.iter().filter(|f| f["kind"] == "matrix-row") {
        let kind = Kind::parse(key(&f["sourceKey"])?)?;
        if !groups.contains_key(&kind) && !kind.available(d, rows) {
            return Err(match kind {
                Kind::Group => "Tableau croisé du filtre indisponible : group-status",
                Kind::TicketType => "Tableau croisé du filtre indisponible : type-status",
                Kind::Category => "Tableau croisé du filtre indisponible : category-status",
            });
        }
        let values = list(&f["values"])?;
        let selected = if values.is_empty() {
            std::slice::from_ref(&f["value"])
        } else {
            values
        };
        let labels = selected
            .iter()
            .map(|v| text(v, 2000).map(upper))
            .collect::<Local<BTreeSet<_>>>()?;
        groups.entry(kind).or_default().push(Clause {
            exclude: f["exclude"] == true,
            labels,
        });
    }
    Ok(Selection(groups))
}

impl Selection {
    pub(super) fn accepts(&self, d: &Source<'_>, i: usize) -> bool {
        if self.0.is_empty() {
            return true;
        }
        let status = crate::signals::status(d.cell(i, 2));
        self.0.iter().all(|(kind, clauses)| {
            let names = kind
                .labels(d, i, status)
                .iter()
                .map(|s| upper(s))
                .collect::<Vec<_>>();
            // Exclude is applied exactly once, including to rows outside the
            // stock. Distinct groups on one row can satisfy different clauses.
            clauses.iter().all(|clause| {
                names.iter().any(|name| clause.labels.contains(name)) != clause.exclude
            })
        })
    }
}

pub(super) fn reason(d: &Source<'_>, w: &Value, content: &Value) -> String {
    if content["available"] == true {
        return String::new();
    }
    if w["sourceKey"] != "group-status" {
        return UNAVAILABLE.into();
    }
    let bindings = d
        .mapping
        .map(|m| m.bindings(&d.table.headers))
        .unwrap_or_default();
    let mut missing = Vec::new();
    for (role, k) in [("status", 2), ("group", 14)] {
        if d.mapped[k].is_some() {
            continue;
        }
        let Some(binding) = bindings.iter().find(|b| b.key == role) else {
            missing.push("Correspondance absente".to_owned());
            continue;
        };
        let message = match binding.state {
            "ambiguous" => "plusieurs colonnes possibles".into(),
            "missing-override" => format!(
                "colonne configurée « {} » absente",
                clip(&binding.header, 250)
            ),
            _ => "colonne absente du relevé".into(),
        };
        missing.push(format!("{} : {message}", binding.label));
    }
    if missing.is_empty() {
        "La colonne Statut est présente, mais aucune valeur reconnue ne permet de déterminer le stock actif.".into()
    } else {
        format!("{}.", missing.join(" ; "))
    }
}

struct Row {
    label: String,
    total: usize,
    indices: [Vec<usize>; 7],
}

struct Matrix {
    kind: Kind,
    available: bool,
    rows: Vec<Row>,
    // Coordinates in display order. Empty active cells are included even if
    // the row has only one known status, as required by the original chart.
    cells: Vec<(usize, usize)>,
}

impl Matrix {
    fn build(d: &Source<'_>, indices: &[usize], kind: Kind) -> Local<Self> {
        if indices.iter().any(|&i| i >= d.table.rows().len()) {
            return Err("Ligne devenue indisponible.");
        }
        let available = kind.available(d, indices);
        let mut rows = Vec::<Row>::new();
        let mut by_name = BTreeMap::new();
        if available {
            for &i in indices {
                let status = crate::signals::status(d.cell(i, 2));
                for label in kind.labels(d, i, status) {
                    let identity = if kind == Kind::Group {
                        upper(&label)
                    } else {
                        label.clone()
                    };
                    let &mut index = by_name.entry(identity).or_insert_with(|| {
                        rows.push(Row {
                            label,
                            total: 0,
                            indices: Default::default(),
                        });
                        rows.len() - 1
                    });
                    let row = &mut rows[index];
                    row.total += 1;
                    row.indices[usize::from(status)].push(i);
                }
            }
        }
        let mut cells = Vec::new();
        if kind == Kind::Category {
            for (i, row) in rows.iter().enumerate() {
                for (s, members) in row.indices.iter().enumerate() {
                    if !members.is_empty() {
                        cells.push((i, s))
                    }
                }
            }
            cells.sort_by(|&(i, a), &(j, b)| {
                rows[j].indices[b]
                    .len()
                    .cmp(&rows[i].indices[a].len())
                    .then_with(|| localized(&rows[i].label, &rows[j].label))
                    .then_with(|| localized(STATUS[a], STATUS[b]))
            });
        } else {
            rows.sort_by_cached_key(|row| (std::cmp::Reverse(row.total), upper(&row.label)));
            for i in 0..rows.len() {
                cells.extend((1..=4).map(|s| (i, s)))
            }
        }
        Ok(Self {
            kind,
            available,
            rows,
            cells,
        })
    }

    fn cells(&self, offset: usize, limit: usize) -> Vec<Value> {
        self.cells.iter().skip(offset).take(limit).map(|&(i,status)|{
            let row=&self.rows[i];
            let count=row.indices[status].len();
            json!({"rowLabel":row.label,"columnLabel":STATUS[status],"value":count,"count":count})
        }).collect()
    }
    fn summary(&self, key: &str) -> Value {
        let mut seen = BTreeSet::new();
        let mut totals = Vec::new();
        for &(i, _) in self.cells.iter().take(400) {
            if seen.insert(i) {
                let row = &self.rows[i];
                totals.push(json!({"label":row.label,"value":row.total}));
            }
        }
        let maximum = self.rows.iter().map(|r| r.total).max().unwrap_or_default();
        let unit = if self.kind == Kind::Group {
            "participations"
        } else {
            "occurrences"
        };
        json!({"key":key,"title":self.kind.title(),"available":self.available,"unit":unit,
            "cells":self.cells(0,400),"total":self.cells.len(),"rowTotals":totals,
            "maximumRowTotal":maximum,"explanation":self.kind.explanation()})
    }
}

// Categories use the user's Windows collation, unlike the ordinal comparison
// used for stock rows. Keep distinct spellings even for case-only ties.
fn localized(a: &str, b: &str) -> Ordering {
    if a == b {
        return Ordering::Equal;
    }
    super::super::vues::by_text(a, b).then_with(|| b.cmp(a))
}

pub(super) fn content(d: &Source<'_>, rows: &[usize], key: &str) -> Local<Value> {
    let Ok(kind) = Kind::parse(key) else {
        return Ok(Value::Null);
    };
    Ok(Matrix::build(d, rows, kind)?.summary(key))
}

pub(super) fn details(d: &Source<'_>, run: &Run, op: &str, a: &Value) -> Local<Value> {
    let id = argument(a, "widgetId", 96, "Champ texte invalide : widgetId")?;
    let rows = if id.is_empty() {
        run.rows.as_slice()
    } else {
        run.scope(a).map_err(|_| "Widget introuvable.")?
    };
    let k = argument(a, "key", 200, "Champ texte invalide : key")?;
    match op {
        "dashboard.data" => {
            let offset = number(a, "offset", 0, 1_000_000)?;
            let limit = number(a, "limit", 100, 500)?;
            let matrix = Matrix::build(d, rows, Kind::parse(k)?)?;
            Ok(
                json!({"total":matrix.cells.len(),"offset":offset,"limit":limit,"rows":matrix.cells(offset,limit)}),
            )
        }
        "dashboard.copyIds" => {
            // 6.4 only supports the stock drill-down types for this command.
            // Never prepare a clipboard payload for a matrix cell.
            if d.mapped[0].is_none() {
                return Err("La colonne des identifiants est absente ou ambiguë.");
            }
            argument(a, "part", 40, "Champ texte invalide : part")?;
            Err("Type de détail inconnu.")
        }
        "dashboard.rows" => {
            let label = argument(a, "label", 1000, "Champ texte invalide : label")?;
            let matrix = Matrix::build(d, rows, Kind::parse(k)?)?;
            let mut selected = Vec::new();
            if let Some(row) = matrix.rows.iter().find(|row| row.label == label) {
                let col = argument(a, "columnLabel", 1000, "Champ texte invalide : columnLabel")?;
                if let Some(status) = STATUS.iter().position(|&s| s == col) {
                    selected.clone_from(&row.indices[status]);
                    selected.sort_unstable();
                    selected.dedup();
                }
            }
            row_page(d, run, a, selected)
        }
        _ => Err(BAD),
    }
}
