//! Visible ticket sections, retaining the original GLPI coordinates. No
//! assumption about missing tabs or the confidentiality of a different view.
use crate::history::parse_date;
use chrono::NaiveDate;
use unicode_normalization::{UnicodeNormalization, char::is_combining_mark};

#[derive(Debug)]
pub struct Section {
    pub name: String,
    pub kind: String,
    pub headers: Vec<String>,
    pub rows: Vec<Vec<String>>,
}
pub struct Hit<'a> {
    pub section: usize,
    pub row: usize,
    pub data: &'a Section,
}
impl Hit<'_> {
    pub fn text(&self) -> String {
        let row = &self.data.rows[self.row];
        self.data
            .headers
            .iter()
            .enumerate()
            .map(|(index, header)| {
                format!("{header} : {}", row.get(index).map_or("", String::as_str))
            })
            .collect::<Vec<_>>()
            .join("\n")
    }
}
fn fold(s: &str) -> String {
    s.nfd()
        .filter(|c| !is_combining_mark(*c))
        .flat_map(char::to_lowercase)
        .collect()
}
pub fn contains(text: &str, query: &str) -> bool {
    fold(text).contains(&fold(query))
}
pub fn search<'a>(sections: &'a [Section], query: &str, limit: usize) -> Vec<Hit<'a>> {
    let mut hits = vec![];
    let term = fold(query.trim());
    if term.is_empty() {
        return hits;
    }
    for (section, data) in sections.iter().enumerate() {
        let all = fold(&data.name).contains(&term);
        for (row, columns) in data.rows.iter().enumerate() {
            if all || columns.iter().any(|text| fold(text).contains(&term)) {
                hits.push(Hit { section, row, data });
                if hits.len() >= limit.clamp(1, 10000) {
                    return hits;
                }
            }
        }
    }
    hits
}
#[derive(Default)]
pub struct Filter<'a> {
    pub kind: &'a str,
    pub author: &'a str,
    pub from: Option<NaiveDate>,
    pub to: Option<NaiveDate>,
}
#[derive(Default)]
pub struct Selection<'a> {
    pub rows: Vec<&'a [String]>,
    pub unreadable: usize,
    pub total: usize,
}
fn timeline(sections: &[Section]) -> impl Iterator<Item = &[String]> {
    sections
        .iter()
        .filter(|s| s.kind == "timeline")
        .flat_map(|s| s.rows.iter().map(Vec::as_slice))
}
pub fn select<'a>(sections: &'a [Section], filter: Filter<'_>) -> Selection<'a> {
    let mut selection = Selection::default();
    let author = fold(filter.author);
    let kind = filter.kind.to_lowercase();
    for row in timeline(sections) {
        selection.total += 1;
        if !kind.is_empty() && row.first().is_none_or(|v| v.to_lowercase() != kind)
            || !author.is_empty() && row.get(2).is_none_or(|v| !fold(v).contains(&author))
        {
            continue;
        }
        if filter.from.is_some() || filter.to.is_some() {
            let Some(date) = row.get(1).and_then(|v| parse_date(v)).map(|d| d.date()) else {
                selection.unreadable += 1;
                continue;
            };
            if filter.from.is_some_and(|from| date < from) || filter.to.is_some_and(|to| date > to)
            {
                continue;
            }
        }
        selection.rows.push(row)
    }
    selection
}
pub fn summary(sections: &[Section]) -> Vec<Vec<String>> {
    let mut report = vec![vec![format!(
        "{} section(s) visible(s). Les onglets non lus peuvent contenir d’autres informations.",
        sections.len()
    )]];
    let mut counts = Vec::<(&str, usize)>::new();
    for row in timeline(sections) {
        let key = row.first().map_or("Type absent", String::as_str);
        if let Some((_, count)) = counts.iter_mut().find(|(k, _)| *k == key) {
            *count += 1
        } else {
            counts.push((key, 1))
        }
    }
    for (key, n) in counts {
        report.push(vec![format!("{key} · entrées lues"), n.to_string()]);
    }
    for kind in ["Suivi", "Tâche", "Solution", "Validation"] {
        // Reverse first so equal timestamps keep the first visible entry.
        let mut dated = timeline(sections)
            .filter(|r| r.len() > 3 && fold(&r[0]).contains(&fold(kind)))
            .filter_map(|row| Some((parse_date(&row[1])?, row)))
            .collect::<Vec<_>>();
        dated.reverse();
        if let Some((_, row)) = dated.into_iter().max_by_key(|(date, _)| *date) {
            report.push(vec![
                format!("{kind} · dernière entrée datée lue"),
                format!("{} · {}\n{}", row[1], row[2], row[3]),
            ]);
        }
    }
    for row in sections
        .iter()
        .filter(|s| s.kind == "fields")
        .flat_map(|s| &s.rows)
        .filter(|row| {
            row.len() >= 2
                && ["attente", "validation", "echeance"]
                    .iter()
                    .any(|word| fold(&row[0]).contains(word))
        })
        .take(20)
    {
        report.push(vec![format!("{} · champ lu", row[0]), row[1].clone()]);
    }
    report
}

#[cfg(test)]
mod tests {
    use super::*;
    fn row<const N: usize>(values: [&str; N]) -> Vec<String> {
        values.map(String::from).to_vec()
    }
    fn fixture() -> Vec<Section> {
        vec![
            Section {
                name: "Description".into(),
                kind: "fields".into(),
                headers: row(["Champ", "Valeur"]),
                rows: vec![row(["Description", "Panne réseau"])],
            },
            Section {
                name: "Traitement".into(),
                kind: "timeline".into(),
                headers: row(["Type", "Date", "Auteur", "Contenu", "Informations"]),
                rows: vec![
                    row(["Suivi", "20/10/2026 09:00", "Alice", "Premier contrôle", ""]),
                    row([
                        "Tâche",
                        "21/10/2026 08:00",
                        "Bob",
                        "Réparer réseau",
                        "Planification non fournie",
                    ]),
                    row(["Suivi", "illisible", "Alice", "Sans date exploitable", ""]),
                ],
            },
        ]
    }
    #[test]
    fn search_keeps_glpi_coordinates() {
        let sections = fixture();
        let hits = search(&sections, "reseau", 2000);
        assert_eq!(hits.len(), 2);
        assert_eq!((hits[1].section, hits[1].row), (1, 1));
        assert!(hits[1].text().contains("Contenu : Réparer réseau"));
        assert!(search(&sections, " ", 10).is_empty());
        assert_eq!(search(&sections, "e", 1).len(), 1);
        assert_eq!(search(&sections, "traitement", 100).len(), 3);
    }
    #[test]
    fn dates_inclusive_and_unreadable_reported() {
        let sections = fixture();
        let day = NaiveDate::from_ymd_opt(2026, 10, 20);
        let found = select(
            &sections,
            Filter {
                kind: "Suivi",
                author: "alice",
                from: day,
                to: day,
            },
        );
        assert_eq!((found.total, found.unreadable, found.rows.len()), (3, 1, 1));
        assert_eq!(found.rows[0][3], "Premier contrôle");
        assert_eq!(
            select(
                &sections,
                Filter {
                    kind: "Suivi",
                    ..Default::default()
                }
            )
            .rows
            .len(),
            2
        );
    }
    #[test]
    fn last_dated_event_is_never_an_inferred_deadline() {
        let mut sections = fixture();
        sections[1].rows.insert(
            0,
            row(["Suivi", "2026-10-22 12:30", "Alice", "Contrôle terminé", ""]),
        );
        let result = summary(&sections);
        assert!(
            result
                .iter()
                .any(|r| r[0].starts_with("Suivi · dernière") && r[1].contains("Contrôle terminé"))
        );
        assert!(!result.iter().any(|r| r[0].contains("échéance")));
    }
}
