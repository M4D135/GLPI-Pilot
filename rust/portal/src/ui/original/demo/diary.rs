//! Calendar in the isolated exercise. Dates are wall times in Europe/Paris.
//! The seed is fixed at creation, while the upcoming/past boundary follows the clock.
pub(in crate::ui::original) mod live;
use super::{BAD, BTreeSet, Demo, Local, Value, catalog, json};
use chrono::{DateTime, Datelike, Days, NaiveDate, NaiveDateTime, TimeDelta, Utc, Weekday};
use chrono_tz::Europe::Paris;
use glpi_pilot::calendar::{self, Recurrence, format_local, resolve_local};
const ERR_DATE: &str = "Date du calendrier invalide (AAAA-MM-JJ, entre 2000 et 2100).";
const ERR_TABLE: &str =
    "Le relevé de démonstration est incomplet ou ne correspond pas au modèle attendu.";
const ERR_UNSUPPORTED: &str =
    "Filtre du calendrier non pris en charge par la génération de démonstration.";
const ERR_RANGE_93: &str = "La vue accepte une période de 1 à 93 jours, avec une fin exclusive.";
const ERR_RANGE_732: &str = "La vue accepte une période de 1 à 732 jours, avec une fin exclusive.";

fn parse_date(value: &Value) -> Result<NaiveDate, &'static str> {
    let Some(text) = value.as_str() else {
        return Err(ERR_DATE);
    };
    NaiveDate::parse_from_str(text, "%Y-%m-%d")
        .ok()
        .filter(|day| (2000..=2100).contains(&day.year()) && day.to_string() == text)
        .ok_or(ERR_DATE)
}

fn window(args: &Value, at: NaiveDateTime, linked: bool) -> Local<(NaiveDate, NaiveDate)> {
    if !args.is_object()
        || args.get("timeZoneId").is_some_and(|z| z != "Europe/Paris")
        || args.get("siteId").is_some_and(|v| v != "")
    {
        return Err(ERR_UNSUPPORTED);
    }
    let from = match args.get("from") {
        Some(v) => parse_date(v)?,
        None if linked => at.date().checked_sub_days(Days::new(365)).ok_or(ERR_DATE)?,
        None => at.date(),
    };
    let to = match args.get("to") {
        Some(v) => parse_date(v)?,
        None if linked => at.date().checked_add_days(Days::new(366)).ok_or(ERR_DATE)?,
        None => from.checked_add_days(Days::new(7)).ok_or(ERR_DATE)?,
    };
    if !(2000..=2100).contains(&from.year()) || !(2000..=2100).contains(&to.year()) {
        return Err(ERR_DATE);
    }
    let days = (to - from).num_days();
    if !(1..=if linked { 732 } else { 93 }).contains(&days) {
        return Err(if linked { ERR_RANGE_732 } else { ERR_RANGE_93 });
    }
    Ok((from, to))
}
fn first_day(at: NaiveDateTime) -> Result<NaiveDate, &'static str> {
    let mut day = at.date().checked_add_days(Days::new(1)).ok_or(ERR_DATE)?;
    while matches!(day.weekday(), Weekday::Sat | Weekday::Sun) {
        day = day.checked_add_days(Days::new(1)).ok_or(ERR_DATE)?;
    }
    if !(2000..=2100).contains(&day.year()) {
        return Err(ERR_DATE);
    }
    Ok(day)
}

mod edit;
pub(super) use edit::Book;
#[derive(Clone)]
struct Visit {
    rev: u64,
    series: bool,
    extra: Value,
    id: String,
    key: String,
    title: String,
    start: NaiveDateTime,
    end: NaiveDateTime,
    start_utc: DateTime<Utc>,
    end_utc: DateTime<Utc>,
    person: [String; 1],
    kind: &'static str,
    state: &'static str,
    row: Option<usize>,
    tickets: Vec<String>,
}
impl Visit {
    fn value(&self, d: &Demo) -> Value {
        let linked = self.row.is_some();
        let tickets = self
            .row
            .map(|i| d.calendar_ticket(i))
            .into_iter()
            .collect::<Vec<_>>();
        let location = self.row.map_or("", |i| d.table.rows()[i][19].as_str());
        let recurrence = self
            .series
            .then(|| json!({"frequency":"weekly","interval":1,"count":4,"weekDays":[],"until":""}));
        let mut data = json!({"key":self.key,"id":self.id,"interventionId":self.id,"title":self.title,"revision":self.rev,
    "startLocal":format_local(self.start),"endLocal":format_local(self.end),"startUtc":self.start_utc.to_rfc3339(),"endUtc":self.end_utc.to_rfc3339(),
    "originalStartLocal":format_local(self.start),"kind":self.kind,"state":self.state,"participantKeys":self.person,"tickets":tickets,
    "siteId":"","location":location,"address":"","allDay":false,"remote":false,"timeZoneId":"Europe/Paris",
    "notes":if linked{"Intervention entièrement fictive. Essayez le déplacement, la modification et l'annulation."}else{"Indisponibilité fictive pour essayer le contrôle des conflits."},
    "contact":if linked{"Contact fictif du site"}else{""},"equipment":if linked{"Matériel de formation"}else{""},
    "travelBeforeMinutes":if linked{15}else{0},"travelAfterMinutes":0,"reminderMinutes":(linked&&self.state!="done").then_some(30),
    "source":"calendar","recurrence":recurrence,"exceptions":[],"requiredSkills":[],"history":[],
    "warnings":[if self.series{"Les séries sont en lecture seule dans cette démonstration."}else{"Démonstration locale. Les changements seront effacés à la sortie."}]});
        if let (Some(map), Some(extra)) = (data.as_object_mut(), self.extra.as_object()) {
            map.extend(extra.clone());
        }
        data
    }
}
fn summary(items: &[Visit]) -> calendar::CalendarSummary {
    let participants = items
        .iter()
        .map(|v| [v.person[0].as_str()])
        .collect::<Vec<_>>();
    let links = items
        .iter()
        .map(|v| v.tickets.iter().map(String::as_str).collect::<Vec<_>>())
        .collect::<Vec<_>>();
    let events = items
        .iter()
        .enumerate()
        .map(|(i, v)| calendar::Occurrence {
            key: &v.key,
            kind: v.kind,
            state: v.state,
            participants: &participants[i],
            tickets: &links[i],
            site_id: "",
            start_utc: v.start_utc,
            end_utc: v.end_utc,
        })
        .collect::<Vec<_>>();
    calendar::summarize(&events)
}
fn resources(d: &Demo) -> Vec<Value> {
    let periods=(1..=5).flat_map(|day|[(540,720),(780,1020)].map(|(start,end)|json!({"day":day,"startMinute":start,"endMinute":end,"capacityMinutes":end-start}))).collect::<Vec<_>>();
    d.seed_people.iter().chain(&d.people.created).map(|(key,label)|d.conflits.resource(key).cloned().unwrap_or_else(||json!({"key":key,"label":label,"timeZoneId":"Europe/Paris","teamKeys":[],"active":true,"workPeriods":periods,"capacityDays":[],"capacityKnown":true}))).collect()
}
impl Demo {
    fn visits(&self) -> Local<Vec<Visit>> {
        let people = self.seed_people.iter().collect::<Vec<_>>();
        if people.len() != 6 || self.table.rows().len() < 6 {
            return Err(ERR_TABLE);
        }
        let day = first_day(self.opened)?;
        let mut out = Vec::new();
        for index in 0..=6 {
            let absence = index == 6;
            let (person, name) = people[if absence { 1 } else { index }];
            let row = (!absence).then_some(index);
            let title = if absence {
                format!("Démonstration · formation de {name}")
            } else {
                let record = &self.table.rows()[index];
                let mut parts = record[1].split(" · ");
                let case_title = match (parts.next(), parts.next(), parts.next(), parts.next()) {
                    (Some(site), Some(title), Some(marker), None)
                        if site == record[19]
                            && !title.is_empty()
                            && marker.starts_with("cas fictif ") =>
                    {
                        title
                    }
                    _ => return Err(ERR_TABLE),
                };
                format!("Démonstration · {case_title}")
            };
            let base = if index < 2 {
                day.checked_sub_days(Days::new(7)).ok_or(ERR_DATE)?
            } else if absence {
                day.succ_opt().ok_or(ERR_DATE)?
            } else {
                day
            };
            let hour = 9 + ((index % 3) * 2) as u32;
            let first = base.and_hms_opt(hour, 0, 0).ok_or(ERR_DATE)?;
            let rule = (index == 5).then_some(Recurrence {
                count: Some(4),
                ..Default::default()
            });
            let id = format!("{}{:02x}", self.instance.get(..30).ok_or(BAD)?, index);
            for start in calendar::starts(
                &format_local(first),
                rule.as_ref(),
                first + TimeDelta::weeks(3),
            )? {
                let end = start + TimeDelta::hours(if absence { 3 } else { 1 });
                out.push(Visit {
                    rev: 1,
                    series: index == 5,
                    extra: Value::Null,
                    key: format!("{id}:{}", format_local(start)),
                    id: id.clone(),
                    title: title.clone(),
                    start,
                    end,
                    start_utc: resolve_local(start, &Paris, None)?,
                    end_utc: resolve_local(end, &Paris, None)?,
                    kind: if absence {
                        "unavailability"
                    } else {
                        "intervention"
                    },
                    state: if index < 2 { "done" } else { "planned" },
                    person: [person.clone()],
                    row,
                    tickets: row.map(|i| self.key(i)).into_iter().collect(),
                });
            }
        }
        self.book.overlay(&mut out);
        out.sort_by(|a, b| a.start.cmp(&b.start).then_with(|| a.key.cmp(&b.key)));
        Ok(out)
    }
    pub(super) fn tour_bookings(&self) -> Local<Vec<(String, i64, i64, String)>> {
        Ok(self
            .visits()?
            .into_iter()
            .filter(|v| !matches!(v.state, "cancelled" | "done"))
            .map(|v| {
                (
                    v.person[0].clone(),
                    v.start_utc.timestamp(),
                    v.end_utc.timestamp(),
                    v.title,
                )
            })
            .collect())
    }
    pub(super) fn planned_rows(&self) -> Local<BTreeSet<usize>> {
        Ok(self
            .visits()?
            .into_iter()
            .filter(|v| !matches!(v.state, "cancelled" | "done"))
            .filter_map(|v| v.row)
            .collect())
    }
    pub(super) fn diary(
        &self,
        op: &str,
        args: &Value,
        rev: u64,
        search: Option<&BTreeSet<usize>>,
        at: NaiveDateTime,
    ) -> Local<Value> {
        let mut items = self.visits()?;
        if op == "calendar.item" {
            let first = items
                .iter()
                .find(|i| args["id"] == i.id)
                .ok_or("Cette intervention n’existe plus dans le planning. Actualisez la vue.")?;
            return Ok(
                json!({"intervention":first.value(self),"revision":first.rev,"pending":false,"conflicts":0,"deleted":false,"history":[]}),
            );
        }
        let linked = op == "calendar.forTicket";
        let (from, to) = window(args, at, linked)?;
        let people = catalog::technicians(args, &self.people.identity)?;
        let ticket = if linked || args.get("ticketKey").is_some_and(|k| k != "") {
            Some(self.opened_index(args)?)
        } else {
            None
        };
        items.retain(|v| {
            v.start.date() < to
                && (v.end.date() > from
                    || v.end.date() == from && v.end.time() != chrono::NaiveTime::MIN)
                && (people.is_empty() || people.contains(&v.person[0].as_str()))
                && ticket.is_none_or(|i| v.row == Some(i))
        });
        let before = items.len();
        if let Some(keys) = search {
            items.retain(|v| v.row.is_none_or(|i| keys.contains(&i)))
        }
        let upcoming = items
            .iter()
            .filter(|v| v.end >= at && v.state != "cancelled")
            .take(if linked { 8 } else { 12 })
            .map(|v| v.value(self))
            .collect::<Vec<_>>();
        if linked {
            let past = items
                .iter()
                .rev()
                .filter(|v| v.end < at || matches!(v.state, "done" | "cancelled"))
                .take(5)
                .map(|v| v.value(self))
                .collect::<Vec<_>>();
            let count = items.iter().map(|v| &v.id).collect::<BTreeSet<_>>().len();
            return Ok(
                json!({"past":past,"upcoming":upcoming,"total":items.len(),"linkedInterventions":count,"from":from.to_string(),"to":to.to_string()}),
            );
        }
        let mine = args["scope"] == "mine";
        let mut issues = vec![];
        if op == "calendar.get" {
            let complete = self.visits()?;
            let mut seen = BTreeSet::new();
            for entry in &items {
                for issue in self.constraints(entry, &complete) {
                    if seen.insert(issue.to_string()) {
                        issues.push(issue)
                    }
                }
            }
        }
        let mut reply = json!({"summary":summary(&items),"upcoming":upcoming,"issues":issues,"revision":rev,"timeZoneId":"Europe/Paris",
       "sync":{"enabled":false,"simulated":true,"pending":0,"conflicts":0},"personalTechnician":self.people.identity,"identityRequired":mine&&self.people.identity.is_empty()});
        if op == "calendar.get" {
            let backlog=self.calendar_tickets(&json!({"unplanned":true,"limit":100,"technicians":args.get("technicians").cloned().unwrap_or(json!([])),"scope":if mine{"mine"}else{"all"}}),search,rev)?;
            let rows = items.iter().map(|v| v.value(self)).collect::<Vec<_>>();
            let view = json!({"from":from.to_string(),"to":to.to_string(),"scope":if mine{"mine"}else{"all"},"sourceRevision":rev,"sourceLoaded":true,
       "occurrences":rows,"outsideSearch":before-items.len(),"resources":resources(self),"teams":[],"sites":[],"cities":[],"newer":0,"dueReminders":[],
       "backlog":backlog["tickets"],"backlogTotal":backlog["total"]});
            reply
                .as_object_mut()
                .ok_or(BAD)?
                .extend(view.as_object().ok_or(BAD)?.clone());
        }
        Ok(reply)
    }
}
#[cfg(test)]
mod tests {
    use super::super::Demo;
    use chrono::NaiveDate;
    use serde_json::{Value, json};
    fn exercise() -> Demo {
        Demo::at(
            Value::Null,
            NaiveDate::from_ymd_opt(2024, 3, 1)
                .unwrap()
                .and_hms_opt(8, 0, 0)
                .unwrap(),
        )
        .unwrap()
    }
    fn fetch(d: &mut Demo, op: &str, args: Value) -> Result<Value, &'static str> {
        let s = d.describe(json!({"revision":33}));
        if !op.starts_with("calendar.") {
            return d.read(op, &args, &s, &Value::Null, 33);
        }
        let rows = d.calendar_search(&args, &s, &Value::Null, 33)?;
        d.diary(op, &args, 33, rows.as_ref(), d.opened)
    }
    fn projection(occ: &Value) -> Value {
        json!({"title":occ["title"],"startLocal":occ["startLocal"],"endLocal":occ["endLocal"],"state":occ["state"],"participantKeys":occ["participantKeys"],"ticket":occ["tickets"][0]["id"]})
    }
    fn ordered(mut rows: Vec<Value>) -> Value {
        rows.sort_by(|a, b| {
            (a["startLocal"].as_str(), a["title"].as_str())
                .cmp(&(b["startLocal"].as_str(), b["title"].as_str()))
        });
        json!(rows)
    }
    #[test]
    fn diary_matches_expansion_and_nine_totals_in_pinned_windows() {
        let cases: Vec<Value> =
            serde_json::from_str(include_str!("../../../../../parity/diary.json")).unwrap();
        assert_eq!(cases.len(), 4);
        let mut d = exercise();
        for case in &cases {
            let to = NaiveDate::parse_from_str(case["to"].as_str().unwrap(), "%Y-%m-%d")
                .unwrap()
                .succ_opt()
                .unwrap();
            let args = json!({"from":case["from"],"to":to.to_string(),"scope":"all"});
            let view = fetch(&mut d, "calendar.get", args.clone()).unwrap();
            let compact = fetch(&mut d, "calendar.summary", args).unwrap();
            for (name, expected) in case["summary"].as_object().unwrap() {
                assert_eq!(view["summary"][name].as_f64(), expected.as_f64(), "{name}");
                assert_eq!(
                    compact["summary"][name].as_f64(),
                    expected.as_f64(),
                    "{name}"
                );
            }
            assert_eq!(
                ordered(
                    view["occurrences"]
                        .as_array()
                        .unwrap()
                        .iter()
                        .map(projection)
                        .collect()
                ),
                case["rows"]
            );
            let next = case["rows"]
                .as_array()
                .unwrap()
                .iter()
                .filter(|v| v["endLocal"].as_str().unwrap() >= "2024-03-01T08:00")
                .cloned()
                .collect();
            assert_eq!(
                ordered(
                    compact["upcoming"]
                        .as_array()
                        .unwrap()
                        .iter()
                        .map(projection)
                        .collect()
                ),
                ordered(next)
            );
        }
        for i in [0, 1, 2, 3, 4, 5, 6, 59] {
            let ticket = fetch(
                &mut d,
                "workplace.ticket.open",
                json!({"revision":33,"rowIndex":i}),
            )
            .unwrap();
            let linked = fetch(
                &mut d,
                "calendar.forTicket",
                json!({"ticketKey":ticket["personal"]["key"]}),
            )
            .unwrap();
            let target = (i + 1).to_string();
            let expected = cases[1]["rows"]
                .as_array()
                .unwrap()
                .iter()
                .filter(|v| v["ticket"] == target.as_str())
                .cloned()
                .collect::<Vec<_>>();
            assert_eq!(linked["total"], expected.len());
            assert_eq!(
                linked["linkedInterventions"],
                usize::from(!expected.is_empty())
            );
            let past = linked["past"].as_array().unwrap();
            assert_eq!(past.len(), usize::from(i < 2));
            assert_eq!(
                ordered(
                    past.iter()
                        .chain(linked["upcoming"].as_array().unwrap())
                        .map(projection)
                        .collect()
                ),
                ordered(expected)
            );
        }
    }
    #[test]
    fn diary_ticket_filters_keep_absences_and_reject_stale_selections() {
        let mut d = exercise();
        let mut args = json!({"from":"2024-03-01","to":"2024-03-08","ticketSearch":{"revision":33,"indices":[3]}});
        let view = fetch(&mut d, "calendar.get", args.clone()).unwrap();
        assert_eq!(view["outsideSearch"], 3);
        assert_eq!(view["summary"]["interventions"], 1);
        assert_eq!(view["summary"]["unavailabilities"], 1);
        let item = &view["occurrences"][0];
        let detail = fetch(
            &mut d,
            "calendar.item",
            json!({"id":item["interventionId"]}),
        )
        .unwrap();
        assert_eq!(detail["intervention"]["title"], item["title"]);
        assert_eq!(item["tickets"][0]["key"], d.key(3));
        args["ticketSearch"]["indices"] = json!([]);
        assert_eq!(
            fetch(&mut d, "calendar.get", args.clone()).unwrap()["occurrences"]
                .as_array()
                .unwrap()
                .len(),
            1
        );
        args["ticketSearch"]["revision"] = json!(32);
        assert!(fetch(&mut d, "calendar.get", args).is_err());
        let unopened = d.key(0);
        assert!(fetch(&mut d, "calendar.forTicket", json!({"ticketKey":unopened})).is_err());
        assert!(fetch(&mut d, "calendar.item", json!({"id":"unknown"})).is_err());
        let mine = fetch(
            &mut d,
            "calendar.get",
            json!({"from":"2024-03-01","to":"2024-03-08","scope":"mine","mine":true}),
        )
        .unwrap();
        assert_eq!(mine["identityRequired"], true);
        assert_eq!(mine["occurrences"], json!([]));
        let person = fetch(
            &mut d,
            "calendar.get",
            json!({"from":"2024-03-01","to":"2024-03-08","technicians":["NORA EXEMPLE"]}),
        )
        .unwrap();
        assert_eq!(person["summary"]["interventions"], 1);
        assert_eq!(person["summary"]["unavailabilities"], 0);
    }
    #[test]
    fn bounded_half_open_dates_and_paris_clock_change() {
        let mut d = exercise();
        for (from, to, allowed) in [
            ("2024-03-04", "2024-03-04", false),
            ("2024-03-01", "2024-06-02", true),
            ("2024-03-01", "2024-06-03", false),
            ("2024-02-30", "2024-03-01", false),
            ("1999-12-31", "2000-01-02", false),
        ] {
            assert_eq!(
                fetch(&mut d, "calendar.get", json!({"from":from,"to":to})).is_ok(),
                allowed
            );
        }
        d.opened = NaiveDate::from_ymd_opt(2024, 3, 21)
            .unwrap()
            .and_hms_opt(8, 0, 0)
            .unwrap();
        let series = d
            .visits()
            .unwrap()
            .into_iter()
            .filter(|v| v.row == Some(5))
            .collect::<Vec<_>>();
        assert_eq!(series.len(), 4);
        assert_eq!(
            series[2].start - series[1].start,
            chrono::TimeDelta::hours(168)
        );
        assert_eq!(
            series[2].start_utc - series[1].start_utc,
            chrono::TimeDelta::hours(167)
        );
    }
}
