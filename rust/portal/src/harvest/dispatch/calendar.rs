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
