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
                host.floating.len()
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
                let Some(frame) = host.floating.values().next() else {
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
                if !host.floating.is_empty() || !yes("tabFixture.returned()") {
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
            }
            6 => {
                web.probe("tabFixture.next()");
            }
            7 => {
                if !yes("tabFixture.loaded()") {
                    return Ok(());
                }
                web.probe_tab_gesture()?;
            }
            8 => {
                let count = (self.cycle - 30) as usize % 6 + 1;
                if host.floating.len() != count
                    || host.floating.values().any(|frame| frame.handle().is_none())
                {
                    return Ok(());
                }
                if !yes("tabFixture.keep()") {
                    return Ok(());
                }
                self.cycle += 1;
                writeln!(f, "native simultaneous {count}")?;
                if count < 6 {
                    self.phase = 5;
                }
            }
            9 => {
                if host.floating.len() != 6 || !yes("tabFixture.six()") {
                    return Err("Perte de la fenêtre d’un autre onglet.".into());
                }
                let mut handles = std::collections::BTreeSet::new();
                for (id, frame) in &host.floating {
                    let h = frame.handle().ok_or("Fenêtre absente.")?;
                    if !handles.insert(h as usize)
                        || unsafe { IsWindowVisible(h) } == 0
                        || unsafe {
                            GetMenuState(GetSystemMenu(h, 0), screens::CHOOSE as u32, MF_BYCOMMAND)
                        } == u32::MAX
                    {
                        return Err("Fenêtre ou sélection d’écran absente.".into());
                    }
                    if self.cycle == 36 {
                        frame.child.capture_fixture(&format!("ensemble-{id}.png"))?;
                        let monitors = Window::check_frame_screens(h)?;
                        if !frame.focus() || unsafe { GetActiveWindow() } != h {
                            return Err("Activation de l’onglet refusée.".into());
                        }
                        writeln!(f, "native {id} active foreground {}", unsafe {
                            GetForegroundWindow() == h
                        })?;
                        writeln!(f, "native {id} monitors {monitors}")?;
                    }
                }
                if self.cycle == 36 {
                    let data = host
                        .floating
                        .get("data")
                        .and_then(floating::Floating::handle)
                        .ok_or("Données absentes.")?;
                    unsafe {
                        SendMessageW(data, WM_CLOSE, 0, 0);
                    }
                } else {
                    web.probe("document.querySelector('.gp-message button').click()");
                    self.phase = 13;
                }
            }
            10 => {
                if host.floating.len() != 5 || !yes("tabFixture.five()") {
                    return Ok(());
                }
                writeln!(f, "native five independent survivors and retained data")?;
                web.probe("tabFixture.reunite()");
            }
            11 => {
                if !host.floating.is_empty() || !yes("tabFixture.allBack()") {
                    return Ok(());
                }
                web.probe("tabFixture.visitSaved()");
            }
            12 => {
                if !yes("tabFixture.saved()") {
                    return Ok(());
                }
                if !yes("tabFixture.finished()") {
                    self.phase = 10;
                }
            }
            13 => {
                writeln!(f, "native six original controls restored")?;
                self.phase = 5;
            }
            14 => {
                if !host.floating.is_empty() || !yes("tabFixture.masked()") {
                    return Ok(());
                }
                writeln!(f, "native simultaneous mask revoked six windows")?;
                web.probe("document.querySelector('.gp-lock button').click()");
            }
            15 => {
                if !yes("!!document.querySelector('.gp-tabs [data-tab][aria-current]')") {
                    return Ok(());
                }
                host.close(web)?;
            }
            _ => return Ok(()),
        }
        self.phase += 1;
        self.last = Instant::now();
        Ok(())
    }
}
