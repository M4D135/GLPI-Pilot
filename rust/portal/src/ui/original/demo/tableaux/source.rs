//! Borrow the original rows. Resolve every role once and preserve source indices
//! even when columns are reordered or a role is missing or ambiguous.
use super::super::correspondance::State as Mapping;
use super::{BAD, Demo, Local, Value, indicateurs::UNSUP, list};
use crate::signals::status;
use chrono::NaiveDateTime;
use glpi_pilot::{
    copies::lists::{List, mapping},
    history::parse_date,
};
use std::collections::{BTreeMap, BTreeSet};

const ROLES: [&str; 22] = [
    "id",
    "title",
    "status",
    "updated",
    "created",
    "priority",
    "requester",
    "assignee",
    "category",
    "followupAuthor",
    "taskAuthor",
    "",
    "",
    "type",
    "group",
    "closed",
    "",
    "",
    "",
    "location",
    "resolved",
    "due",
];

pub(in crate::ui::original) struct Source<'a> {
    pub table: &'a List,
    pub(in crate::ui::original) mapping: Option<&'a Mapping>,
    pub queries: &'a [Value],
    pub demo: Option<&'a Demo>,
    pub opened: NaiveDateTime,
    pub instance: &'a str,
    pub mapped: [Option<usize>; 22],
    pub reliable: bool,
    pub known: bool,
    pub complete: bool,
    pub test: bool,
    pub cached: bool,
    pub identity: &'a str,
}
impl<'a> Source<'a> {
    pub fn exercise(d: &'a Demo) -> Self {
        Self {
            table: &d.table,
            mapping: None,
            demo: Some(d),
            queries: d.query_library(),
            opened: d.opened,
            instance: &d.instance,
            mapped: std::array::from_fn(Some),
            reliable: true,
            known: true,
            complete: true,
            test: true,
            cached: false,
            identity: &d.people.identity,
        }
    }
    pub fn local(
        table: &'a List,
        session: &Value,
        instance: &'a str,
        opened: NaiveDateTime,
        mapping: &'a Mapping,
    ) -> Self {
        let bindings = mapping.indices(&table.headers);
        let mapped = std::array::from_fn(|i| bindings.get(ROLES[i]).copied());
        let mut ids = BTreeSet::new();
        let reliable = mapped[0].is_some_and(|id| {
            !table.rows().is_empty()
                && table.rows().iter().all(|row| {
                    let key = row[id].trim();
                    !key.is_empty()
                        && key.bytes().all(|b| b.is_ascii_digit())
                        && key.parse::<u64>().is_ok_and(|n| n > 0 && ids.insert(n))
                })
        });
        let known = mapped[2].is_some_and(|k| {
            table
                .rows()
                .iter()
                .all(|r| status(mapping.normalize("status", &r[k])) != 0)
        });
        Self {
            table,
            demo: None,
            queries: &[],
            instance,
            opened,
            mapped,
            reliable,
            known,
            identity: "",
            mapping: Some(mapping),
            complete: (session["sourceKind"] == "browser"
                && session["provenance"]["scopeVerified"] == true
                && session["complete"] == true)
                || session["fileReadComplete"] == true
                || session["testFileReadComplete"] == true,
            cached: session["cachedSource"] == true,
            test: session["testMode"] == true,
        }
    }
    pub fn interpretation(&self) -> Value {
        match self.mapping {
            Some(m) => m.interpretation(),
            None => self
                .demo
                .map(|d| d.correspondance.interpretation())
                .unwrap_or_default(),
        }
    }
    pub fn ready(&self) -> bool {
        self.complete && self.reliable && self.known
    }
    pub fn cell(&self, i: usize, k: usize) -> &'a str {
        let raw = self.mapped[k].map_or("", |c| self.table.rows()[i][c].as_str());
        if matches!(k, 0 | 3 | 4 | 20 | 21) {
            return raw;
        }
        self.mapping.map_or(raw, |m| m.normalize(ROLES[k], raw))
    }
    pub fn require(&self, k: usize) -> Local<()> {
        if k == 15 && self.demo.is_some() {
            return Err(UNSUP);
        }
        self.mapped[k].map(|_| ()).ok_or(UNSUP)
    }
    pub fn date(&self, i: usize, k: usize) -> Local<NaiveDateTime> {
        let raw = self.cell(i, k);
        self.mapping
            .map_or_else(|| parse_date(raw), |m| m.date(raw))
            .ok_or(UNSUP)
    }
    pub fn parts(&self, s: &'a str) -> impl Iterator<Item = &'a str> + 'a {
        let extra = self.mapping.map_or("", Mapping::separators);
        s.split(move |c: char| matches!(c, '\n' | '\r') || extra.contains(c))
            .map(str::trim)
            .filter(|s| !s.is_empty())
    }
    pub fn days(&self, old: bool) -> i64 {
        self.mapping
            .map_or(if old { 30 } else { 7 }, |m| m.days(old))
    }
    pub fn roster(&self) -> BTreeMap<String, (&str, usize, usize)> {
        let mut map = BTreeMap::new();
        for i in 0..self.table.rows().len() {
            let v = self.cell(i, 7);
            let active = matches!(status(self.cell(i, 2)), 1..=4);
            for name in self.parts(v).collect::<BTreeSet<_>>() {
                let (_, total, live) = map.entry(name.to_uppercase()).or_insert((name, 0, 0));
                *total += 1;
                *live += usize::from(active);
            }
        }
        map
    }
    pub fn selected(&self, a: &Value) -> Local<Vec<usize>> {
        if let Some(d) = self.demo {
            return super::super::scope(self.table, a, &d.people.identity);
        }
        if a["mine"] == true && self.identity.is_empty() {
            return Err("Choisissez une identité pour voir vos tickets.");
        }
        if a.get("mine").is_some_and(|v| !v.is_boolean())
            || a.get("focusKey").is_some_and(|v| v != "")
        {
            return Err(BAD);
        }
        let mut keys = BTreeSet::new();
        for item in list(&a["technicianKeys"])? {
            keys.insert(item.as_str().ok_or(BAD)?);
        }
        if keys.is_empty() && a["mine"] != true {
            return Ok((0..self.table.rows().len()).collect());
        }
        self.require(7)?;
        let roster = self.roster();
        if keys
            .iter()
            .any(|k| *k != "@unassigned" && !roster.contains_key(*k))
        {
            return Err("Technicien inconnu.");
        }
        Ok((0..self.table.rows().len())
            .filter(|&i| {
                let names = self.cell(i, 7);
                let has = |key: &str| self.parts(names).any(|v| v.trim().to_uppercase() == key);
                (a["mine"] != true || has(self.identity))
                    && (keys.is_empty()
                        || (names.trim().is_empty() && keys.contains("@unassigned"))
                        || keys.iter().any(|v| has(v)))
            })
            .collect())
    }

    pub fn supports(&self, k: &str) -> bool {
        if self.demo.is_some() || k == "total" {
            return true;
        }
        let required: &[usize] = match k {
            "high" => &[2, 5],
            "overdue" | "overdue-pending" => &[2, 21],
            "stale" => &[2, 3],
            "old" => &[2, 4],
            "unassigned" if self.mapped[7].is_some() => &[2, 7],
            "unassigned" => &[2, 14],
            "active-incidents" | "active-requests" => &[2, 13],
            "without-technician" => &[2, 7],
            "group-only" => &[2, 7, 14],
            "without-group" | "active-multiple-groups" => &[2, 14],
            "active-no-author" => &[2, 9, 10],
            "active-no-category" => &[2, 8],
            "missing-category" => &[8],
            _ => &[2],
        };
        required.iter().all(|k| self.mapped[*k].is_some())
    }
    pub fn grain(&self) -> &'static str {
        if self.reliable { "tickets" } else { "lignes" }
    }
    pub fn eligible(&self, i: usize, k: &str) -> bool {
        if !matches!(status(self.cell(i, 2)), 1..=4) {
            return false;
        }
        match k {
            "high" => matches!(
                mapping::norm(self.cell(i, 5)).as_str(),
                "1" | "2"
                    | "3"
                    | "4"
                    | "5"
                    | "6"
                    | "tres basse"
                    | "basse"
                    | "moyenne"
                    | "haute"
                    | "tres haute"
                    | "majeure"
                    | "very low"
                    | "low"
                    | "medium"
                    | "high"
                    | "very high"
                    | "major"
            ),
            "old" => self.date(i, 4).is_ok_and(|t| t <= self.opened),
            "stale" => self.date(i, 3).is_ok_and(|t| {
                t <= self.opened && self.date(i, 4).ok().is_none_or(|created| created <= t)
            }),
            "overdue" | "overdue-pending" => self.date(i, 21).is_ok(),
            _ => true,
        }
    }
    pub fn local_metric(&self, i: usize, k: &str) -> Local<bool> {
        if !self.supports(k) {
            return Err(UNSUP);
        }
        let s = status(self.cell(i, 2));
        let active = matches!(s, 1..=4);
        let members = |c| super::participation::members(self, i, c);
        let empty = |c| super::participation::is_missing(self.cell(i, c));
        Ok(match k {
            "total" => true,
            "active" => active,
            "new" => s == 1,
            "processing" => s == 2 || s == 3,
            "pending" => s == 4,
            "resolved" => s == 5,
            "closed" => s == 6,
            "unknown-status" => s == 0,
            "high" => {
                active
                    && matches!(
                        mapping::norm(self.cell(i, 5)).as_str(),
                        "haute"
                            | "tres haute"
                            | "majeure"
                            | "high"
                            | "very high"
                            | "major"
                            | "4"
                            | "5"
                            | "6"
                    )
            }
            "old" => {
                active
                    && self
                        .date(i, 4)
                        .is_ok_and(|t| (self.opened - t).num_days() >= self.days(true))
            }
            "stale" => {
                self.eligible(i, k)
                    && self
                        .date(i, 3)
                        .is_ok_and(|t| (self.opened - t).num_days() >= self.days(false))
            }
            "overdue" => active && s != 4 && self.date(i, 21).is_ok_and(|t| t < self.opened),
            "overdue-pending" => s == 4 && self.date(i, 21).is_ok_and(|t| t < self.opened),
            "unassigned" => active && members(7).is_empty() && empty(14),
            "without-technician" => active && members(7).is_empty(),
            "without-group" => active && members(14).is_empty(),
            "group-only" => active && members(7).is_empty() && !empty(14),
            "active-incidents" => active && self.cell(i, 13).eq_ignore_ascii_case("incident"),
            "active-requests" => {
                active
                    && matches!(
                        mapping::norm(self.cell(i, 13)).as_str(),
                        "demande" | "request"
                    )
            }
            "active-multiple-groups" => active && members(14).len() > 1,
            "active-no-author" => active && members(9).is_empty() && members(10).is_empty(),
            "active-no-category" => active && empty(8),
            "missing-category" => empty(8),
            _ => return Err(UNSUP),
        })
    }
}
