//! Explicit metric selection on the current, verified collection.
//! Keep the standalone 6.3.1 HTML styles and the ordered, wide CSV table.
use super::{Board, Book, INVALID, Model, Plan, Result, find, revision};
use std::collections::BTreeSet;
use std::fmt::Write;

const EMPTY: &str = "Choisissez au moins un bloc du tableau actif pour le rapport.";
const MISSING: &str = "La sélection contient un bloc absent, masqué ou répété. Reprenez la sélection sur le tableau actif.";
const UNAVAILABLE: &str = "Indicateur indisponible sur ce relevé.";
const SCOPE: &str = "Relevé complet";
const UNFILTERED: &str = "Aucun";
const CSS: &str = include_str!("rapport.css");
#[derive(Debug)]
struct Section {
    id: String,
    title: String,
    metric: Option<String>,
    unit: String,
    notes: Vec<String>,
}
struct Report {
    title: String,
    context: Vec<(String, String)>,
    blocks: Vec<Section>,
}
fn encode(v: &str) -> String {
    let mut out = String::new();
    for c in v.chars() {
        match c {
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '&' => out.push_str("&amp;"),
            '"' => out.push_str("&quot;"),
            '\'' => out.push_str("&#39;"),
            '\u{a0}'..='\u{ff}' | '\u{10000}'.. => {
                let _ = write!(out, "&#{};", u32::from(c));
            }
            _ => out.push(c),
        }
    }
    out
}
impl Report {
    fn rows(&self) -> Vec<[String; 8]> {
        let mut rows = vec![
            [
                "Ordre",
                "Bloc",
                "Périmètre",
                "Filtres",
                "Tableau",
                "Type",
                "Colonne 1",
                "Colonne 2",
            ]
            .map(str::to_owned),
        ];
        for (k, v) in &self.context {
            rows.push(
                [
                    "0",
                    "Contexte du rapport",
                    "",
                    "",
                    "Provenance",
                    "Contexte",
                    k.as_str(),
                    v.as_str(),
                ]
                .map(str::to_owned),
            );
        }
        for (i, s) in self.blocks.iter().enumerate() {
            let order = (i + 1).to_string();
            let mut add = |kind: &str, value: &str, unit: &str| {
                rows.push(
                    [
                        order.as_str(),
                        s.title.as_str(),
                        SCOPE,
                        UNFILTERED,
                        "",
                        kind,
                        value,
                        unit,
                    ]
                    .map(str::to_owned),
                )
            };
            add("Bloc", &s.title, "");
            if let Some(value) = &s.metric {
                add("Indicateur", value, &s.unit)
            }
            for note in &s.notes {
                add("Note", note, "")
            }
        }
        rows
    }
    fn csv(&self) -> Result<Vec<u8>> {
        let mut out = String::from("\u{feff}");
        for row in self.rows() {
            crate::history::csv_row(&mut out, &row.each_ref().map(String::as_str))?;
        }
        Ok(out.into_bytes())
    }
    fn html(&self) -> Vec<u8> {
        let mut out = String::new();
        let mut line = |s: &str| {
            out.push_str(s);
            out.push_str("\r\n");
        };
        let title = encode(&self.title);
        line(&format!(
            r#"<!doctype html><html lang="fr"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action 'none'"><title>{title}</title><style>{}</style></head><body><main><h1>{title}</h1><p class="muted">Sélection de réunion · GLPI Pilot · aucun contenu des blocs non sélectionnés n’est ajouté.</p><section class="context"><h2>Source, périmètre et fraîcheur</h2><table><tbody>"#,
            CSS.trim_end()
        ));
        for (k, v) in &self.context {
            line(&format!(
                "<tr><th>{}</th><td>{}</td></tr>",
                encode(k),
                encode(v)
            ))
        }
        line("</tbody></table></section>");
        for s in &self.blocks {
            line(&format!(
                r#"<section class="report-section" data-widget-id="{}"><h2>{}</h2><p class="scope">Périmètre : {}<br>Filtres : {UNFILTERED}</p>"#,
                encode(&s.id),
                encode(&s.title),
                encode(SCOPE)
            ));
            if let Some(value) = &s.metric {
                line(&format!(
                    r#"<p class="metric">{} <small>{}</small></p>"#,
                    encode(value),
                    encode(&s.unit)
                ))
            }
            for note in &s.notes {
                line(&format!("<p>{}</p>", encode(note)))
            }
            line("</section>");
        }
        line(
            r#"<p class="muted">Fin du rapport · données figées à l’export · document autonome hors ligne, sans script ni ressource distante.</p></main></body></html>"#,
        );
        out.into_bytes()
    }
}
fn selected<'a>(board: &'a Board, input: &[&str]) -> Result<Vec<&'a crate::boards::Widget>> {
    if input.is_empty() || input.len() > 120 {
        return Err(EMPTY);
    }
    let mut ids = BTreeSet::new();
    input
        .iter()
        .map(|&id| {
            if id.is_empty() || id.encode_utf16().count() > 96 || !ids.insert(id) {
                return Err(MISSING);
            }
            board.widgets.iter().find(|w| w.id == id).ok_or(MISSING)
        })
        .collect()
}
impl Model<'_> {
    pub(super) fn report(&self, b: &Book, op: usize, input: &str) -> Result<Plan> {
        let mut fields = input.split(';').map(str::trim);
        revision(fields.next().ok_or(INVALID)?, b)?;
        let ids = fields.take(121).collect::<Vec<_>>();
        let layout = &b.journal.current;
        let board = layout
            .boards
            .iter()
            .find(|board| board.id == layout.active_board_id)
            .ok_or(MISSING)?;
        let mut blocks = Vec::new();
        for w in selected(board, &ids)? {
            let mut section = Section {
                id: w.id.clone(),
                title: w.title.clone(),
                metric: None,
                unit: "tickets".into(),
                notes: vec![],
            };
            if let Some(id) = w.source_key.strip_prefix("query:") {
                if let Ok(query) = find(b, id)
                    && let Ok(answer) = query.evaluate(self.sample, self.run.entries())
                {
                    if query.aggregate == "percent" {
                        section.unit = "%".into();
                        section.metric = answer.value.map(|x| format!("{x:.2}").replace('.', ","));
                    } else {
                        section.metric = Some(answer.rows.len().to_string())
                    }
                    section.notes.push(format!(
                        "Requête {} · {} tickets dans la base de calcul.",
                        query.name, answer.base
                    ));
                }
            } else if let Ok(rows) = self.sample.cohort(&w.source_key) {
                section.metric = Some(rows.len().to_string());
            }
            if section.metric.as_deref() == Some("1") && section.unit == "tickets" {
                section.unit = "ticket".into()
            }
            if section.metric.is_none() {
                section.notes.push(UNAVAILABLE.into());
                section.unit.clear();
            }
            blocks.push(section);
        }
        let report = Report {
            title: board.name.clone(),
            context: vec![
                ("Relevé".into(), self.day.into()),
                ("Tableau".into(), board.name.clone()),
                ("Tickets".into(), self.run.entries().len().to_string()),
                ("Révision du tableau".into(), b.revision.to_string()),
            ],
            blocks,
        };
        let mut output = format!(
            "{} · {} indicateurs · {} tickets\n",
            report.title,
            report.blocks.len(),
            self.run.entries().len()
        );
        for (i, block) in report.blocks.iter().enumerate() {
            let _ = writeln!(
                output,
                "{}. {} • {} {}",
                i + 1,
                block.title,
                block.metric.as_deref().unwrap_or("Indisponible"),
                block.unit
            );
            for note in &block.notes {
                let _ = writeln!(output, "   {note}");
            }
        }
        let export = match op {
            125 => None,
            126 => Some((String::new(), report.html())),
            127 => Some((String::new(), report.csv()?)),
            _ => return Err(INVALID),
        };
        Ok(Plan {
            output: output.replace('\n', "\r\n"),
            export,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use base64::{Engine as _, engine::general_purpose::STANDARD};
    use serde_json::{Value, json};
    #[test]
    fn report_model_selection_and_guards() {
        let mut run = crate::harvest::Run::default();
        let columns = ["ID", "Titre", "Statut", "Lieu"].map(String::from);
        let rows = [vec![
            "42".into(),
            "Texte de ticket privé".into(),
            "Nouveau".into(),
            "Nord".into(),
        ]];
        run.page(&columns, &rows, Some(1), false).unwrap();
        run.detail(42, &[], false).unwrap();
        run.page(&columns, &rows, Some(1), false).unwrap();
        let sample = run.sample(1, true).unwrap();
        let model = Model {
            run: &run,
            sample: &sample,
            day: "2024-03-01",
        };
        let mut b = Book::new("source");
        let board = b.journal.current.active().unwrap();
        board.add("x".into(), "active", "Actifs");
        board.add("y".into(), "resolved", "Résolus");
        board.add("z".into(), "total", "Omis");
        let args = format!("{};y;x", b.revision);
        let report = model.report(&b, 125, &args).unwrap();
        assert!(report.export.is_none());
        assert!(
            report.output.contains("1. Résolus • 0 tickets")
                && report.output.contains("2. Actifs • 1 ticket")
        );
        for ext in [126, 127] {
            let file = model.report(&b, ext, &args).unwrap().export.unwrap().1;
            let data = String::from_utf8(file).unwrap();
            assert!(!data.contains("Texte de ticket") && !data.contains("Omis"));
            let first = if ext == 126 {
                encode("Résolus")
            } else {
                "Résolus".into()
            };
            assert!(data.find(&first).unwrap() < data.find("Actifs").unwrap());
        }
        for bad in ["x;x", "missing", "x;;y", ""] {
            assert!(
                model
                    .report(&b, 125, &format!("{};{bad}", b.revision))
                    .is_err()
            )
        }
        b.revision += 1;
        assert!(model.report(&b, 126, &args).is_err());
    }
    #[test]
    fn report_selection_html_csv_bytes_match_reference() {
        let it: Value =
            serde_json::from_str(include_str!("../../../../parity/reports.json")).unwrap();
        let report = Report {
            title: "Pilotage & actions".into(),
            context: vec![
                ("Relevé".into(), "2024-03-01".into()),
                ("Tableau".into(), "Pilotage & actions".into()),
            ],
            blocks: vec![
                Section {
                    id: "w-2".into(),
                    title: "Réseau <VPN> & équipe".into(),
                    metric: Some("3".into()),
                    unit: "tickets".into(),
                    notes: vec![],
                },
                Section {
                    id: "w-1".into(),
                    title: " \u{200b}=2+2".into(),
                    metric: None,
                    unit: String::new(),
                    notes: vec!["Indisponible <test>\n\"détail\" · l’essai 🐈".into()],
                },
            ],
        };
        let rows = report.rows();
        assert_eq!(json!(rows[0]), it["headers"]);
        for (i, row) in rows.iter().skip(1).enumerate() {
            let v = &it["rows"][i];
            assert_eq!(json!(row[..v.as_array().unwrap().len()]), *v);
        }
        for (kind, out) in [("html", report.html()), ("csv", report.csv().unwrap())] {
            let expected = STANDARD.decode(it[kind].as_str().unwrap()).unwrap();
            let at = expected.iter().zip(out.iter()).position(|(a, b)| a != b);
            if let Some(i) = at {
                panic!(
                    "{kind} @{i} expected {:?} got {:?}",
                    String::from_utf8_lossy(&expected[i..expected.len().min(i + 55)]),
                    String::from_utf8_lossy(&out[i..out.len().min(i + 55)])
                )
            }
            assert_eq!(out.len(), expected.len());
        }
    }
}
