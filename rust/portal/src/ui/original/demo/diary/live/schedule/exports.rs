//! File exports use the active calendar projection, never appointments or
//! output paths supplied by the page. Identity keys are relabelled on a copy.
use super::*;
use crate::{
    ical,
    ui::{Window, files, metrics},
};
use std::fmt::Write as _;

const HEADER: &str = r##"<!doctype html><html lang="fr"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Interventions GLPI Pilot</title><style>body{font:15px system-ui,sans-serif;max-width:1000px;margin:2rem auto;padding:0 1.5rem;color:#17283f}h1{font-size:26px}article{border:1px solid #d4dfeb;border-radius:12px;padding:1.2rem;margin:1rem 0;break-inside:avoid}h2{margin:0 0 .4rem;font-size:20px}p{line-height:1.5;margin:.4rem 0}.muted{color:#536578}.notes{white-space:pre-wrap}.tag{display:inline-block;background:#eaf1fb;border-radius:5px;padding:3px 8px;margin-right:5px}button{padding:.6rem 1rem}@media print{button{display:none}body{margin:0;max-width:none}article{box-shadow:none}}</style><body><button onclick="window.print()">Imprimer / PDF</button><h1>Interventions GLPI Pilot</h1>"##;
const FORMAT: &str = "Format d’export du planning inconnu.";
const LARGE: &str = "Calendrier trop volumineux. Réduisez la période.";

#[derive(Deserialize)]
struct Link<'a> {
    id: &'a str,
    title: &'a str,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct Visit<'a> {
    key: &'a str,
    title: &'a str,
    revision: u64,
    state: &'a str,
    start_local: &'a str,
    end_local: &'a str,
    #[serde(deserialize_with = "utc")]
    start_utc: Instant,
    #[serde(deserialize_with = "utc")]
    end_utc: Instant,
    all_day: bool,
    time_zone_id: &'a str,
    location: &'a str,
    address: &'a str,
    remote: bool,
    notes: &'a str,
    equipment: &'a str,
    contact: &'a str,
    reminder_minutes: Option<u32>,
    #[serde(borrow)]
    tickets: Vec<Link<'a>>,
    participant_keys: Vec<&'a str>,
    warnings: Vec<&'a str>,
}

fn utc<'de, D: serde::Deserializer<'de>>(input: D) -> Result<Instant, D::Error> {
    <&str>::deserialize(input)?
        .parse()
        .map_err(serde::de::Error::custom)
}

// WebUtility.HtmlEncode in the original printable sheet encodes Latin-1
// and supplementary code points as decimal references.
pub(in crate::ui::original) fn html(s: &str) -> String {
    let mut out = String::new();
    for c in s.chars() {
        match c {
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '&' => out.push_str("&amp;"),
            '"' => out.push_str("&quot;"),
            '\'' => out.push_str("&#39;"),
            '\u{a0}'..='\u{ff}' | '\u{10000}'.. => write!(out, "&#{};", c as u32).unwrap(),
            _ => out.push(c),
        }
    }
    out
}

impl Visit<'_> {
    fn place(&self) -> String {
        if self.remote {
            return "À distance".to_owned();
        }
        [self.location, self.address]
            .into_iter()
            .filter(|s| !s.is_empty())
            .collect::<Vec<_>>()
            .join(" · ")
    }
    fn tickets(&self, sheet: bool) -> String {
        self.tickets
            .iter()
            .map(|t| {
                if sheet || !t.title.is_empty() {
                    format!("{} — {}", t.id, t.title)
                } else {
                    t.id.to_owned()
                }
            })
            .collect::<Vec<_>>()
            .join(if sheet { " · " } else { ", " })
    }
    fn event(&self) -> Local<ical::Event> {
        let mut lines = Vec::new();
        if !self.participant_keys.is_empty() {
            lines.push(format!(
                "Participants : {}",
                self.participant_keys.join(", ")
            ))
        }
        if !self.tickets.is_empty() {
            lines.push(format!("Tickets : {}", self.tickets(false)))
        }
        if !self.notes.is_empty() {
            lines.push(self.notes.to_owned())
        }
        if !self.contact.is_empty() {
            lines.push(format!("Contact : {}", self.contact))
        }
        if !self.equipment.is_empty() {
            lines.push(format!("Matériel : {}", self.equipment))
        }
        lines.extend(self.warnings.iter().map(|s| s.to_string()));
        let date = |s: &str| {
            s.get(..10)
                .and_then(|v| v.parse::<NaiveDate>().ok())
                .ok_or(INVALID)
        };
        let dates = if self.all_day {
            Some((date(self.start_local)?, date(self.end_local)?))
        } else {
            None
        };
        Ok(ical::Event {
            key: self.key.into(),
            from: self.start_utc,
            to: self.end_utc,
            title: self.title.into(),
            place: self.place(),
            description: lines.join("\n"),
            cancelled: self.state == "cancelled",
            confirmed: self.state != "planned",
            dates,
            reminder: self.reminder_minutes,
            revision: self.revision,
        })
    }
    fn print(&self, out: &mut String) {
        let state = match self.state {
            "confirmed" => "Confirmée",
            "inProgress" => "En cours",
            "done" => "Terminée",
            "cancelled" => "Annulée",
            _ => "Planifiée",
        };
        write!(out,r#"<article><h2>{}</h2><p class="muted">{} → {} · {}</p><p><span class="tag">{}</span>{}</p>"#,
            html(self.title),html(&self.start_local.replace('T'," ")),html(&self.end_local.replace('T'," ")),html(self.time_zone_id),html(state),html(&self.place())).unwrap();
        if !self.participant_keys.is_empty() {
            write!(
                out,
                "<p><strong>Participants :</strong> {}</p>",
                html(&self.participant_keys.join(", "))
            )
            .unwrap();
        }
        if !self.tickets.is_empty() {
            write!(
                out,
                "<p><strong>Tickets :</strong> {}</p>",
                html(&self.tickets(true))
            )
            .unwrap();
        }
        for (label, value) in [
            ("Instructions", self.notes),
            ("Contact", self.contact),
            ("Matériel", self.equipment),
        ] {
            if !value.is_empty() {
                write!(
                    out,
                    r#"<p class="notes"><strong>{label} :</strong> {}</p>"#,
                    html(value)
                )
                .unwrap()
            }
        }
        if !self.warnings.is_empty() {
            write!(
                out,
                r#"<p class="notes">{}</p>"#,
                html(&self.warnings.join("\n"))
            )
            .unwrap()
        }
        out.push_str("</article>");
    }
}

struct Document {
    ext: &'static str,
    filter: &'static str,
    count: usize,
    name: String,
    bytes: Vec<u8>,
}

fn prepare(view: &Value, a: &Value, now: Instant) -> Local<Document> {
    let (ext, filter) = match param(a, "format", 10, "ics")? {
        "html" => ("html", "Fiche imprimable HTML\0*.html\0"),
        "ics" => ("ics", "Calendrier iCalendar\0*.ics\0"),
        _ => return Err(FORMAT),
    };
    let from = view["from"].as_str().ok_or(INVALID)?;
    from.parse::<NaiveDate>().map_err(|_| INVALID)?;
    let labels = view["resources"]
        .as_array()
        .ok_or(INVALID)?
        .iter()
        .map(|r| {
            Ok((
                r["key"].as_str().ok_or(INVALID)?,
                r["label"].as_str().ok_or(INVALID)?,
            ))
        })
        .collect::<Local<BTreeMap<_, _>>>()?;
    let mut unique = BTreeSet::new();
    let mut visits = Vec::new();
    let rows = view["occurrences"].as_array().ok_or(INVALID)?;
    for v in rows {
        let mut visit = Visit::deserialize(v).map_err(|_| INVALID)?;
        if visit.key.is_empty() || visit.start_utc >= visit.end_utc {
            return Err(INVALID);
        }
        if !unique.insert(visit.key) {
            continue;
        }
        for key in &mut visit.participant_keys {
            if let Some(label) = labels.get(key) {
                *key = label
            }
        }
        visits.push(visit);
    }
    let bytes = if ext == "html" {
        visits.sort_by_key(|v| v.start_utc);
        let mut out = HEADER.to_owned();
        for v in visits {
            v.print(&mut out);
            if out.len() > 15 * 1024 * 1024 {
                return Err(LARGE);
            }
        }
        out.push_str("</body></html>");
        out.into_bytes()
    } else {
        visits.sort_by(|x, y| {
            x.start_utc
                .cmp(&y.start_utc)
                .then_with(|| x.key.encode_utf16().cmp(y.key.encode_utf16()))
        });
        ical::interventions(visits.iter().map(Visit::event).collect::<Local<_>>()?, now)?
    };
    Ok(Document {
        ext,
        filter,
        count: rows.len(),
        name: format!("GLPI-Pilot-interventions-{from}.{ext}"),
        bytes,
    })
}

impl Host {
    pub(in crate::ui::original) fn export_agenda(
        &mut self,
        win: &Window,
        web: &Original,
        a: &Value,
    ) -> Local<Value> {
        let epoch = policy::generation();
        let profile = self.profile;
        let stamp = Instant::from(std::time::SystemTime::now());
        let build = |host: &mut Self| prepare(&host.read_agenda(web, "calendar.get", a)?, a, stamp);
        let document = build(self)?;
        if self.check {
            return Ok(
                json!({"cancelled":true,"preparedBytes":document.bytes.len(),"count":document.count}),
            );
        }
        let path = match files::dialog(win, Some(document.ext), &document.name, document.filter) {
            Ok(p) => p,
            Err("Choix annulé.") => return Ok(json!({"cancelled":true})),
            Err(e) => return Err(e),
        };
        let file = path.to_str().ok_or(team::IO)?;
        let target = metrics::file_path(file, document.ext)?;
        if !win.confirm(&format!("Créer un nouveau fichier en clair avec {} intervention(s), les notes, les contacts et les tickets visibles ?\n{file}",document.count)){
            return Ok(json!({"cancelled":true}))
        }
        let valid = || {
            if policy::blocked()
                || policy::generation() != epoch
                || policy::profile() != profile
                || web.local_source().is_none()
            {
                return Err(PROFILE);
            }
            Ok(())
        };
        valid()?;
        // Never replace an existing database or sidecar. The host writes a
        // new sibling and publishes it only after the final identity check.
        let current = build(self)?;
        if current.bytes != document.bytes
            || current.name != document.name
            || current.count != document.count
        {
            return Err(CHANGED);
        }
        team::write_checked(target, &document.bytes, false, valid)?;
        Ok(json!({"cancelled":false,"path":file,"count":document.count}))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn examples() -> Value {
        serde_json::from_str(
            include_str!("../../../../../../../../parity/agendaexports-session.json")
                .trim_start_matches('\u{feff}'),
        )
        .unwrap()
    }
    fn view(rows: &Value) -> Value {
        json!({"resources":[],"occurrences":rows,"from":"2031-05-01"})
    }
    #[test]
    fn original_html_and_ics_match_640_bytes_including_folding_duplicates_cancellations_and_empty()
    {
        let fixture = examples();
        let now = fixture["stamp"].as_str().unwrap().parse().unwrap();
        let examples = fixture["examples"].as_array().unwrap();
        assert_eq!(examples.len(), 3);
        for case in examples {
            let agenda = view(&case["occurrences"]);
            for format in ["ics", "html"] {
                let got = prepare(&agenda, &json!({"format":format}), now).unwrap();
                assert_eq!(
                    got.name,
                    format!("GLPI-Pilot-interventions-2031-05-01.{format}")
                );
                let text = String::from_utf8(got.bytes).unwrap();
                assert_eq!(text, case[format].as_str().unwrap());
                assert!(!text.contains("example.invalid"));
                if format == "ics" {
                    assert!(text.split("\r\n").all(|line| line.len() <= 75))
                }
            }
        }
    }

    #[test]
    fn original_export_only_relabels_the_copy_and_never_uses_arguments_for_content() {
        let fixture = examples();
        let now = fixture["stamp"].as_str().unwrap().parse().unwrap();
        let mut agenda = view(&fixture["examples"][1]["occurrences"]);
        agenda["resources"] = json!([{"label":"<Bureau>","key":"Équipe A"}]);
        let before = agenda.clone();
        let args = json!({"format":"html","occurrences":[{"title":"FAUX"}],"path":"IGNORER"});
        let page = String::from_utf8(prepare(&agenda, &args, now).unwrap().bytes).unwrap();
        assert!(page.contains("&lt;Bureau&gt;, Technicien B"));
        assert!(!page.contains("FAUX") && !page.contains("IGNORER") && !page.contains("<Visite>"));
        assert_eq!(before, agenda);
        assert_eq!(
            prepare(&agenda, &json!({"format":"csv"}), now).err(),
            Some(FORMAT)
        );
        agenda["occurrences"][0]["endUtc"] = Value::Null;
        assert_eq!(prepare(&agenda, &json!({}), now).err(), Some(INVALID));
    }
}
