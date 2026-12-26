use super::pagination::{NativeTicketPageLimitEvidence as Page, may_compare};
use super::*;
use chrono::TimeZone;
use serde_json::json;
use std::time::Duration;

#[test]
fn manual_defaults_rate_and_version_limits() {
    let options = LibraryCollectionOptions::new("UTC");
    assert!(!options.automatic && !options.all_ticket_tabs && !options.large_inventory);
    assert_eq!(options.delay_milliseconds, 3000);
    options.validate(&Utc).unwrap();
    let mut doc = serde_json::to_value(&options).unwrap();
    for (name, low, high) in [
        ("version", 1, 1),
        ("intervalMinutes", 5, 10080),
        ("delayMilliseconds", 1000, 60000),
        ("batchSize", 1, 500),
        ("batchPauseSeconds", 0, 3600),
        ("maximumMinutes", 1, 1440),
        ("startMinute", 0, 1439),
        ("endMinute", 1, 1440),
        ("consecutiveErrorLimit", 1, 10),
    ] {
        let saved = doc[name].clone();
        for n in [low - 1, low, high, high + 1] {
            doc[name] = json!(n);
            let option: LibraryCollectionOptions = serde_json::from_value(doc.clone()).unwrap();
            assert_eq!(
                option.validate(&Utc).is_ok(),
                (low..=high).contains(&n),
                "{name} {n}"
            );
        }
        doc[name] = saved;
    }
    let mut fast = LibraryCollectionOptions {
        large_inventory: true,
        delay_milliseconds: 100,
        ..options
    };
    fast.validate(&Utc).unwrap();
    fast.delay_milliseconds = 99;
    assert!(fast.validate(&Utc).is_err());
    assert_eq!(
        LibraryCollectionOptions::new("Unknown").validate(&Utc),
        Err(BAD_ZONE)
    );
}

#[test]
fn collection_windows_use_local_minutes_and_exclude_the_end() {
    let mut o = LibraryCollectionOptions::new("UTC");
    let at = |h, m| Utc.with_ymd_and_hms(2026, 1, 1, h, m, 59).unwrap();
    assert!(o.allows(at(23, 59), &Utc).unwrap());
    o.start_minute = 22 * 60;
    o.end_minute = 6 * 60;
    for (h, m, allowed) in [
        (21, 59, false),
        (22, 0, true),
        (0, 0, true),
        (5, 59, true),
        (6, 0, false),
    ] {
        assert_eq!(o.allows(at(h, m), &Utc), Ok(allowed));
    }
    struct Shift;
    impl TimeZones for Shift {
        fn known(&self, id: &str) -> bool {
            id == "fixture"
        }
        fn local_time(&self, _: &str, utc: DateTime<Utc>) -> Option<NaiveDateTime> {
            utc.naive_utc()
                .checked_add_signed(chrono::Duration::hours(2))
        }
    }
    o.time_zone = "fixture".into();
    assert!(o.allows(at(20, 0), &Shift).unwrap());
    assert!(!o.allows(at(4, 0), &Shift).unwrap());
    o.end_minute = o.start_minute;
    assert_eq!(o.validate(&Shift), Err(BAD_OPTIONS));
}

#[derive(Default)]
struct Clock {
    ms: u64,
    lost: bool,
    cancel_on_wait: bool,
    progress: Vec<(u64, u128)>,
}
impl PacingHost for Clock {
    type Error = &'static str;
    fn elapsed(&self) -> Duration {
        Duration::from_millis(self.ms)
    }
    fn check_cancelled(&self) -> Result<(), Self::Error> {
        Ok(())
    }
    fn is_cancellation(error: &Self::Error) -> bool {
        *error == "cancel"
    }
    fn wait(&mut self, delay: Duration) -> Result<(), Self::Error> {
        if self.cancel_on_wait {
            return Err("cancel");
        }
        self.ms += delay.as_millis() as u64;
        Ok(())
    }
    fn verify(&mut self) -> Result<(), Self::Error> {
        if self.lost { Err("lost") } else { Ok(()) }
    }
    fn progress(&mut self, n: u64, d: Duration) {
        self.progress.push((n, d.as_millis()));
    }
}

#[test]
fn pace_spaces_starts_and_excludes_waits_from_work() {
    let mut clock = Clock::default();
    let mut options = LibraryCollectionOptions::new("UTC");
    options.batch_size = 2;
    let mut pace = LibraryCollectionPacer::enter(&options, &Utc).unwrap();
    options.delay_milliseconds = 1000;
    for _ in 0..3 {
        pace.read_detail(&mut clock, |p, c| {
            p.before_navigation(c)?;
            c.ms += 500;
            Ok(())
        })
        .unwrap();
    }
    assert_eq!(
        clock.progress,
        [(1, 0), (1, 2500), (2, 0), (2, 32500), (3, 0)]
    );
    assert_eq!(pace.work_seconds(&clock), 1.5);
    assert_eq!(pace.requests(), 3);
}

#[test]
fn cancellation_and_lost_lease_never_admit_another_navigation() {
    let mut clock = Clock::default();
    let mut pace =
        LibraryCollectionPacer::enter(&LibraryCollectionOptions::new("UTC"), &Utc).unwrap();
    pace.before_navigation(&mut clock).unwrap();
    clock.cancel_on_wait = true;
    assert_eq!(
        pace.read_detail(&mut clock, |p, c| p.before_navigation(c)),
        Err("cancel")
    );
    clock.cancel_on_wait = false;
    clock.lost = true;
    assert_eq!(pace.before_navigation(&mut clock), Err("lost"));
    assert_eq!(pace.requests(), 1);
    assert_eq!(clock.ms, 3000);
    assert_eq!(pace.work_seconds(&clock), 0.0);
}

#[test]
fn slow_reads_back_off_at_five_seconds_failures_double_and_fast_reads_recover() {
    let mut clock = Clock::default();
    let mut pace =
        LibraryCollectionPacer::enter(&LibraryCollectionOptions::new("UTC"), &Utc).unwrap();
    let mut read = |delay: u64, fail: bool| {
        let before = clock.ms;
        let result = pace.read_detail(&mut clock, |p, c| {
            p.before_navigation(c)?;
            c.ms += delay;
            if fail { Err("failed") } else { Ok(()) }
        });
        assert_eq!(result.is_err(), fail);
        clock.ms - before - delay
    };
    assert_eq!(read(5000, false), 0);
    assert_eq!(read(5000, false), 0);
    assert_eq!(read(0, false), 1000);
    assert_eq!(read(0, false), 3500);
    assert_eq!(read(0, true), 3000);
    for gap in [4000, 5000, 7000, 11000, 19000, 33000, 33000] {
        assert_eq!(read(0, true), gap);
    }
}

#[test]
fn dates_ids_and_filter_limits_are_strict_even_on_a_disabled_scope() {
    let mut scope = LibraryCollectionScope {
        from_date: "2024-02-29".into(),
        to_date: "2024-02-29".into(),
        ..Default::default()
    };
    scope.validate().unwrap();
    for date in ["0000-01-01", "2023-02-29", "2024-2-29", "2024-03-01"] {
        scope.from_date = date.into();
        assert!(scope.validate().is_err());
    }
    scope.from_date.clear();
    for id in ["0", "-1", "+1", "", "18446744073709551616", "1 2"] {
        scope.ticket_ids = vec![id.into()];
        assert!(scope.validate().is_err());
    }
    scope.ticket_ids = vec![u64::MAX.to_string(); 10000];
    scope.validate().unwrap();
    scope.ticket_ids.push("1".into());
    assert!(scope.validate().is_err());
    scope.ticket_ids.clear();
    scope.text = "💬".repeat(1000);
    scope.fields.push(LibraryCollectionFieldFilter {
        column: "Groupe".into(),
        values: vec!["Support".into(); 2048],
    });
    scope.validate().unwrap();
    scope.text.push('a');
    assert!(scope.validate().is_err());
    scope.text.clear();
    scope.fields.push(scope.fields[0].clone());
    assert!(scope.validate().is_err());
}

#[test]
fn state_is_held_by_status_and_validates_references() {
    let mut s: LibraryCollectionState =
        serde_json::from_value(json!({"options":{"timeZone":"UTC"},"state":"paused","held":false}))
            .unwrap();
    assert!(s.held());
    assert_eq!(serde_json::to_value(&s).unwrap()["held"], true);
    s.run_id = "a".repeat(32);
    for status in [
        "idle",
        "paused",
        "running",
        "attention",
        "stopped",
        "completed",
        "interrupted",
        "budget",
    ] {
        s.state = status.into();
        assert_eq!(
            s.held(),
            matches!(status, "paused" | "attention" | "stopped" | "interrupted")
        );
        assert!(s.validate_for_save(0, &Utc).is_ok());
    }
    assert!(s.validate_for_save(-1, &Utc).is_err());
    s.scope_run_id = "wrong".into();
    assert!(s.validate_for_save(0, &Utc).is_err());
}

#[test]
fn coverage_rejects_bad_states_and_rounds_midpoints_to_even() {
    let mut coverage = LibraryCollectionCoverage::default();
    assert_eq!(coverage.percent(), None);
    assert!(coverage.add("unknown").is_err());
    coverage.add("complete").unwrap();
    for _ in 0..15 {
        coverage.add("missing").unwrap();
    }
    assert_eq!(coverage.to_read(), 15);
    assert_eq!(coverage.percent(), Some(6.2));
    assert_eq!(serde_json::to_value(&coverage).unwrap()["selected"], 16);
}

fn page(count: i32, ids: &[&str]) -> Page {
    Page {
        scope: "fixture".into(),
        count,
        start: 0,
        limit: ids.len() as i32,
        headers: vec!["Titre".into(), "Statut".into()],
        ids: ids.iter().map(|s| s.to_string()).collect(),
    }
}

#[test]
fn page_limits_wait_for_native_evidence_and_permit_reordering() {
    for mask in 0..16 {
        assert_eq!(
            may_compare(mask & 1 != 0, mask & 2 != 0, mask & 4 != 0, mask & 8 != 0),
            mask == 11
        );
    }
    let before = page(100, &["1", "2", "3"]);
    let mut after = page(100, &["5", "3", "1", "4", "2"]);
    assert!(!before.same_observation(&after));
    assert_eq!(before.refusal(&after), None);
    after.ids[0] = "2".into();
    assert!(before.refusal(&after).unwrap().starts_with("Des tickets"));
    after.headers.reverse();
    assert!(before.refusal(&after).unwrap().starts_with("Les colonnes"));
    after.start = 2;
    assert!(before.refusal(&after).unwrap().starts_with("La liste"));
    after.scope = "other".into();
    assert!(before.refusal(&after).unwrap().starts_with("Le filtre"));
}

#[test]
fn growth_requires_an_exact_baseline_full_prefix_and_strictly_increasing_ids() {
    let before = page(100, &["1", "2", "3"]);
    let after = page(101, &["1", "2", "3", "4", "5"]);
    assert!(before.refusal(&after).unwrap().starts_with("Le total"));
    assert!(before.verified_growth(&after, Some(100), 5));
    assert!(!before.verified_growth(&after, None, 5));
    assert!(!before.verified_growth(&after, Some(99), 5));
    assert!(!before.verified_growth(&after, Some(100), 4));
    for ids in [
        ["1", "3", "2", "4", "5"],
        ["1", "2", "4", "5", "6"],
        ["1", "2", "3", "4", "4"],
        ["1", "2", "3", "6", "5"],
        ["1", "2", "3", "4", "18446744073709551616"],
    ] {
        assert!(!before.verified_growth(&page(101, &ids), Some(100), 5));
    }
    let mut partial = after;
    partial.ids.pop();
    assert!(!before.verified_growth(&partial, Some(100), 5));
}
