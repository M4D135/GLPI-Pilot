//! Alt+Space opens the Windows system menu. Only our own top-level
//! window is moved. Device IDs never come from page content.
pub(super) mod layout;
use super::*;
use crate::{team, workspace};
use serde::{Deserialize, Serialize};
type Outcome<T> = team::Result<T>;
pub(super) const PLACE: usize = 0x1ad0;
pub(super) const CHOOSE: usize = 0x1af0;
const UNAVAILABLE: &str = "Écran indisponible. Actualisez la liste des écrans.";
const FAILED_MOVE: &str = "Windows n’a pas confirmé le déplacement.";
const BAD: &str = "Placement de la fenêtre invalide.";
#[derive(Clone, Copy, PartialEq, Eq, Debug, Serialize, Deserialize)]
struct Area(i32, i32, i32, i32);
impl From<[i32; 4]> for Area {
    fn from([x, y, w, h]: [i32; 4]) -> Self {
        Self(x, y, w, h)
    }
}
impl Area {
    fn new(r: RECT) -> Option<Self> {
        let width = r.right.checked_sub(r.left)?;
        let height = r.bottom.checked_sub(r.top)?;
        (width > 0 && height > 0).then_some(Self(r.left, r.top, width, height))
    }
    fn intersects(self, other: Self) -> bool {
        self.0 < other.0.saturating_add(other.2)
            && other.0 < self.0.saturating_add(self.2)
            && self.1 < other.1.saturating_add(other.3)
            && other.1 < self.1.saturating_add(self.3)
    }
    fn fit(self, area: Self) -> Self {
        Self(self.0, self.1, self.2.max(800), self.3.max(560)).confined_to(area)
    }
    // A detached quarter can legitimately be smaller than the main window.
    fn confined_to(self, area: Self) -> Self {
        let w = self.2.min(area.2);
        let h = self.3.min(area.3);
        Self(
            self.0.clamp(area.0, area.0 + (area.2 - w)),
            self.1.clamp(area.1, area.1 + (area.3 - h)),
            w,
            h,
        )
    }
}
#[derive(Clone, Debug, PartialEq, Eq)]
struct Screen {
    name: String,
    primary: bool,
    work: Area,
    bounds: Area,
}
impl Screen {
    fn caption(&self, index: usize) -> String {
        format!(
            "Écran {index}{}    {} × {}    {}",
            if self.primary { " • principal" } else { "" },
            self.work.2,
            self.work.3,
            self.name.replace('&', "&&")
        )
    }
}
fn info(handle: HMONITOR) -> Option<Screen> {
    let mut m = MONITORINFOEXW::default();
    m.monitorInfo.cbSize = std::mem::size_of::<MONITORINFOEXW>() as u32;
    // SAFETY: MONITORINFOEXW starts with MONITORINFO and cbSize covers the device field.
    if unsafe { GetMonitorInfoW(handle, (&raw mut m).cast()) } == 0 {
        return None;
    }
    let end = m.szDevice.iter().position(|v| *v == 0)?;
    let name = String::from_utf16(&m.szDevice[..end]).ok()?;
    if name.is_empty() {
        return None;
    }
    Some(Screen {
        name,
        primary: m.monitorInfo.dwFlags & MONITORINFOF_PRIMARY != 0,
        work: Area::new(m.monitorInfo.rcWork)?,
        bounds: Area::new(m.monitorInfo.rcMonitor)?,
    })
}
unsafe extern "system" fn visit(handle: HMONITOR, _: HDC, _: *mut RECT, arg: LPARAM) -> i32 {
    let Some(s) = info(handle) else { return 0 };
    // SAFETY: EnumDisplayMonitors invokes this callback synchronously on the caller thread.
    unsafe { (&mut *(arg as *mut Vec<Screen>)).push(s) }
    1
}
fn screens() -> Outcome<Vec<Screen>> {
    let mut list = Vec::<Screen>::new();
    if unsafe { EnumDisplayMonitors(null_mut(), null(), Some(visit), (&raw mut list) as LPARAM) }
        == 0
        || list.is_empty()
        || list
            .iter()
            .enumerate()
            .any(|(i, s)| list[..i].iter().any(|t| t.name == s.name))
    {
        return Err(UNAVAILABLE);
    }
    Ok(list)
}

#[derive(Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
struct Placement {
    screen: String,
    area: Area,
    maximized: bool,
}
impl Placement {
    fn capture(hwnd: HWND) -> Outcome<Self> {
        let screen = info(unsafe { MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) })
            .ok_or(UNAVAILABLE)?;
        let mut place = WINDOWPLACEMENT {
            length: std::mem::size_of::<WINDOWPLACEMENT>() as u32,
            ..Default::default()
        };
        if unsafe { GetWindowPlacement(hwnd, &mut place) } == 0 {
            return Err(FAILED_MOVE);
        }
        let maximized = unsafe { IsZoomed(hwnd) != 0 };
        let iconic = unsafe { IsIconic(hwnd) != 0 };
        let area = if maximized || iconic {
            // WINDOWPLACEMENT uses workspace coordinates for a standard overlapped window.
            let mut r = Area::new(place.rcNormalPosition).ok_or(BAD)?;
            r.0 =
                r.0.saturating_add(screen.work.0.saturating_sub(screen.bounds.0));
            r.1 =
                r.1.saturating_add(screen.work.1.saturating_sub(screen.bounds.1));
            r
        } else {
            let mut r = RECT::default();
            if unsafe { GetWindowRect(hwnd, &mut r) } == 0 {
                return Err(BAD);
            }
            Area::new(r).ok_or(BAD)?
        };
        Ok(Self {
            screen: screen.name,
            area,
            maximized: maximized || iconic && place.flags & WPF_RESTORETOMAXIMIZED != 0,
        })
    }
    fn restored(&self, list: &[Screen]) -> Outcome<Area> {
        let selected = list
            .iter()
            .find(|s| s.work.intersects(self.area))
            .or_else(|| list.iter().find(|s| s.name == self.screen))
            .or_else(|| list.iter().find(|s| s.primary))
            .or_else(|| list.first())
            .ok_or(UNAVAILABLE)?;
        Ok(self.area.fit(selected.work))
    }
    fn load(base: &std::path::Path) -> Outcome<Self> {
        let path = base.join("placement.v1");
        let p: Self = workspace::unseal(&team::read(&path, 65536)?)?;
        if p.screen.len() > 128 || p.area.2 <= 0 || p.area.3 <= 0 {
            return Err(BAD);
        }
        Ok(p)
    }
    fn save(&self, base: &std::path::Path) -> Outcome<()> {
        team::make_local(base)?;
        team::directory(base)?;
        team::write(&base.join("placement.v1"), &workspace::sealed(self)?, true)
    }
}
fn apply(hwnd: HWND, r: Area) -> Outcome<()> {
    if unsafe {
        SetWindowPos(
            hwnd,
            null_mut(),
            r.0,
            r.1,
            r.2,
            r.3,
            SWP_NOZORDER | SWP_NOACTIVATE,
        )
    } == 0
    {
        return Err(FAILED_MOVE);
    }
    Ok(())
}
fn relocate(hwnd: HWND, requested: &Screen) -> Outcome<()> {
    let list = screens()?;
    if !list.contains(requested) || policy::blocked() {
        return Err(UNAVAILABLE);
    }
    if unsafe { IsZoomed(hwnd) != 0 || IsIconic(hwnd) != 0 } {
        unsafe {
            ShowWindow(hwnd, SW_RESTORE);
        }
    }
    let fit = Placement::capture(hwnd)?.area.fit(requested.work);
    apply(hwnd, fit)?;
    // A cross-DPI move can adjust the size synchronously (WM_DPICHANGED).
    let current = Placement::capture(hwnd)?;
    if current.screen != requested.name {
        return Err(FAILED_MOVE);
    }
    if !requested.work.intersects(current.area) {
        return Err(FAILED_MOVE);
    }
    if current.area != fit {
        apply(hwnd, current.area.fit(requested.work))?;
    }
    Ok(())
}
struct Menu(HMENU);
impl Drop for Menu {
    fn drop(&mut self) {
        unsafe {
            DestroyMenu(self.0);
        }
    }
}
pub(super) fn available() -> Outcome<serde_json::Value> {
    Ok(serde_json::Value::Array(screens()?.into_iter().map(|s|serde_json::json!({"id":s.name,"primary":s.primary,"width":s.work.2,"height":s.work.3})).collect()))
}
impl Window {
    pub(super) fn move_to(&self, id: &str) -> Outcome<()> {
        let list = screens()?;
        let target = list.iter().find(|s| s.name == id).ok_or(UNAVAILABLE)?;
        relocate(self.hwnd, target)
    }
    pub(super) fn screen_menu(&self) -> Outcome<()> {
        // The system owns this menu. Our transient popup is dropped separately.
        let menu = unsafe { GetSystemMenu(self.hwnd, 0) };
        if menu.is_null()
            || unsafe { AppendMenuW(menu, MF_STRING, PLACE, w!("Placer cette fenêtre…")) } == 0
            || unsafe { AppendMenuW(menu, MF_STRING, CHOOSE, w!("Déplacer vers un écran…")) } == 0
        {
            return Err(UNAVAILABLE);
        }
        Ok(())
    }
    pub(super) fn place_window(&self) -> Outcome<()> {
        Self::place_frame(self.hwnd, [780, 510])
    }
    pub(super) fn place_frame(hwnd: HWND, minimum: [i32; 2]) -> Outcome<()> {
        use glpi_pilot::desk::PLACEMENTS;
        if policy::blocked() {
            return Err(UNAVAILABLE);
        }
        let menu = unsafe { CreatePopupMenu() };
        if menu.is_null() {
            return Err(UNAVAILABLE);
        }
        let menu = Menu(menu);
        for (index, title) in PLACEMENTS.iter().enumerate() {
            if unsafe { AppendMenuW(menu.0, MF_STRING, index + 1, wide(title).as_ptr()) } == 0 {
                return Err(UNAVAILABLE);
            }
        }
        let mut rect = RECT::default();
        if unsafe { GetWindowRect(hwnd, &mut rect) } == 0 {
            return Err(UNAVAILABLE);
        }
        let result = unsafe {
            TrackPopupMenu(
                menu.0,
                TPM_RETURNCMD | TPM_NONOTIFY,
                rect.left + 20,
                rect.top + 34,
                0,
                hwnd,
                null(),
            )
        };
        if result == 0 {
            return Ok(());
        }
        if policy::blocked() || unsafe { GetForegroundWindow() != hwnd } {
            return Err(UNAVAILABLE);
        }
        Self::place_slot(hwnd, minimum, result as usize - 1).map(|_| ())
    }
    pub(super) fn place_slot(hwnd: HWND, minimum: [i32; 2], index: usize) -> Outcome<[i32; 4]> {
        use glpi_pilot::desk::placement;
        if policy::blocked() {
            return Err(UNAVAILABLE);
        }
        let screen = info(unsafe { MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) })
            .ok_or(UNAVAILABLE)?;
        let Area(x, y, w, h) = screen.work;
        let area = Placement::capture(hwnd)?.area;
        let dpi = unsafe { GetDpiForWindow(hwnd) }.max(96) as i32;
        let [dx, dy, width, height] = placement(
            index,
            [w, h],
            [area.2, area.3],
            minimum.map(|n| n * dpi / 96),
        )
        .ok_or(BAD)?;
        if unsafe { IsZoomed(hwnd) != 0 || IsIconic(hwnd) != 0 } {
            unsafe {
                ShowWindow(hwnd, SW_RESTORE);
            }
        }
        apply(hwnd, Area(x + dx, y + dy, width, height))?;
        Ok([x + dx, y + dy, width, height])
    }
    pub(super) fn pick_screen(&self) -> Outcome<()> {
        if Self::pick_frame(self.hwnd)? {
            self.status("Fenêtre déplacée. Position enregistrée à la fermeture.");
        }
        Ok(())
    }
    pub(super) fn recover_frame(hwnd: HWND) -> Outcome<()> {
        if policy::blocked() || unsafe { IsIconic(hwnd) != 0 || IsWindowVisible(hwnd) == 0 } {
            return Ok(());
        }
        let current = Placement::capture(hwnd)?;
        let list = screens()?;
        if let [only] = list.as_slice() {
            let fitted = current.area.confined_to(only.work);
            if !current.maximized && current.area != fitted {
                apply(hwnd, fitted)?;
            }
            return Ok(());
        }
        let Area(x, y, w, h) = current.area;
        let title = Area(x, y, w, h.min(32));
        if !list.iter().any(|screen| screen.work.intersects(title)) {
            apply(hwnd, current.restored(&list)?)?;
        }
        Ok(())
    }
    // Exercise the production relocation and placement paths. Read back the
    // Win32 rectangles, including the origin of each monitor's work area.
    pub(super) fn check_frame_screens(
        hwnd: HWND,
        slot: usize,
        minimum: [i32; 2],
    ) -> Outcome<usize> {
        let list = screens()?;
        let before = Placement::capture(hwnd)?;
        for screen in &list {
            relocate(hwnd, screen)?;
            for index in 0..glpi_pilot::desk::PLACEMENTS.len() {
                let expected = Area::from(Self::place_slot(hwnd, minimum, index)?);
                let actual = Placement::capture(hwnd)?;
                if actual.screen != screen.name
                    || actual.area != expected
                    || expected.0 < screen.work.0
                    || expected.1 < screen.work.1
                    || expected.0 + expected.2 > screen.work.0 + screen.work.2
                    || expected.1 + expected.3 > screen.work.1 + screen.work.3
                {
                    return Err(FAILED_MOVE);
                }
            }
        }
        let original = list
            .iter()
            .find(|s| s.name == before.screen)
            .ok_or(UNAVAILABLE)?;
        relocate(hwnd, original)?;
        apply(hwnd, before.area)?;
        if list.len() >= 2 {
            let screen = &list[slot % 2];
            relocate(hwnd, screen)?;
            Self::place_slot(hwnd, minimum, [0, 5, 7][slot / 2])?;
        }
        Ok(list.len())
    }
    pub(super) fn check_distribution(handles: &[HWND]) -> Outcome<Vec<[i32; 5]>> {
        let list = screens()?;
        if list.len() < 2 {
            return Ok(Vec::new());
        }
        let mut occupied: Vec<Area> = Vec::new();
        let mut actual = Vec::new();
        for (i, &hwnd) in handles.iter().enumerate() {
            let place = Placement::capture(hwnd)?;
            if place.screen != list[i % 2].name
                || occupied.iter().any(|area| area.intersects(place.area))
            {
                return Err(FAILED_MOVE);
            }
            occupied.push(place.area);
            let Area(x, y, w, h) = place.area;
            actual.push([(i % 2) as i32 + 1, x, y, w, h])
        }
        Ok(actual)
    }
    pub(super) fn check_on_remaining_display(hwnd: HWND) -> Outcome<Option<[i32; 4]>> {
        let list = screens()?;
        if list.len() != 1 {
            return Ok(None);
        }
        let rect = Placement::capture(hwnd)?.area;
        let work = list[0].work;
        let inside = unsafe { IsWindowVisible(hwnd) != 0 && IsIconic(hwnd) == 0 }
            && rect.0 >= work.0
            && rect.1 >= work.1
            && rect.0 + rect.2 <= work.0 + work.2
            && rect.1 + rect.3 <= work.1 + work.3;
        Ok(inside.then_some([rect.0, rect.1, rect.2, rect.3]))
    }
    pub(super) fn pick_frame(hwnd: HWND) -> Outcome<bool> {
        if policy::blocked() {
            return Err(UNAVAILABLE);
        }
        let list = screens()?;
        let menu = unsafe { CreatePopupMenu() };
        if menu.is_null() {
            return Err(UNAVAILABLE);
        }
        let menu = Menu(menu);
        let id = Placement::capture(hwnd)?.screen;
        for (i, s) in list.iter().enumerate() {
            let flags = if s.name == id {
                MF_CHECKED
            } else {
                MF_UNCHECKED
            };
            if unsafe {
                AppendMenuW(
                    menu.0,
                    flags | MF_STRING,
                    i + 1,
                    wide(&s.caption(i + 1)).as_ptr(),
                )
            } == 0
            {
                return Err(UNAVAILABLE);
            }
        }
        let mut rect = RECT::default();
        if unsafe { GetWindowRect(hwnd, &mut rect) } == 0 {
            return Err(UNAVAILABLE);
        }
        let result = unsafe {
            TrackPopupMenu(
                menu.0,
                TPM_RETURNCMD | TPM_NONOTIFY,
                rect.left + 20,
                rect.top + 34,
                0,
                hwnd,
                null(),
            )
        };
        if result == 0 {
            return Ok(false);
        }
        if unsafe { GetForegroundWindow() != hwnd } {
            return Err(UNAVAILABLE);
        }
        let s = list
            .get((result as usize).wrapping_sub(1))
            .ok_or(UNAVAILABLE)?;
        relocate(hwnd, s)?;
        Ok(true)
    }
    pub(super) fn restore_screen(&self) -> Outcome<bool> {
        let placement = Placement::load(&work::local(false)?)?;
        apply(self.hwnd, placement.restored(&screens()?)?)?;
        Ok(placement.maximized)
    }
    pub(super) fn save_screen(&self) -> Outcome<()> {
        Placement::capture(self.hwnd)?.save(&work::local(false)?)
    }
    pub(super) fn screen_check(&self) -> Outcome<usize> {
        let list = screens()?;
        let before = Placement::capture(self.hwnd)?;
        let s = list
            .iter()
            .find(|s| s.name == before.screen)
            .ok_or(UNAVAILABLE)?;
        let mut stale = s.clone();
        stale.name.push_str("-absent");
        if relocate(self.hwnd, &stale).is_ok() {
            return Err(FAILED_MOVE);
        }
        relocate(self.hwnd, s)?;
        let current = Placement::capture(self.hwnd)?;
        if current.screen != before.screen || !s.work.intersects(current.area) {
            return Err(FAILED_MOVE);
        }
        let base = work::local(true)?;
        current.save(&base)?;
        let read = Placement::load(&base)?;
        if read.screen != current.screen
            || read.area != current.area
            || read.maximized != current.maximized
        {
            return Err(FAILED_MOVE);
        }
        Ok(list.len())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn screens_compare_631_pinned_fit() {
        #[derive(Deserialize)]
        struct Vector {
            bounds: Area,
            area: Area,
            fit: Area,
        }
        let cases: Vec<Vector> =
            serde_json::from_str(include_str!("../../../parity/screens.json")).unwrap();
        assert_eq!(cases.len(), 72);
        for case in cases {
            assert_eq!(case.bounds.fit(case.area), case.fit)
        }
    }
    #[test]
    fn screens_detached_or_swapped_monitor() {
        let a = Area(0, 0, 1800, 1020);
        let b = Area(-1600, 0, 1600, 860);
        let list = [
            Screen {
                name: "A".into(),
                work: a,
                bounds: a,
                primary: true,
            },
            Screen {
                name: "B".into(),
                work: b,
                bounds: b,
                primary: false,
            },
        ];
        let mut p = Placement {
            screen: "B".into(),
            area: Area(-1600, 0, 950, 650),
            maximized: false,
        };
        assert_eq!(p.restored(&list), Ok(p.area));
        assert_eq!(p.restored(&list[..1]), Ok(Area(0, 0, 950, 650)));
        p.area = Area(2800, 0, 960, 810);
        assert_eq!(p.restored(&list), Ok(Area(-960, 0, 960, 810)));
        p.screen = "C".into();
        assert_eq!(p.restored(&list), Ok(Area(840, 0, 960, 810)));
        p.area = Area(-200, 0, 960, 810);
        assert_eq!(p.restored(&list), Ok(Area(0, 0, 960, 810)));
        assert_eq!(p.restored(&[]), Err(UNAVAILABLE));
    }

    #[test]
    fn unplug_after_dpi_change_keeps_the_whole_frame_in_the_work_area() {
        let work = Area(0, 0, 1920, 1128);
        for (frame, expected) in [
            (Area(489, 363, 1440, 774), Area(480, 354, 1440, 774)),
            (Area(1920, 0, 1440, 1548), Area(480, 0, 1440, 1128)),
            (Area(-9, -9, 960, 516), Area(0, 0, 960, 516)),
            (Area(960, 564, 960, 564), Area(960, 564, 960, 564)),
        ] {
            assert_eq!(frame.confined_to(work), expected);
            assert_eq!(expected.confined_to(work), expected);
        }
    }

    #[test]
    fn three_screens_thirteen_slots_at_three_scales_and_unplug() {
        let primary = Area(0, 0, 1921, 1041);
        let remaining = [Screen {
            name: "Main".into(),
            primary: true,
            bounds: primary,
            work: primary,
        }];
        for Area(x, y, w, h) in [
            primary,
            Area(-1601, -151, 1601, 901),
            Area(33, -1441, 2561, 1441),
        ] {
            for dpi in [96, 120, 144] {
                let minimum = [300, 190].map(|n| n * dpi / 96);
                for i in 0..glpi_pilot::desk::PLACEMENTS.len() {
                    let [dx, dy, width, height] =
                        glpi_pilot::desk::placement(i, [w, h], [1190, 720], minimum).unwrap();
                    assert!(dx >= 0 && dy >= 0 && width >= minimum[0] && height >= minimum[1]);
                    assert!(dx + width <= w && dy + height <= h);
                    let old = Placement {
                        screen: "Removed".into(),
                        area: Area(x + dx, y + dy, width, height),
                        maximized: false,
                    };
                    let Area(left, top, rw, rh) = old.restored(&remaining).unwrap();
                    assert!(
                        left >= 0 && top >= 0 && left + rw <= primary.2 && top + rh <= primary.3
                    )
                }
            }
        }
    }
}
