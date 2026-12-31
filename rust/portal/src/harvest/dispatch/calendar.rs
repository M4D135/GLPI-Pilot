//! In-memory projection only. Never serialize the technician book into
//! calendar documents, exports, reviews or the WebView.
use super::*;
use serde_json::{Value, json};

#[derive(Default)]
pub(crate) struct Directory {
    profiles: BTreeMap<String, Preference>,
    pub(crate) names: BTreeMap<String, String>,
}

impl Book {
    pub(crate) fn calendar_directory(self) -> Directory {
        let profiles = self
            .preferences
            .into_iter()
            .map(|(id, p)| {
                (
                    id,
                    Preference {
                        daily_capacity_minutes: p.daily_capacity_minutes,
                        work_periods: p.work_periods,
                        capacity_days: p.capacity_days,
                        unavailable_from: p.unavailable_from,
                        unavailable_until: p.unavailable_until,
                        skills: p.skills.into_iter().map(|s| s.to_uppercase()).collect(),
                        ..Preference::default()
                    },
                )
            })
            .collect();
        Directory {
            profiles,
            names: BTreeMap::new(),
        }
    }
}
impl Directory {
    pub(crate) fn keys(&self) -> impl Iterator<Item = &String> {
        self.profiles.keys().chain(self.names.keys())
    }
    pub(crate) fn skills(&self, id: &str) -> &[String] {
        self.profiles
            .get(&key(id))
            .map_or(&[], |p| p.skills.as_slice())
    }
    pub(crate) fn absent(&self, id: &str, date: NaiveDate) -> bool {
        self.profiles
            .get(&key(id))
            .is_some_and(|p| p.capacity(date)[2] == Some(0))
    }
    pub(crate) fn daily_limit(&self, id: &str) -> Option<u32> {
        self.profiles
            .get(&key(id))
            .filter(|p| p.work_periods.is_empty())?
            .daily_capacity_minutes
    }
    pub(crate) fn person(&self, id: &str, zone: &str, teams: Vec<&str>) -> Value {
        let p = self.profiles.get(&key(id));
        let periods = p
            .into_iter()
            .flat_map(|x| &x.work_periods)
            .map(|w| {
                json!({"day":if w.day==0{7}else{w.day},"startMinute":w.start_minute,
                "endMinute":w.end_minute,"capacityMinutes":w.capacity_minutes})
            })
            .collect::<Vec<_>>();
        let days = p.map_or(&[][..], |p| p.capacity_days.as_slice());
        json!({"key":id,"label":self.names.get(id).map_or(id,String::as_str),
            "teamKeys":teams,"timeZoneId":zone,"active":true,"workPeriods":periods,"capacityDays":days,"revision":0})
    }
}

// Only return fields used by the original tour planner. Notes, favorite
// status and estimates from the private dispatch book stay off the wire.
pub(crate) fn tour_day(book: Option<&Book>, worker: &str, d: NaiveDate) -> Value {
    let p = book.map(|b| b.preference(worker)).unwrap_or_default();
    let date = d.to_string();
    let [am, pm, total] = p.capacity(d);
    let absent = p
        .unavailable_from
        .as_ref()
        .zip(p.unavailable_until.as_ref())
        .is_some_and(|(start, end)| start <= &date && &date <= end);
    let exception = p.capacity_days.iter().find(|e| e.date == date);
    let windows=(!p.work_periods.is_empty()).then(||p.work_periods.iter()
   .filter(|w|w.day==d.weekday().num_days_from_sunday())
   .map(|w|{
     let special=exception.is_some_and(|e|(w.start_minute<720&&e.morning_minutes.is_some())||(w.end_minute>720&&e.afternoon_minutes.is_some()));
     json!({"fromMinute":w.start_minute,"untilMinute":w.end_minute,"capacityMinutes":(!special).then_some(w.capacity_minutes)})
   }).collect::<Vec<_>>());
    let mut seen = BTreeSet::new();
    let territories = p
        .primary_territories
        .iter()
        .chain(&p.backup_territories)
        .filter(|s| seen.insert(s.to_uppercase()))
        .collect::<Vec<_>>();
    json!({"technicianKey":worker,"day":date,"capacityMinutes":total,"unavailable":absent,
 "skills":p.skills,"territories":territories,"workWindows":windows,"morningCapacityMinutes":am,"afternoonCapacityMinutes":pm})
}

#[test]
fn tour_declared_windows_preserve_half_day_exceptions_and_never_serialize_private_notes() {
    let mut book = Book::new(&"c".repeat(64));
    book.preferences.insert(
        "TEST UN".into(),
        Preference {
            notes: "privé".into(),
            estimated_ticket_minutes: Some(22),
            work_periods: vec![
                Period {
                    day: 4,
                    start_minute: 480,
                    end_minute: 660,
                    capacity_minutes: 120,
                },
                Period {
                    day: 4,
                    start_minute: 780,
                    end_minute: 1020,
                    capacity_minutes: 180,
                },
            ],
            unavailable_from: Some("2026-03-27".into()),
            unavailable_until: Some("2026-03-28".into()),
            primary_territories: vec!["Nord".into()],
            backup_territories: vec!["nord".into(), "Sud".into()],
            capacity_days: vec![Exception {
                date: "2026-03-26".into(),
                morning_minutes: Some(45),
                afternoon_minutes: None,
            }],
            ..Preference::default()
        },
    );
    let row = tour_day(Some(&book), "TEST UN", day("2026-03-26").unwrap());
    assert_eq!(row["capacityMinutes"], 225);
    assert_eq!(row["morningCapacityMinutes"], 45);
    assert_eq!(row["workWindows"][0]["capacityMinutes"], Value::Null);
    assert_eq!(row["workWindows"][1]["capacityMinutes"], 180);
    assert_eq!(row["territories"], json!(["Nord", "Sud"]));
    assert!(!row.to_string().contains("privé"));
    let next = tour_day(Some(&book), "TEST UN", day("2026-03-27").unwrap());
    assert_eq!(next["unavailable"], true);
    assert_eq!(next["capacityMinutes"], 0);
}
