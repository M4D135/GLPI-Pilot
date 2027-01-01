//! Windows-only fixture for the actual desktop, with its normal popup gate.
use super::*;

pub(super) struct Test {
    cycle: u8,
    phase: u8,
    last: Instant,
}
impl Default for Test {
    fn default() -> Self {
        Self {
            cycle: 0,
            phase: 0,
            last: Instant::now(),
        }
    }
}
impl Test {
    pub(super) fn step(
        &mut self,
        web: &Original,
        host: &mut Host,
        f: &mut std::fs::File,
    ) -> Result<()> {
        if self.last.elapsed() > Duration::from_secs(16) {
            let state = web.probe("window.tabFixture?.state()");
            writeln!(
                f,
                "step {} cycle {} state {state:?} frame {}",
                self.phase,
                self.cycle,
                host.floating.is_some()
            )?;
            return Err("Délai du contrôle des onglets.".into());
        }
        let yes = |s| web.probe(s) == Some(json!(true));
        match self.phase {
            0 => {
                if !host.ready || !yes("!!document.querySelector('.gp-arrange')") {
                    return Ok(());
                }
                if !yes(include_str!("tabs.js")) {
                    return Err("Banc des onglets indisponible.".into());
                }
                writeln!(f, "native desktop ready")?;
            }
            1 => {
                web.probe("tabFixture.next()");
            }
            2 => {
                if !yes("tabFixture.loaded()") {
                    return Ok(());
                }
                if self.cycle == 0 {
                    writeln!(f, "native gesture requested")?;
                }
                web.probe_tab_gesture()?;
            }
            3 => {
                let Some(frame) = host.floating.as_ref() else {
                    return Ok(());
                };
                let Some(h) = frame.handle() else {
                    return Ok(());
                };
                if !yes("tabFixture.moved()") {
                    return Ok(());
                }
                if unsafe { IsWindowVisible(h) } == 0
                    || unsafe {
                        GetMenuState(GetSystemMenu(h, 0), screens::PLACE as u32, MF_BYCOMMAND)
                    } == u32::MAX
                {
                    return Err("Menu système absent.".into());
                }
                if self.cycle < 6 {
                    frame
                        .child
                        .capture_fixture(&format!("onglet-{}.png", self.cycle + 1))?;
                }
                if self.cycle == 0 {
                    for index in 0..glpi_pilot::desk::PLACEMENTS.len() {
                        let expected = Window::place_slot(h, floating::MINIMUM, index)?;
                        let mut rect = RECT::default();
                        if unsafe { GetWindowRect(h, &mut rect) } == 0
                            || [
                                rect.left,
                                rect.top,
                                rect.right - rect.left,
                                rect.bottom - rect.top,
                            ] != expected
                        {
                            return Err("Placement absent.".into());
                        }
                    }
                    writeln!(f, "native placements 13")?;
                }
                if self.cycle == 10 && !yes("tabFixture.typeInOwner()") {
                    return Err("Saisie de contrôle indisponible.".into());
                }
                if (self.cycle + self.cycle / 6) % 3 == 2 && self.cycle != 29 {
                    unsafe {
                        SendMessageW(h, WM_CLOSE, 0, 0);
                    }
                } else {
                    web.probe("tabFixture.recall()");
                }
            }
            4 => {
                if host.floating.is_some() || !yes("tabFixture.returned()") {
                    return Ok(());
                }
                writeln!(f, "native cycle {} returned", self.cycle + 1)?;
                if self.cycle == 10 {
                    writeln!(f, "native owner kept focus and unsaved value on WM_CLOSE")?;
                }
                self.cycle += 1;
                self.phase = if self.cycle == 30 { 4 } else { 0 };
            }
            5 => {
                if !yes("!!document.querySelector('.gp-tabs [data-tab][aria-current]')") {
                    return Ok(());
                }
                writeln!(
                    f,
                    "native 6 tabs, 30 moves, system close, button, shortcut, mask and restore"
                )?;
                host.close(web)?;
            }
            _ => return Ok(()),
        }
        self.phase += 1;
        self.last = Instant::now();
        Ok(())
    }
}
