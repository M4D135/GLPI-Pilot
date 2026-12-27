//! Personal workspace rules. Reminder instants are UTC ticks. Briefing
//! deadlines are local wall-clock ticks parsed by the host in the source culture.
use serde::{Deserialize, Serialize};

#[derive(Clone, Copy, Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct DayFacts {
    pub mine: bool,
    pub active: Option<bool>,
    pub saved: bool,
    pub pinned: bool,
    pub queued: bool,
    pub reminder: Option<i64>,
    pub acknowledged: Option<i64>,
    pub snoozed_until: Option<i64>,
}

#[derive(Debug, PartialEq, Serialize)]
pub struct DayDecision {
    pub visible: bool,
    pub due: bool,
}

impl DayFacts {
    pub fn decide(&self, scope: u8, now: i64) -> Option<DayDecision> {
        let snoozed = self.snoozed_until.is_some_and(|until| until > now);
        let due = !snoozed
            && self
                .reminder
                .is_some_and(|at| at <= now && self.acknowledged.is_none_or(|ack| ack < at));
        let visible = match scope {
            0 => {
                !snoozed
                    && (self.queued
                        || due
                        || self.pinned
                        || (self.mine && self.active != Some(false)))
            }
            1 => self.mine,
            2 => self.queued,
            3 => self.pinned,
            4 => due,
            5 => snoozed,
            6 => self.saved,
            _ => return None,
        };
        Some(DayDecision { visible, due })
    }
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct BriefFacts {
    pub mine: bool,
    pub priority: Option<i32>,
    pub status: i32,
    pub due: Option<i64>,
    // None means absent from the previous observation, not unassigned.
    pub previously_mine: Option<bool>,
    pub status_changed: bool,
    pub due_changed: bool,
}

#[derive(Debug, Default, PartialEq, Serialize)]
pub struct Changes {
    pub priority: bool,
    pub overdue: bool,
    pub appeared: bool,
    pub assigned: bool,
    pub status: bool,
    pub due: bool,
}

impl BriefFacts {
    pub fn changes(&self, comparable: bool, now: i64) -> Changes {
        let open = !matches!(self.status, 5 | 6);
        let mut changes = Changes {
            priority: open && self.mine && self.priority.is_some_and(|p| p >= 4),
            overdue: open && self.due.is_some_and(|d| d < now),
            ..Changes::default()
        };
        if comparable {
            match self.previously_mine {
                None => changes.appeared = self.mine,
                Some(was_mine) => {
                    changes.assigned = self.mine && !was_mine;
                    changes.status = self.status_changed;
                    changes.due = self.due_changed;
                }
            }
        }
        changes
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reminder_is_inclusive_but_acknowledgement_and_snooze_are_not() {
        let mut row = DayFacts {
            reminder: Some(11),
            acknowledged: Some(10),
            snoozed_until: Some(11),
            ..DayFacts::default()
        };
        assert!(!row.decide(4, 10).unwrap().visible);
        assert!(row.decide(4, 11).unwrap().visible);
        row.acknowledged = Some(11);
        assert!(!row.decide(4, 12).unwrap().due);
        row.reminder = Some(12);
        assert!(row.decide(4, 12).unwrap().due);
        row.reminder = None;
        assert!(!row.decide(4, i64::MAX).unwrap().due);
    }

    #[test]
    fn explicit_scopes_keep_snoozed_rows_but_today_excludes_them() {
        let mut row = DayFacts {
            mine: true,
            ..DayFacts::default()
        };
        assert!(row.decide(0, 0).unwrap().visible);
        row.active = Some(false);
        assert!(!row.decide(0, 0).unwrap().visible);
        row.queued = true;
        row.saved = true;
        row.pinned = true;
        row.reminder = Some(0);
        row.snoozed_until = Some(1);
        for scope in 0..=6 {
            let d = row.decide(scope, 0).unwrap();
            assert_eq!(d.visible, !matches!(scope, 0 | 4));
            assert!(!d.due);
        }
        assert!(row.decide(7, 0).is_none());
    }

    #[test]
    fn no_inference_between_sources_or_from_absence() {
        let mut row = BriefFacts {
            mine: true,
            priority: Some(4),
            due: Some(100),
            status_changed: true,
            due_changed: true,
            ..BriefFacts::default()
        };
        assert_eq!(
            row.changes(false, 100),
            Changes {
                priority: true,
                ..Changes::default()
            }
        );
        let first = row.changes(true, 101);
        assert!(first.appeared && first.overdue);
        assert!(!first.assigned && !first.status && !first.due);
        row.previously_mine = Some(false);
        for status in [5, 6] {
            row.status = status;
            assert_eq!(
                row.changes(true, 101),
                Changes {
                    assigned: true,
                    status: true,
                    due: true,
                    ..Changes::default()
                }
            );
        }
        row.previously_mine = Some(true);
        assert!(!row.changes(true, 101).assigned);
    }
}
