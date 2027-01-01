//! Window placement and tab state. No data rows, paths or executable actions.
use serde::{Deserialize, Serialize};
use std::collections::BTreeSet;

const TABS: [&str; 6] = [
    "home",
    "records",
    "interventions",
    "pilot",
    "data",
    "settings",
];
const MODES: [(&str, &str, usize); 8] = [
    ("left", "Gauche", 2),
    ("right", "Droite", 2),
    ("top", "Haut", 2),
    ("bottom", "Bas", 2),
    ("full", "Réunir", 1),
    ("wide", "Deux tiers", 2),
    ("three", "Trio", 3),
    ("four", "Quarts", 4),
];
const BAD: &str = "Disposition indisponible pour les sections ouvertes.";
#[derive(Debug, Clone, PartialEq, Eq, Default, Serialize)]
struct Layout {
    mode: String,
    panes: Vec<String>,
}
#[derive(Debug, Clone, Serialize, Deserialize, Eq, PartialEq)]
#[serde(deny_unknown_fields)]
struct Frame {
    #[serde(default)]
    right: bool,
    #[serde(default)]
    titles: TabTitles,
    x: u8,
    y: u8,
    sidebar: u16,
    rows: u8,
    panes: [String; 3],
}
#[derive(Debug, Default, Clone, Copy, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "lowercase")]
enum TabTitles {
    #[default]
    Both,
    Icons,
    Text,
}
impl Default for Frame {
    fn default() -> Self {
        Self {
            right: false,
            titles: TabTitles::Both,
            x: 50,
            y: 50,
            sidebar: 214,
            rows: 31,
            panes: ["list", "case", "events"].map(str::to_owned),
        }
    }
}
impl Frame {
    fn valid(&self) -> bool {
        (35..=65).contains(&self.x)
            && (35..=65).contains(&self.y)
            && (160..=440).contains(&self.sidebar)
            && (24..=56).contains(&self.rows)
            && ["list", "case", "events"]
                .iter()
                .all(|id| self.panes.iter().any(|pane| pane == id))
    }
}
// The persisted projection never contains opened records, page text, active
// commands, history, a session revision or external credentials.
#[derive(Deserialize, Serialize, Clone, Debug)]
#[serde(deny_unknown_fields)]
struct Saved {
    frame: Frame,
    tabs: Vec<String>,
    pins: BTreeSet<String>,
}
impl Saved {
    fn valid(&self) -> bool {
        let unique: BTreeSet<_> = self.tabs.iter().cloned().collect();
        self.frame.valid()
            && !unique.is_empty()
            && unique.len() == self.tabs.len()
            && unique.iter().all(|name| TABS.contains(&name.as_str()))
            && self.pins.is_subset(&unique)
    }
}
type Slots = [Option<Saved>; 3];
#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct Book {
    current: Saved,
    slots: Slots,
}
#[derive(Default, Serialize, Debug, Clone)]
pub struct Desk {
    #[serde(skip)]
    slots: Slots,
    frame: Frame,
    revision: u64,
    tabs: Vec<String>,
    pins: BTreeSet<String>,
    recent: Vec<String>,
    active: String,
    layout: Layout,
    undo: Option<Layout>,
}
#[derive(Deserialize)]
#[serde(tag = "op", rename_all = "lowercase", deny_unknown_fields)]
enum Request {
    Visit { tab: String },
    Close { tab: String },
    Pin { tab: String },
    Move { tab: String, to: usize },
    Split { tab: String, mode: String },
    Undo,
    Configure { frame: Frame },
    Store { slot: usize, frame: Frame },
    Load { slot: usize },
    Defaults,
    Reset,
}
fn safe(s: &str) -> bool {
    matches!(s, "home" | "records" | "interventions" | "pilot")
}
impl Desk {
    fn snapshot(&self) -> Saved {
        Saved {
            frame: self.frame.clone(),
            tabs: self.tabs.clone(),
            pins: self.pins.clone(),
        }
    }
    pub fn preferences(&self) -> serde_json::Value {
        let current = self.snapshot();
        if self.slots.iter().all(Option::is_none) {
            return serde_json::json!(current);
        }
        serde_json::json!(Book {
            current,
            slots: self.slots.clone()
        })
    }
    fn apply(&mut self, saved: Saved) {
        self.tabs = saved.tabs;
        self.frame = saved.frame;
        self.pins = saved.pins;
        // A layout never navigates, closes the working form or revives an old projection.
        if !self.active.is_empty() && !self.tabs.contains(&self.active) {
            self.tabs.push(self.active.clone());
        }
        self.recent.retain(|tab| self.tabs.contains(tab));
        self.clear_layout()
    }
    pub fn restore(&mut self, revision: u64, value: &serde_json::Value) {
        if revision == 0 || self.revision == revision {
            return;
        }
        *self = Self {
            revision,
            ..Default::default()
        };
        if let Ok(book) = serde_json::from_value::<Book>(value.clone()) {
            if book.current.valid() && book.slots.iter().flatten().all(Saved::valid) {
                self.slots = book.slots;
                self.apply(book.current)
            }
        } else if let Ok(saved) = serde_json::from_value::<Saved>(value.clone())
            && saved.valid()
        {
            self.apply(saved)
        }
    }

    /// Only the exact active visit can lend its controls. A saved tab or a
    /// read-only pane is insufficient, even when it belongs to this revision.
    pub fn interactive(&self, revision: u64) -> Option<(&'static str, &'static str)> {
        if revision == 0 || self.revision != revision || !self.tabs.contains(&self.active) {
            return None;
        }
        let id = *TABS.iter().find(|id| **id == self.active)?;
        Some((
            id,
            match id {
                "home" => "Accueil",
                "records" => "Tickets",
                "interventions" => "Interventions",
                "pilot" => "Supervision",
                "data" => "Données",
                "settings" => "Réglages",
                _ => return None,
            },
        ))
    }

    /// Saving an arrangement never grants a visit in this session.
    pub fn retains_window(&self, revision: u64, id: &str) -> bool {
        revision != 0
            && self.revision == revision
            && TABS.contains(&id)
            && self.recent.iter().any(|t| t == id)
            && self.tabs.iter().any(|t| t == id)
    }

    pub fn projection(
        &self,
        revision: u64,
        tab: &str,
        lines: &[String],
    ) -> Result<&'static str, &'static str> {
        if self.revision != revision
            || self.active != tab
            || lines.is_empty()
            || lines.len() > 14
            || lines.iter().any(|s| {
                s.trim().is_empty()
                    || s.encode_utf16().count() > 128
                    || s.chars().any(|c| {
                        c.is_control()
                            || matches!(c,'\u{202a}'..='\u{202e}'|'\u{2066}'..='\u{2069}')
                    })
            })
        {
            return Err(BAD);
        }
        match tab {
            "home" => Ok("Accueil"),
            "records" => Ok("Tickets"),
            "interventions" => Ok("Interventions"),
            "pilot" => Ok("Supervision"),
            _ => Err(BAD),
        }
    }

    fn candidates(&self, first: &str) -> Vec<String> {
        let mut list = Vec::new();
        for tab in std::iter::once(first)
            .chain(std::iter::once(self.active.as_str()))
            .chain(
                self.layout
                    .panes
                    .iter()
                    .chain(&self.recent)
                    .map(String::as_str),
            )
        {
            if safe(tab) && self.recent.iter().any(|v| v == tab) && !list.iter().any(|v| v == tab) {
                list.push(tab.to_owned())
            }
        }
        list
    }
    fn clear_layout(&mut self) {
        self.layout = Layout::default();
        self.undo = None;
    }
    fn visit(&mut self, tab: String) {
        if !self.tabs.contains(&tab) {
            self.tabs.push(tab.clone())
        }
        if !self.layout.panes.contains(&tab) {
            self.clear_layout()
        }
        self.recent.retain(|v| *v != tab);
        self.recent.insert(0, tab.clone());
        self.active = tab;
    }
    pub fn execute(
        &mut self,
        revision: u64,
        args: serde_json::Value,
    ) -> Result<serde_json::Value, &'static str> {
        use Request::*;
        if revision == 0 {
            return Err(BAD);
        }
        if self.revision != revision {
            *self = Desk {
                revision,
                ..Default::default()
            };
        }
        match serde_json::from_value::<Request>(args).map_err(|_| BAD)? {
            Visit { tab } if TABS.contains(&tab.as_str()) => {
                if self.tabs.is_empty() {
                    self.tabs.push("home".into());
                    self.pins.insert("home".into());
                }
                self.visit(tab)
            }
            Close { tab }
                if self.tabs.contains(&tab) && self.active != tab && !self.pins.contains(&tab) =>
            {
                self.tabs.retain(|v| *v != tab);
                self.recent.retain(|v| *v != tab);
                if self.layout.panes.contains(&tab) {
                    self.clear_layout()
                }
                self.undo = None;
            }
            Pin { tab } if self.tabs.contains(&tab) => {
                if !self.pins.remove(&tab) {
                    self.pins.insert(tab);
                }
                self.tabs.sort_by_key(|v| !self.pins.contains(v));
            }
            Move { tab, to } if to < self.tabs.len() => {
                let i = self.tabs.iter().position(|v| *v == tab).ok_or(BAD)?;
                self.tabs.remove(i);
                self.tabs.insert(to, tab);
            }
            Split { tab, mode } if self.tabs.contains(&tab) => {
                let count = MODES.iter().find(|f| f.0 == mode).ok_or(BAD)?.2;
                let mut next = Layout::default();
                if count > 1 {
                    let mut panes = self.candidates(&tab);
                    if !safe(&tab) || !safe(&self.active) || panes.len() < count {
                        return Err(BAD);
                    }
                    panes.truncate(count);
                    next = Layout { mode, panes };
                }
                if self.layout != next {
                    self.undo = Some(std::mem::replace(&mut self.layout, next))
                }
            }
            Undo => {
                let last = self.undo.take().ok_or(BAD)?;
                if !last.panes.is_empty() && !last.panes.contains(&self.active) {
                    return Err(BAD);
                }
                self.layout = last;
            }
            Configure { frame } if !self.active.is_empty() && frame.valid() => self.frame = frame,
            Store {
                slot: slot @ 1..=3,
                frame,
            } if !self.active.is_empty() && frame.valid() => {
                self.frame = frame;
                self.slots[slot - 1] = Some(self.snapshot())
            }
            Load { slot: slot @ 1..=3 } if !self.active.is_empty() => {
                let saved = self.slots[slot - 1].clone().ok_or(BAD)?;
                self.apply(saved)
            }
            Defaults if !self.active.is_empty() => {
                self.frame = Frame::default();
                self.tabs = TABS
                    .iter()
                    .filter(|t| self.tabs.iter().any(|id| id == **t))
                    .map(|t| (*t).to_string())
                    .collect();
                self.pins = self.tabs.iter().filter(|s| *s == "home").cloned().collect();
                self.clear_layout();
            }
            Reset => *self = Self::default(),
            _ => return Err(BAD),
        }
        let mut state = serde_json::json!(self);
        state["slots"] = serde_json::json!(self.slots.each_ref().map(Option::is_some));
        state["modes"] = serde_json::json!(MODES);
        state["available"] = serde_json::json!(if safe(&self.active) {
            self.candidates(&self.active).len()
        } else {
            0
        });
        Ok(state)
    }
}

pub const PLACEMENTS: [&str; 13] = [
    "Moitié gauche",
    "Moitié droite",
    "Moitié haute",
    "Moitié basse",
    "Quart supérieur gauche",
    "Quart supérieur droit",
    "Quart inférieur gauche",
    "Quart inférieur droit",
    "Deux tiers à gauche",
    "Dernier tiers à droite",
    "Premier tiers à gauche",
    "Deux tiers à droite",
    "Centrer",
];
/// Return x,y,width,height relative to the monitor's usable rectangle.
pub fn placement(
    index: usize,
    work: [i32; 2],
    size: [i32; 2],
    minimum: [i32; 2],
) -> Option<[i32; 4]> {
    let [w, h] = work;
    if !(1..=1_000_000).contains(&w) || !(1..=1_000_000).contains(&h) {
        return None;
    }
    let mut left = 0;
    let mut top = 0;
    let mut right = w;
    let mut bottom = h;
    match index {
        0 => right = w / 2,
        1 => left = w / 2,
        2 => bottom = h / 2,
        3 => top = h / 2,
        4..=7 => {
            if index.is_multiple_of(2) {
                right = w / 2
            } else {
                left = w / 2
            }
            if index < 6 {
                bottom = h / 2
            } else {
                top = h / 2
            }
        }
        8 => right = w * 2 / 3,
        9 => left = w * 2 / 3,
        10 => right = w / 3,
        11 => left = w / 3,
        12 => {
            right = size[0];
            bottom = size[1]
        }
        _ => return None,
    }
    let width = right.saturating_sub(left).clamp(minimum[0].clamp(1, w), w);
    let height = bottom.saturating_sub(top).clamp(minimum[1].clamp(1, h), h);
    if index == 12 {
        left = (w - width) / 2;
        top = (h - height) / 2
    }
    Some([left.min(w - width), top.min(h - height), width, height])
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn splits_reunite_without_navigation_and_never_admit_settings() {
        let mut d = Desk::default();
        for t in &TABS[..4] {
            d.execute(7, json!({"op":"visit","tab":t})).unwrap();
        }
        let original = d.tabs.clone();
        for i in 0..30 {
            let mode = MODES[i % 8].0;
            if mode == "full" {
                continue;
            }
            d.execute(7, json!({"op":"split","mode":mode,"tab":"home"}))
                .unwrap();
            assert!(d.layout.panes.contains(&d.active));
            assert_eq!(d.layout.panes.len(), MODES[i % 8].2);
            d.execute(7, json!({"op":"undo"})).unwrap();
            assert_eq!(d.tabs, original);
            assert_eq!(d.active, "pilot");
            assert!(d.layout.panes.is_empty());
        }
        d.execute(7, json!({"op":"visit","tab":"settings"}))
            .unwrap();
        assert!(
            d.execute(7, json!({"op":"split","tab":"home","mode":"left"}))
                .is_err()
        );
        assert!(
            d.execute(7, json!({"op":"visit","tab":"assistant"}))
                .is_err()
        );
        assert!(
            d.execute(7, json!({"op":"visit","tab":"home","url":"other"}))
                .is_err()
        );
        assert!(d.execute(8, json!({"op":"undo"})).is_err());
        assert!(d.tabs.is_empty());
    }
    #[test]
    fn only_display_preferences_survive_a_restart() {
        let mut desk = Desk::default();
        for tab in ["home", "records", "pilot"] {
            desk.execute(7, json!({"op":"visit","tab":tab})).unwrap();
        }
        desk.execute(7, json!({"op":"pin","tab":"pilot"})).unwrap();
        desk.execute(7, json!({"op":"move","tab":"home","to":1}))
            .unwrap();
        let frame = json!({"right":true,"titles":"icons","x":42,"y":63,"rows":27,"sidebar":250,"panes":["events","list","case"]});
        desk.execute(7, json!({"op":"configure","frame":frame}))
            .unwrap();
        let saved = desk.preferences();
        assert_eq!(saved.as_object().unwrap().len(), 3);
        let mut next = Desk::default();
        next.restore(16, &saved);
        assert!(next.active.is_empty() && next.recent.is_empty());
        assert_eq!(next.preferences(), saved);
        let result = next
            .execute(16, json!({"op":"visit","tab":"pilot"}))
            .unwrap();
        assert_eq!(result["frame"], frame);
        assert_eq!(result["tabs"], json!(["pilot", "home", "records"]));
        assert_eq!(result["available"], 1);
        assert!(
            next.execute(16, json!({"op":"split","mode":"left","tab":"records"}))
                .is_err()
        );
        for (field, val) in [
            ("right", json!(1)),
            ("titles", json!("unknown")),
            ("x", json!(0)),
            ("y", json!(66)),
            ("sidebar", json!(441)),
            ("sidebar", json!(159)),
            ("rows", json!(57)),
            ("rows", json!(12)),
            ("panes", json!(["case", "case", "list"])),
            ("role", json!("admin")),
        ] {
            let mut bad = frame.clone();
            bad[field] = val;
            assert!(
                next.execute(16, json!({"op":"configure","frame":bad}))
                    .is_err()
            );
            assert_eq!(next.preferences(), saved);
        }
        next.execute(16, json!({"op":"defaults"})).unwrap();
        assert_eq!(next.frame, Frame::default());
        let mut forged = saved.clone();
        forged["tabs"][0] = json!("assistant");
        next.restore(17, &forged);
        assert!(next.tabs.is_empty());
    }
    #[test]
    fn three_slots_survive_defaults_without_reviving_old_views() {
        let mut d = Desk::default();
        for tab in ["home", "records"] {
            d.execute(1, json!({"op":"visit","tab":tab})).unwrap();
        }
        d.execute(1, json!({"op":"move","tab":"records","to":0}))
            .unwrap();
        d.execute(1, json!({"op":"pin","tab":"records"})).unwrap();
        let mut frame = serde_json::json!(Frame::default());
        for (i, (rows, sidebar)) in [(24, 160), (33, 260), (56, 440)].into_iter().enumerate() {
            frame["rows"] = json!(rows);
            frame["sidebar"] = json!(sidebar);
            d.execute(1, json!({"op":"store","slot":i+1,"frame":frame}))
                .unwrap();
        }
        let stored = d.execute(1, json!({"op":"defaults"})).unwrap();
        assert_eq!(stored["slots"], json!([true, true, true]));
        let mut saved = d.preferences();
        let mut next = Desk::default();
        next.restore(2, &saved);
        next.execute(2, json!({"op":"visit","tab":"pilot"}))
            .unwrap();
        for (slot, height) in [(1, 24), (2, 33), (3, 56)] {
            let state = next.execute(2, json!({"op":"load","slot":slot})).unwrap();
            assert_eq!(state["frame"]["rows"], height);
            assert_eq!(state["active"], "pilot");
            assert_eq!(state["available"], 1);
            assert_eq!(state["tabs"], json!(["records", "home", "pilot"]));
            assert!(next.pins.contains("records"));
        }
        for req in [
            json!({"op":"load","slot":0}),
            json!({"op":"store","slot":4,"frame":frame}),
            json!({"op":"load","slot":1,"title":"X"}),
        ] {
            assert!(next.execute(2, req).is_err());
        }
        saved["slots"][2]["frame"]["ticket"] = json!(42);
        next.restore(3, &saved);
        assert!(next.tabs.is_empty());
        next.execute(3, json!({"op":"visit","tab":"home"})).unwrap();
        assert!(next.execute(3, json!({"op":"load","slot":3})).is_err());
    }
    #[test]
    fn simultaneous_windows_survive_other_visits_and_revoke_by_context() {
        let mut d = Desk::default();
        for tab in TABS {
            d.execute(4, serde_json::json!({"op":"visit","tab":tab}))
                .unwrap();
        }
        let mut restored = Desk::default();
        restored.restore(4, &d.preferences());
        for tab in TABS {
            assert!(d.retains_window(4, tab));
            assert!(!d.retains_window(5, tab));
            assert!(!restored.retains_window(4, tab));
        }
        d.execute(4, serde_json::json!({"op":"close","tab":"records"}))
            .unwrap();
        assert!(!d.retains_window(4, "records"));
        assert!(d.retains_window(4, "settings"));
        d.execute(4, serde_json::json!({"op":"reset"})).unwrap();
        assert!(TABS.iter().all(|t| !d.retains_window(4, t)));
    }

    #[test]
    fn only_a_current_visit_can_move_its_interactive_controls() {
        let mut d = Desk::default();
        for tab in TABS {
            assert!(d.interactive(1).is_none());
            d.execute(1, serde_json::json!({"op":"visit","tab":tab}))
                .unwrap();
            assert_eq!(d.interactive(1).unwrap().0, tab);
            assert!(d.interactive(2).is_none());
            let mut other = Desk::default();
            other.restore(1, &d.preferences());
            assert!(other.interactive(1).is_none());
            d.execute(1, serde_json::json!({"op":"reset"})).unwrap();
        }
    }

    #[test]
    fn detached_projection_requires_a_current_allowed_page_and_plain_text() {
        let mut d = Desk::default();
        d.execute(7, json!({"op":"visit","tab":"records"})).unwrap();
        let data = vec!["Relevé de test".into()];
        assert_eq!(d.projection(7, "records", &data), Ok("Tickets"));
        assert!(d.projection(8, "records", &data).is_err());
        assert!(d.projection(7, "home", &data).is_err());
        assert!(
            d.projection(7, "records", &["Test\nMessage".into()])
                .is_err()
        );
        assert!(d.projection(7, "records", &["a".repeat(129)]).is_err());
        d.execute(7, json!({"op":"visit","tab":"settings"}))
            .unwrap();
        assert!(d.projection(7, "settings", &data).is_err());
    }
    #[test]
    fn tabs_do_not_close_a_pinned_or_active_section() {
        let mut d = Desk::default();
        for t in &TABS[..3] {
            d.execute(3, json!({"op":"visit","tab":t})).unwrap();
        }
        for t in ["home", "interventions"] {
            assert!(d.execute(3, json!({"op":"close","tab":t})).is_err());
        }
        d.execute(3, json!({"op":"pin","tab":"home"})).unwrap();
        d.execute(3, json!({"op":"move","tab":"records","to":0}))
            .unwrap();
        assert_eq!(d.tabs[0], "records");
        d.execute(3, json!({"op":"close","tab":"home"})).unwrap();
        assert!(!d.recent.contains(&"home".to_string()));
    }
    #[test]
    fn fractional_windows_use_every_pixel_and_respect_the_work_area() {
        for w in [780, 901, 1366, 1921, 3840] {
            let p = |i| placement(i, [w, 1033], [825, 780], [1, 1]).unwrap();
            for (i, j) in [(0, 1), (4, 5), (6, 7), (8, 9), (10, 11)] {
                assert_eq!(p(i)[2], p(j)[0]);
                assert_eq!(p(j)[0] + p(j)[2], w);
            }
            for i in 0..PLACEMENTS.len() {
                let [x, y, a, b] = placement(i, [w, 1033], [1000, 700], [780, 510]).unwrap();
                assert!(x >= 0 && y >= 0 && a >= 780 && b >= 510 && x + a <= w && y + b <= 1033);
            }
        }
        assert!(placement(13, [800, 600], [1, 1], [1, 1]).is_none());
    }
}
