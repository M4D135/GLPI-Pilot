//! Personal metric boards, without persisted results or ticket rows.
use crate::{analytics::*, signals::METRICS};
use serde::{Deserialize, Serialize};
use std::collections::HashSet;
pub const MAX: usize = 512 * 1024;
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
pub struct Journal {
    pub current: Layout,
    pub undo: Vec<Layout>,
    pub redo: Vec<Layout>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Layout {
    pub version: u8,
    pub active_board_id: String,
    pub boards: Vec<Board>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Board {
    pub id: String,
    pub name: String,
    pub widgets: Vec<Widget>,
    pub presentation: Option<Deck>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Widget {
    pub id: String,
    pub kind: String,
    pub source_key: String,
    pub title: String,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Deck {
    pub version: u8,
    pub slides: Vec<Slide>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Slide {
    pub id: String,
    pub title: String,
    pub items: Vec<Item>,
}
#[derive(Clone, Debug, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "PascalCase", deny_unknown_fields)]
pub struct Item {
    pub id: String,
    pub widget_id: String,
    pub x: u32,
    pub y: u32,
    pub width: u32,
    pub height: u32,
}
impl Deck {
    fn check(&self, widgets: &HashSet<&str>) -> Result<()> {
        if self.version != 1 || self.slides.len() > 40 {
            return Err(INVALID);
        }
        let mut slides = HashSet::new();
        let mut items = HashSet::new();
        for slide in &self.slides {
            if !text(&slide.id, 96)
                || !slides.insert(&slide.id)
                || slide.items.len() > 20
                || slide.title.encode_utf16().count() > 180
                || slide.title.chars().any(char::is_control)
            {
                return Err(INVALID);
            }
            let mut shown = HashSet::new();
            for i in &slide.items {
                if !text(&i.id, 96)
                    || !items.insert(&i.id)
                    || items.len() > 300
                    || !widgets.contains(i.widget_id.as_str())
                    || !shown.insert(&i.widget_id)
                    || !(80..=1000).contains(&i.width)
                    || !(80..=1000).contains(&i.height)
                    || i.x > 1000 - i.width
                    || i.y > 1000 - i.height
                {
                    return Err("Bloc hors de la diapositive, répété ou indicateur absent.");
                }
            }
        }
        Ok(())
    }
}
impl Board {
    pub fn new(id: String, name: &str) -> Self {
        Self {
            id,
            name: name.into(),
            widgets: vec![],
            presentation: None,
        }
    }
    pub fn add(&mut self, id: String, key: &str, title: &str) {
        self.widgets.push(Widget {
            id,
            kind: "metric".into(),
            source_key: key.into(),
            title: title.into(),
        });
    }
}
impl Layout {
    pub fn active(&mut self) -> Result<&mut Board> {
        self.boards
            .iter_mut()
            .find(|b| b.id == self.active_board_id)
            .ok_or(INVALID)
    }
    pub fn check(&self) -> Result<()> {
        if self.version != 1 || !(1..=12).contains(&self.boards.len()) {
            return Err("Choisissez entre 1 et 12 tableaux.");
        }
        let mut boards = HashSet::new();
        for b in &self.boards {
            if !text(&b.id, 96)
                || !boards.insert(&b.id)
                || !text(&b.name, 120)
                || b.widgets.len() > 60
            {
                return Err(INVALID);
            }
            let mut widgets = HashSet::new();
            for w in &b.widgets {
                if !text(&w.id, 96)
                    || !widgets.insert(w.id.as_str())
                    || w.kind != "metric"
                    || w.title.encode_utf16().count() > 180
                    || w.title.chars().any(char::is_control)
                    || !(METRICS[..8].iter().any(|m| m.0 == w.source_key)
                        || w.source_key.strip_prefix("query:").is_some_and(guid))
                {
                    return Err(INVALID);
                }
            }
            if let Some(deck) = &b.presentation {
                deck.check(&widgets)?
            }
        }
        if !boards.contains(&self.active_board_id) {
            return Err("Tableau actif absent.");
        }
        bytes(self, MAX)?;
        Ok(())
    }
    pub fn append(&self, other: Self, mut id: impl FnMut() -> Result<String>) -> Result<Self> {
        other.check()?;
        let mut next = self.clone();
        let mut names: HashSet<_> = self.boards.iter().map(|b| b.name.to_lowercase()).collect();
        for mut b in other.boards {
            let active = b.id == other.active_board_id;
            if next.boards.iter().any(|x| x.id == b.id) {
                b.id = id()?
            }
            if active {
                next.active_board_id = b.id.clone()
            }
            let base = b.name.clone();
            let mut index = 1;
            while !names.insert(b.name.to_lowercase()) {
                let suffix = if index == 1 {
                    " (importé)".to_owned()
                } else {
                    format!(" (importé {index})")
                };
                let mut prefix = base.clone();
                while prefix.encode_utf16().count() + suffix.encode_utf16().count() > 120 {
                    prefix.pop();
                }
                b.name = format!("{}{suffix}", prefix.trim_end());
                index += 1;
            }
            next.boards.push(b);
        }
        next.check()?;
        Ok(next)
    }
}
impl Default for Journal {
    fn default() -> Self {
        let mut b = Board::new("overview".into(), "Pilotage");
        for (k, name) in &METRICS[..8] {
            b.add(k.to_string(), k, name)
        }
        Self {
            current: Layout {
                version: 1,
                active_board_id: b.id.clone(),
                boards: vec![b],
            },
            undo: vec![],
            redo: vec![],
        }
    }
}
impl Journal {
    pub fn validate(&self) -> Result<()> {
        if self.undo.len() + self.redo.len() > 20 {
            return Err(INVALID);
        }
        for layout in self.undo.iter().chain(&self.redo).chain([&self.current]) {
            layout.check()?
        }
        bytes(self, 4 * 1024 * 1024)?;
        Ok(())
    }
    pub fn save(&mut self, next: Layout) -> Result<()> {
        next.check()?;
        if next != self.current {
            self.redo.clear();
            self.undo.push(std::mem::replace(&mut self.current, next));
            if self.undo.len() > 20 {
                self.undo.remove(0);
            }
        }
        Ok(())
    }
    pub fn step(&mut self, redo: bool) -> Result<()> {
        let (from, to) = if redo {
            (&mut self.redo, &mut self.undo)
        } else {
            (&mut self.undo, &mut self.redo)
        };
        let next = from.pop().ok_or("Aucune modification dans ce sens.")?;
        to.push(std::mem::replace(&mut self.current, next));
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::{Value, json};
    fn layout(n: usize) -> Layout {
        Layout {
            version: 1,
            active_board_id: "b0".into(),
            boards: (0..n)
                .map(|i| {
                    let mut b = Board::new(format!("b{i}"), &format!("File {i}"));
                    b.add("w".into(), "total", "");
                    b
                })
                .collect(),
        }
    }
    #[test]
    fn reference_631_layout_and_slides() {
        let f: Value = serde_json::from_str(include_str!("../../parity/analytics.json")).unwrap();
        for v in f["layouts"].as_array().unwrap() {
            assert_eq!(
                layout(v["n"].as_u64().unwrap() as usize).check().is_ok(),
                v["ok"]
            )
        }
        for v in f["slides"].as_array().unwrap() {
            let mut one = layout(1);
            one.active().unwrap().presentation =
                Some(serde_json::from_value(v["deck"].clone()).unwrap());
            assert_eq!(one.check().is_ok(), v["ok"]);
        }
        let next = layout(1).append(layout(1), || Ok("new".into())).unwrap();
        assert_eq!(
            json!(next.boards.iter().map(|b| &b.name).collect::<Vec<_>>()),
            f["appended"]
        );
        assert_eq!(next.active_board_id == "new", f["active"]);
        assert!(layout(12).append(layout(1), || Ok("new".into())).is_err());
    }
    #[test]
    fn history_does_not_change_after_refusal() {
        let mut j = Journal::default();
        for i in 0..24 {
            let mut next = layout(1);
            next.active().unwrap().name = format!("File {i}");
            j.save(next).unwrap();
        }
        j.validate().unwrap();
        assert_eq!(j.undo.len(), 20);
        let last = j.current.clone();
        j.step(false).unwrap();
        let before = j.clone();
        assert!(j.save(layout(0)).is_err());
        assert_eq!(j, before);
        j.step(true).unwrap();
        assert_eq!(j.current, last);
        j.step(false).unwrap();
        j.save(layout(3)).unwrap();
        assert!(j.step(true).is_err());
    }
}
