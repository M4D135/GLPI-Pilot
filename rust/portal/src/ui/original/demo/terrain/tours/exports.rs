//! Offline exports of the visible simulation only. No path is accepted from a page.
use super::*;
use crate::{
    document::hash,
    history::csv_row,
    ical::{Event, printable, render},
};
use chrono::{DateTime, TimeZone, Utc};
use chrono_tz::Europe::Paris;

pub(in crate::ui::original) const EXPORTS: &[&str] = &[
    "calendar.export",
    "terrain.tours.export",
    "terrain.tours.departure",
    "terrain.tours.projectionExport",
];
const EMPTY: &str = "Aucune visite à exporter.";
const FORMAT: &str = "Choisissez le format HTML ou iCalendar.";
const RECHECK: &str = "Vérifiez les données du planning avant de créer le calendrier.";
const CHANGES: &str = "Le regroupement a changé. Actualisez la liste des villes.";
pub(super) struct Briefing {
    created: String,
    source: String,
    fields: BTreeMap<&'static str, String>,
}
pub(in crate::ui::original) struct Output {
    pub(in crate::ui::original) bytes: Vec<u8>,
    pub(in crate::ui::original) ext: &'static str,
    pub(in crate::ui::original) data: Value,
    snapshot: Option<(String, Briefing)>,
}
impl Output {
    fn visits(
        format: &str,
        title: &str,
        mut events: Vec<Event>,
        warnings: &[Value],
    ) -> Local<Self> {
        if events.is_empty() {
            return Err(EMPTY);
        }
        let count = events.len();
        let (ext, bytes) = match format {
            "ics" => ("ics", render(events)?),
            "html" => {
                // Sort a copy. HTML and iCalendar are derived from the same public fields.
                events.sort_by_key(|e| e.from);
                let mut body = String::from("Simulation · heures de Paris · données fictives\n");
                for w in warnings {
                    body.push_str("\nAttention · ");
                    body.push_str(w.as_str().ok_or(BAD)?)
                }
                for e in events {
                    let status = if e.cancelled {
                        "Annulé"
                    } else if e.confirmed {
                        "Confirmé"
                    } else {
                        "Provisoire"
                    };
                    body.push_str(&format!(
                        "\n\n{} – {} · {status}\n{}\n{}\n{}",
                        e.from.with_timezone(&Paris).format("%d/%m/%Y %H:%M"),
                        e.to.with_timezone(&Paris).format("%d/%m/%Y %H:%M"),
                        e.title,
                        e.place,
                        e.description
                    ));
                }
                ("html", printable(title, &body)?)
            }
            _ => return Err(FORMAT),
        };
        Ok(Self {
            bytes,
            ext,
            data: json!({"format":ext,"count":count,"visits":count,"baselineSaved":false,"cancelled":false}),
            snapshot: None,
        })
    }
    pub(in crate::ui::original) fn saved(mut self, d: &mut Demo, file: &str) -> Value {
        if let Some((id, snapshot)) = self.snapshot.take() {
            d.terrain.tours.reports.insert(id, snapshot);
            self.data["baselineSaved"] = json!(true)
        }
        self.data["path"] = json!(file);
        self.data
    }
}
fn txt<'a>(v: &'a Value, k: &str) -> Local<&'a str> {
    v[k].as_str().ok_or(BAD)
}
fn utc(v: &Value, k: &str) -> Local<DateTime<Utc>> {
    txt(v, k)?.parse().map_err(|_| BAD)
}
fn local(v: &Value, k: &str, tz: chrono_tz::Tz) -> Local<DateTime<Utc>> {
    let t = NaiveDateTime::parse_from_str(txt(v, k)?, "%Y-%m-%dT%H:%M:%S").map_err(|_| BAD)?;
    tz.from_local_datetime(&t)
        .single()
        .map(|t| t.to_utc())
        .ok_or(RECHECK)
}
impl Demo {
    pub(in crate::ui::original) fn export_calendar(
        &self,
        a: &Value,
        rev: u64,
        search: Option<&BTreeSet<usize>>,
    ) -> Local<Output> {
        if a.get("revision").is_some() && a["revision"] != rev {
            return Err(STALE);
        }
        let view = self.diary("calendar.get", a, rev, search, now()?)?;
        let mut events = vec![];
        for v in view["occurrences"].as_array().ok_or(BAD)? {
            let names = v["participantKeys"]
                .as_array()
                .ok_or(BAD)?
                .iter()
                .map(|k| {
                    self.resource_label(k.as_str().ok_or(BAD)?)
                        .cloned()
                        .ok_or(BAD)
                })
                .collect::<Local<Vec<_>>>()?;
            let dates = if v["allDay"] == true {
                Some((
                    day(txt(v, "startLocal")?.get(..10).ok_or(BAD)?)?,
                    day(txt(v, "endLocal")?.get(..10).ok_or(BAD)?)?,
                ))
            } else {
                None
            };
            let status = txt(v, "state")?;
            events.push(Event {
                key: txt(v, "key")?.to_owned(),
                from: utc(v, "startUtc")?,
                to: utc(v, "endUtc")?,
                title: txt(v, "title")?.to_owned(),
                place: if v["remote"] == true {
                    "À distance"
                } else {
                    txt(v, "location")?
                }
                .to_owned(),
                description: names.join(", "),
                cancelled: status == "cancelled",
                confirmed: matches!(status, "planned" | "done" | "confirmed"),
                dates,
                reminder: v["reminderMinutes"]
                    .as_u64()
                    .and_then(|n| u32::try_from(n).ok()),
                revision: v["revision"].as_u64().ok_or(BAD)?,
            });
        }
        let format = match a.get("format") {
            None => "ics",
            Some(v) => v.as_str().ok_or(FORMAT)?,
        };
        Output::visits(format, "Planning des interventions", events, &[])
    }
}

impl Tour {
    fn snapshot(&self, d: &Demo) -> Local<Briefing> {
        let mut fields = BTreeMap::new();
        fields.insert(
            "Consignes ou état de la tournée",
            hash(json!([self.h, self.state]).to_string()),
        );
        fields.insert(
            "Étapes ou affectations",
            hash(json!(self.stops).to_string()),
        );
        fields.insert(
            "Tickets ou localisation",
            hash(json!(self.reconcile(d)?).to_string()),
        );
        let plan = self.report(d, "terrain.tours.calculate", &json!({"limit":200}))?;
        fields.insert(
            "Horaires et disponibilités",
            hash(json!([plan["items"], plan["warnings"]]).to_string()),
        );
        Ok(Briefing {
            created: stamp(),
            source: self.extracted.clone(),
            fields,
        })
    }
}
impl Demo {
    fn current_export(&self, a: &Value, rev: u64) -> Local<&Tour> {
        if a["revision"] != rev {
            return Err(STALE);
        }
        self.terrain.tours.checked(a)
    }
    pub(in crate::ui::original) fn check_departure(&self, a: &Value, rev: u64) -> Local<Value> {
        let tour = self.current_export(a, rev)?;
        let Some(saved) = self.terrain.tours.reports.get(&tour.id) else {
            return Ok(json!({"missing":true,"sourceExtractedAt":tour.extracted}));
        };
        let checked = tour.snapshot(self)?;
        let changes = checked
            .fields
            .iter()
            .filter(|(k, v)| saved.fields.get(**k) != Some(*v))
            .map(|(k, _)| format!("{k} · modification détectée"))
            .collect::<Vec<_>>();
        Ok(
            json!({"missing":false,"created":saved.created,"source":saved.source,"origin":"Briefing exporté en simulation","checkedAt":checked.created,"lastSync":null,"offline":true,"changes":changes}),
        )
    }
    pub(in crate::ui::original) fn export_tour(&self, a: &Value, rev: u64) -> Local<Output> {
        let tour = self.current_export(a, rev)?;
        let format = field(a, "format", 12)?;
        let plan = tour.report(self, "terrain.tours.calculate", &json!({"limit":200}))?;
        if format == "ics" && plan["canExportCalendar"] != true {
            return Err(RECHECK);
        }
        let tz = if tour.h.time_zone_id == "Romance Standard Time" {
            Paris
        } else {
            tour.h.time_zone_id.parse().map_err(|_| RECHECK)?
        };
        let mut events = vec![];
        for v in plan["items"].as_array().ok_or(BAD)? {
            let id = txt(v, "stopId")?;
            let step = tour.stops.iter().find(|s| s.id == id).ok_or(BAD)?;
            events.push(Event {
                key: format!("tour:{}:{id}", tour.id),
                from: local(v, "start", tz)?,
                to: local(v, "finish", tz)?,
                title: format!("{} · {}", tour.h.name, txt(v, "place")?),
                place: txt(v, "address")?.to_owned(),
                description: format!(
                    "{} · {} tickets",
                    txt(v, "technician")?,
                    step.ticket_ids.len()
                ),
                cancelled: false,
                confirmed: tour.state != "draft",
                dates: None,
                reminder: None,
                revision: self.terrain.tours.version,
            });
        }
        if events.len() != tour.stops.len() {
            return Err(RECHECK);
        }
        let mut out = Output::visits(
            format,
            &format!("Briefing · {}", tour.h.name),
            events,
            plan["warnings"].as_array().ok_or(BAD)?,
        )?;
        if format == "html" {
            out.snapshot = Some((tour.id.clone(), tour.snapshot(self)?))
        }
        Ok(out)
    }
    pub(in crate::ui::original) fn export_projection(&self, a: &Value, rev: u64) -> Local<Output> {
        if a["revision"] != rev {
            return Err(STALE);
        }
        let (version, (owner, all), order, _) = self
            .terrain
            .tours
            .projection
            .current
            .as_ref()
            .ok_or(CHANGES)?;
        if *version != rev || order.is_empty() {
            return Err(CHANGES);
        }
        let mut data = "\u{feff}".to_owned();
        csv_row(
            &mut data,
            &[
                "Ordre",
                "Ville",
                "Site",
                "Numéro",
                "Titre",
                "Statut",
                "Technicien",
            ],
        )?;
        let mut count = 0usize;
        for (number, index) in order.iter().enumerate() {
            for row in self.table.rows() {
                if (!owner.is_empty() && row[7].to_uppercase() != *owner)
                    || (!*all && !classify(row, self.opened)?[0])
                {
                    continue;
                }
                let location = self.terrain.at(row)?.0;
                if location.index != *index {
                    continue;
                }
                csv_row(
                    &mut data,
                    &[
                        &(number + 1).to_string(),
                        &location.city(),
                        &location.label(),
                        &row[0],
                        &row[1],
                        &row[2],
                        &row[7],
                    ],
                )?;
                count += 1;
            }
        }
        if count == 0 {
            return Err(CHANGES);
        }
        Ok(Output {
            bytes: data.into_bytes(),
            ext: "csv",
            data: json!({"rows":count,"cancelled":false}),
            snapshot: None,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn demo() -> Demo {
        Demo::at(Value::Null, time("01/03/2024 16:00").unwrap()).unwrap()
    }
    fn start(d: &mut Demo) -> Value {
        d.tours(
            "terrain.tours.select",
            &json!({"revision":3,"rows":[0,1]}),
            3,
            None,
        )
        .unwrap();
        let state = d
            .tours(
                "terrain.tours.create",
                &json!({"revision":3,"name":"Équipe <script>","date":"2024-03-04"}),
                3,
                None,
            )
            .unwrap();
        json!({"revision":3,"draftVersion":state["draftVersion"],"format":"html"})
    }
    #[test]
    fn visible_calendar_only_and_private_notes_absent() {
        let d = demo();
        let mut a = json!({"from":"2024-03-01","to":"2024-03-08","revision":3,"scope":"all"});
        let bytes = d.export_calendar(&a, 3, None).unwrap().bytes;
        let text = String::from_utf8(bytes).unwrap();
        assert_eq!(text.matches("BEGIN:VEVENT").count(), 5);
        assert!(text.contains("DTSTART:20240304T") && text.contains("VALARM"));
        assert!(!text.contains("Contact fictif") && !text.contains("entièrement fictive"));
        let selected = BTreeSet::from([3]);
        a["format"] = json!("html");
        let out = d.export_calendar(&a, 3, Some(&selected)).unwrap();
        assert_eq!(out.data["count"], 2);
        let body = String::from_utf8(out.bytes).unwrap();
        assert!(
            body.contains("Content-Security-Policy")
                && !body.contains("Contact fictif")
                && !body.contains("entièrement fictive")
        );
        assert!(d.export_calendar(&a, 4, None).is_err());
        a["format"] = json!("pdf");
        assert!(d.export_calendar(&a, 3, None).is_err());
        a["format"] = json!("ics");
        a["to"] = a["from"].clone();
        assert!(d.export_calendar(&a, 3, None).is_err());
    }
    #[test]
    fn only_successful_html_sets_departure_marker_and_changes_are_reported() {
        let mut d = demo();
        let mut a = start(&mut d);
        let preview = d.export_tour(&a, 3).unwrap();
        let html = std::str::from_utf8(&preview.bytes).unwrap();
        assert!(!html.contains("<script>") && html.contains("&lt;script&gt;"));
        drop(preview);
        assert_eq!(d.check_departure(&a, 3).unwrap()["missing"], true);
        assert!(d.export_tour(&a, 4).is_err());
        a["format"] = json!("ics");
        let ics = d.export_tour(&a, 3).unwrap();
        assert!(
            std::str::from_utf8(&ics.bytes)
                .unwrap()
                .contains("DTSTART:20240304T074500Z")
        );
        assert_eq!(ics.saved(&mut d, "test.ics")["baselineSaved"], false);
        assert_eq!(d.check_departure(&a, 3).unwrap()["missing"], true);
        a["format"] = json!("html");
        assert_eq!(
            d.export_tour(&a, 3).unwrap().saved(&mut d, "test.html")["baselineSaved"],
            true
        );
        assert_eq!(d.check_departure(&a, 3).unwrap()["changes"], json!([]));
        let mut edit = a.clone();
        edit["fields"] = d.terrain.tours.draft.as_ref().unwrap().header();
        edit["fields"]["notes"] = json!("Contenu privé");
        let state = d.tours("terrain.tours.edit", &edit, 3, None).unwrap();
        assert!(d.check_departure(&a, 3).is_err());
        assert!(d.export_tour(&a, 3).is_err());
        a["draftVersion"] = state["draftVersion"].clone();
        let check = d.check_departure(&a, 3).unwrap();
        assert_eq!(check["changes"].as_array().unwrap().len(), 1);
        assert!(!check.to_string().contains("Contenu privé"));
        a["format"] = json!("txt");
        assert!(d.export_tour(&a, 3).is_err());
    }
    #[test]
    fn projection_respects_order_scope_and_current_revision() {
        let mut d = demo();
        let a = json!({"revision":3});
        assert!(d.export_projection(&a, 3).is_err());
        let view = d.tours("terrain.tours.projection", &a, 3, None).unwrap();
        let city = view["items"][1]["cityName"].as_str().unwrap();
        d.tours(
            "terrain.tours.projectionMove",
            &json!({"revision":3,"cityId":view["items"][0]["cityId"],"delta":1}),
            3,
            None,
        )
        .unwrap();
        let out = d.export_projection(&a, 3).unwrap();
        assert_eq!(out.data["rows"], 40);
        let data = String::from_utf8(out.bytes).unwrap();
        assert_eq!(data.lines().count(), 41);
        assert!(data.lines().nth(1).unwrap().contains(city));
        assert!(d.export_projection(&json!({"revision":4}), 4).is_err());
        d.tours(
            "terrain.tours.projection",
            &json!({"revision":3,"allStatuses":true}),
            3,
            None,
        )
        .unwrap();
        assert_eq!(d.export_projection(&a, 3).unwrap().data["rows"], 60);
    }
    #[test]
    fn publication_never_replaces_files_and_honors_late_refusal() {
        let root = std::env::temp_dir().join(team::guid().unwrap());
        std::fs::create_dir(&root).unwrap();
        let path = root.join("visites.html");
        let mut d = demo();
        let a = start(&mut d);
        let doc = d.export_tour(&a, 3).unwrap();
        assert!(team::write_checked(&path, &doc.bytes, false, || Err(BAD)).is_err());
        assert_eq!(std::fs::read_dir(&root).unwrap().count(), 0);
        team::write_checked(&path, &doc.bytes, false, || Ok(())).unwrap();
        assert!(team::write_checked(&path, b"autre", false, || Ok(())).is_err());
        assert_eq!(std::fs::read(&path).unwrap(), doc.bytes);
        std::fs::remove_file(path).unwrap();
        std::fs::remove_dir(root).unwrap();
    }
}
