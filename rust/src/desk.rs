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
    x: u8,
    y: u8,
    sidebar: u16,
    rows: u8,
    panes: [String; 3],
}
impl Default for Frame {
    fn default() -> Self {
        Self {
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
            && (176..=340).contains(&self.sidebar)
            && matches!(self.rows, 27 | 31 | 37)
            && ["list", "case", "events"]
                .iter()
                .all(|id| self.panes.iter().any(|pane| pane == id))
    }
}
// The persisted projection never contains opened records, page text, active
// commands, history, a session revision or external credentials.
#[derive(Deserialize, Serialize)]
#[serde(deny_unknown_fields)]
struct Saved {
    frame: Frame,
    tabs: Vec<String>,
    pins: BTreeSet<String>,
}
#[derive(Default, Serialize, Debug, Clone)]
pub struct Desk {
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
    Defaults,
    Reset,
}
fn safe(s: &str) -> bool {
    matches!(s, "home" | "records" | "interventions" | "pilot")
}
impl Desk {
    pub fn preferences(&self) -> serde_json::Value {
        serde_json::json!(Saved {
            frame: self.frame.clone(),
            tabs: self.tabs.clone(),
            pins: self.pins.clone()
        })
    }
    pub fn restore(&mut self, revision: u64, value: &serde_json::Value) {
        if revision == 0 || self.revision == revision {
            return;
        }
        *self = Self {
            revision,
            ..Default::default()
        };
        let Ok(saved) = serde_json::from_value::<Saved>(value.clone()) else {
            return;
        };
        let unique: BTreeSet<_> = saved.tabs.iter().cloned().collect();
        if saved.frame.valid()
            && !unique.is_empty()
            && unique.len() == saved.tabs.len()
            && unique.iter().all(|name| TABS.contains(&name.as_str()))
            && saved.pins.is_subset(&unique)
        {
            self.frame = saved.frame;
            self.tabs = saved.tabs;
            self.pins = saved.pins;
        }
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
        let frame = json!({"x":42,"y":63,"rows":27,"sidebar":250,"panes":["events","list","case"]});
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
            ("x", json!(0)),
            ("y", json!(66)),
            ("sidebar", json!(341)),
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
