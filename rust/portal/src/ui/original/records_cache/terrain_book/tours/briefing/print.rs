//! Same text-only ICS and printable sheet as the original client.
//! The static print button is the only script. Every dynamic cell is encoded.
use super::*;
use crate::ical::{escape, line};
use chrono::{DateTime, TimeZone, Utc};
use demo::diary::live::schedule::exports::html as h;
use std::fmt::Write as _;
const DST: &str = "Un horaire tombe dans un changement d’heure ambigu ou inexistant. Ajustez-le avant l’export calendrier.";
const EXPORT: &str = "Le calendrier nécessite des tickets uniques et présents, des lieux à jour et au moins une étape. Consultez le rapprochement et actualisez les étapes.";
fn tickets(stop: &Value) -> Local<Vec<&str>> {
    rows(stop, "ticketIds")?
        .iter()
        .map(|t| t.as_str().ok_or(team::IO))
        .collect()
}
fn stop<'a>(all: &'a BTreeMap<&str, &Value>, v: &schedule::Visit) -> Local<&'a Value> {
    all.get(v.stop_id.as_str()).copied().ok_or(team::IO)
}
pub(super) fn ics(tour: &Value, plan: &schedule::ScheduleData) -> Local<String> {
    if !plan.can_export {
        return Err(EXPORT);
    }
    let zone = schedule::tz_for(s(tour, "timeZoneId"))?;
    let utc = |value| {
        zone.from_local_datetime(value)
            .single()
            .ok_or(DST)
            .map(|at| at.with_timezone(&Utc).format("%Y%m%dT%H%M%SZ").to_string())
    };
    let now: DateTime<Utc> = std::time::SystemTime::now().into();
    let stamp = now.format("%Y%m%dT%H%M%SZ");
    let mut out="BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//GLPI Pilot//Tournees locales//FR\r\nCALSCALE:GREGORIAN\r\nMETHOD:PUBLISH\r\n".to_owned();
    let warnings = plan.warnings.join("\n");
    let all = stops(tour)?;
    for v in &plan.visits {
        let item = stop(&all, v)?;
        let key = s(tour, "id");
        if !team::identifier(key) || !team::identifier(&v.stop_id) {
            return Err(team::IO);
        }
        line(&mut out, "BEGIN:VEVENT");
        line(
            &mut out,
            &format!("UID:{key}-{}@glpi-pilot.local", v.stop_id),
        );
        line(&mut out, &format!("DTSTAMP:{stamp}"));
        line(&mut out, &format!("DTSTART:{}", utc(&v.start)?));
        line(&mut out, &format!("DTEND:{}", utc(&v.finish)?));
        line(
            &mut out,
            &format!(
                "SUMMARY:{}",
                escape(&format!("{} · {}", s(tour, "name"), v.place))
            ),
        );
        line(
            &mut out,
            &format!(
                "LOCATION:{}",
                escape(format!("{} · {}", v.place, v.address).trim_matches([' ', '·']))
            ),
        );
        let body = format!(
            "Technicien : {}\nTickets : {}\n{}\n{}",
            v.technician,
            tickets(item)?.join(", "),
            s(item, "notes"),
            warnings
        );
        line(&mut out, &format!("DESCRIPTION:{}", escape(&body)));
        line(&mut out, "STATUS:TENTATIVE");
        line(&mut out, "END:VEVENT");
        if out.len() > LIMIT {
            return Err(team::IO);
        }
    }
    line(&mut out, "END:VCALENDAR");
    Ok(out)
}

fn precise(time: &str) -> Local<String> {
    DateTime::parse_from_rfc3339(time)
        .map(|d| {
            format!(
                "{}.{:07}{}",
                d.format("%Y-%m-%dT%H:%M:%S"),
                d.timestamp_subsec_nanos() / 100,
                d.format("%:z")
            )
        })
        .map_err(|_| team::IO)
}
fn stops(tour: &Value) -> Local<BTreeMap<&str, &Value>> {
    Ok(rows(tour, "stops")?
        .iter()
        .map(|item| (s(item, "id"), item))
        .collect())
}

fn weather(out: &mut String, w: &Value) -> Local<()> {
    let number = |key: &str, n: usize| {
        w[key]
            .as_f64()
            .map(|v| format!("{v:.n$}").replace('.', ","))
            .unwrap_or_else(|| "—".into())
    };
    let code = w["weatherCode"]
        .as_i64()
        .map_or_else(|| "non disponible".to_owned(), |c| c.to_string());
    let stamp = DateTime::parse_from_rfc3339(s(w, "retrievedAt")).map_err(|_| team::IO)?;
    write!(out,"<p><strong>Prévision météo du {} :</strong> code WMO {} · minimum {} °C · maximum {} °C · risque de précipitation {} %. Source : {} ; reçu le {}.</p>",h(s(w,"day")),code,number("minimumCelsius",1),number("maximumCelsius",1),number("rainProbabilityPercent",0),h(s(w,"provider")),stamp.format("%d/%m/%Y %H:%M")).unwrap();
    Ok(())
}
pub(super) fn sheet(
    ctx: &Context<'_>,
    src: &Source,
    tour: &Value,
    plan: &schedule::ScheduleData,
    matching: &[schedule::Recon],
) -> Local<String> {
    let mut out = String::from(
        r##"<!doctype html><html lang="fr"><meta charset="utf-8"><title>Feuille de tournée</title><style>body{font:15px system-ui,sans-serif;color:#172338;max-width:1100px;margin:36px auto;padding:0 20px}h1{font-size:28px}h2{margin-top:30px}p{line-height:1.5}table{border-collapse:collapse;width:100%;margin:12px 0}td,th{padding:10px;text-align:left;border-bottom:1px solid #ccd3df}small{color:#536175}.notice{background:#f4f6fa;border-radius:12px;padding:14px}article{break-inside:avoid}button{padding:10px 16px}@media print{button{display:none}body{margin:0;font-size:11px}}</style><body><button onclick="window.print()">Imprimer / PDF</button>"##,
    );
    let warnings = plan
        .warnings
        .iter()
        .map(|v| h(v))
        .collect::<Vec<_>>()
        .join("<br>");
    write!(out,"<h1>{}</h1><p>{} · {}–{} · {}</p><p>Départ : {} · Retour : {}</p><div class=\"notice\">{}</div>",
        h(s(tour,"name")),h(s(tour,"date")),h(s(tour,"startTime")),h(s(tour,"endTime")),h(s(tour,"timeZoneId")),h(s(&tour["start"],"label")),h(s(&tour["end"],"label")),warnings).unwrap();
    let ids: BTreeMap<_, _> = matching
        .iter()
        .map(|m| (m.ticket_id.as_str(), m.source_index))
        .collect();
    let (cities, sites) = schedule::build_maps(ctx.effective);
    let all = stops(tour)?;
    for v in &plan.visits {
        let item = stop(&all, v)?;
        write!(out,"<article><h2>{} · {}</h2><p>{} · {}–{} · intervention {} min · trajet prévu {} min</p><p>{}</p><table><tr><th>Ticket</th><th>Titre actuel</th><th>Statut</th><th>Échéance</th></tr>",v.number,h(&v.place),h(&v.technician),v.start.format("%d/%m %H:%M"),v.finish.format("%H:%M"),item["durationMinutes"],v.travel_used,h(&v.address)).unwrap();
        for id in tickets(item)? {
            let row = ids
                .get(id)
                .copied()
                .flatten()
                .and_then(|i| src.rows.get(i as usize));
            let cell = |key: &str, missing: &str| {
                row.map_or_else(|| missing.to_string(), |r| h(s(r, key)))
            };
            write!(
                out,
                "<tr><td>{}</td><td>{}</td><td>{}</td><td>{}</td></tr>",
                h(id),
                cell("title", "Indisponible dans le relevé actuel"),
                cell("status", "—"),
                cell("due", "—")
            )
            .unwrap();
        }
        let filled = |k| {
            h(match s(item, k) {
                "" => "Non renseigné",
                t => t,
            })
        };
        write!(out,"</table><p><strong>Contact :</strong> {}</p><p><strong>Matériel / accès :</strong> {}</p>",filled("contact"),filled("equipment")).unwrap();
        let day = match s(item, "date") {
            "" => s(tour, "date"),
            d => d,
        };
        if let Some(w) = schedule::weather_for_stop(tour, &v.stop_id, day, &cities, &sites) {
            weather(&mut out, &w)?;
        }
        write!(out,"<p>{}</p><p>Intervention réalisée : ☐ &nbsp; Observations : __________________________________________</p></article>",h(s(item,"notes")).replace('\n',"<br>")).unwrap();
        if out.len() > LIMIT {
            return Err(team::IO);
        }
    }
    out.push_str("<h2>Rapprochement du relevé</h2><table><tr><th>Ticket</th><th>État</th><th>Détail</th></tr>");
    for r in matching.iter().filter(|r| r.state != "Inchangé") {
        write!(
            out,
            "<tr><td>{}</td><td>{}</td><td>{}</td></tr>",
            h(&r.ticket_id),
            h(&r.state),
            h(&r.detail)
        )
        .unwrap();
    }
    write!(out,"</table><small>Source de préparation : {}. Relevé actuel : {}. Plan local ; aucune affectation ni mise à jour dans GLPI.</small></body></html>",precise(s(tour,"sourceExtractedAt"))?,precise(&src.stamp)?).unwrap();
    Ok(out)
}
