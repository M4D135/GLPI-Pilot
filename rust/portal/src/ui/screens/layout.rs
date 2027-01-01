//! Only native geometry and known tab keys. No page content, visits or privileges.
use super::*;
use std::collections::BTreeMap;

#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(in crate::ui) struct Position {
    screen: String,
    work: Area,
    rect: Area,
    maximized: bool,
}
impl Area {
    fn sane(self) -> bool {
        self.0.unsigned_abs() <= 1_000_000
            && self.1.unsigned_abs() <= 1_000_000
            && (1..=65536).contains(&self.2)
            && (1..=65536).contains(&self.3)
    }
    fn map_to(self, from: Self, to: Self) -> Area {
        let scale = |n: i32, a: i32, b: i32| {
            (i64::from(n) * i64::from(b) / i64::from(a)).clamp(-1_000_000, 1_000_000) as i32
        };
        let x = |n| scale(n, from.2, to.2);
        let y = |n| scale(n, from.3, to.3);
        Area(
            to.0 + x(self.0 - from.0),
            to.1 + y(self.1 - from.1),
            x(self.2).max(300),
            y(self.3).max(190),
        )
        .confined_to(to)
    }
}
impl Position {
    fn capture(hwnd: HWND, list: &[Screen]) -> Outcome<Self> {
        let p = Placement::capture(hwnd)?;
        let screen = list
            .iter()
            .find(|s| s.name == p.screen)
            .ok_or(UNAVAILABLE)?;
        Ok(Self {
            screen: p.screen,
            work: screen.work,
            rect: p.area,
            maximized: p.maximized,
        })
    }
    fn target(&self, list: &[Screen]) -> Outcome<Area> {
        if self.screen.len() > 128 || !self.work.sane() || !self.rect.sane() {
            return Err(BAD);
        }
        let s = list
            .iter()
            .find(|s| s.name == self.screen)
            .or_else(|| list.iter().find(|s| s.primary))
            .or_else(|| list.first())
            .ok_or(UNAVAILABLE)?;
        if !s.work.sane() {
            return Err(BAD);
        }
        Ok(self.rect.map_to(self.work, s.work))
    }
    pub(in crate::ui) fn apply(&self, hwnd: HWND) -> Outcome<()> {
        let r = self.target(&screens()?)?;
        if unsafe { IsZoomed(hwnd) != 0 || IsIconic(hwnd) != 0 } {
            unsafe {
                ShowWindow(hwnd, SW_SHOWNOACTIVATE);
            }
        }
        apply(hwnd, r)?;
        // WM_DPICHANGED may have replaced our requested rectangle.
        if Placement::capture(hwnd)?.area != r {
            apply(hwnd, r)?
        }
        if self.maximized {
            unsafe {
                ShowWindow(hwnd, SW_SHOWMAXIMIZED);
            }
        }
        Ok(())
    }
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(in crate::ui) struct Layout {
    screens: Vec<String>,
    owner: Position,
    pub(in crate::ui) active: String,
    pub(in crate::ui) tabs: BTreeMap<String, Position>,
}
fn names(list: &[Screen]) -> Vec<String> {
    let mut keys: Vec<_> = list.iter().map(|s| s.name.clone()).collect();
    keys.sort();
    keys
}
impl Layout {
    pub(in crate::ui) fn capture<'a>(
        owner: HWND,
        active: &str,
        frames: impl Iterator<Item = (&'a str, HWND)>,
    ) -> Outcome<Self> {
        let list = screens()?;
        let tabs = frames
            .map(|(key, h)| Ok((key.to_owned(), Position::capture(h, &list)?)))
            .collect::<Outcome<_>>()?;
        Ok(Self {
            screens: names(&list),
            owner: Position::capture(owner, &list)?,
            active: active.to_owned(),
            tabs,
        })
    }
    pub(in crate::ui) fn present(&self, hwnd: HWND) -> Outcome<()> {
        self.owner.apply(hwnd)
    }
}
#[derive(Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(in crate::ui) struct Book {
    recent: Vec<Layout>,
    slots: [Option<Layout>; 3],
}
impl Book {
    fn path(check: bool, key: &str) -> Outcome<std::path::PathBuf> {
        let dir = work::local(check)?;
        team::make_local(&dir)?;
        team::directory(&dir)?;
        Ok(dir.join(format!("fenetres-{}.v1", crate::hash(key))))
    }
    fn read(path: &std::path::Path) -> Outcome<(Self, Option<Vec<u8>>)> {
        if !path.try_exists().map_err(|_| team::IO)? {
            return Ok((Self::default(), None));
        }
        let raw = team::read(path, 131072)?;
        let book: Self = workspace::unseal(&raw)?;
        if book.recent.len() > 8 {
            return Err(BAD);
        }
        Ok((book, Some(raw)))
    }
    fn remember(&mut self, layout: Layout, slot: Option<usize>) -> Outcome<()> {
        if let Some(i) = slot {
            *self.slots.get_mut(i).ok_or(BAD)? = Some(layout);
        } else {
            self.recent.retain(|p| p.screens != layout.screens);
            self.recent.insert(0, layout);
            self.recent.truncate(8)
        }
        Ok(())
    }
    pub(in crate::ui) fn save(
        check: bool,
        key: &str,
        role: Role,
        layout: Layout,
        slot: Option<usize>,
    ) -> Outcome<()> {
        let path = Self::path(check, key)?;
        let (mut book, raw) = Self::read(&path)?;
        book.remember(layout, slot)?;
        let bytes = workspace::sealed(&book)?;
        team::write_checked(&path, &bytes, raw.is_some(), || {
            if policy::blocked()
                || policy::profile().active() != role
                || Self::read(&path)?.1 != raw
            {
                return Err(UNAVAILABLE);
            }
            Ok(())
        })
    }
    fn choose(&self, list: &[Screen], slot: Option<usize>) -> Option<&Layout> {
        if let Some(i) = slot {
            return self.slots.get(i)?.as_ref();
        }
        let ids = names(list);
        self.recent
            .iter()
            .find(|p| p.screens == ids)
            .or_else(|| self.recent.first())
    }
    pub(in crate::ui) fn load(
        check: bool,
        key: &str,
        slot: Option<usize>,
    ) -> Outcome<Option<Layout>> {
        let (book, _) = Self::read(&Self::path(check, key)?)?;
        Ok(book.choose(&screens()?, slot).cloned())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    fn screen(name: &str, x: i32, w: i32) -> Screen {
        let work = Area(x, 0, w, 1000);
        Screen {
            name: name.into(),
            primary: x == 0,
            work,
            bounds: work,
        }
    }
    #[test]
    fn layout_maps_to_the_original_screen_and_bounds_missing_or_resized_monitors() {
        let pos = Position {
            screen: "B".into(),
            work: Area(-1600, 0, 1600, 1000),
            rect: Area(-800, 0, 800, 500),
            maximized: false,
        };
        let primary = screen("A", 0, 1920);
        assert_eq!(
            pos.target(std::slice::from_ref(&primary)),
            Ok(Area(960, 0, 960, 500))
        );
        assert_eq!(
            pos.target(&[primary, screen("B", -1200, 1200)]),
            Ok(Area(-600, 0, 600, 500))
        );
        assert!(pos.target(&[]).is_err());
        let bad = Position {
            work: Area(0, 0, 0, 0),
            ..pos
        };
        assert!(bad.target(&[screen("A", 0, 1920)]).is_err())
    }
    #[test]
    fn layout_remembers_each_monitor_group_and_explicit_slots_separately() {
        let mut book = Book::default();
        let a = screen("A", 0, 1920);
        let b = screen("B", -1600, 1600);
        let mut p = Layout {
            active: "records".into(),
            owner: Position {
                screen: "A".into(),
                work: a.work,
                rect: a.work,
                maximized: true,
            },
            screens: names(&[a.clone(), b.clone()]),
            tabs: BTreeMap::new(),
        };
        book.remember(p.clone(), None).unwrap();
        book.remember(p.clone(), Some(2)).unwrap();
        p.screens = names(std::slice::from_ref(&a));
        p.active = "home".into();
        book.remember(p, None).unwrap();
        let book: Book = serde_json::from_slice(&serde_json::to_vec(&book).unwrap()).unwrap();
        assert_eq!(
            book.choose(std::slice::from_ref(&a), None).unwrap().active,
            "home"
        );
        assert_eq!(book.choose(&[b, a], None).unwrap().active, "records");
        assert!(book.choose(&[], Some(2)).unwrap().owner.maximized);
        assert!(book.choose(&[], Some(3)).is_none());
    }
}
