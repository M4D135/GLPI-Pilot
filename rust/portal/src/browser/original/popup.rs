//! A deferred about:blank popup of the local desktop, never of the remote
//! GLPI page. The child has neither a message receiver nor host objects.
use super::*;
use std::time::{Duration, Instant};
use windows::core::Result as WinResult;

#[derive(Default)]
struct Gate {
    name: RefCell<String>,
    restore: RefCell<Option<(String, Instant)>>,
    frames: RefCell<std::collections::BTreeMap<String, HWND>>,
    generation: Cell<u64>,
}

impl Gate {
    fn accepts(&self, user: bool, source: &str, uri: &str, name: &str) -> bool {
        if self.frames.borrow().contains_key(name)
            || source != PAGE
            || uri != "about:blank"
            || name.is_empty()
            || *self.name.borrow() != name
        {
            return false;
        }
        // Ordinary popups still require a gesture. A native, saved layout can
        // admit one local blank document for this exact authorized visit.
        let restored = self
            .restore
            .borrow_mut()
            .take()
            .is_some_and(|(key, start)| key == name && start.elapsed() < Duration::from_secs(8));
        user || restored
    }
}

pub(crate) struct Requests {
    gate: Rc<Gate>,
    rx: mpsc::Receiver<Offer>,
}

struct Deferred {
    request: ICoreWebView2NewWindowRequestedEventArgs,
    deferral: ICoreWebView2Deferral,
}
impl Drop for Deferred {
    fn drop(&mut self) {
        unsafe {
            let _ = self.deferral.Complete();
        }
    }
}

pub(crate) struct Offer {
    name: String,
    gate: Rc<Gate>,
    generation: u64,
    env: ICoreWebView2Environment,
    deferred: Option<Deferred>,
}
impl Drop for Offer {
    fn drop(&mut self) {
        self.deferred.take();
        self.gate.frames.borrow_mut().remove(&self.name);
    }
}
impl Requests {
    pub(super) fn bind(web: &ICoreWebView2, modal: Modal) -> WinResult<Self> {
        let (tx, rx) = mpsc::sync_channel(1);
        let gate = Rc::new(Gate::default());
        let access = gate.clone();
        let mut token = 0;
        unsafe {
            web.add_NewWindowRequested(
                &NewWindowRequestedEventHandler::create(Box::new(move |parent, args| {
                    let Some(request) = args else { return Ok(()) };
                    request.SetHandled(true)?;
                    let Some(parent) = parent else { return Ok(()) };
                    if modal.borrow().is_some() || crate::policy::blocked() {
                        return Ok(());
                    }
                    let mut user = BOOL::default();
                    request.IsUserInitiated(&mut user)?;
                    let mut raw = PWSTR::null();
                    request.Uri(&mut raw)?;
                    let uri = CoTaskMemPWSTR::from(raw).to_string();
                    let mut raw = PWSTR::null();
                    request
                        .cast::<ICoreWebView2NewWindowRequestedEventArgs2>()?
                        .Name(&mut raw)?;
                    let name = CoTaskMemPWSTR::from(raw).to_string();
                    if !access.accepts(user.as_bool(), &source(&parent)?, &uri, &name) {
                        return Ok(());
                    }
                    let env = parent.cast::<ICoreWebView2_2>()?.Environment()?;
                    let deferral = request.GetDeferral()?;
                    access
                        .frames
                        .borrow_mut()
                        .insert(name.clone(), HWND::default());
                    let _ = tx.try_send(Offer {
                        name,
                        gate: access.clone(),
                        generation: access.generation.get(),
                        env,
                        deferred: Some(Deferred { request, deferral }),
                    });
                    Ok(())
                })),
                &mut token,
            )?;
        }
        Ok(Self { gate, rx })
    }
    pub(crate) fn allow(&self, name: String) {
        // The current visit may request a new frame. Existing frames
        // live until their own tab closes or the shared session is revoked.
        self.gate.name.replace(name);
    }
    pub(crate) fn restore_once(&self, name: String) {
        self.gate.restore.replace(Some((name, Instant::now())));
    }
    pub(crate) fn end_restore(&self) {
        self.gate.restore.borrow_mut().take();
    }
    pub(crate) fn suspend(&self) {
        self.end_restore();
        self.gate.name.borrow_mut().clear();
        self.gate
            .generation
            .set(self.gate.generation.get().wrapping_add(1));
        let handles: Vec<_> = self.gate.frames.borrow().values().copied().collect();
        for handle in handles.into_iter().filter(|h| !h.0.is_null()) {
            unsafe {
                let _ = windows::Win32::UI::WindowsAndMessaging::ShowWindow(
                    handle,
                    windows::Win32::UI::WindowsAndMessaging::SW_HIDE,
                );
            }
        }
    }
    pub(crate) fn pending(&self) -> Option<Offer> {
        self.rx
            .try_recv()
            .ok()
            .filter(|offer| offer.valid() && *self.gate.name.borrow() == offer.name)
    }
}

impl Offer {
    fn valid(&self) -> bool {
        self.generation == self.gate.generation.get() && !crate::policy::blocked()
    }
    pub(crate) fn start(self, handle: HWND) -> WinResult<Child> {
        let private = self.env.cast::<ICoreWebView2Environment10>()?;
        let (tx, rx) = mpsc::sync_channel(1);
        unsafe {
            let options = private.CreateCoreWebView2ControllerOptions()?;
            options.SetIsInPrivateModeEnabled(true)?;
            private.CreateCoreWebView2ControllerWithOptions(
                handle,
                &options,
                &CreateCoreWebView2ControllerCompletedHandler::create(Box::new(
                    move |result, value| {
                        if let Some(ctrl) = value
                            && (result.is_err() || tx.try_send(ctrl.clone()).is_err())
                        {
                            let _ = ctrl.Close();
                        }
                        Ok(())
                    },
                )),
            )?;
        }
        Ok(Child {
            offer: self,
            rx,
            controller: None,
            closed: Rc::default(),
            start: Instant::now(),
        })
    }
}

pub(crate) struct Child {
    offer: Offer,
    rx: mpsc::Receiver<ICoreWebView2Controller>,
    controller: Option<ICoreWebView2Controller>,
    closed: Rc<Cell<bool>>,
    start: Instant,
}
impl Drop for Child {
    fn drop(&mut self) {
        if let Some(c) = self.controller.take().or_else(|| self.rx.try_recv().ok()) {
            unsafe {
                let _ = c.Close();
            }
        }
    }
}
impl Child {
    pub(crate) fn capture_fixture(&self, path: &str) -> Result<()> {
        if std::env::args_os()
            .nth(1)
            .is_none_or(|s| s != "--check-tabs")
        {
            return Err("Essai indisponible.".into());
        }
        let view = unsafe {
            self.controller
                .as_ref()
                .ok_or("Contrôleur absent.")?
                .CoreWebView2()?
        };
        Original::capture_view(&view, path)
    }
    pub(crate) fn alive(&self) -> bool {
        self.offer.valid() && !self.closed.get()
    }
    pub(crate) fn ready(&mut self, handle: HWND, rect: RECT) -> Result<bool> {
        if self.controller.is_some() {
            return Ok(true);
        }
        let ctrl = match self.rx.try_recv() {
            Ok(c) => c,
            Err(mpsc::TryRecvError::Empty) if self.start.elapsed() < Duration::from_secs(8) => {
                return Ok(false);
            }
            Err(_) => return Err("Ouverture de la fenêtre interrompue.".into()),
        };
        self.controller = Some(ctrl.clone());
        let mut token = 0;
        unsafe {
            let web = ctrl.CoreWebView2()?;
            lockdown(&web)?;
            let settings = web.Settings()?;
            settings.SetIsZoomControlEnabled(false)?;
            settings.SetIsStatusBarEnabled(false)?;
            settings
                .cast::<ICoreWebView2Settings3>()?
                .SetAreBrowserAcceleratorKeysEnabled(false)?;
            resources(&web, self.offer.env.clone(), Rc::default(), true)?;
            let mut first = true;
            web.add_NavigationStarting(
                &NavigationStartingEventHandler::create(Box::new(move |_, args| {
                    if let Some(a) = args {
                        a.SetCancel(true)?;
                        let mut raw = PWSTR::null();
                        a.Uri(&mut raw)?;
                        if std::mem::take(&mut first)
                            && CoTaskMemPWSTR::from(raw).to_string() == "about:blank"
                        {
                            a.SetCancel(false)?
                        }
                    }
                    Ok(())
                })),
                &mut token,
            )?;
            web.add_FrameNavigationStarting(
                &NavigationStartingEventHandler::create(Box::new(|_, args| {
                    if let Some(a) = args {
                        a.SetCancel(true)?
                    }
                    Ok(())
                })),
                &mut token,
            )?;
            let closed = self.closed.clone();
            web.add_WindowCloseRequested(
                &WindowCloseRequestedEventHandler::create(Box::new(move |_, _| {
                    closed.set(true);
                    Ok(())
                })),
                &mut token,
            )?;
            let failed = self.closed.clone();
            web.add_ProcessFailed(
                &ProcessFailedEventHandler::create(Box::new(move |_, _| {
                    failed.set(true);
                    Ok(())
                })),
                &mut token,
            )?;
            ctrl.SetBounds(rect)?;
            ctrl.SetIsVisible(true)?;
            if !self.alive() {
                return Err("Onglet indisponible.".into());
            }
            let pending = self.offer.deferred.take().ok_or("Demande expirée.")?;
            pending.request.SetNewWindow(&web)?;
            self.offer
                .gate
                .frames
                .borrow_mut()
                .insert(self.offer.name.clone(), handle);
            drop(pending);
        }
        Ok(true)
    }
    pub(crate) fn fit(&self, rect: RECT, focus: bool) -> WinResult<()> {
        if let Some(c) = &self.controller {
            unsafe {
                c.SetBounds(rect)?;
                c.NotifyParentWindowPositionChanged()?;
                if focus {
                    c.MoveFocus(COREWEBVIEW2_MOVE_FOCUS_REASON_PROGRAMMATIC)?
                }
            }
        }
        Ok(())
    }
}

impl Original {
    pub(crate) fn recall_tab(&self, id: &str) {
        if self.local_source().is_some() {
            unsafe {
                let _ = self.web.ExecuteScript(
                    &HSTRING::from(format!(
                        "window.dispatchEvent(new CustomEvent('pilot:recall',{{detail:{}}}))",
                        serde_json::json!(id)
                    )),
                    &ExecuteScriptCompletedHandler::create(Box::new(|_, _| Ok(()))),
                );
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_a_gesture_for_the_authorised_local_visit_issues_a_deferral() {
        let gate = Gate::default();
        let name = "GLPI_home_8";
        let blank = "about:blank";
        assert!(!gate.accepts(true, PAGE, blank, ""));
        gate.name.replace(name.into());
        assert!(gate.accepts(true, PAGE, blank, name));
        assert!(!gate.accepts(false, PAGE, blank, name));
        assert!(!gate.accepts(true, "https://demo.invalid/", blank, name));
        assert!(!gate.accepts(true, PAGE, "https://demo.invalid/", name));
        assert!(!gate.accepts(true, PAGE, "about:blank#other", name));
        for other in ["GLPI_home_7", "GLPI_records_8", "_blank", "GLPI_home_8 "] {
            assert!(!gate.accepts(true, PAGE, blank, other));
        }
        gate.frames
            .borrow_mut()
            .insert(name.into(), HWND::default());
        assert!(!gate.accepts(true, PAGE, blank, name));
    }

    #[test]
    fn saved_frame_admission_is_local_scoped_and_single_use() {
        let g = Gate::default();
        let name = "GLPI_records_1";
        g.name.replace(name.into());
        g.restore.replace(Some((name.into(), Instant::now())));
        assert!(!g.accepts(false, "https://demo.invalid/", "about:blank", name));
        assert!(!g.accepts(false, PAGE, "about:blank", "GLPI_home_1"));
        assert!(!g.accepts(false, PAGE, "https://demo.invalid/", name));
        assert!(g.accepts(false, PAGE, "about:blank", name));
        assert!(!g.accepts(false, PAGE, "about:blank", name));
    }
    #[test]
    fn six_admissions_are_independent_and_a_revocation_cancels_the_batch() {
        let gate = Rc::new(Gate::default());
        let mut desk = glpi_pilot::desk::Desk::default();
        for tab in [
            "home",
            "records",
            "interventions",
            "pilot",
            "data",
            "settings",
        ] {
            desk.execute(5, serde_json::json!({"op":"visit","tab":tab}))
                .unwrap();
            let name = format!("GLPI_{tab}_5");
            gate.name.replace(name.clone());
            assert!(gate.accepts(true, PAGE, "about:blank", &name));
            gate.frames
                .borrow_mut()
                .insert(name.clone(), HWND::default());
            assert!(!gate.accepts(true, PAGE, "about:blank", &name));
        }
        assert_eq!(gate.frames.borrow().len(), 6);
        gate.frames.borrow_mut().remove("GLPI_records_5");
        assert_eq!(gate.frames.borrow().len(), 5);
        let requests = Requests {
            gate: gate.clone(),
            rx: mpsc::channel().1,
        };
        requests.suspend();
        assert_eq!(gate.generation.get(), 1);
        assert!(!gate.accepts(true, PAGE, "about:blank", "GLPI_records_5"));
    }
}
