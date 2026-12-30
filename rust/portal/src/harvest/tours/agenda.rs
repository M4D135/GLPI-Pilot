//! Read-only calendar projection of the saved tours in one verified browser
//! context. The caller supplies the corresponding catalog and local atlas.
//! No saved XML, free path, network request or other installation is consulted.
use super::*;
use crate::{document::hash, site::Site};
use chrono::{
    DateTime, LocalResult, NaiveDateTime, NaiveTime, Offset, SecondsFormat, TimeDelta, TimeZone,
    Utc,
};
use chrono_tz::{OffsetComponents, Tz};
use glpi_pilot::{calendar::format_local, history::parse_date, ticket::parse_query};
use serde_json::{Value, json};

const RECONCILE: &str =
    "Les tickets ou leurs lieux doivent être rapprochés du relevé courant avant le départ.";
const TOO_MANY: &str = "Plus de 25 000 occurrences : réduisez la période du calendrier.";

fn stamp(t: DateTime<Utc>) -> String {
    t.to_rfc3339_opts(SecondsFormat::Secs, false)
}

// Match ResolveLocal: a tour has no explicit disambiguating offset. Never
// advance to the next valid minute or silently choose the first occurrence.
fn resolve(t: NaiveDateTime, zone: Tz) -> std::result::Result<DateTime<Utc>, String> {
    resolve_wall(t, zone, None, zone.name())
}
pub(crate) fn resolve_wall(
    t: NaiveDateTime,
    zone: Tz,
    offset: Option<i32>,
    name: &str,
) -> std::result::Result<DateTime<Utc>, String> {
    match zone.from_local_datetime(&t) {
        LocalResult::Single(at) => Ok(at.to_utc()),
        LocalResult::None => Err(format!(
            "L’horaire {} n’existe pas dans le fuseau {name} (passage à l’heure d’été). Choisissez un autre horaire.",
            format_local(t)
        )),
        LocalResult::Ambiguous(a, b) => {
            if let Some(selected) = [a, b]
                .into_iter()
                .find(|at| Some(at.offset().fix().local_minus_utc() / 60) == offset)
            {
                return Ok(selected.to_utc());
            }
            let mut offsets = [a, b].map(|at| at.offset().fix().local_minus_utc() / 60);
            offsets.sort_unstable();
            Err(format!(
                "L’horaire {} apparaît deux fois dans le fuseau {name}. Précisez son décalage UTC en minutes ({} ou {}).",
                format_local(t),
                offsets[0],
                offsets[1]
            ))
        }
    }
}

fn invalid_time(
    tour: &Tour,
    stop: &Stop,
    key: &str,
    wall: NaiveDateTime,
    zone: Tz,
    reason: &str,
) -> Value {
    // The conflict spans 24 hours at BaseUtcOffset, even on a 23/25-hour day.
    let midnight = wall.date().and_time(NaiveTime::MIN);
    let offset = zone.offset_from_utc_datetime(&midnight).base_utc_offset();
    let start = (midnight - offset).and_utc();
    json!({
        "kind":"tour-time-invalid", "severity":"danger", "participantKey":stop.tech,
        "message":format!("La tournée « {} » comporte une visite dont l’horaire doit être corrigé : {reason}",tour.name),
        "occurrenceKeys":[key], "startUtc":stamp(start), "endUtc":stamp(start+TimeDelta::days(1))
    })
}

// Only the read-only ticket URLs emitted by the calendar catalog are admissible.
// The ID and installation are also checked independently against the ticket key.
fn ticket_url(url: &str, path: &str, id: &str) -> bool {
    if url.len() > 8192
        || url.contains(['#', '\\'])
        || url.chars().any(|c| c.is_control() || c.is_whitespace())
    {
        return false;
    }
    let Some(pairs) = url.strip_prefix(path).and_then(parse_query) else {
        return false;
    };
    let mut found = false;
    for (name, value) in pairs {
        match name.as_str() {
            "id" if value == id => found = true,
            "forcetab" | "_glpi_tab"
                if (1..=128).contains(&value.len())
                    && value
                        .bytes()
                        .all(|b| b.is_ascii_alphanumeric() || b"_$\\:.-".contains(&b)) => {}
            _ => return false,
        }
    }
    found
}

struct Catalog<'a> {
    installation: &'a str,
    places: &'a BTreeMap<String, String>,
    rows: HashMap<u64, Option<&'a Value>>,
}

impl<'a> Catalog<'a> {
    fn new(
        site: &'a Site,
        places: &'a BTreeMap<String, String>,
        catalog: &'a [Value],
    ) -> Result<Self> {
        let installation = site.home().trim_end_matches('/');
        let path = format!("{}front/ticket.form.php?", site.home());
        let mut rows = HashMap::new();
        for row in catalog {
            if row["installation"] != installation {
                continue;
            }
            let raw = row["id"].as_str().unwrap_or_default();
            let Ok(id) = raw.parse::<u64>() else { continue };
            if id == 0
                || raw != id.to_string()
                || row["key"] != team::ticket_key(site, id)?
                || !row["url"]
                    .as_str()
                    .is_some_and(|url| ticket_url(url, &path, raw))
                || row["title"]
                    .as_str()
                    .is_none_or(|title| title.encode_utf16().count() > 2000)
            {
                continue;
            }
            // Repeated canonical IDs are not independently attributable.
            rows.entry(id)
                .and_modify(|slot| *slot = None)
                .or_insert(Some(row));
        }
        Ok(Self {
            installation,
            places,
            rows,
        })
    }

    fn details(
        &self,
        tour: &Tour,
        stop: &Stop,
        visit: &Visit,
        finish: NaiveDateTime,
        end: DateTime<Utc>,
    ) -> Result<Details> {
        // Keep the IDs used by Book::contribution even for old, non-GUID atlas keys.
        let site_id = if analytics::guid(&stop.place) {
            stop.place.clone()
        } else {
            analytics::site_id(&format!("{}/pilot/{}", self.installation, stop.place))
        };
        let name = self
            .places
            .get(&stop.place)
            .filter(|s| !s.trim().is_empty());
        let mut address = "";
        let mut reconcile = name.is_none();
        let mut overdue = false;
        let mut tickets = Vec::with_capacity(stop.ids.len());
        for &id in &stop.ids {
            let Some(row) = self.rows.get(&id).copied().flatten() else {
                reconcile = true;
                tickets.push(json!({
                    "id":id.to_string(), "installation":self.installation,
                    "key":hash(format!("{}\n{id}",self.installation)),
                    "url":"", "title":format!("Ticket {id}")
                }));
                continue;
            };
            let current = row["siteId"].as_str().unwrap_or_default();
            let matches = name.is_some_and(|place| {
                if current.is_empty() {
                    plain(row["location"].as_str().unwrap_or_default()) == plain(place)
                } else {
                    current == site_id || current == stop.place
                }
            });
            if matches && !current.is_empty() && address.is_empty() {
                address = row["address"].as_str().unwrap_or_default();
                if address.len() > 8192 {
                    return Err(BAD);
                }
            }
            // The public catalog carries no private evidence fingerprint.
            reconcile |= !matches
                || status(row["status"].as_str().unwrap_or_default()) != tour.baseline[&id].status;
            let due = row["due"].as_str().unwrap_or_default().trim();
            overdue |= match DateTime::parse_from_rfc3339(due) {
                Ok(at) => end > at.to_utc(),
                Err(_) => parse_date(due).is_some_and(|at| finish > at),
            };
            tickets.push(json!({
                "key":row["key"], "id":row["id"], "installation":self.installation,
                "url":row["url"], "title":row["title"]
            }));
        }
        let mut warnings = Vec::new();
        if visit.late || overdue {
            warnings.push(if name.is_none() {
                "Lieu retiré du référentiel"
            } else if visit.late {
                "Fin après la fenêtre prévue"
            } else {
                "Intervention après une échéance de ticket"
            });
        }
        if reconcile {
            warnings.push(RECONCILE);
        }
        let location = match name {
            Some(s) => format!("{s} · commune non renseignée"),
            None => "Site retiré ou rattachement modifié".to_owned(),
        };
        Ok(Details {
            site_id,
            location,
            address: address.to_owned(),
            tickets,
            warnings,
        })
    }
}

struct Details {
    site_id: String,
    location: String,
    address: String,
    tickets: Vec<Value>,
    warnings: Vec<&'static str>,
}

impl Book {
    /// The caller loads this book with Store::tours(role, verified_scope).
    /// The native local format does not yet persist a separate zone per tour.
    pub(crate) fn calendar_stops(
        &self,
        from: DateTime<Utc>,
        to: DateTime<Utc>,
        zone: &str,
        catalog: &[Value],
        home: &str,
        places: &BTreeMap<String, String>,
    ) -> Result<(Vec<Value>, Vec<Value>)> {
        if from >= to
            || !(1..=9999).contains(&from.year())
            || !(1..=9999).contains(&to.year())
            || self.key.len() != 64
            || !self.key.bytes().all(|b| b.is_ascii_hexdigit())
        {
            return Err(BAD);
        }
        let site = Site::parse(home).ok_or(BAD)?;
        let tz = zone
            .parse::<Tz>()
            .map_err(|_| "Ce fuseau horaire n’est pas disponible sur ce poste.")?;
        self.validate(&self.key)?;
        if self.saved.is_empty() {
            return Ok((vec![], vec![]));
        }
        let catalog = Catalog::new(&site, places, catalog)?;
        let first = (from.with_timezone(&tz).date_naive() - TimeDelta::days(2)).to_string();
        let last = (to.with_timezone(&tz).date_naive() + TimeDelta::days(2)).to_string();
        let mut events = Vec::new();
        let mut issues = Vec::new();
        let mut size = 0usize;
        for tour in &self.saved {
            if !tour.stops.iter().any(|s| s.date >= first && s.date < last) {
                continue;
            }
            let state = match tour.state {
                State::Draft => "planned",
                State::Ready => "confirmed",
                State::Done => "done",
            };
            // Compute the entire tour first: previous visits outside the window
            // still advance the clock of their own technician for that day.
            let schedule = tour.schedule(None);
            let mut visits = tour
                .stops
                .iter()
                .zip(&schedule.visits)
                .enumerate()
                .map(|(i, (stop, visit))| {
                    let date =
                        NaiveDate::parse_from_str(&stop.date, "%Y-%m-%d").map_err(|_| BAD)?;
                    let midnight = date.and_time(NaiveTime::MIN);
                    let wall = |m: u32| midnight + TimeDelta::minutes(i64::from(m));
                    Ok((i, stop, visit, wall(visit.start), wall(visit.finish)))
                })
                .collect::<Result<Vec<_>>>()?;
            visits.sort_by_key(|&(i, _, _, at, _)| (at, i));
            for (i, stop, visit, wall, finish) in visits {
                let stop_id = analytics::site_id(&format!("{}/{i}", tour.id));
                let key = format!("tour:{}:stop:{stop_id}", tour.id);
                let times =
                    resolve(wall, tz).and_then(|start| resolve(finish, tz).map(|end| (start, end)));
                let (list, record) = match times {
                    Err(reason) => (
                        &mut issues,
                        invalid_time(tour, stop, &key, wall, tz, &reason),
                    ),
                    Ok((start, end)) => {
                        if end <= from || start >= to {
                            continue;
                        }
                        if start >= end {
                            return Err(BAD);
                        }
                        let d = catalog.details(tour, stop, visit, finish, end)?;
                        let local = format_local(wall);
                        let event = json!({
                            "key":key, "interventionId":format!("tour:{}",tour.id), "revision":0,
                            "originalStartLocal":local, "startLocal":local, "endLocal":format_local(finish),
                            "startUtc":stamp(start),"endUtc":stamp(end),"timeZoneId":zone,
                            "title":format!("{} · {}", tour.name,d.location),"kind":"intervention","state":state,
                            "allDay":false,"participantKeys":[stop.tech],"tickets":d.tickets,"siteId":d.site_id,
                            "location":d.location,"address":d.address,"remote":false,
                            "notes":"","contact":"","equipment":"","requiredSkills":[],
                            "travelBeforeMinutes":stop.travel,"travelAfterMinutes":0,"reminderMinutes":null,
                            "source":"tour","cityId":"","tourId":tour.id,"stopId":stop_id,
                            "readOnly":true,"recurring":false,"exception":false,"warnings":d.warnings,
                            "durationMinutes":(end-start).num_minutes()
                        });
                        (&mut events, event)
                    }
                };
                size = size.saturating_add(record.to_string().len());
                if size > 16 * 1024 * 1024 || list.len() >= 25_000 {
                    return Err(TOO_MANY);
                }
                list.push(record);
            }
        }
        Ok((events, issues))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    const HOME: &str = "https://glpi.example.invalid/help";
    const PARIS: &str = "Europe/Paris";

    fn instant(s: &str) -> DateTime<Utc> {
        DateTime::parse_from_rfc3339(s).unwrap().to_utc()
    }

    fn fixture(date: &str, minute: u32) -> Book {
        let mut book = Book::new(&"a".repeat(64));
        book.keep(&Tour {
            id: "1".repeat(32),
            name: "Essai".into(),
            date: date.into(),
            begin: minute - 15,
            end: 1200,
            back: 10,
            state: State::Ready,
            stops: vec![Stop {
                place: "PAR".into(),
                ids: vec![101],
                tech: "ALICE".into(),
                date: date.into(),
                travel: 15,
                work: 30,
                earliest: None,
                latest: None,
                locked: false,
            }],
            baseline: BTreeMap::from([(
                101,
                Evidence {
                    status: 1,
                    stamp: "f".repeat(64),
                },
            )]),
            history: vec!["Journal interne".into()],
        })
        .unwrap();
        book
    }

    fn places() -> BTreeMap<String, String> {
        BTreeMap::from([("PAR".into(), "Paris".into())])
    }

    fn row(home: &str) -> Value {
        let site = Site::parse(home).unwrap();
        json!({
            "key":team::ticket_key(&site, 101).unwrap(),"id":"101","installation":home,
            "url":format!("{}&forcetab=Ticket%241",site.ticket(101)), "title":"Écran",
            "siteId":analytics::site_id(&format!("{home}/pilot/PAR")), "address":"2 rue du Test",
            "status":"Nouveau", "due":"", "conversation":"Privé"
        })
    }

    #[test]
    fn tour_windows_match_reference_including_both_dst_transitions() {
        let reference: Value =
            serde_json::from_str(include_str!("../../../../parity/tours.json")).unwrap();
        for sample in reference["windows"].as_array().unwrap() {
            let date = sample["date"].as_str().unwrap();
            let book = fixture(date, minutes(sample["start"].as_str().unwrap()).unwrap());
            let start = instant(&format!("{date}T00:00:00Z"));
            let (events, issues) = book
                .calendar_stops(
                    start,
                    start + TimeDelta::days(1),
                    PARIS,
                    &[],
                    HOME,
                    &places(),
                )
                .unwrap();
            if sample["ok"] == true {
                assert!(issues.is_empty());
                assert_eq!(events.len(), 1);
                let mut times = Vec::new();
                for (field, label) in [("startUtc", "DTSTART"), ("endUtc", "DTEND")] {
                    let utc = instant(events[0][field].as_str().unwrap());
                    times.push(format!("{label}:{}", utc.format("%Y%m%dT%H%M%SZ")));
                }
                assert_eq!(json!(times), sample["times"]);
            } else {
                assert!(events.is_empty());
                assert_eq!(issues.len(), 1);
                let issue = &issues[0];
                assert_eq!(issue["kind"], "tour-time-invalid");
                assert_eq!(issue["participantKey"], "ALICE");
                assert_eq!(issue["startUtc"], stamp(start - TimeDelta::hours(1)));
                assert_eq!(issue["endUtc"], stamp(start + TimeDelta::hours(23)));
                let expected = if date.contains("-03-") {
                    "n’existe pas"
                } else {
                    "60 ou 120"
                };
                assert!(issue["message"].as_str().unwrap().contains(expected));
            }
        }
    }

    #[test]
    fn tour_links_are_read_only_scoped_and_half_open() {
        let book = fixture("2026-10-26", 555);
        let start = instant("2026-10-26T08:15:00Z");
        let end = start + TimeDelta::minutes(30);
        let rows = [row(HOME)];
        let get = |a, b| {
            book.calendar_stops(a, b, PARIS, &rows, HOME, &places())
                .unwrap()
                .0
        };
        assert!(get(start - TimeDelta::hours(1), start).is_empty());
        assert!(get(end, end + TimeDelta::hours(1)).is_empty());
        let events = get(start + TimeDelta::minutes(2), end);
        assert_eq!(events.len(), 1);
        let v = &events[0];
        let id = "1".repeat(32);
        let stop = &hash(format!("{id}/0"))[..32];
        assert_eq!(v["key"], format!("tour:{id}:stop:{stop}"));
        assert_eq!(v["title"], "Essai · Paris · commune non renseignée");
        assert_eq!(v["address"], "2 rue du Test");
        assert_eq!(v["state"], "confirmed");
        assert_eq!(v["source"], "tour");
        assert_eq!(v["readOnly"], true);
        assert_eq!(v["startUtc"], stamp(start));
        assert_eq!(v["endUtc"], stamp(end));
        assert_eq!(v["travelBeforeMinutes"], 15);
        assert_eq!(v["durationMinutes"], 30);
        assert_eq!(v["participantKeys"], json!(["ALICE"]));
        assert_eq!(v["warnings"], json!([]));
        assert_eq!(v["tickets"][0]["title"], "Écran");
        assert_eq!(v["tickets"][0].as_object().unwrap().len(), 5);
        assert!(!v.to_string().contains("Journal interne"));
        assert!(!v.to_string().contains("Privé"));
    }

    #[test]
    fn tour_never_borrows_a_ticket_from_another_installation_or_ambiguous_link() {
        let book = fixture("2026-10-26", 555);
        let start = instant("2026-10-26T08:00:00Z");
        let end = start + TimeDelta::days(1);
        let mut unsafe_url = row(HOME);
        unsafe_url["url"] = json!(format!("{HOME}/front/ticket.form.php?id=101&action=delete"));
        let mut wrong_key = row(HOME);
        wrong_key["key"] = json!("c".repeat(64));
        for rows in [
            vec![row("https://glpi.example.invalid/other")],
            vec![unsafe_url],
            vec![wrong_key],
            vec![row(HOME), row(HOME)],
            vec![],
        ] {
            let (events, _) = book
                .calendar_stops(start, end, PARIS, &rows, HOME, &places())
                .unwrap();
            assert_eq!(
                events[0]["tickets"][0],
                json!({
                    "id":"101","installation":HOME,"key":hash(format!("{HOME}\n101")),
                    "title":"Ticket 101","url":""
                })
            );
            assert_eq!(events[0]["warnings"], json!([RECONCILE]));
            assert_eq!(events[0]["address"], "");
        }
        assert!(
            book.calendar_stops(start, end, PARIS, &[], "file:///test", &places())
                .is_err()
        );
        assert!(
            book.calendar_stops(start, end, "invalid", &[], HOME, &places())
                .is_err()
        );
        assert!(
            book.calendar_stops(end, start, PARIS, &[], HOME, &places())
                .is_err()
        );
    }

    #[test]
    fn tour_keeps_wait_time_and_deadlines_and_reconciles_changed_status() {
        let mut book = fixture("2026-10-26", 555);
        let start = instant("2026-10-26T08:00:00Z");
        let end = start + TimeDelta::days(1);
        let mut ticket = row(HOME);
        ticket["due"] = json!("26/10/2026 10:00");
        ticket["status"] = json!("Résolu");
        let rows = [ticket];
        let project = |book: &Book| {
            book.calendar_stops(start, end, PARIS, &rows, HOME, &places())
                .unwrap()
                .0
        };
        book.saved[0].state = State::Draft;
        book.saved[0].stops[0].earliest = Some(580);
        let events = project(&book);
        assert_eq!(events[0]["state"], "planned");
        assert_eq!(events[0]["startLocal"], "2026-10-26T09:40");
        assert_eq!(events[0]["endLocal"], "2026-10-26T10:10");
        assert_eq!(
            events[0]["warnings"],
            json!(["Intervention après une échéance de ticket", RECONCILE])
        );
        book.saved[0].state = State::Done;
        book.saved[0].stops[0].latest = Some(605);
        let events = project(&book);
        assert_eq!(events[0]["state"], "done");
        assert_eq!(
            events[0]["warnings"],
            json!(["Fin après la fenêtre prévue", RECONCILE])
        );
    }
}
