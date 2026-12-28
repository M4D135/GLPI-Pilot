//! Projection du registre d'équipe. Ni accès GLPI ni lecture des notes privées.
use super::*;
use crate::ical::{self, Event};
use crate::workspace::Roster;
use chrono::{DateTime, NaiveDateTime, TimeDelta, Utc};
use glpi_pilot::calendar::{self, Occurrence};
type Instant = DateTime<Utc>;
const RANGE: &str = "Dates incluses • 2026-10-01;2026-10-31;Europe/Paris (93 jours maximum).";
const LIMIT: &str = "Trop d’occurrences ou de données. Réduisez la période.";
const CONFLICT: &str = "Conflit de calendrier non résolu. Vérifiez le registre d’équipe.";
const SCOPE: &str = "Registre local, propositions incluses. Vérifiez la dernière synchronisation.";
const SLOT: &str = "Ajoutez ;identifiant du participant;durée en minutes (15 à 480).";
struct Window {
    start: NaiveDateTime,
    end: NaiveDateTime,
    zone: chrono_tz::Tz,
    from: Instant,
    to: Instant,
}
impl Window {
    fn parse(fields: &[&str]) -> Result<Self> {
        let [a, b, tz, ..] = fields else {
            return Err(RANGE);
        };
        let zone = tz.parse().map_err(|_| RANGE)?;
        let start = parse_local(&format!("{a}T00:00"))?;
        let end = parse_local(&format!("{b}T00:00"))?
            .checked_add_signed(TimeDelta::days(1))
            .ok_or(RANGE)?;
        if !(1..=93).contains(&(end - start).num_days()) {
            return Err(RANGE);
        }
        Ok(Self {
            start,
            end,
            zone,
            from: resolve_local(start, &zone, None)?,
            to: resolve_local(end, &zone, None)?,
        })
    }
}
struct Row {
    event: Event,
    state: String,
    kind: String,
    people: Vec<String>,
    tickets: Vec<String>,
    busy_from: Instant,
    busy_to: Instant,
}
fn minutes(v: &V, k: &str) -> Result<i64> {
    v[k].as_i64().filter(|n| (0..=1440).contains(n)).ok_or(EDIT)
}
impl Row {
    fn read(
        v: &V,
        key: String,
        revision: u64,
        a: NaiveDateTime,
        b: NaiveDateTime,
        cancel: bool,
    ) -> Result<Self> {
        let (from, to) = instants(v, a, b)?;
        let state = if cancel {
            "cancelled".to_owned()
        } else {
            strings(v, "state")?
        };
        let people: Vec<String> =
            serde_json::from_value(v["participantKeys"].clone()).map_err(|_| EDIT)?;
        let tickets = v["tickets"]
            .as_array()
            .ok_or(EDIT)?
            .iter()
            .map(|t| strings(t, "key"))
            .collect::<Result<Vec<_>>>()?;
        let title = strings(v, "title")?;
        let place = strings(v, "location")?;
        let kind = strings(v, "kind")?;
        if people.len() > 100
            || tickets.len() > 500
            || !matches!(
                state.as_str(),
                "cancelled" | "planned" | "confirmed" | "inProgress" | "done"
            )
            || !matches!(
                kind.as_str(),
                "meeting" | "intervention" | "maintenance" | "unavailability"
            )
            || people
                .iter()
                .chain(&tickets)
                .any(|s| s.trim().is_empty() || s.len() > 2000 || s.chars().any(char::is_control))
            || title.chars().any(char::is_control)
            || title.len() > 1200
            || place.len() > 4000
        {
            return Err(EDIT);
        }
        let reminder = if v["reminderMinutes"].is_null() {
            None
        } else {
            Some(
                v["reminderMinutes"]
                    .as_u64()
                    .filter(|&n| n <= 40320)
                    .ok_or(EDIT)? as u32,
            )
        };
        Ok(Self {
            busy_from: from - TimeDelta::minutes(minutes(v, "travelBeforeMinutes")?),
            busy_to: to + TimeDelta::minutes(minutes(v, "travelAfterMinutes")?),
            event: Event {
                key,
                from,
                to,
                title,
                place,
                revision,
                reminder,
                cancelled: state == "cancelled",
                confirmed: matches!(state.as_str(), "confirmed" | "inProgress" | "done"),
                dates: (v["allDay"] == true).then_some((a.date(), b.date())),
                description: format!(
                    "Participants • {}\nTickets • {}",
                    people.join(", "),
                    tickets.join(", ")
                ),
            },
            state,
            kind,
            people,
            tickets,
        })
    }
    fn due(&self, now: Instant) -> bool {
        !matches!(self.state.as_str(), "done" | "cancelled")
            && now < self.event.to
            && self
                .event
                .reminder
                .is_some_and(|m| now >= self.event.from - TimeDelta::minutes(m.into()))
    }
    fn blocks(&self, who: &str, a: Instant, b: Instant) -> bool {
        !self.event.cancelled
            && self.busy_from < b
            && a < self.busy_to
            && self.people.iter().any(|p| p == who)
    }
    fn display(&self, tz: chrono_tz::Tz) -> String {
        let e = &self.event;
        let time = |t: Instant| {
            t.with_timezone(&tz)
                .format("%Y-%m-%d %H:%M %:z")
                .to_string()
        };
        format!(
            "{} → {} • {} • {} • {} • {} • {} • {} • {}",
            time(e.from),
            time(e.to),
            self.kind,
            self.state,
            e.title,
            self.people.join(", "),
            self.tickets.join(", "),
            e.place,
            e.key
        )
    }
}
fn summary(rows: &[Row]) -> calendar::CalendarSummary {
    fn keys(s: &[String]) -> Vec<&str> {
        s.iter().map(String::as_str).collect()
    }
    let groups = rows
        .iter()
        .map(|r| (keys(&r.people), keys(&r.tickets)))
        .collect::<Vec<_>>();
    let events = rows
        .iter()
        .zip(&groups)
        .map(|(r, (people, tickets))| Occurrence {
            key: &r.event.key,
            kind: &r.kind,
            state: &r.state,
            participants: people,
            tickets,
            site_id: "",
            start_utc: r.event.from,
            end_utc: r.event.to,
        })
        .collect::<Vec<_>>();
    calendar::summarize(&events)
}
fn suggestions(
    w: &Window,
    rows: &[Row],
    who: &str,
    length: &str,
    now: Instant,
    roster: &Roster,
) -> Result<String> {
    let minutes = length
        .parse::<i64>()
        .ok()
        .filter(|n| (15..=480).contains(n))
        .ok_or(SLOT)?;
    if (w.end - w.start).num_days() > 31 {
        return Err("Limitez la recherche de créneaux à 31 jours.");
    }
    let busy = rows
        .iter()
        .filter(|r| !r.event.cancelled && r.people.iter().any(|p| p == who))
        .collect::<Vec<_>>();
    if who.is_empty() || busy.is_empty() && roster.presence(who, w.start.date(), w.zone)?.is_none()
    {
        return Err("Participant inconnu sur cette période. Utilisez sa clé exacte.");
    }
    let mut list = Vec::new();
    let mut last = None;
    let mut day = w.start;
    while day < w.end && list.len() < 8 {
        let rule = roster.presence(who, day.date(), w.zone)?;
        let weekend = calendar::is_weekend(day.date());
        if (!weekend || rule.as_ref().is_some_and(|p| p.weekend()))
            && calendar::holiday(day.date()).is_none()
        {
            let lower = resolve_local(day, &w.zone, None)?;
            let upper = resolve_local(day + TimeDelta::days(1), &w.zone, None)?;
            let nearby = busy
                .iter()
                .copied()
                .filter(|r| r.busy_from < upper && lower < r.busy_to)
                .collect::<Vec<_>>();
            let local = |v: Instant| (v.with_timezone(&w.zone).naive_local() - day).num_minutes();
            let work = nearby
                .iter()
                .filter(|r| r.kind != "unavailability")
                .map(|r| (local(r.busy_from), local(r.busy_to)))
                .collect::<Vec<_>>();
            for m in (420..=1200 - minutes).step_by(15) {
                let a = day + TimeDelta::minutes(m);
                let b = a + TimeDelta::minutes(minutes);
                let (Ok(start), Ok(end)) = (
                    resolve_local(a, &w.zone, None),
                    resolve_local(b, &w.zone, None),
                ) else {
                    continue;
                };
                if start < now
                    || end - start != TimeDelta::minutes(minutes)
                    || last.is_some_and(|previous| start - previous < TimeDelta::minutes(30))
                    || nearby
                        .iter()
                        .any(|r| r.busy_from < end && start < r.busy_to)
                    || rule
                        .as_ref()
                        .is_some_and(|p| !p.accepts(m, m + minutes, &work))
                {
                    continue;
                }
                list.push(format!("{} → {}", format_local(a), format_local(b)));
                last = Some(start);
                if list.len() == 8 {
                    break;
                }
            }
        }
        day += TimeDelta::days(1);
    }
    if list.is_empty() {
        return Err("Aucun créneau trouvé pour ces critères.");
    }
    Ok(format!(
        "Pistes pour {who} • {} • 7 h à 20 h, hors jours fériés français. Week-end sur présence déclarée.\r\nHoraires, capacités et trajets déclarés pris en compte. Présence non vérifiée. Aucune réservation.\r\n{}",
        w.zone,
        list.join("\r\n")
    ))
}
pub struct Report {
    pub text: String,
    pub export: Option<(&'static str, Vec<u8>)>,
}
impl Cache {
    fn period(&self, from: Instant, to: Instant, buffer: bool) -> Result<Vec<Row>> {
        if self.conflicts.values().any(|i| i.calendar()) {
            return Err(CONFLICT);
        }
        let mut rows = Vec::new();
        let mut examined = 0;
        let mut size = 0;
        for item in self
            .items
            .values()
            .filter(|v| !self.pending.contains_key(&v.id))
            .chain(self.pending.values().map(|p| &p.item))
        {
            if item.deleted || item.kind != "calendar-intervention" {
                continue;
            }
            let v = payload(item)?;
            walk(&v, |data, original, a, b, cancel| {
                examined += 1;
                if examined > 200_000 {
                    return Err(LIMIT);
                }
                let (begin, end) = instants(data, a, b)?;
                let margin = if buffer {
                    TimeDelta::days(1)
                } else {
                    TimeDelta::zero()
                };
                if begin >= to + margin || end <= from - margin {
                    return Ok(());
                }
                let row = Row::read(
                    data,
                    format!("{}@{original}", item.id),
                    item.central_revision,
                    a,
                    b,
                    cancel,
                )?;
                size += row.event.description.len()
                    + row.event.title.len()
                    + row.event.place.len()
                    + row.event.key.len()
                    + 256;
                if rows.len() >= 10_000 || size > 8 * 1024 * 1024 {
                    return Err(LIMIT);
                }
                rows.push(row);
                Ok(())
            })?;
        }
        rows.sort_by_key(|r| r.event.from);
        Ok(rows)
    }
    pub fn agenda_help(op: usize) -> String {
        let detail=match op{
            27=>"Ajoutez ;clé exacte du ticket (installation comprise).",
            28=>"Rappels en cours. Aucun envoi ni acquittement.",
            29|30=>"Deuxième ligne • nouveau fichier local .ics ou .html. Les notes sont exclues.",
            31=>SLOT,
            32=>return "Identifiant;révision • préparer le retrait de toute l’intervention, série comprise. Publication séparée.".into(),
            33=>return "Identifiant • retirer la proposition locale en attente, sans modifier la version centrale.".into(),
            34=>return "Identifiant du conflit puis, sur la deuxième ligne, nouveau fichier local .json. Synthèse des deux versions sans notes.".into(),
            _=>"Début et fin au format AAAA-MM-JJ.",
        };
        format!("{SCOPE}\r\n{RANGE}\r\n{detail}")
    }
    pub fn agenda(&self, op: usize, input: &str, now: Instant) -> Result<Report> {
        if op == 31 {
            return Err("Ouvrez les ressources avant la recherche de créneaux.");
        }
        self.agenda_with_roster(op, input, now, &Roster::default())
    }
    pub fn agenda_with_roster(
        &self,
        op: usize,
        input: &str,
        now: Instant,
        roster: &Roster,
    ) -> Result<Report> {
        if op == 34 {
            let mine = self.conflicts.get(input).ok_or("Conflit absent.")?;
            let theirs = self.items.get(input).ok_or(EDIT)?;
            let describe = |i: &Item| -> Result<V> {
                if i.kind != "calendar-intervention" || i.id != input {
                    return Err(EDIT);
                }
                let mut out = json!({"id":i.id,"revision":i.central_revision,"deleted":i.deleted});
                if !i.deleted {
                    let data = payload(i)?;
                    for name in ["title", "startLocal", "endLocal", "state", "timeZoneId"] {
                        out[name] = json!(strings(&data, name)?)
                    }
                }
                Ok(out)
            };
            let data = json!({"local":describe(mine)?,"central":describe(theirs)?});
            return Ok(Report {
                text: format!("Conflit {input} • horaires et titres des deux versions."),
                export: Some(("json", serde_json::to_vec_pretty(&data).map_err(|_| EDIT)?)),
            });
        }
        let fields = input.split(';').map(str::trim).collect::<Vec<_>>();
        let w = Window::parse(&fields)?;
        if fields.len()
            != match op {
                27 => 4,
                28 if fields.len() == 4 && !fields[3].is_empty() => 4,
                31 => 5,
                _ => 3,
            }
        {
            return Err(RANGE);
        }
        let mut rows = self.period(w.from, w.to, op == 31)?;
        match op {
            27 if !fields[3].is_empty() => {
                rows.retain(|r| r.tickets.iter().any(|k| k == fields[3]))
            }
            28 => rows.retain(|r| {
                r.due(now)
                    && fields
                        .get(3)
                        .is_none_or(|key| r.people.iter().any(|k| k == key))
            }),
            31 => {
                return Ok(Report {
                    text: format!(
                        "{SCOPE}\r\n{}",
                        suggestions(&w, &rows, fields[3], fields[4], now, roster)?
                    ),
                    export: None,
                });
            }
            25 | 26 | 29 | 30 => (),
            _ => return Err(EDIT),
        }
        let s = summary(&rows);
        let mut text = format!(
            "{SCOPE}\r\n{} • {} occurrence(s) • {} intervention(s), {} terminée(s), {} sans participant, {} indisponibilité(s), {} annulation(s), {} ticket(s) distinct(s).\r\nInterventions {:.2} h • charge {:.2} h-personnes • indisponibilités {:.2} h",
            w.zone,
            rows.len(),
            s.interventions,
            s.completed,
            s.unassigned,
            s.unavailabilities,
            s.cancelled,
            s.linked_tickets,
            s.intervention_hours,
            s.person_hours,
            s.unavailability_hours
        );
        let mut export = None;
        if op == 29 {
            export = Some((
                "ics",
                ical::render(rows.into_iter().map(|r| r.event).collect())?,
            ))
        } else if op != 25 {
            if op == 30 && rows.is_empty() {
                return Err("Aucune occurrence à exporter.");
            }
            for r in rows {
                let line = r.display(w.zone);
                if op != 30 && text.len() + line.len() > 48_000 {
                    text.push_str("\r\nAffichage tronqué. Réduisez la période.");
                    break;
                }
                text.push_str("\r\n");
                text.push_str(&line);
            }
            if op == 30 {
                export = Some((
                    "html",
                    ical::printable("Calendrier des interventions", &text)?,
                ));
                text.truncate(text.find("\r\nInterventions").unwrap_or(text.len()))
            }
        }
        Ok(Report { text, export })
    }

    pub fn check_visits(&self, visits: &[(String, Instant, Instant)]) -> Result<String> {
        let from = visits.iter().map(|x| x.1).min().ok_or(EDIT)?;
        let to = visits.iter().map(|x| x.2).max().ok_or(EDIT)?;
        if to - from > TimeDelta::days(94) || visits.iter().any(|(_, a, b)| b <= a) {
            return Err(RANGE);
        }
        let rows = self.period(from, to, true)?;
        let mut lines = Vec::new();
        let mut warnings = 0;
        for (i, (tech, a, b)) in visits.iter().enumerate() {
            let ids = rows
                .iter()
                .flat_map(|r| &r.people)
                .filter(|k| k.to_uppercase() == *tech)
                .collect::<std::collections::BTreeSet<_>>();
            let prefix = format!("Étape {} • {tech}", i + 1);
            if ids.len() != 1 {
                lines.push(format!(
                    "{prefix} • identité inconnue ou ambiguë sur cette période."
                ));
                warnings += 1;
                continue;
            }
            let who = ids.first().ok_or(EDIT)?;
            for row in &rows {
                if row.blocks(who, *a, *b) {
                    warnings += 1;
                    if lines.len() < 100 {
                        lines.push(format!(
                            "{prefix} • chevauchement avec {} • {} • {}",
                            row.kind, row.event.title, row.event.key
                        ))
                    }
                }
            }
        }
        lines.truncate(100);
        Ok(format!(
            "{SCOPE}\r\n{} étape(s), {warnings} alerte(s) • 100 premières au maximum, trajets inclus. Contrôle indicatif, aucune réservation.\r\n{}",
            visits.len(),
            lines.join("\r\n")
        ))
    }
    pub fn withdrawal(&self, id: &str) -> Result<(String, String)> {
        if self.conflicts.contains_key(id) {
            return Err(CONFLICT);
        }
        let p = self
            .pending
            .get(id)
            .filter(|p| p.item.kind == "calendar-intervention")
            .ok_or("Aucune proposition de calendrier à retirer.")?;
        Ok((p.mutation_id.clone(), p.item.title.clone()))
    }
    pub fn discard(&mut self, id: &str, token: &str) -> Result<()> {
        if self.withdrawal(id)?.0 != token {
            return Err("La proposition a changé.");
        }
        self.pending.remove(id);
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const PERIOD: &str = "2026-10-26;2026-10-26;UTC";
    fn at(offset: i64) -> Instant {
        parse_local("2026-10-26T08:00").unwrap().and_utc() + TimeDelta::minutes(offset)
    }
    fn sample(i: usize) -> Row {
        let (state, m, d, people, tickets) = match i {
            0 => (
                "planned",
                0,
                30,
                vec!["A", "B"],
                vec!["site-101", "site-102"],
            ),
            1 => ("done", 30, 90, vec!["B"], vec!["site-102"]),
            2 => ("cancelled", 100, 60, vec!["C"], vec!["site-103"]),
            3 => ("confirmed", 130, 60, vec!["A"], vec![]),
            4 => ("planned", 200, 60, vec![], vec![]),
            _ => panic!(),
        };
        let v = json!({"allDay":false,"timeZoneId":"UTC","title":format!("Essai {}",i+1),"state":state,
            "kind":if i==3{"unavailability"}else{"intervention"},"participantKeys":people,"tickets":tickets.into_iter().map(|k|json!({"key":k})).collect::<Vec<_>>(),
            "reminderMinutes":(i==0).then_some(15),"location":"","travelBeforeMinutes":10,"travelAfterMinutes":5});
        Row::read(
            &v,
            format!("event-{}", i + 1),
            i as u64 + 1,
            at(m).naive_utc(),
            at(m + d).naive_utc(),
            false,
        )
        .unwrap()
    }
    #[test]
    fn reference_631_summary_and_ics_fields() {
        let fixture: V =
            serde_json::from_str(include_str!("../../../../parity/agenda.json")).unwrap();
        for case in fixture["summary"].as_array().unwrap() {
            let rows = case["indices"]
                .as_array()
                .unwrap()
                .iter()
                .map(|i| sample(i.as_u64().unwrap() as usize))
                .collect::<Vec<_>>();
            let actual = json!(summary(&rows));
            assert_eq!(case["expected"].as_object().unwrap().len(), 9);
            for (k, v) in case["expected"].as_object().unwrap() {
                let name = k[..1].to_lowercase() + &k[1..];
                assert_eq!(
                    actual[&name].as_f64().unwrap(),
                    v.as_f64().unwrap(),
                    "{name}"
                );
            }
        }
        let file =
            String::from_utf8(ical::render((0..5).map(|i| sample(i).event).collect()).unwrap())
                .unwrap();
        let fields = [
            "SEQUENCE:",
            "DTSTART:",
            "DTEND:",
            "SUMMARY:",
            "STATUS:",
            "TRIGGER:",
        ];
        let lines = file
            .lines()
            .filter(|l| fields.iter().any(|k| l.starts_with(k)))
            .collect::<Vec<_>>();
        assert_eq!(json!(lines), fixture["export"]);
    }
    #[test]
    fn reminders_and_slots_honor_travel_absences_and_boundary_minutes() {
        let rows = (0..5).map(sample).collect::<Vec<_>>();
        assert!(
            !rows[0].due(at(-16))
                && rows[0].due(at(-15))
                && rows[0].due(at(29))
                && !rows[0].due(at(30))
        );
        assert!(!rows[0].blocks("A", at(-30), at(-10)));
        assert!(rows[0].blocks("B", at(30), at(31)));
        assert!(!rows[2].blocks("C", at(100), at(120)));
        let w = Window::parse(&["2026-10-26", "2026-10-26", "UTC"]).unwrap();
        let r = suggestions(&w, &rows, "A", "60", at(90), &Roster::default()).unwrap();
        assert!(r.contains("11:15") && !r.contains("09:30") && !r.contains("11:00"));
        assert!(suggestions(&w, &rows, "X", "60", at(0), &Roster::default()).is_err());
        assert!(Window::parse(&["2026-01-01", "2026-12-31", "UTC"]).is_err());
    }
    #[test]
    fn reference_631_working_intervals_exceptions_and_travel() {
        let data: V =
            serde_json::from_str(include_str!("../../../../parity/availability.json")).unwrap();
        let w = Window::parse(&["2026-10-26", "2026-10-26", "UTC"]).unwrap();
        for row in data.as_array().unwrap() {
            let mut r = Roster::default();
            r.update(38, &format!("0\n{}", row["resource"])).unwrap();
            let result = suggestions(&w, &[sample(0)], "A", "60", at(-480), &r);
            let expected = row["starts"].as_array().unwrap();
            if expected.is_empty() {
                assert!(result.is_err(), "{row}");
                continue;
            }
            let actual = result.unwrap();
            let starts = actual
                .lines()
                .filter_map(|s| s.split_once(" → ").map(|(start, _)| start))
                .collect::<Vec<_>>();
            assert_eq!(json!(starts), row["starts"], "{row}");
        }
    }
    #[test]
    fn resource_without_appointments_zone_weekend_and_boundaries() {
        let mut r = Roster::default();
        r.update(38,"0\n{\"key\":\"A\",\"label\":\"Alice\",\"timeZoneId\":\"Romance Standard Time\",\"active\":true,\"workPeriods\":[{\"day\":6,\"startMinute\":600,\"endMinute\":660}]}").unwrap();
        let w = |tz: &str| Window::parse(&["2026-10-31", "2026-10-31", tz]).unwrap();
        assert!(suggestions(&w("UTC"), &[], "A", "60", at(0), &r).is_err());
        let s = suggestions(&w("Europe/Paris"), &[], "A", "60", at(0), &r).unwrap();
        assert!(s.contains("10:00") && !s.contains("10:15"));
        assert!(suggestions(&w("Europe/Paris"), &[], "A", "61", at(0), &r).is_err());
    }
    fn fixture() -> (Cache, String) {
        let mut c = Cache::default();
        c.meeting(16,"Visite <essai>\n2026-10-25;2026-10-26;Europe/Paris;Alice;;;planned;daily;1;3\nNOTE_NE_PAS_EXPORTER").unwrap();
        let (id, mut p) = c.pending.pop_first().unwrap();
        p.item.central_revision = 7;
        let mut v = payload(&p.item).unwrap();
        v["tickets"] = json!([{"key":"site-101","id":"101"}]);
        p.item.payload = Some(serde_json::value::to_raw_value(&v).unwrap());
        c.items.insert(id.clone(), p.item);
        (c, id)
    }
    #[test]
    fn overlay_exceptions_tombstones_and_private_fields() {
        let (mut c, id) = fixture();
        let day = "2026-10-26;2026-10-26;Europe/Paris";
        let ticket = |c: &Cache, k: &str| c.agenda(27, &format!("{day};{k}"), at(0)).unwrap().text;
        assert!(
            ticket(&c, "site-101").contains("1 intervention(s)")
                && !ticket(&c, "other-101").contains("Visite")
        );
        for op in [29, 30] {
            let file =
                String::from_utf8(c.agenda(op, day, at(0)).unwrap().export.unwrap().1).unwrap();
            assert!(!file.contains("NOTE_NE_PAS_EXPORTER"));
            assert!(file.contains(if op == 29 {
                "DTEND;VALUE=DATE:20261027"
            } else {
                "&lt;essai&gt;"
            }))
        }
        c.meeting(23, &format!("{id};7\n2026-10-26T00:00")).unwrap();
        assert!(ticket(&c, "site-101").contains("1 annulation(s)"));
        assert!(c.discard(&id, "stale").is_err());
        let token = c.withdrawal(&id).unwrap().0;
        c.discard(&id, &token).unwrap();
        assert!(c.discard(&id, &token).is_err());
        c.meeting(
            22,
            &format!("{id};7\n2026-10-26T00:00;2026-10-31T10:00;2026-10-31T11:00"),
        )
        .unwrap();
        assert!(ticket(&c, "site-101").contains("0 occurrence(s)"));
        assert!(
            c.agenda(26, "2026-10-31;2026-10-31;Europe/Paris", at(0))
                .unwrap()
                .text
                .contains("10:00")
        );
        c.pending.clear();
        assert!(c.meeting(32, &format!("{id};6")).is_err());
        c.meeting(32, &format!("{id};7")).unwrap();
        assert!(c.pending[&id].item.deleted && !c.items[&id].deleted);
        assert!(
            c.agenda(26, PERIOD, at(0))
                .unwrap()
                .text
                .contains("0 occurrence(s)")
        );
        c.conflicts.insert(id.clone(), c.items[&id].clone());
        assert!(c.agenda(25, PERIOD, at(0)).is_err());
        assert!(c.withdrawal(&id).is_err());
        let report = c.agenda(34, &id, at(0)).unwrap();
        let file = String::from_utf8(report.export.unwrap().1).unwrap();
        assert!(
            file.contains("central")
                && file.contains("local")
                && !file.contains("NOTE_NE_PAS_EXPORTER")
        );
    }
    #[test]
    fn projections_include_occurrences_after_the_fiftieth() {
        let mut c = Cache::default();
        c.meeting(
            16,
            "Tournée\n2026-09-01T10:00;2026-09-01T11:00;UTC;Alice;;;planned;daily;1;80",
        )
        .unwrap();
        assert!(
            c.agenda(26, PERIOD, at(0))
                .unwrap()
                .text
                .contains("1 intervention(s)")
        );
        assert!(
            c.agenda(26, "2026-10-26;2026-10-26;invalid", at(0))
                .is_err()
        );
    }
}
