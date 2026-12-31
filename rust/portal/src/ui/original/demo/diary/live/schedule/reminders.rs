//! Manual 6.4 reminder checks. The host clock, active profile and local calendar
//! are authoritative. No automatic sweep, external notification service or
//! persisted reminder log is started by this operation.
use super::*;
use crate::ui::{REMINDER_CALLBACK, SHOWN_REMINDER, Window, original::event};
use chrono::Timelike;
use glpi_pilot::permissions::Profile;
use std::collections::VecDeque;
use std::time::{Duration, Instant as Clock, SystemTime};
use windows_sys::Win32::{
    Foundation::HWND,
    UI::{
        Shell::{
            NIF_ICON, NIF_INFO, NIF_MESSAGE, NIF_REALTIME, NIIF_INFO, NIIF_RESPECT_QUIET_TIME,
            NIM_ADD, NIM_DELETE, NIM_MODIFY, NOTIFYICONDATAW, NOTIFYICONDATAW_0,
            QUNS_ACCEPTS_NOTIFICATIONS, SHQueryUserNotificationState, Shell_NotifyIconW,
        },
        WindowsAndMessaging::{IDI_INFORMATION, LoadIconW},
    },
};

const BAD_SCOPE: &str = "Périmètre des rappels inconnu.";
const BAD_FIELD: &str = "Champ texte invalide : scope";
const BAD_NOTIFY: &str = "Choix invalide : notify";

impl view::Context<'_> {
    pub(super) fn reminders(&self, a: &Value) -> Local<Value> {
        // Text(..., "mine") accepts null but does not trim whitespace.
        let all = match a.get("scope") {
            None | Some(Value::Null) => false,
            Some(Value::String(s)) if s.encode_utf16().count() <= 20 => match s.as_str() {
                "mine" => false,
                "all" => true,
                _ => return Err(BAD_SCOPE),
            },
            _ => return Err(BAD_FIELD),
        };
        let mut items = Vec::new();
        if all || !self.personal.trim().is_empty() {
            // 6.4 takes UTC calendar dates, then resolves the two midnights
            // in the workstation zone. No range or clock from the web page.
            let date = self.now.date_naive();
            let range = Range::new(
                date.pred_opt().ok_or(ERR_DATE)?,
                date.checked_add_signed(TimeDelta::days(32))
                    .ok_or(ERR_DATE)?,
                zone(self.zone)?,
            )?;
            let candidates = self.plan.visits.iter().filter(|v| {
                v.reminder_minutes.is_some()
                    || v.exceptions.iter().any(|e| {
                        e.replacement
                            .as_ref()
                            .is_some_and(|r| r.reminder_minutes.is_some())
                    })
            });
            for occurrence in self.plan.expand_visits(&range, candidates)? {
                if occurrence.open()
                    && (all || occurrence.contains("participantKeys", self.personal))
                    && self.now < occurrence.end
                    && occurrence.record["reminderMinutes"]
                        .as_i64()
                        .is_some_and(|m| {
                            (0..=43200).contains(&m)
                                && self.now >= occurrence.start - TimeDelta::minutes(m)
                        })
                {
                    items.push(occurrence.record);
                }
            }
        }
        // Flag(..., "notify") rejects explicit null, numbers and strings.
        if a.get("notify").is_some_and(|v| !v.is_boolean()) {
            return Err(BAD_NOTIFY);
        }
        Ok(json!({"items":items, "count":items.len(), "due":!items.is_empty()}))
    }
}

pub(super) fn reminder_event(result: &Value) -> Local<Value> {
    let items = result["items"].as_array().ok_or(INVALID)?;
    let keys = items
        .iter()
        .map(|item| item["key"].as_str().ok_or(INVALID))
        .collect::<Local<Vec<_>>>()?;
    Ok(json!({"count":items.len(),"keys":keys}))
}
fn quiet(settings: &Value, hour: u32) -> bool {
    let rules = &settings["automation"];
    if rules["quietHours"] == false {
        return false;
    }
    match (
        rules["quietStartHour"].as_u64(),
        rules["quietEndHour"].as_u64(),
    ) {
        (Some(start @ 0..=23), Some(end @ 0..=23)) if rules["quietHours"] == true => {
            let hour = u64::from(hour);
            if start < end {
                hour >= start && hour < end
            } else {
                hour >= start || hour < end
            }
        }
        // Missing or malformed preferences cannot enable desktop notifications.
        _ => true,
    }
}

// No ticket title, location, notes, owner name or raw identifier leaves the
// application. A moved or revised occurrence has a new notification identity.
struct Notice {
    token: String,
    when: String,
    end: Instant,
}
impl Notice {
    fn from_record(row: &Value) -> Option<Self> {
        let start = calendar::parse_local(row["startLocal"].as_str()?).ok()?;
        let key = row["key"].as_str()?;
        let revision = row["revision"].as_u64()?;
        let utc = row["startUtc"].as_str()?;
        Some(Self {
            token: crate::hash(format!("{key}:{revision}:{utc}")),
            when: format_local_time(start),
            end: row["endUtc"].as_str()?.parse().ok()?,
        })
    }
}

fn format_local_time(start: chrono::NaiveDateTime) -> String {
    calendar::format_local(start).replace('T', " ")
}

#[derive(Default)]
struct Delivery {
    shown: BTreeSet<String>,
    pending: VecDeque<Notice>,
}
impl Delivery {
    fn replace(&mut self, items: &[Value], active: Option<&str>) {
        self.pending = items
            .iter()
            .filter_map(Notice::from_record)
            .filter(|notice| {
                Some(notice.token.as_str()) != active && !self.shown.contains(&notice.token)
            })
            .collect();
    }
    fn next(&mut self, now: Instant) -> Option<Notice> {
        while let Some(notice) = self.pending.pop_front() {
            if notice.end > now && !self.shown.contains(&notice.token) {
                return Some(notice);
            }
        }
        if self.shown.len() > 5_000 {
            self.shown.clear();
        }
        None
    }
}

// The main window receives NIN_BALLOONSHOW. Merely accepting the shell
// request is insufficient. Use one unique id per request on this UI thread
// so a late callback cannot acknowledge a new profile's notification.
thread_local! {
    static SEQUENCE: std::cell::Cell<u32> = const { std::cell::Cell::new(0x6400) };
}

fn wide<const N: usize>(text: &str) -> [u16; N] {
    let mut dst = [0; N];
    for (slot, unit) in dst
        .iter_mut()
        .take(N.saturating_sub(1))
        .zip(text.encode_utf16())
    {
        *slot = unit;
    }
    dst
}

struct Balloon {
    hwnd: HWND,
    id: u32,
    token: String,
    sent: Clock,
    shown: bool,
}
impl Balloon {
    fn request(hwnd: HWND, notice: Notice, title: &str) -> Option<Self> {
        let mut state = 0;
        // The icon and callback live on the same thread as the parent window.
        // LoadIconW with a predefined resource returns a shared icon.
        unsafe {
            if SHQueryUserNotificationState(&mut state) != 0 || state != QUNS_ACCEPTS_NOTIFICATIONS
            {
                return None;
            }
            let icon = LoadIconW(std::ptr::null_mut(), IDI_INFORMATION);
            if icon.is_null() {
                return None;
            }
            let id = SEQUENCE.get().wrapping_add(1).max(1);
            SEQUENCE.set(id);
            SHOWN_REMINDER.set(None);
            let balloon = Self {
                hwnd,
                id,
                token: notice.token,
                sent: Clock::now(),
                shown: false,
            };
            let mut data = balloon.data();
            data.uFlags = NIF_ICON | NIF_MESSAGE;
            data.uCallbackMessage = REMINDER_CALLBACK;
            data.hIcon = icon;
            if Shell_NotifyIconW(NIM_ADD, &data) == 0 {
                return None;
            }
            data.uFlags = NIF_INFO | NIF_REALTIME;
            data.dwInfoFlags = NIIF_INFO | NIIF_RESPECT_QUIET_TIME;
            data.szInfoTitle = wide(title);
            data.szInfo = wide(&notice.when);
            data.Anonymous = NOTIFYICONDATAW_0 { uTimeout: 5000 };
            (Shell_NotifyIconW(NIM_MODIFY, &data) != 0).then_some(balloon)
        }
    }
    fn data(&self) -> NOTIFYICONDATAW {
        NOTIFYICONDATAW {
            cbSize: std::mem::size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: self.hwnd,
            uID: self.id,
            ..Default::default()
        }
    }
    fn finished(&mut self, shown: &mut BTreeSet<String>) -> bool {
        if !self.shown {
            if SHOWN_REMINDER.get() != Some((self.hwnd, self.id)) {
                return self.sent.elapsed() >= Duration::from_secs(3);
            }
            shown.insert(self.token.clone());
            self.shown = true;
        }
        self.sent.elapsed() >= Duration::from_secs(5)
    }
}
impl Drop for Balloon {
    fn drop(&mut self) {
        unsafe {
            Shell_NotifyIconW(NIM_DELETE, &self.data());
        }
    }
}

pub(in crate::ui::original) struct Queue {
    hwnd: HWND,
    profile: Profile,
    epoch: i64,
    revision: u64,
    delivery: Delivery,
    current: Option<Balloon>,
}

impl Host {
    pub(in crate::ui::original) fn check_reminders(
        &mut self,
        win: &Window,
        web: &Original,
        a: &Value,
    ) -> Local<Value> {
        let (result, simulated) =
            self.agenda_source(web, true, |ctx, _| Ok((ctx.reminders(a)?, ctx.simulated)))?;
        let items = result["items"].as_array().ok_or(INVALID)?;
        event(web, "calendar.reminders.due", reminder_event(&result)?)
            .map_err(|_| "Impossible d’afficher les rappels du calendrier.")?;
        if a["notify"] == true && !self.check && !simulated {
            let epoch = policy::generation();
            let profile = self.profile;
            let revision = self.revision;
            if self.calendar_reminders.as_ref().is_some_and(|q| {
                q.epoch != epoch
                    || q.profile != profile
                    || q.revision != revision
                    || q.hwnd != win.hwnd
            }) {
                self.calendar_reminders = None;
            }
            if !items.is_empty() || self.calendar_reminders.is_some() {
                let queue = self.calendar_reminders.get_or_insert_with(|| Queue {
                    hwnd: win.hwnd,
                    profile,
                    epoch,
                    revision,
                    delivery: Delivery::default(),
                    current: None,
                });
                queue
                    .delivery
                    .replace(items, queue.current.as_ref().map(|v| v.token.as_str()));
                self.calendar_reminders_tick(web);
            }
        }
        Ok(result)
    }

    /// Drive only explicitly queued notifications on the existing UI thread.
    /// Session locks and profile changes are tracked on this thread by policy.
    pub(in crate::ui::original) fn calendar_reminders_tick(&mut self, web: &Original) {
        let Some(queue) = self.calendar_reminders.as_mut() else {
            return;
        };
        if self.check
            || self.demo.is_some()
            || self.records_cache.testing()
            || policy::blocked()
            || self.profile.active() == Role::User
            || queue.epoch != policy::generation()
            || queue.profile != self.profile
            || queue.revision != self.revision
        {
            self.calendar_reminders = None;
            return;
        }
        if queue.current.is_none() && queue.delivery.pending.is_empty() {
            return;
        }
        if policy::profile() != queue.profile || web.local_source().is_none() {
            self.calendar_reminders = None;
            return;
        }
        let now = Instant::from(SystemTime::now());
        if crate::schedule::local_time(now.timestamp())
            .is_none_or(|t| quiet(&self.settings.value, t.hour()))
        {
            queue.current = None;
            queue.delivery.pending.clear();
            return;
        }
        if let Some(active) = &mut queue.current {
            if !active.finished(&mut queue.delivery.shown) {
                return;
            }
            queue.current = None;
        }
        if let Some(notice) = queue.delivery.next(now) {
            queue.current = Balloon::request(queue.hwnd, notice, "Intervention à préparer");
        }
    }
}

/// One coalesced count for private ticket reminders. The window callback is
/// the only evidence of delivery. A failed or suppressed request is retryable.
#[derive(Default)]
pub(in crate::ui::original) struct PersonalNotices {
    site: String,
    generation: i64,
    active: Option<Balloon>,
    pending: Vec<String>,
    delivered: BTreeSet<String>,
    confirmed: bool,
}
impl PersonalNotices {
    pub(in crate::ui::original) fn tick(&mut self, enabled: bool) {
        if !enabled || self.generation != policy::generation() {
            *self = Self::default();
            return;
        }
        if let Some(b) = self.active.as_mut() {
            let ended = b.finished(&mut BTreeSet::new());
            if b.shown && !self.pending.is_empty() {
                self.delivered.extend(self.pending.drain(..));
                self.confirmed = true;
            }
            if ended {
                self.active = None;
                self.pending.clear();
            }
        }
    }
    pub(in crate::ui::original) fn show(
        &mut self,
        win: &Window,
        due: &[String],
        site: &str,
        settings: &Value,
    ) -> (bool, bool) {
        self.tick(true);
        if self.site != site {
            *self = Self {
                site: site.to_owned(),
                generation: policy::generation(),
                ..Self::default()
            };
        }
        self.delivered.retain(|key| due.contains(key));
        let confirmed = std::mem::take(&mut self.confirmed);
        if due.is_empty() {
            self.active = None;
            self.pending.clear();
            return (false, false);
        }
        let now = Instant::from(SystemTime::now());
        if crate::schedule::local_time(now.timestamp()).is_none_or(|t| quiet(settings, t.hour())) {
            return (confirmed, true);
        }
        let pending = due
            .iter()
            .filter(|key| !self.delivered.contains(key.as_str()))
            .cloned()
            .collect::<Vec<_>>();
        if pending.is_empty() {
            return (confirmed, false);
        }
        if self.active.is_none() {
            let notice = Notice {
                token: String::new(),
                when: format!("{} rappel(s) à traiter dans l’Accueil.", pending.len()),
                end: now,
            };
            self.active = Balloon::request(win.hwnd, notice, "GLPI Pilot · rappels personnels");
            if self.active.is_some() {
                self.pending = pending;
            }
        }
        (confirmed, true)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn plan() -> Plan {
        let f: Value = serde_json::from_str(
            include_str!("../../../../../../../../parity/agenda-session.json")
                .trim_start_matches('\u{feff}'),
        )
        .unwrap();
        let visit: Intervention = serde_json::from_value(f["documents"][0].clone()).unwrap();
        assert!(visit.valid(false));
        Plan {
            timing: None,
            directory: Default::default(),
            visits: vec![visit],
            resources: vec![],
            pending: 0,
            conflicts: 0,
            mode: "local",
        }
    }
    fn check(plan: &Plan, who: &str, at: &str, args: Value) -> Local<Value> {
        view::Context {
            plan,
            personal: who,
            now: at.parse().unwrap(),
            zone: "Romance Standard Time",
            tours: None,
            settings: &Value::Null,
            catalog: &[],
            teams: &[],
            due: &[],
            loaded: false,
            revision: 0,
            simulated: false,
        }
        .reminders(&args)
    }
    const NOW: &str = "2040-01-03T08:30:00Z";
    const ME: &str = "A TEST";

    #[test]
    fn reminders_mine_all_and_exact_bounds_from_640_series() {
        let mut p = plan();
        p.visits[0].reminder_minutes = Some(30);
        let empty = json!({"items":[],"count":0,"due":false});
        for at in [
            "2040-01-03T08:29:59Z",
            "2040-01-03T10:15:00Z",
            "2040-01-10T09:00:00Z",
        ] {
            assert_eq!(check(&p, ME, at, json!({})).unwrap(), empty);
        }
        let due = check(&p, ME, NOW, json!({})).unwrap();
        assert_eq!(due["count"], 1);
        assert_eq!(due["due"], true);
        assert_eq!(due["items"][0]["startLocal"], "2040-01-03T10:00");
        assert_eq!(due["items"][0]["endUtc"], "2040-01-03T10:15:00+00:00");
        for who in ["", "  ", "a test", "AUTRE"] {
            assert_eq!(check(&p, who, NOW, json!({"scope":null})).unwrap(), empty);
            assert_eq!(
                check(&p, who, NOW, json!({"scope":"all","notify":true})).unwrap(),
                due
            );
        }
        for state in ["done", "cancelled"] {
            p.visits[0].state = state.into();
            assert_eq!(check(&p, ME, NOW, json!({"scope":"all"})).unwrap(), empty);
        }
    }

    #[test]
    fn reminders_moved_exception_only_and_thirty_day_advance() {
        let mut p = plan();
        p.visits[0].exceptions[1]
            .replacement
            .as_mut()
            .unwrap()
            .reminder_minutes = Some(0);
        let get = |p: &Plan, at| check(p, ME, at, json!({})).unwrap();
        assert_eq!(get(&p, "2040-01-17T09:00:00Z")["count"], 0);
        assert_eq!(get(&p, "2040-01-18T12:59:59Z")["count"], 0);
        let due = get(&p, "2040-01-18T13:00:00Z");
        assert_eq!(due["count"], 1);
        assert_eq!(due["items"][0]["originalStartLocal"], "2040-01-17T10:00");
        assert_eq!(due["items"][0]["exception"], true);
        p.visits[0].reminder_minutes = Some(43200);
        assert_eq!(get(&p, "2039-12-04T08:59:59Z")["count"], 0);
        assert_eq!(get(&p, "2039-12-04T09:00:00Z")["count"], 1);
    }

    #[test]
    fn reminders_validate_contract_and_skip_unrelated_series() {
        let mut p = plan();
        p.visits[0].time_zone_id = "not-a-zone".into();
        assert_eq!(check(&p, ME, NOW, json!({})).unwrap()["due"], false);
        for (a, e) in [
            (json!({"scope":" mine "}), BAD_SCOPE),
            (json!({"scope":"ALL"}), BAD_SCOPE),
            (json!({"scope":"📅".repeat(11)}), BAD_FIELD),
            (json!({"scope":true}), BAD_FIELD),
            (json!({"notify":"true"}), BAD_NOTIFY),
            (json!({"notify":null}), BAD_NOTIFY),
        ] {
            assert_eq!(check(&p, ME, NOW, a), Err(e));
        }
    }

    #[test]
    fn reminders_quiet_hours_apply_only_to_desktop_delivery() {
        let prefs =
            |a, b| json!({"automation":{"quietHours":true,"quietStartHour":a,"quietEndHour":b}});
        assert!(quiet(&prefs(20, 8), 20));
        assert!(quiet(&prefs(20, 8), 7));
        assert!(!quiet(&prefs(20, 8), 8));
        assert!(quiet(&prefs(13, 15), 14));
        assert!(!quiet(&prefs(13, 15), 15));
        assert!(quiet(&prefs(10, 10), 11));
        assert!(quiet(&Value::Null, 10));
        assert!(!quiet(&json!({"automation":{"quietHours":false}}), 0));
    }

    #[test]
    fn reminders_retry_unshown_and_deduplicate_by_revision_and_start_without_titles() {
        let mut p = plan();
        p.visits[0].reminder_minutes = Some(30);
        let mut due = check(&p, ME, NOW, json!({})).unwrap();
        let rows = due["items"].as_array_mut().unwrap();
        let now = NOW.parse().unwrap();
        let mut queue = Delivery::default();
        queue.replace(rows, None);
        let first = queue.next(now).unwrap();
        assert_eq!(first.when, "2040-01-03 10:00");
        queue.replace(rows, Some(&first.token));
        assert!(queue.next(now).is_none());
        queue.replace(rows, None);
        let retry = queue.next(now).unwrap();
        assert_eq!(retry.token, first.token);
        queue.shown.insert(retry.token);
        queue.replace(rows, None);
        assert!(queue.next(now).is_none());
        rows[0]["revision"] = json!(2);
        queue.replace(rows, None);
        let revised = queue.next(now).unwrap();
        assert_ne!(revised.token, first.token);
        queue.shown.insert(revised.token);
        rows[0]["startUtc"] = json!("2040-01-03T09:01:00+00:00");
        queue.replace(rows, None);
        assert!(queue.next(now).is_some());
        queue.replace(rows, None);
        assert!(queue.next(first.end).is_none());
    }
}
