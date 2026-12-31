//! Text-only iCalendar events. Fold at UTF-8 boundaries and never interpolate
//! free-form fields into names, parameters, STATUS or UID.
use crate::analytics::Result;
use chrono::{DateTime, Utc};
pub struct Event {
    pub key: String,
    pub from: DateTime<Utc>,
    pub to: DateTime<Utc>,
    pub title: String,
    pub place: String,
    pub description: String,
    pub cancelled: bool,
    pub confirmed: bool,
    pub dates: Option<(chrono::NaiveDate, chrono::NaiveDate)>,
    pub reminder: Option<u32>,
    pub revision: u64,
}
pub(crate) fn escape(s: &str) -> String {
    s.replace('\\', "\\\\")
        .replace(';', "\\;")
        .replace(',', "\\,")
        .replace("\r\n", "\n")
        .replace(['\r', '\n'], "\\n")
        .chars()
        .filter(|c| !c.is_control())
        .collect()
}
pub(crate) fn line(buf: &mut String, text: &str) {
    let mut width = 0;
    for c in text.chars() {
        if width + c.len_utf8() > 75 {
            buf.push_str("\r\n ");
            width = 1
        }
        buf.push(c);
        width += c.len_utf8();
    }
    buf.push_str("\r\n");
}
pub fn render(mut events: Vec<Event>) -> Result<Vec<u8>> {
    if events.is_empty() {
        return Err("Aucune visite à exporter.");
    }
    events.sort_by_key(|e| e.from);
    let stamp: DateTime<Utc> = std::time::SystemTime::now().into();
    render_events(
        events,
        stamp,
        "PRODID:-//GLPI Pilot//Planning local//FR\r\nCALSCALE:GREGORIAN\r\nMETHOD:PUBLISH\r\n",
    )
}

/// A filtered calendar can legitimately contain no visits. Events have been
/// deduplicated and sorted by the original calendar's projection.
pub(crate) fn interventions(events: Vec<Event>, stamp: DateTime<Utc>) -> Result<Vec<u8>> {
    render_events(
        events,
        stamp,
        "PRODID:-//GLPI Pilot//Interventions//FR\r\nCALSCALE:GREGORIAN\r\nX-WR-CALNAME:Interventions GLPI Pilot\r\n",
    )
}

fn render_events(events: Vec<Event>, stamp: DateTime<Utc>, header: &str) -> Result<Vec<u8>> {
    let mut out = format!("BEGIN:VCALENDAR\r\nVERSION:2.0\r\n{header}");
    let mut uids = std::collections::BTreeSet::new();
    for e in events {
        if e.to <= e.from || !uids.insert(e.key.clone()) {
            return Err("Visite dupliquée ou durée invalide.");
        }
        let uid = crate::document::hash(&e.key);
        line(&mut out, "BEGIN:VEVENT");
        line(&mut out, &format!("UID:{uid}@glpi-pilot.local"));
        line(
            &mut out,
            &format!("DTSTAMP:{}", stamp.format("%Y%m%dT%H%M%SZ")),
        );
        line(&mut out, &format!("SEQUENCE:{}", e.revision));
        if let Some((from, to)) = e.dates {
            line(
                &mut out,
                &format!("DTSTART;VALUE=DATE:{}", from.format("%Y%m%d")),
            );
            line(
                &mut out,
                &format!("DTEND;VALUE=DATE:{}", to.format("%Y%m%d")),
            );
        } else {
            for (k, v) in [("DTSTART", e.from), ("DTEND", e.to)] {
                line(&mut out, &format!("{k}:{}", v.format("%Y%m%dT%H%M%SZ")));
            }
        }
        let title = escape(&e.title);
        for (k, v) in [
            ("SUMMARY", e.title),
            ("LOCATION", e.place),
            ("DESCRIPTION", e.description),
        ] {
            line(&mut out, &format!("{k}:{}", escape(&v)));
        }
        line(
            &mut out,
            if e.cancelled {
                "STATUS:CANCELLED"
            } else if e.confirmed {
                "STATUS:CONFIRMED"
            } else {
                "STATUS:TENTATIVE"
            },
        );
        line(&mut out, "TRANSP:OPAQUE");
        if !e.cancelled
            && let Some(minutes) = e.reminder
        {
            line(&mut out, "BEGIN:VALARM");
            line(&mut out, &format!("TRIGGER:-PT{minutes}M"));
            line(&mut out, "ACTION:DISPLAY");
            line(&mut out, &format!("DESCRIPTION:{title}"));
            line(&mut out, "END:VALARM");
        }
        line(&mut out, "END:VEVENT");
        if out.len() > 15 * 1024 * 1024 {
            return Err("Calendrier trop volumineux. Réduisez la période.");
        }
    }
    line(&mut out, "END:VCALENDAR");
    Ok(out.into_bytes())
}
pub fn printable(title: &str, content: &str) -> Result<Vec<u8>> {
    let safe = |s: &str| {
        s.replace('&', "&amp;")
            .replace('<', "&lt;")
            .replace('>', "&gt;")
            .replace('"', "&quot;")
            .replace('\'', "&#39;")
    };
    let html = format!(
        "<!doctype html><html lang=\"fr\"><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'\"><title>{}</title><style>body{{font:16px system-ui;max-width:60rem;margin:2em auto;padding:0 1em;color:#162739}}pre{{font:inherit;white-space:pre-wrap;overflow-wrap:anywhere;line-height:1.55}}h1{{border-bottom:2px solid #08786d;padding-bottom:.4em}}</style><h1>{}</h1><pre>{}</pre></html>",
        safe(title),
        safe(title),
        safe(content)
    );
    if html.len() > 15 * 1024 * 1024 {
        return Err("Document volumineux. Réduisez la période.");
    }
    Ok(html.into_bytes())
}
