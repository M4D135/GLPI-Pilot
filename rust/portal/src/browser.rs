//! Single-STA, private WebView2. The remote page has no host objects, message
//! channel, or control over the native buttons. It never supplies a command.
use crate::{
    read,
    site::{Page, Site},
};
use glpi_pilot::{permissions::Role, session};
use std::{cell::RefCell, path::PathBuf, rc::Rc, sync::mpsc};
use webview2_com::{Microsoft::Web::WebView2::Win32::*, *};
use windows::{
    Win32::Foundation::{HWND, RECT},
    core::{BOOL, HSTRING, Interface, PCWSTR, PWSTR},
};

type Result<T> = std::result::Result<T, Box<dyn std::error::Error>>;
const BLOCKED: &str = "Destination hors du portail. Navigation refusée.";
pub const DENIED: &str = "Accès refusé par GLPI (403).";
pub const CHANGED: &str = "La page a changé. Relancez la lecture.";
pub const ROLE: &str = "Le profil Windows ne permet pas la lecture technique.";

#[derive(Default)]
struct State {
    generation: u64,
    navigation: u64,
    ready: Option<String>,
    pending: Option<u64>,
    result: Option<Notice>,
    requested: Option<Page>,
}
pub enum Notice {
    Clear(&'static str),
    Loaded(Page),
    Report(read::View),
    Scanned(Box<read::Scan>),
    Related(String),
}
impl State {
    fn clear(&mut self, reason: &'static str) {
        self.generation += 1;
        self.ready = None;
        self.pending = None;
        self.result = Some(Notice::Clear(reason));
    }
    fn arrive(&mut self, site: &Site, uri: String, status: i32, success: bool) {
        if !success || !(200..300).contains(&status) {
            self.clear(
                match session::server(u16::try_from(status).unwrap_or_default()) {
                    "denied" => DENIED,
                    "login" => "Authentification requise (401).",
                    "missing" => "Page introuvable (404).",
                    _ => "Le portail n’a pas fourni de réponse exploitable.",
                },
            );
            return;
        }
        let Some(page) = site.classify(&uri) else {
            self.clear(BLOCKED);
            return;
        };
        if let Some(target) = self.requested
            && page != target
            && page != Page::Portal
        {
            self.clear("La redirection ne correspond pas à la demande.");
            return;
        }
        self.requested = None;
        self.ready = Some(uri);
        self.result = Some(Notice::Loaded(page));
    }
}

struct Folder(PathBuf);
impl Folder {
    fn create() -> Result<Self> {
        let dir = std::env::temp_dir().join(format!(
            "GLPI-Pilot-WV-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)?
                .as_nanos()
        ));
        std::fs::create_dir(&dir)?;
        Ok(Self(dir))
    }
}
impl Drop for Folder {
    fn drop(&mut self) {
        // Browser processes release file locks asynchronously after Close.
        for _ in 0..50 {
            if std::fs::remove_dir_all(&self.0).is_ok() || !self.0.exists() {
                break;
            }
            std::thread::sleep(std::time::Duration::from_millis(60));
        }
    }
}

pub struct Browser {
    controller: ICoreWebView2Controller,
    web: ICoreWebView2,
    state: Rc<RefCell<State>>,
    pub site: Site,
    env: ICoreWebView2Environment,
    check: bool,
    _folder: Rc<Folder>,
    hidden: std::cell::Cell<bool>,
    table: std::cell::Cell<Option<(u64, bool)>>,
    post: Rc<quiet::Gate>,
}
impl Drop for Browser {
    fn drop(&mut self) {
        self.state.borrow_mut().clear(CHANGED);
        unsafe {
            let _ = self.controller.Close();
        }
    }
}
fn source(web: &ICoreWebView2) -> windows::core::Result<String> {
    let mut url = PWSTR::null();
    unsafe {
        web.Source(&mut url)?;
    }
    Ok(CoTaskMemPWSTR::from(url).to_string())
}

mod original;
mod quiet;
pub(crate) use original::{Original, popup};

fn private_view(
    parent: HWND,
) -> Result<(
    Folder,
    ICoreWebView2Environment,
    ICoreWebView2Controller,
    ICoreWebView2,
)> {
    let folder = Folder::create()?;
    let path = HSTRING::from(folder.0.as_os_str());
    let (tx, rx) = mpsc::channel();
    CreateCoreWebView2EnvironmentCompletedHandler::wait_for_async_operation(
        Box::new(move |handler| unsafe {
            CreateCoreWebView2EnvironmentWithOptions(PCWSTR::null(), &path, None, &handler)
                .map_err(Into::into)
        }),
        Box::new(move |result, value| {
            result?;
            let _ = tx.send(value);
            Ok(())
        }),
    )?;
    let env = rx.recv()?.ok_or("Environnement WebView2 indisponible")?;
    let (controller, web) = private_controller(parent, &env)?;
    Ok((folder, env, controller, web))
}

fn private_controller(
    parent: HWND,
    env: &ICoreWebView2Environment,
) -> Result<(ICoreWebView2Controller, ICoreWebView2)> {
    let private = env.cast::<ICoreWebView2Environment10>()?;
    let (tx, rx) = mpsc::channel();
    CreateCoreWebView2ControllerCompletedHandler::wait_for_async_operation(
        Box::new(move |handler| unsafe {
            let options = private.CreateCoreWebView2ControllerOptions()?;
            options.SetIsInPrivateModeEnabled(true)?;
            private
                .CreateCoreWebView2ControllerWithOptions(parent, &options, &handler)
                .map_err(Into::into)
        }),
        Box::new(move |result, value| {
            result?;
            let _ = tx.send(value);
            Ok(())
        }),
    )?;
    let controller = rx.recv()?.ok_or("Contrôleur WebView2 indisponible")?;
    let web = unsafe { controller.CoreWebView2()? };

    Ok((controller, web))
}

fn lockdown(web: &ICoreWebView2) -> windows::core::Result<()> {
    restrict(web)?;
    unsafe {
        let mut token = 0;
        web.add_NewWindowRequested(
            &NewWindowRequestedEventHandler::create(Box::new(|_, args| {
                if let Some(a) = args {
                    a.SetHandled(true)?;
                }
                Ok(())
            })),
            &mut token,
        )?;
    }
    Ok(())
}

fn restrict(web: &ICoreWebView2) -> windows::core::Result<()> {
    unsafe {
        let settings = web.Settings()?;
        settings.SetIsWebMessageEnabled(false)?;
        settings.SetAreHostObjectsAllowed(false)?;
        settings.SetAreDevToolsEnabled(false)?;
        settings.SetAreDefaultContextMenusEnabled(false)?;
        let settings = settings.cast::<ICoreWebView2Settings4>()?;
        settings.SetIsGeneralAutofillEnabled(false)?;
        settings.SetIsPasswordAutosaveEnabled(false)?;
        let mut token = 0;
        web.add_PermissionRequested(
            &PermissionRequestedEventHandler::create(Box::new(|_, args| {
                if let Some(a) = args {
                    a.SetState(COREWEBVIEW2_PERMISSION_STATE_DENY)?;
                }
                Ok(())
            })),
            &mut token,
        )?;
        web.cast::<ICoreWebView2_4>()?.add_DownloadStarting(
            &DownloadStartingEventHandler::create(Box::new(|_, args| {
                if let Some(a) = args {
                    a.SetCancel(true)?;
                    a.SetHandled(true)?;
                }
                Ok(())
            })),
            &mut token,
        )?;
    }
    Ok(())
}

impl Browser {
    pub fn new(parent: HWND, site: Site, check: bool) -> Result<Self> {
        let (folder, env, controller, web) = private_view(parent)?;
        Self::configured(site, check, Rc::new(folder), env, controller, web)
    }

    /// Keep the verified list in place while a second private view reads one
    /// ticket. Both controllers die with this connection. The native host never
    /// exports or replays cookies, and the fixture remains intercepted.
    pub(crate) fn is_fixture_view(&self) -> bool {
        self.check && self.site.home() == crate::fixture::HOME
    }
    pub(crate) fn ticket_view(&self, parent: HWND) -> Result<Self> {
        let (controller, web) = private_controller(parent, &self.env)?;
        let child = Self::configured(
            self.site.clone(),
            self.check,
            self._folder.clone(),
            self.env.clone(),
            controller,
            web,
        )?;
        quiet::restrict(&child)?;
        child.bounds(RECT {
            left: 0,
            top: 0,
            right: 1280,
            bottom: 900,
        })?;
        child.set_displayed(false)?;
        Ok(child)
    }

    fn configured(
        site: Site,
        check: bool,
        folder: Rc<Folder>,
        env: ICoreWebView2Environment,
        controller: ICoreWebView2Controller,
        web: ICoreWebView2,
    ) -> Result<Self> {
        let browser = Self {
            env: env.clone(),
            check,
            web,
            controller,
            site,
            state: Rc::default(),
            _folder: folder,
            hidden: Default::default(),
            table: Default::default(),
            post: Rc::default(),
        };
        browser.configure()?;
        if check {
            crate::fixture::install(&browser.web, env)?;
        }
        Ok(browser)
    }

    fn configure(&self) -> Result<()> {
        let web = &self.web;
        lockdown(web)?;
        unsafe {
            let mut token = 0;
            let state = self.state.clone();
            let site = self.site.clone();
            web.add_NavigationStarting(
                &NavigationStartingEventHandler::create(Box::new(move |_, args| {
                    let Some(a) = args else { return Ok(()) };
                    a.SetCancel(true)?;
                    let mut uri = PWSTR::null();
                    a.Uri(&mut uri)?;
                    let uri = CoTaskMemPWSTR::from(uri).to_string();
                    let mut nav = 0;
                    a.NavigationId(&mut nav)?;
                    let allowed = site.classify(&uri).is_some();
                    {
                        let mut state = state.borrow_mut();
                        state.navigation = nav;
                        state.clear(if allowed {
                            "Chargement du portail…"
                        } else {
                            BLOCKED
                        });
                    }
                    if allowed {
                        a.SetCancel(false)?;
                    }
                    Ok(())
                })),
                &mut token,
            )?;
            let state = self.state.clone();
            web.add_SourceChanged(
                &SourceChangedEventHandler::create(Box::new(move |_, _| {
                    state.borrow_mut().clear(CHANGED);
                    Ok(())
                })),
                &mut token,
            )?;
            let state = self.state.clone();
            web.add_ProcessFailed(
                &ProcessFailedEventHandler::create(Box::new(move |_, _| {
                    state
                        .borrow_mut()
                        .clear("Le navigateur a été interrompu. Reconnectez-vous.");
                    Ok(())
                })),
                &mut token,
            )?;
            let state = self.state.clone();
            let site = self.site.clone();
            web.add_NavigationCompleted(
                &NavigationCompletedEventHandler::create(Box::new(move |sender, args| {
                    if let (Some(web), Some(a)) = (sender, args) {
                        let (mut nav, mut success, mut code) = (0, BOOL::default(), 0);
                        a.NavigationId(&mut nav)?;
                        a.IsSuccess(&mut success)?;
                        a.cast::<ICoreWebView2NavigationCompletedEventArgs2>()?
                            .HttpStatusCode(&mut code)?;
                        let uri = source(&web)?;
                        let mut state = state.borrow_mut();
                        if state.navigation == nav {
                            state.arrive(&site, uri, code, success.as_bool());
                        }
                    }
                    Ok(())
                })),
                &mut token,
            )?;
            self.controller.SetIsVisible(true)?;
        }
        Ok(())
    }

    pub fn page(&self) -> Option<(u64, Page)> {
        let revision = self.current()?;
        let state = self.state.borrow();
        if state.pending.is_some() {
            return None;
        }
        Some((revision, self.site.classify(state.ready.as_deref()?)?))
    }
    pub fn inspect_table(&self, revision: Option<u64>) {
        self.table.set(revision.map(|id| (id, false)))
    }
    pub fn select_table(&self, revision: u64) -> bool {
        if self.table.get().map(|t| t.0) != Some(revision)
            || self.page() != Some((revision, Page::List))
        {
            return false;
        }
        self.table.set(Some((revision, true)));
        true
    }
    pub fn chosen(&self, revision: u64) -> bool {
        self.table.get() == Some((revision, true)) && self.page() == Some((revision, Page::List))
    }
    pub fn displayed(&self) -> bool {
        !self.hidden.get()
    }
    pub fn set_displayed(&self, show: bool) -> Result<()> {
        let mut visible = BOOL::default();
        unsafe {
            self.controller.SetIsVisible(show)?;
            self.controller.IsVisible(&mut visible)?;
        }
        if visible.as_bool() != show {
            return Err(CHANGED.into());
        }
        self.hidden.set(!show);
        Ok(())
    }
    pub fn visible(&self, on: bool) -> Result<()> {
        unsafe {
            self.controller.SetIsVisible(on && self.displayed())?;
        }
        Ok(())
    }
    pub fn bounds(&self, rect: RECT) -> Result<()> {
        unsafe {
            self.controller.SetBounds(rect)?;
        }
        Ok(())
    }

    pub fn go(&self, address: &str) -> Result<()> {
        let target = self.site.classify(address).ok_or(BLOCKED)?;
        if crate::policy::profile().active() == Role::User {
            return Err(ROLE.into());
        }
        {
            let mut state = self.state.borrow_mut();
            state.clear("Chargement…");
            state.requested = (target != Page::Portal).then_some(target);
        }
        unsafe {
            self.web.Navigate(&HSTRING::from(address))?;
        }
        Ok(())
    }

    pub fn take(&self) -> Option<Notice> {
        let notice = self.state.borrow_mut().result.take()?;
        if matches!(
            notice,
            Notice::Report(_) | Notice::Scanned(_) | Notice::Related(_)
        ) {
            if crate::policy::profile().active() == Role::User {
                return Some(Notice::Clear(ROLE));
            }
            let current = source(&self.web).ok();
            if current.is_none() || current != self.state.borrow().ready {
                return Some(Notice::Clear(CHANGED));
            }
        }
        Some(notice)
    }

    // Never return the live URL (which can carry login or paging parameters)
    // to the document. Compare the active source in the native controller.
    pub(crate) fn matches_grid(&self, matches: impl FnOnce(&str) -> bool) -> bool {
        let Some((revision, Page::List)) = self.page() else {
            return false;
        };
        let Ok(url) = source(&self.web) else {
            return false;
        };
        matches(&url) && self.current() == Some(revision)
    }
    pub fn current(&self) -> Option<u64> {
        if crate::policy::profile().active() == Role::User {
            return None;
        }
        let current = source(&self.web).ok()?;
        let state = self.state.borrow();
        (Some(&current) == state.ready.as_ref()).then_some(state.generation)
    }
    fn check(&self, item: &read::Reference) -> Result<u64> {
        let generation = self.current().ok_or(CHANGED)?;
        if self.state.borrow().ready.as_deref() != Some(self.site.ticket(item.ticket).as_str())
            || self.site.classify(&item.target).is_none()
        {
            return Err(CHANGED.into());
        }
        Ok(generation)
    }
    pub fn archive(&self, view: &read::View, root: PathBuf) -> Result<crate::transfer::Step> {
        let item = view.links.iter().find(|i| i.document).ok_or(CHANGED)?;
        let generation = self.check(item)?;
        let batch = crate::transfer::Batch::new(&self.site, root, view, generation)?;
        Ok(batch.next(&self.web, self.current())?)
    }
    pub fn save(
        &self,
        item: &read::Reference,
        target: PathBuf,
    ) -> Result<crate::transfer::Transfer> {
        if !item.document {
            return Err(CHANGED.into());
        }
        Ok(crate::transfer::Transfer::start(
            &self.web,
            &self.site,
            self.check(item)?,
            item,
            target,
        )?)
    }
    pub fn related(&self, item: &read::Reference) -> Result<()> {
        if item.document {
            return Err(CHANGED.into());
        }
        let generation = self.check(item)?;
        let state = self.state.clone();
        let target = item.target.clone();
        unsafe {
            self.web.ExecuteScript(
                &HSTRING::from(item.current_script(&self.site)),
                &ExecuteScriptCompletedHandler::create(Box::new(move |result, raw| {
                    let mut state = state.borrow_mut();
                    if state.generation == generation {
                        if result.is_ok()
                            && serde_json::from_str::<String>(&raw).ok().as_ref() == Some(&target)
                        {
                            state.result = Some(Notice::Related(target));
                        } else {
                            state.clear(CHANGED)
                        }
                    }
                    Ok(())
                })),
            )?;
        }
        Ok(())
    }

    pub fn binding(&self) -> Option<glpi_pilot::ticket::actions::Binding> {
        self.bound(false)
    }
    pub fn create_binding(&self) -> Option<glpi_pilot::ticket::actions::Binding> {
        self.bound(true)
    }
    fn bound(&self, creation: bool) -> Option<glpi_pilot::ticket::actions::Binding> {
        let revision = self.current()?;
        let state = self.state.borrow();
        let uri = state.ready.as_ref()?;
        if state.pending.is_some() {
            return None;
        }
        let ticket = match (creation, self.site.classify(uri)?) {
            (true, Page::Portal) if *uri == self.site.create() => 0,
            (false, Page::Ticket(id)) if *uri == self.site.ticket(id) => id,
            _ => return None,
        };
        Some(glpi_pilot::ticket::actions::Binding {
            installation: self.site.home().into(),
            ticket,
            revision,
            frame: state.navigation,
            role: crate::policy::profile().active(),
            live: true,
            locked: false,
            unresolved: false,
        })
    }

    /// Called only from the outer native command loop, never a COM callback.
    /// No browser messages or remote debugging listener are enabled.
    pub fn evaluate(&self, expression: String) -> Option<serde_json::Value> {
        self.evaluate_bound(expression, false)
    }
    pub fn create_evaluate(&self, expression: String) -> Option<serde_json::Value> {
        self.evaluate_bound(expression, true)
    }
    fn evaluate_bound(&self, expression: String, creation: bool) -> Option<serde_json::Value> {
        let binding = self.bound(creation)?;
        let result = self.execute_script(expression)?;
        (self.bound(creation)? == binding).then_some(result)
    }
    pub fn read_objects(&self, expression: String) -> Option<serde_json::Value> {
        let generation = self.current()?;
        let role = crate::policy::profile().active();
        if self.state.borrow().pending.is_some() || role == Role::User {
            return None;
        }
        let result = self.execute_script(expression)?;
        (self.current()? == generation
            && crate::policy::profile().active() == role
            && self.state.borrow().pending.is_none())
        .then_some(result)
    }
    fn execute_script(&self, expression: String) -> Option<serde_json::Value> {
        let (tx, rx) = mpsc::channel();
        let params = HSTRING::from(
            serde_json::json!({"expression":expression,"returnByValue":true,
            "awaitPromise":true,"silent":true,"timeout":25000})
            .to_string(),
        );
        let web = self.web.clone();
        CallDevToolsProtocolMethodCompletedHandler::wait_for_async_operation(
            Box::new(move |handler| unsafe {
                web.CallDevToolsProtocolMethod(
                    &HSTRING::from("Runtime.evaluate"),
                    &params,
                    &handler,
                )
                .map_err(Into::into)
            }),
            Box::new(move |result, raw| {
                result?;
                if raw.len() <= 2_097_152 {
                    let _ = tx.send(raw);
                }
                Ok(())
            }),
        )
        .ok()?;
        let raw = rx.try_recv().ok()?;
        let result = serde_json::from_str::<serde_json::Value>(&raw).ok()?;
        if result.get("exceptionDetails").is_some() {
            return None;
        }
        result.pointer("/result/value").cloned()
    }

    pub fn at(&self, address: &str) -> bool {
        self.current().is_some() && self.state.borrow().ready.as_deref() == Some(address)
    }
    pub fn read(&self) -> Result<()> {
        self.read_page("")
    }
    pub fn read_page(&self, phase: &'static str) -> Result<()> {
        self.read_panel(phase, None)
    }
    pub fn read_panel(&self, phase: &'static str, panel: Option<&serde_json::Value>) -> Result<()> {
        if crate::policy::profile().active() == Role::User {
            return Err(ROLE.into());
        }
        let uri = source(&self.web)?;
        let page = self.site.classify(&uri).ok_or(BLOCKED)?;
        let js = if phase.is_empty() {
            read::script(&self.site, page)
        } else {
            read::build_panel(&self.site, page, phase, panel)
        }
        .ok_or("Ouvrez une liste ou une fiche.")?;
        let generation = {
            let mut state = self.state.borrow_mut();
            if state.ready.as_ref() != Some(&uri) {
                return Err(CHANGED.into());
            }
            state.generation += 1;
            let id = state.generation;
            state.pending = Some(id);
            state.result = None;
            id
        };
        let state = self.state.clone();
        let site = self.site.clone();
        unsafe {
            self.web.ExecuteScript(
                &HSTRING::from(js),
                &ExecuteScriptCompletedHandler::create(Box::new(move |result, raw| {
                    if state.borrow().pending != Some(generation) {
                        return Ok(());
                    }
                    let report = if result.is_err() {
                        Err("Lecture interrompue.")
                    } else {
                        if phase.is_empty() {
                            read::decode(&site, page, &raw).map(Notice::Report)
                        } else {
                            read::scan(&site, page, &raw)
                                .map(|scan| Notice::Scanned(Box::new(scan)))
                        }
                    };
                    let mut state = state.borrow_mut();
                    state.pending = None;
                    state.result = Some(match report {
                        Ok(notice) => notice,
                        Err(reason) => Notice::Clear(reason),
                    });
                    Ok(())
                })),
            )?;
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn no_old_result_after_navigation() {
        let mut state = State {
            pending: Some(3),
            ready: Some("old".into()),
            ..State::default()
        };
        state.clear(CHANGED);
        assert!(state.pending.is_none() && state.ready.is_none());
    }
    #[test]
    fn reject_redirect_and_error_document() {
        let s = Site::parse("https://a/").unwrap();
        let mut state = State {
            requested: Some(Page::Ticket(7)),
            ..State::default()
        };
        state.arrive(&s, s.ticket(8), 200, true);
        assert!(state.ready.is_none());
        state.arrive(&s, s.ticket(7), 403, true);
        assert!(state.ready.is_none());
        state.arrive(&s, s.ticket(7), 200, true);
        assert_eq!(state.ready, Some(s.ticket(7)));
    }
}
