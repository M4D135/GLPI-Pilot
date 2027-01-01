//! Windows-only fixture for the actual desktop, with its normal popup gate.
use super::*;

const SECTIONS: [&str; 6] = [
    "home",
    "records",
    "interventions",
    "pilot",
    "data",
    "settings",
];
pub(super) struct Test {
    recovered: Option<([[i32; 4]; 6], Instant)>,
    section: usize,
    stable: u8,
    monitors: usize,
    observed: u8,
    cycle: u8,
    phase: u8,
    last: Instant,
}
impl Default for Test {
    fn default() -> Self {
        Self {
            recovered: None,
            section: 0,
            stable: 0,
            monitors: 0,
            observed: 0,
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
        let verifying = std::path::Path::new("check-restore.flag").is_file();
        if self.last.elapsed()
            > Duration::from_secs(if self.phase == 18 || verifying {
                60
            } else {
                16
            })
        {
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
            0 if verifying => {
                if !host.ready
                    || host.resume.busy()
                    || host.floating.len() != 6
                    || !yes(
                        "document.querySelectorAll('.gp-tabs .gp-out').length===6 && !document.querySelector('dialog[open]')",
                    )
                {
                    return Ok(());
                }
                if !yes(
                    "!Array.from(document.querySelectorAll('input')).some(n=>n.value==='https://six.invalid/')",
                ) {
                    return Err("Saisie restaurée à tort.".into());
                }
                let mut handles = std::collections::BTreeSet::new();
                for id in SECTIONS {
                    let Some(h) = host.floating.get(id).and_then(floating::Floating::handle) else {
                        return Ok(());
                    };
                    let mut r = RECT::default();
                    if !handles.insert(h as usize)
                        || unsafe {
                            IsWindowVisible(h) == 0
                                || IsIconic(h) != 0
                                || GetWindowRect(h, &mut r) == 0
                        }
                    {
                        return Err("Fenêtre de reprise absente.".into());
                    }
                    writeln!(
                        f,
                        "native resumed {id} rect {} {} {} {}",
                        r.left,
                        r.top,
                        r.right - r.left,
                        r.bottom - r.top
                    )?;
                }
                writeln!(f, "native restored six on restart")?;
                host.close(web)?;
                self.phase = 19;
            }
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
                for (i, id) in SECTIONS.into_iter().enumerate() {
                    let frame = host.floating.get(id).ok_or("Onglet absent.")?;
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
                        let monitors = Window::check_frame_screens(h, i, floating::MINIMUM)?;
                        if i != 0 && self.monitors != monitors {
                            return Err("La liste des écrans a changé pendant le test.".into());
                        }
                        self.monitors = monitors;
                        writeln!(f, "native {id} monitors {monitors}")?;
                    }
                }
                if self.cycle == 36 {
                    writeln!(
                        f,
                        "native slot checks {}",
                        self.monitors * 6 * glpi_pilot::desk::PLACEMENTS.len()
                    )?;
                    self.phase = 15;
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
                self.phase = 19; // Do not re-enter the focus sequence while the host flushes.
            }
            16 => {
                if self.section == 0 {
                    let handles = SECTIONS
                        .iter()
                        .map(|id| host.floating.get(id).and_then(floating::Floating::handle))
                        .collect::<Option<Vec<_>>>()
                        .ok_or("Fenêtres absentes.")?;
                    let actual = Window::check_distribution(&handles)?;
                    if self.monitors >= 2 && actual.len() != 6 {
                        return Err("Répartition sur deux écrans incomplète.".into());
                    }
                    for (id, [screen, x, y, w, h]) in SECTIONS.into_iter().zip(actual) {
                        writeln!(f, "native tile {id} screen {screen} rect {x} {y} {w} {h}")?;
                    }
                }
                if !yes("tabFixture.intact() && tabFixture.activate()") {
                    return Err("Onglet non activable depuis le bureau.".into());
                }
                self.stable = 0;
            }
            17 => {
                let id = SECTIONS[self.section];
                let frame = host
                    .floating
                    .get(id)
                    .ok_or("Fenêtre perdue après le déplacement.")?;
                let h = frame.handle().ok_or("Onglet absent.")?;
                // Activation messages have to run through the WebView2 bridge
                // and the Win32 queue before we can measure the real foreground.
                if unsafe { GetActiveWindow() } != h {
                    self.stable = 0;
                    return Ok(());
                }
                if frame.foreground() {
                    self.stable += 1
                } else {
                    self.stable = 0
                }
                if self.stable < 3 && self.last.elapsed() < Duration::from_secs(2) {
                    return Ok(());
                }
                if self.monitors >= 2 {
                    frame.child.capture_fixture(&format!("tile-{id}.png"))?;
                }
                let seen = self.stable >= 3;
                self.observed += u8::from(seen);
                writeln!(f, "native {id} active foreground {seen}")?;
                self.section += 1;
                if self.section < SECTIONS.len() {
                    self.phase = 15;
                } else {
                    writeln!(f, "native foreground stable {}/6", self.observed)?;
                    if !yes("tabFixture.intact()") {
                        return Err("Perte de saisie pendant le changement de fenêtre.".into());
                    }
                    if std::path::Path::new("check-save.flag").is_file() {
                        host.remember(unsafe { GetWindow(h, GW_OWNER) }, None)?;
                        writeln!(f, "native saved six at close")?;
                        host.close(web)?;
                        self.phase = 19;
                    } else if std::path::Path::new("check-unplug.flag").is_file() {
                        if self.monitors != 2 {
                            return Err("Le retrait exige deux écrans.".into());
                        }
                        writeln!(f, "native waiting for display removal")?;
                        f.flush()?;
                    } else {
                        self.phase = 18;
                    }
                }
            }
            18 => {
                // Only observe. The test binary never changes the desktop or
                // touches display drivers, even when this opt-in flag is set.
                let mut rects = [[0; 4]; 6];
                for (id, rect) in SECTIONS.into_iter().zip(&mut rects) {
                    let h = host
                        .floating
                        .get(id)
                        .and_then(floating::Floating::handle)
                        .ok_or("Fenêtre perdue au retrait.")?;
                    let Some(area) = Window::check_on_remaining_display(h)? else {
                        self.recovered = None;
                        return Ok(());
                    };
                    *rect = area;
                }
                match self.recovered {
                    Some((previous, since)) if previous == rects => {
                        if since.elapsed() < Duration::from_secs(1) {
                            return Ok(());
                        }
                    }
                    _ => {
                        self.recovered = Some((rects, Instant::now()));
                        return Ok(());
                    }
                }
                for (id, [x, y, w, h]) in SECTIONS.into_iter().zip(rects) {
                    writeln!(f, "native returned {id} rect {x} {y} {w} {h}")?;
                }
                if !yes("tabFixture.intact()") {
                    return Err("Formulaire perdu au retrait.".into());
                }
                writeln!(f, "native recovered six on one monitor")?;
            }
            19 => {
                let data = host
                    .floating
                    .get("data")
                    .and_then(floating::Floating::handle)
                    .ok_or("Données absentes.")?;
                unsafe {
                    SendMessageW(data, WM_CLOSE, 0, 0);
                }
                self.phase = 9;
            }
            _ => return Ok(()),
        }
        self.phase += 1;
        self.last = Instant::now();
        Ok(())
    }
}
