//! Decisions over a single, already observed GLPI document. No browser handles,
//! ticket contents, search terms or session credentials belong in this protocol.
use serde::{Deserialize, Serialize};
use std::collections::HashSet;

const NATIVE_LIMIT: usize = 1000;
const ANSWER: usize = 25;
const ANSWERS: usize = 10;

fn valid_id(id: &str) -> bool {
    (1..=20).contains(&id.len()) && !id.starts_with('0') && id.bytes().all(|b| b.is_ascii_digit())
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Entry {
    id: String,
    // None means no status column. An unrecognised visible status is "".
    status: Option<String>,
}

#[derive(Deserialize, Serialize, Debug, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub enum Status {
    All,
    Old,
    Notold,
    #[serde(untagged)]
    Code(String),
}

impl Status {
    fn accepts(&self, code: &str) -> bool {
        match self {
            Self::All => true,
            Self::Old => matches!(code, "5" | "6"),
            Self::Notold => matches!(code, "1" | "2" | "3" | "4"),
            Self::Code(expected) => {
                matches!(code, "1" | "2" | "3" | "4" | "5" | "6") && code == expected
            }
        }
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Page {
    native_start: usize,
    observed_start: usize,
    start: usize,
    take: usize,
    total: usize,
    size: usize,
    entries: Vec<Entry>,
    selected: Vec<String>,
    ticket: Option<String>,
    status: Option<Status>,
}

impl Page {
    // Check *all* native rows, even those outside the small materialized slice.
    pub fn check(&self) -> &'static str {
        let start = self.observed_start;
        if start != self.native_start || start > self.total {
            return "shift";
        }
        if self.size > NATIVE_LIMIT {
            return "limit";
        }
        let Some(offset) = self.start.checked_sub(start) else {
            return "pager";
        };
        if offset >= self.size
            || !(1..=NATIVE_LIMIT).contains(&self.take)
            || self.entries.len() != self.size.min(self.total - start)
        {
            return "pager";
        }
        if self.ticket.is_some() && self.total > 1 {
            return "mismatch";
        }
        let mut ids = HashSet::new();
        for row in &self.entries {
            if !valid_id(&row.id) || !ids.insert(&row.id) {
                return "pager";
            }
            if self.ticket.as_ref().is_some_and(|id| id != &row.id)
                || self
                    .status
                    .as_ref()
                    .zip(row.status.as_deref())
                    .is_some_and(|(filter, code)| !filter.accepts(code))
            {
                return "mismatch";
            }
        }
        if self
            .entries
            .iter()
            .skip(offset)
            .take(self.take)
            .map(|row| &row.id)
            .ne(&self.selected)
        {
            return "pager";
        }
        ""
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Window {
    start: usize,
    page: usize,
    size: usize,
    previous_size: Option<usize>,
    total: usize,
    rows: Vec<String>,
    seen: HashSet<String>,
    native: bool,
    continues: bool,
}

#[derive(Serialize, Debug, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct Selection {
    keep: Vec<usize>,
    fill: usize,
    next: Option<usize>,
    native_start: usize,
}

impl Window {
    // Run once on the current slice and again after joining the next native
    // page if needed. Seen IDs consume slots, so they cannot stall the cursor.
    pub fn select(&self) -> Option<Selection> {
        let raw = self.rows.len();
        if !(1..=NATIVE_LIMIT).contains(&self.size)
            || !(1..=ANSWERS).contains(&self.page)
            || self.previous_size.is_some_and(|n| n != self.size)
            || raw > if self.native { NATIVE_LIMIT } else { ANSWER }
            || self.rows.iter().any(|id| !valid_id(id))
            || self.rows.iter().collect::<HashSet<_>>().len() != raw
        {
            return None;
        }
        let following = self.start.checked_add(raw)?;
        if following > self.total || (raw == 0 && following < self.total) {
            return None;
        }
        let fill = if !self.native
            && self.previous_size.is_some()
            && self.size > ANSWER
            && following < self.total
        {
            ANSWER - raw
        } else {
            0
        };
        let next = (fill == 0 && self.continues && self.page < ANSWERS && following < self.total)
            .then_some(following);
        Some(Selection {
            keep: self
                .rows
                .iter()
                .enumerate()
                .filter_map(|(i, id)| (!self.seen.contains(id)).then_some(i))
                .collect(),
            fill,
            next,
            native_start: following / self.size * self.size,
        })
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Section {
    fields: bool,
    headers: usize,
    widths: Vec<usize>,
    maximum: usize,
    total: usize,
}

impl Section {
    pub fn read(&self) -> &'static str {
        if self.headers == 0 || (self.fields && self.widths.is_empty()) {
            return "skip";
        }
        if self.maximum == 0
            || self.widths.len() != self.total.min(self.maximum)
            || self.widths.iter().any(|n| *n != self.headers)
        {
            return "invalid";
        }
        if self.widths.len() == self.total {
            "complete"
        } else {
            "limited"
        }
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Panel {
    page: usize,
    limit: usize,
    expected: usize,
    previous_total: Option<usize>,
    pager: bool,
    empty: bool,
    start: Option<usize>,
    end: Option<usize>,
    total: Option<usize>,
    has_next: bool,
    next_start: Option<usize>,
}

impl Panel {
    // A detail range is one-based and inclusive. GLPI's next offset is
    // zero-based. Only a proved 0–0 of 0 can stand for an empty table.
    pub fn read(&self) -> &'static str {
        if !self.pager {
            return if self.page > 0 {
                "interrupted"
            } else if self.has_next {
                "offset"
            } else {
                "done"
            };
        }
        let (Some(a), Some(b), Some(total)) = (self.start, self.end, self.total) else {
            return "range";
        };
        if self.previous_total.is_some_and(|old| total != old)
            || (self.page > 0 && self.previous_total.is_none())
            || if self.empty {
                self.page != 0 || a != 0 || b != 0 || total != 0
            } else {
                a == 0 || a != self.expected || b < a || b > total
            }
        {
            return "range";
        }
        if !self.has_next {
            return if b == total { "done" } else { "incomplete" };
        }
        if self.page.saturating_add(1) >= self.limit {
            return "limit";
        }
        if b >= total || Some(b) != self.next_start {
            return "offset";
        }
        "next"
    }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Event {
    solution: bool,
    objection: bool,
    ticks: Option<i64>,
}

// Find the *first* applicable objection in document order, even when timestamps
// are unsorted. A later objection with an earlier date cannot change the first
// match. A missing timestamp always makes the order uncertain.
pub fn objections(events: &[Event]) -> Option<Vec<usize>> {
    if events.len() > 1_000_000 {
        return None;
    }
    let mut records = Vec::new();
    for (i, event) in events.iter().enumerate() {
        if event.objection && !event.solution {
            let time = event.ticks.unwrap_or(i64::MAX);
            if records.last().is_none_or(|&(previous, _)| previous < time) {
                records.push((time, i + 1));
            }
        }
    }
    Some(
        events
            .iter()
            .map(|event| {
                if !event.solution {
                    return 0;
                }
                let skip =
                    records.partition_point(|&(time, _)| time < event.ticks.unwrap_or(i64::MIN));
                records.get(skip).map_or(0, |&(_, index)| index)
            })
            .collect(),
    )
}

#[derive(Deserialize, Eq, Ord, PartialEq, PartialOrd)]
#[serde(deny_unknown_fields)]
pub struct Rank {
    // Declaration order matches the four keys of the GLPI reference sort.
    remedy: bool,
    ticks: i64,
    history: bool,
    disputed: bool,
}

pub fn excerpts(events: &[Rank]) -> Vec<usize> {
    let mut indices: Vec<_> = (0..events.len()).collect();
    indices.sort_by(|&a, &b| events[b].cmp(&events[a]));
    indices.truncate(40);
    indices
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn page() -> Page {
        serde_json::from_value(json!({
            "nativeStart":0,"observedStart":0,"start":1,"take":1,"size":3,"total":180000,
            "entries":[{"id":"11","status":"6"},{"id":"12","status":"5"},{"id":"13","status":"6"}],
            "selected":["12"],"ticket":null,"status":"old"
        }))
        .unwrap()
    }

    #[test]
    fn native_range_and_projected_slice_must_agree() {
        let mut p = page();
        assert_eq!(p.check(), "");
        p.selected[0] = "11".into();
        assert_eq!(p.check(), "pager");
        p.observed_start = 30;
        assert_eq!(p.check(), "shift");
        p.observed_start = 0;
        p.size = 1001;
        assert_eq!(p.check(), "limit");
    }

    #[test]
    fn check_rows_outside_the_slice_and_missing_columns() {
        let mut p = page();
        p.entries[2].status = None;
        assert_eq!(p.check(), "");
        p.entries[2].status = Some(String::new());
        assert_eq!(p.check(), "mismatch");
        p.status = Some(Status::All);
        p.entries[2].id = "11".into();
        assert_eq!(p.check(), "pager");
        for bad in ["0", "01", " 1", "1&x", "１２", "123456789012345678901"] {
            p.entries[2].id = bad.into();
            assert_eq!(p.check(), "pager");
        }
    }

    #[test]
    fn only_a_proved_empty_list_is_empty() {
        let mut p = page();
        p.selected.clear();
        p.entries.clear();
        p.start = 0;
        assert_eq!(p.check(), "pager");
        p.total = 0;
        assert_eq!(p.check(), "");
        p.total = 1;
        p.ticket = Some("42".into());
        p.entries.push(Entry {
            id: "43".into(),
            status: None,
        });
        p.selected.push("43".into());
        assert_eq!(p.check(), "mismatch");
    }

    #[test]
    fn cursor_consumes_seen_rows_and_bridges_native_pages() {
        let mut w = Window {
            start: 25,
            page: 2,
            size: 30,
            previous_size: Some(30),
            total: 180000,
            rows: (26..=30).map(|id| id.to_string()).collect(),
            seen: HashSet::from(["42".into()]),
            native: false,
            continues: true,
        };
        assert_eq!(w.select().unwrap().fill, 20);
        w.rows.extend((31..=50).map(|id| id.to_string()));
        let done = w.select().unwrap();
        assert_eq!(
            (done.keep.len(), done.next, done.native_start),
            (24, Some(50), 30)
        );
        assert!(!done.keep.contains(&16));
        w.page = 10;
        assert_eq!(w.select().unwrap().next, None);
        w.size = 50;
        assert!(w.select().is_none());
        w.size = 30;
        w.rows[24] = "26".into();
        assert!(w.select().is_none());
    }

    #[test]
    fn explicit_limit_is_distinct_from_a_missing_or_malformed_row() {
        let mut s = Section {
            fields: false,
            headers: 2,
            widths: vec![2, 2],
            maximum: 2,
            total: 2,
        };
        assert_eq!(s.read(), "complete");
        s.total = 3;
        assert_eq!(s.read(), "limited");
        s.maximum = 3;
        assert_eq!(s.read(), "invalid");
        s.widths.push(1);
        assert_eq!(s.read(), "invalid");
        s.fields = true;
        s.widths.clear();
        s.total = 0;
        assert_eq!(s.read(), "skip");
    }

    #[test]
    fn panel_requires_an_exact_chain_and_only_moves_forward() {
        let mut p = Panel {
            page: 0,
            limit: 2,
            expected: 1,
            previous_total: None,
            pager: true,
            empty: false,
            start: Some(1),
            end: Some(10),
            total: Some(20),
            has_next: true,
            next_start: Some(10),
        };
        assert_eq!(p.read(), "next");
        p.next_start = Some(11);
        assert_eq!(p.read(), "offset");
        p.has_next = false;
        assert_eq!(p.read(), "incomplete");
        p.page = 1;
        p.expected = 11;
        p.previous_total = Some(20);
        assert_eq!(p.read(), "range");
        p.start = Some(11);
        p.end = Some(20);
        assert_eq!(p.read(), "done");
        p.total = Some(21);
        assert_eq!(p.read(), "range");
        p.pager = false;
        assert_eq!(p.read(), "interrupted");
    }

    #[test]
    fn objections_match_the_first_applicable_event_even_in_reverse_order() {
        let mut events = Vec::new();
        for ticks in [Some(3), Some(1), Some(5), None, Some(7)] {
            events.push(Event {
                solution: false,
                objection: true,
                ticks,
            });
        }
        for ticks in [Some(4), Some(3), None, Some(9)] {
            events.push(Event {
                solution: true,
                objection: true,
                ticks,
            });
        }
        assert_eq!(&objections(&events).unwrap()[5..], &[3, 1, 1, 4]);
    }

    #[test]
    fn stable_excerpt_rank_preserves_remedies_beyond_the_display_limit() {
        let mut events: Vec<_> = (0..60)
            .map(|_| Rank {
                remedy: false,
                ticks: 9,
                history: false,
                disputed: false,
            })
            .collect();
        events[55].remedy = true;
        events[55].ticks = 1;
        events[56].disputed = true;
        let order = excerpts(&events);
        assert_eq!(order.len(), 40);
        assert_eq!(order[..4], [55, 56, 0, 1]);
    }

    #[test]
    fn refuse_extra_browser_data_in_ticket_facts() {
        assert!(
            serde_json::from_value::<Entry>(json!({"id":"42","status":"5","text":"ignored"}))
                .is_err()
        );
        assert!(
            serde_json::from_value::<Event>(
                json!({"solution":true,"objection":false,"ticks":1,"body":"ignored"})
            )
            .is_err()
        );
    }
}
