use super::*;
#[derive(Default)]
pub(super) struct Record {
    pub id: Option<u64>,
    pub status: u8,
    pub priority: u8,
    pub kind: u8,
    pub level: [u8; 2],
    pub solution: bool,
    pub category: bool,
    pub requester: bool,
    pub author: bool,
    pub group: bool,
    pub tech: usize,
    pub groups: usize,
    pub created: Option<Date>,
    pub updated: Option<Date>,
    pub resolved: Option<Date>,
    pub closed: Option<Date>,
    pub due: Option<Date>,
    pub no_due: bool,
    pub no_resolution: bool,
    pub dated: bool,
    pub history: bool,
    pub pairs: bool,
    pub invalid: bool,
    pub future: bool,
    pub inconsistent: bool,
    pub reported: [Option<f64>; 3],
    pub mismatch: Option<bool>,
    pub invited: bool,
    pub score: Option<f64>,
}
impl Record {
    pub fn active(&self) -> bool {
        matches!(self.status, 1..=4)
    }
    pub fn done(&self) -> bool {
        matches!(self.status, 5 | 6)
    }
    pub fn high(&self) -> bool {
        self.active() && self.priority >= 4
    }
    pub fn unassigned(&self) -> bool {
        self.active() && self.tech == 0 && !self.group
    }
    pub fn resolved(&self) -> bool {
        self.status == 5
            && self
                .resolved
                .is_some_and(|t| self.created.is_none_or(|c| t >= c))
    }
}
pub(super) fn elapsed(now: Date, date: Option<Date>, valid: bool) -> Option<f64> {
    let delta = now - date?;
    valid.then_some(delta.num_microseconds()? as f64 / 86_400_000_000.)
}
pub(super) fn range(start: Option<Date>, end: Option<Date>) -> Option<f64> {
    let delta = end? - start?;
    (delta >= chrono::TimeDelta::zero())
        .then_some(delta.num_microseconds()? as f64 / 3_600_000_000.)
}
fn severity(s: &str, priority: bool) -> u8 {
    match mapping::norm(s).as_str() {
        "1" | "tres basse" | "very low" => 1,
        "2" | "basse" | "low" => 2,
        "3" | "moyenne" | "medium" => 3,
        "4" | "haute" | "high" => 4,
        "5" | "tres haute" | "very high" => 5,
        "6" | "majeure" | "major" if priority => 6,
        "tres bas" if !priority => 1,
        "bas" if !priority => 2,
        "moyen" if !priority => 3,
        "haut" if !priority => 4,
        "tres haut" if !priority => 5,
        _ => 0,
    }
}
fn number_id(s: &str) -> Option<u64> {
    let v = s.trim();
    if v.is_empty() || v.encode_utf16().count() > 64 {
        return None;
    }
    let mut groups = v
        .split([' ', '\u{a0}', '\u{202f}'])
        .filter(|s| !s.is_empty())
        .peekable();
    let first = groups.next()?;
    if groups.peek().is_some() && first.len() > 3 {
        return None;
    }
    let mut raw = first.to_string();
    for g in groups {
        if g.len() != 3 {
            return None;
        }
        raw.push_str(g);
    }
    if !raw.bytes().all(|b| b.is_ascii_digit()) {
        return None;
    }
    raw.parse().ok().filter(|n| *n > 0)
}
pub(super) fn collect(
    source: &Source<'_>,
    settings: &Value,
    now: Time,
) -> Local<(Vec<Record>, BTreeMap<&'static str, usize>)> {
    let map = source.mapping.ok_or(BAD)?;
    let columns = map.indices(&source.table.headers);
    let scale = settings["dashboard"]["satisfactionScale"]
        .as_f64()
        .unwrap_or(5.);
    let priorities = &settings["dashboard"]["priorityRules"];
    let mut records = Vec::with_capacity(source.table.rows().len());
    // DashboardService normalizes all columns through the role dictionary
    // before applying status, number, assignment and date rules. Keep raw
    // source identifiers for incident contributors in evaluate.rs.
    for row in source.table.rows() {
        let cell = |role: &str| {
            columns
                .get(role)
                .and_then(|&c| row.get(c))
                .map(|s| map.query_value(role, s))
                .unwrap_or("")
        };
        let numeric = |role: &str| {
            map.source_number(cell(role))
                .filter(|n| n.is_finite() && *n >= 0.)
        };
        let priority = severity(cell("priority"), true);
        let level = [
            severity(cell("urgency"), false),
            severity(cell("impact"), false),
        ];
        let mismatch = if priority == 0 || level.contains(&0) {
            None
        } else {
            priorities[format!("{}:{}", level[1], level[0])]
                .as_u64()
                .map(|n| n != priority as u64)
        };
        let mut r = Record {
            id: number_id(cell("id")),
            status: status(cell("status")),
            priority,
            level,
            mismatch,
            kind: match mapping::norm(cell("type")).as_str() {
                "1" | "incident" => 1,
                "2" | "demande" | "request" => 2,
                _ => 0,
            },
            solution: !is_missing(cell("solution")),
            requester: !is_missing(cell("requester")),
            category: !is_missing(cell("category")),
            group: !is_missing(cell("group")),
            tech: map.query_members(cell("assignee")).len(),
            groups: map.query_members(cell("group")).len(),
            author: !map.query_members(cell("followupAuthor")).is_empty()
                || !map.query_members(cell("taskAuthor")).is_empty(),
            reported: [
                numeric("reportedAge"),
                numeric("reportedGroupCount").filter(|v| v.fract() == 0. && *v <= i32::MAX as f64),
                numeric("reportedAuthorCount").filter(|v| v.fract() == 0. && *v <= i32::MAX as f64),
            ],
            score: numeric("satisfaction").filter(|v| *v <= scale),
            invited: matches!(
                mapping::norm(cell("satisfaction-invited")).as_str(),
                "oui" | "yes" | "true" | "1"
            ) || map
                .date_at(cell("satisfaction-invited"), *now.offset())
                .is_some(),
            no_due: is_missing(cell("due")),
            no_resolution: is_missing(cell("resolved")),
            ..Default::default()
        };
        let mut date = |role: &str| -> Option<Date> {
            let raw = cell(role);
            if is_missing(raw) {
                return None;
            }
            r.dated = true;
            let Some(t) = map.date_at(raw, *now.offset()) else {
                r.invalid = true;
                return None;
            };
            if role != "due" {
                r.history = true;
                if t > source.opened {
                    r.future = true;
                    return None;
                }
            }
            Some(t)
        };
        r.created = date("created");
        r.updated = date("updated");
        r.resolved = date("resolved");
        r.closed = date("closed");
        r.due = date("due");
        r.pairs = r.created.is_some()
            && (r.updated.is_some() || r.resolved.is_some() || r.closed.is_some())
            || r.resolved.is_some() && r.closed.is_some();
        let before = |first: Option<Date>, second: Option<Date>| {
            first.zip(second).is_some_and(|(a, b)| b < a)
        };
        r.inconsistent = before(r.created, r.updated)
            || before(r.created, r.closed)
            || before(r.created, r.resolved)
            || before(r.resolved, r.closed);
        if before(r.created, r.updated) {
            r.updated = None
        }
        records.push(r);
    }
    Ok((records, columns))
}
