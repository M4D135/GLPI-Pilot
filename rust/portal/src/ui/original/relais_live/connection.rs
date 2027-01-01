//! A separate native window owns the GLPI controller. The local WebView never
//! receives credentials, scripts from GLPI, cookies or navigation targets.
use super::*;
use crate::workspace::operations::State as JobState;
use crate::{ui::collect::live::original::Reader, workspace::sources};
const LOST: &str = "Session GLPI fermée ou modifiée. Reconnectez-vous.";
pub(in crate::ui::original) const CLOSED: &str = "Connexion interrompue.";
mod capture;
mod choices;
mod displayed;
mod outgoing;
mod private_ticket;
mod totals;
pub(in crate::ui::original) use outgoing::Destination;
use private_ticket::PendingRead;
const COLLECT_DISPLAYED: usize = 0x4c32;
const NAME_LIVE: *const u16 = w!("GlpiPilotOriginalLive64");

unsafe extern "system" fn remote_proc(hwnd: HWND, msg: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    // Do not post WM_QUIT: the main window owns the application message loop.
    unsafe {
        if msg == WM_COMMAND
            && wp == COLLECT_DISPLAYED
            && lp != 0
            && GetDlgItem(hwnd, COLLECT_DISPLAYED as i32) == lp as HWND
        {
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, 1);
            return 0;
        }
        if msg == WM_CLOSE {
            ShowWindow(hwnd, SW_HIDE);
            return 0;
        }
        DefWindowProcW(hwnd, msg, wp, lp)
    }
}
struct Frame(HWND);
impl Drop for Frame {
    fn drop(&mut self) {
        unsafe {
            DestroyWindow(self.0);
        }
    }
}
impl Frame {
    fn new(parent: HWND) -> Local<Self> {
        Self::create(parent, true)
    }
    fn create(parent: HWND, visible: bool) -> Local<Self> {
        // SAFETY: this STA owns the frame and destroys the WebView first.
        unsafe {
            let module = GetModuleHandleW(null());
            let class = WNDCLASSW {
                lpfnWndProc: Some(remote_proc),
                hInstance: module,
                lpszClassName: NAME_LIVE,
                hCursor: LoadCursorW(null_mut(), IDC_ARROW),
                hbrBackground: (COLOR_WINDOW + 1) as HBRUSH,
                ..Default::default()
            };
            if RegisterClassW(&class) == 0 && GetLastError() != ERROR_CLASS_ALREADY_EXISTS {
                return Err(FAILED);
            }
            let hwnd = CreateWindowExW(
                0,
                NAME_LIVE,
                w!("GLPI · Connexion"),
                WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN,
                CW_USEDEFAULT,
                CW_USEDEFAULT,
                1040,
                750,
                parent,
                null_mut(),
                module,
                null(),
            );
            if hwnd.is_null() {
                return Err(FAILED);
            }
            if visible {
                ShowWindow(hwnd, SW_SHOWNORMAL);
            }
            Ok(Self(hwnd))
        }
    }
    fn title(&self, text: &str) {
        unsafe {
            SetWindowTextW(self.0, wide(text).as_ptr());
        }
    }
}
pub(super) struct Connection {
    outgoing: Option<outgoing::View>,
    ticket: Option<PendingRead>,
    capture: Option<Box<capture::Pass>>,
    counting: Option<Box<totals::Counting>>,
    last_total: Option<totals::Observation>,
    monitor: crate::library::capture::desktop::Desk,
    inspection: Option<private_ticket::CheckedForms>,
    browser: Browser,
    frame: Frame,
    reader: Reader,
    revision: u64,
    request: Option<String>,
    recovery: bool,
    viewing: bool,
    publishing: bool,
    displayed: bool,
    browsing: bool,
    instance: String,
    active: Option<u64>,
    last_title: String,
    size: (i32, i32),
    checked: Instant,
    source_checked: Instant,
    last_query: Option<String>,
    idle: Instant,
}
impl Connection {
    fn new(win: &Window, site: Site, revision: u64, id: &str, fixture_only: bool) -> Local<Self> {
        let limits = if fixture_only {
            if site.home() != fixture::HOME {
                return Err(LOST);
            }
            None
        } else {
            sources::load(&work::local(false)?, policy::profile().active())?.limits(site.home())
        };
        let frame = Frame::new(win.hwnd)?;
        let browser = Browser::new(Parent(frame.0), site, fixture_only).map_err(|_| FAILED)?;
        let mut c = Self {
            outgoing: None,
            ticket: None,
            capture: None,
            counting: None,
            last_total: None,
            monitor: Default::default(),
            inspection: None,
            browser,
            frame,
            reader: Reader::new(limits),
            revision,
            request: Some(id.into()),
            recovery: false,
            viewing: false,
            publishing: false,
            displayed: false,
            browsing: false,
            instance: team::guid()?,
            active: None,
            last_title: String::new(),
            size: (0, 0),
            checked: Instant::now(),
            source_checked: Instant::now(),
            last_query: None,
            idle: Instant::now(),
        };
        c.layout()?;
        c.browser.visible(true).map_err(|_| FAILED)?;
        c.browser.go(&c.browser.site.list("")).map_err(|_| LOST)?;
        Ok(c)
    }
    fn request_grid(&mut self) -> Local<()> {
        self.reader.request_grid()?;
        self.publishing = true;
        Ok(())
    }
    fn publish(
        &mut self,
        state: &mut records_cache::State,
        revision: &mut u64,
        mapping: &demo::correspondance::State,
    ) -> Local<usize> {
        if !self.publishing
            || self.revision != *revision
            || self.viewing
            || state.testing()
            || self.browser.current() != self.active
        {
            return Err(LOST);
        }
        let next = revision.checked_add(1).ok_or(LOST)?;
        let count = if self.displayed {
            self.publish_displayed(state, mapping)?
        } else {
            let (table, scope) = self.reader.take_grid(&self.browser)?;
            let count = table.rows().len();
            state.install_history(self.browser.site.home(), table, scope);
            count
        };
        *revision = next;
        self.revision = next;
        self.publishing = false;
        Ok(count)
    }
    fn layout(&mut self) -> Local<()> {
        let mut rect = RECT::default();
        unsafe {
            if IsWindowVisible(self.frame.0) == 0 || GetClientRect(self.frame.0, &mut rect) == 0 {
                return Err(CLOSED);
            }
            if IsIconic(self.frame.0) != 0 {
                return Ok(());
            }
        }
        if self.size != (rect.right, rect.bottom) {
            self.browser
                .bounds(Bounds {
                    left: 0,
                    top: if self.displayed
                        && (self.publishing || self.browsing && self.request.is_some())
                    {
                        40
                    } else {
                        0
                    },
                    right: rect.right,
                    bottom: rect.bottom,
                })
                .map_err(|_| FAILED)?;
            self.size = (rect.right, rect.bottom);
        }
        Ok(())
    }
    fn advance(&mut self) -> Local<Option<Value>> {
        self.layout()?;
        if !self.reader.valid() {
            return Err(LOST);
        }
        if self.outgoing.is_some()
            && let Some(value) = self.advance_outgoing()?
        {
            return Ok(Some(value));
        }
        if self.outgoing.as_ref().is_some_and(|v| v.pending()) {
            return Ok(None);
        }
        if self.request.is_none() {
            if self.idle.elapsed() > Duration::from_secs(900) {
                return Err(LOST);
            }
            if self.viewing {
                return Ok(None);
            }
            if self.active != self.browser.current() {
                return Err(LOST);
            }
            if self.checked.elapsed() > Duration::from_secs(6) {
                if !self.grid_ready() {
                    return Err(LOST);
                }
                self.checked = Instant::now();
            }
            return Ok(None);
        }
        if self.counting.is_some() {
            return self.advance_total();
        }
        if self.capture.is_some() {
            return self.advance_library();
        }
        if self.ticket.is_some() {
            return self.advance_ticket();
        }
        if self.viewing {
            return self.reader.advance_open(&self.browser);
        }
        let title = self.reader.progress();
        if self.last_title != title {
            self.frame.title(&format!(
                "GLPI · {}",
                title.lines().next().unwrap_or("Lecture")
            ));
            self.last_title = title;
        }
        if self.displayed {
            if unsafe { GetWindowLongPtrW(self.frame.0, GWLP_USERDATA) } != 1 {
                if self.idle.elapsed() > Duration::from_secs(900) {
                    return Err(LOST);
                }
                self.frame.title(if self.browsing {
                    "GLPI · Réglez la recherche puis confirmez l’onglet"
                } else {
                    "GLPI · Réglez la recherche puis chargez la liste affichée"
                });
                return Ok(None);
            }
            if !self.reader.connect(&self.browser)? || !self.reader.displayed_ready(&self.browser) {
                return Err(LOST);
            }
            unsafe {
                ShowWindow(GetDlgItem(self.frame.0, COLLECT_DISPLAYED as i32), SW_HIDE);
            }
            self.size = (0, 0);
        } else if !self.reader.advance(&self.browser)? {
            return Ok(None);
        }
        self.active = self.browser.current();
        self.checked = Instant::now();
        self.idle = Instant::now();
        self.frame.title(if self.browsing {
            "GLPI · Onglet prêt à inspecter · Fermer pour déconnecter"
        } else {
            "GLPI · Relevé vérifié · Fermer pour déconnecter"
        });
        unsafe {
            ShowWindow(self.frame.0, SW_SHOWMINNOACTIVE);
        }
        if self.recovery {
            self.recovery = false;
            return self.reader.recovered().map(Some);
        }
        Ok(Some(
            json!({"connected":true,"available":true,"count":self.reader.count(),"installation":self.browser.site.home()}),
        ))
    }
    fn open(&mut self, id: &str, conversation: &str, key: &str, passage: &str) -> Local<Value> {
        let ticket = self
            .reader
            .open(&self.browser, conversation, key, passage)?;
        self.viewing = true;
        self.request = Some(id.into());
        self.frame.title(&format!("GLPI · Ticket #{ticket}"));
        unsafe {
            ShowWindow(self.frame.0, SW_RESTORE);
            SetForegroundWindow(self.frame.0);
        }
        Ok(Value::Null)
    }
}

impl State {
    pub(in crate::ui::original) fn connection_active(&self) -> bool {
        self.connection.is_some()
    }
    pub(in crate::ui::original) fn pending(&self, id: &str) -> bool {
        self.connection.as_ref().and_then(|c| c.request.as_deref()) == Some(id)
    }
    pub(in crate::ui::original) fn busy(&self) -> bool {
        self.connection
            .as_ref()
            .is_some_and(|c| c.request.is_some())
    }
    pub(in crate::ui::original) fn cancel(&mut self, id: &str) {
        if self.pending(id) {
            if let Some(c) = self.connection.as_mut()
                && (c.counting.take().is_some()
                    || c.capture.take().is_some()
                    || c.ticket.take().is_some()
                    || c.abort_outgoing())
            {
                c.monitor.interrupt();
                c.request = None;
                return;
            }
            self.connection = None;
        } else if let Some(c) = self.connection.as_mut()
            && c.last_query.as_deref() == Some(id)
        {
            c.reader.interrupt();
            c.last_query = None;
        }
    }
}

fn displayed_request(a: &Value) -> bool {
    a["displayedSearch"] == true
        && a.get("fullHistory").is_none_or(|v| v == false)
        && a.get("explicitExport").is_none_or(|v| v == false)
}
fn history_request(a: &Value) -> bool {
    a["fullHistory"] == true
        && a.get("displayedSearch").is_none_or(|v| v == false)
        && a.get("explicitExport").is_none_or(|v| v == false)
}
impl Host {
    fn forget_grid(&mut self, web: &Original) -> Local<()> {
        if self.records_cache.forget_history() {
            self.revision = self.revision.checked_add(1).ok_or(LOST)?;
            self.feedback = None;
            self.proposed = None;
            self.memory_review = None;
            if web.local_source().is_some()
                && !self.change
                && !policy::blocked()
                && policy::profile() == self.profile
            {
                event(web, "session.changed", self.current()).map_err(|_| LOST)?;
            }
        }
        Ok(())
    }
    pub(in crate::ui::original) fn interrupt_queue(
        &mut self,
        web: &Original,
        request: Option<&str>,
    ) -> Result<bool> {
        let Some(c) = self.relais_live.connection.as_mut() else {
            return Ok(false);
        };
        if !c.ticket.as_ref().is_some_and(|p| p.target.is_batch())
            || request.is_some_and(|id| c.request.as_deref() != Some(id))
        {
            return Ok(false);
        }
        let id = c.request.take().ok_or(LOST)?;
        let pending = c.ticket.take().ok_or(LOST)?;
        drop(pending.reading);
        let stopped = self.finish_queue_read(web, &id, pending.target, None);
        if request.is_none() {
            reply(web, &id, stopped.and_then(|v| v.ok_or(LOST)))?;
        }
        Ok(true)
    }
    pub(in crate::ui::original) fn check_live_grid(&mut self, web: &Original) -> Local<()> {
        if self.records_cache.live()
            && !self.relais_live.connection.as_ref().is_some_and(|c| {
                !c.viewing
                    && !c.publishing
                    && c.revision == self.revision
                    && c.active == c.browser.current()
                    && self
                        .live_site()
                        .is_ok_and(|s| s.home() == c.browser.site.home())
                    && c.grid_ready()
            })
        {
            self.forget_grid(web)?;
            return Err(LOST);
        }
        Ok(())
    }
    pub(in crate::ui::original) fn collect_history(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        a: &Value,
    ) -> Local<Value> {
        if self.records_cache.testing()
            || self.pending.is_some()
            || self.assistant.busy()
            || self.journal.active()
        {
            return Err(PROFILE);
        }
        if !history_request(a) && !displayed_request(a) {
            return Err(
                "Choisissez la recherche affichée ou tout l’historique, sans export explicite.",
            );
        }
        if a.get("revision").is_some() && a["revision"].as_u64() != Some(self.revision) {
            return Err(LOST);
        }
        self.live_operation(win, web, id, "collect.run", a)
    }
    pub(in crate::ui::original) fn remap_grid(&mut self) {
        if self.records_cache.live()
            && let Some(c) = self.relais_live.connection.as_mut()
        {
            c.revision = self.revision;
        }
    }
    fn live_site(&self) -> Local<Site> {
        if self.profile.active() == Role::User
            || self.demo.is_some()
            || self.check
            || self.change
            || policy::blocked()
            || policy::profile() != self.profile
            || self.archives.source.is_none()
        {
            return Err(PROFILE);
        }
        if archives::read(&work::local(false)?)? != self.archives.source {
            return Err(LOST);
        }
        Site::parse(&archives::site(&self.settings.value)?).ok_or(ERR_NO_SOURCE)
    }
    pub(in crate::ui::original) fn live_status(&self, v: &mut Value) {
        if let Ok(site) = self.live_site() {
            v["canConnect"] = json!(true);
            v["installation"] = json!(site.home());
            v["available"] =
                json!(
                    self.relais_live
                        .connection
                        .as_ref()
                        .is_some_and(|c| c.request.is_none()
                            && !c.viewing
                            && c.revision == self.revision
                            && c.browser.site.home() == site.home()
                            && c.reader.ready(&c.browser))
                );
        }
    }
    pub(in crate::ui::original) fn live_tick(&mut self, web: &Original) -> Result<()> {
        let Some(c) = self.relais_live.connection.as_ref() else {
            self.forget_grid(web)?;
            return Ok(());
        };
        let verify_source =
            c.counting.is_some() || c.source_checked.elapsed() >= Duration::from_secs(2);
        let valid = c.revision == self.revision
            && c.reader.valid()
            && !self.change
            && self.demo.is_none()
            && web.local_source().is_some()
            && (!verify_source
                || self
                    .live_site()
                    .is_ok_and(|s| s.home() == c.browser.site.home()));
        let Some(c) = self.relais_live.connection.as_mut() else {
            return Ok(());
        };
        if verify_source {
            c.source_checked = Instant::now();
        }
        let result = if valid { c.advance() } else { Err(LOST) };
        if valid {
            if result.is_err() && c.capture.is_some() {
                c.monitor.interrupt()
            }
            if let Some(activity) = c.monitor.take_progress() {
                event(web, "library.collection.progress", activity)?;
            }
        }
        match result {
            Ok(None) => (),
            Ok(Some(mut value)) => {
                let id = c.request.take().ok_or(LOST)?;
                if let Some(counting) = c.counting.take() {
                    let result = self.finish_total(web, *counting);
                    reply(web, &id, result)?;
                    return Ok(());
                }
                if c.capture.take().is_some() {
                    event(
                        web,
                        "library.changed",
                        json!({"captured":true,"runId":value["runId"]}),
                    )?;
                    reply(web, &id, Ok(value))?;
                    return Ok(());
                }
                if let Some(pending) = c.ticket.take() {
                    if pending.target.is_batch() && c.ticket_ready() {
                        let reply_value = self
                            .finish_queue_read(web, &id, pending.target, Some(Ok(value)))
                            .transpose();
                        if let Some(answer) = reply_value {
                            reply(web, &id, answer)?
                        }
                        return Ok(());
                    }
                    let result = if c.ticket_ready() && pending.target.inspect {
                        match c.inspect_ticket(pending, self.profile.active()) {
                            Err(e) => Err(e),
                            Ok((target, forms)) => {
                                let result = self.finish_ticket_read(web, target, forms);
                                if result.is_err()
                                    && let Some(live) = self.relais_live.connection.as_mut()
                                {
                                    live.inspection = None;
                                }
                                result
                            }
                        }
                    } else if c.ticket_ready() {
                        self.finish_ticket_read(web, pending.target, value)
                    } else {
                        Err(LOST)
                    };
                    reply(web, &id, result)?;
                    return Ok(());
                }
                if c.browsing && value["connected"] == true {
                    let result = self.browser_choices(web, "collect.pages", &json!({}));
                    reply(web, &id, result)?;
                    return Ok(());
                }
                if c.publishing && value["connected"] == true {
                    let site = c.browser.site.home().to_owned();
                    let valid = self.live_site().is_ok_and(|s| s.home() == site)
                        && web.local_source().is_some();
                    let publish = self
                        .relais_live
                        .connection
                        .as_mut()
                        .filter(|_| valid)
                        .ok_or(LOST)
                        .and_then(|c| {
                            let mapping = demo::correspondance::State::restored(
                                &self.settings.value["dashboard"],
                            )?;
                            let rows =
                                c.publish(&mut self.records_cache, &mut self.revision, &mapping)?;
                            self.records_cache.apply_mapping(mapping);
                            Ok(rows)
                        });
                    match publish {
                        Ok(rows) => {
                            self.feedback = None;
                            self.proposed = None;
                            self.memory_review = None;
                            if let Err(reason) = self.remember_grid(web) {
                                let saved = self.jobs.finish(&id, JobState::error(reason), None);
                                reply(web, &id, self.startup.settle(&id, saved.and(Err(reason))))?;
                                return Ok(());
                            }
                            let mut session = self.current();
                            if self.jobs.current(&site).is_some()
                                && self.archive_after_collection(web, &session).is_err()
                            {
                                // A retention failure never causes a second collection.
                                self.records_cache.cache_error =
                                    "Archivage impossible. Le relevé reste disponible.".into();
                                session = self.current();
                            }
                            // Both qualified history refreshes and displayed searches
                            // reach this point once. Reads, reconnects and failed captures
                            // never feed the rules. Fail closed if the profile changed.
                            let evaluation = if self.jobs.current(&site).is_some() {
                                self.alerts_after_collection(web)
                            } else {
                                Err(PROFILE)
                            };
                            let outcome = match evaluation {
                                Ok(()) => jobs::received(&session),
                                Err(reason) => JobState::error(reason),
                            };
                            let saved = self.jobs.finish(&id, outcome, Some(rows)).and(evaluation);
                            let answer = saved.map(|_| json!({"rows":rows,"session":session}));
                            reply(web, &id, self.startup.settle(&id, answer))?;
                            event(web, "session.changed", session)?;
                            event(web, "relais.agent.changed", json!({"available":true}))?;
                        }
                        Err(err) => {
                            self.relais_live.connection = None;
                            let saved = self.jobs.finish(&id, JobState::error(err), None);
                            reply(web, &id, self.startup.settle(&id, saved.and(Err(err))))?;
                        }
                    }
                    return Ok(());
                }
                if value["connected"] == true {
                    value["session"] = self.current();
                }
                reply(web, &id, Ok(value))?;
            }
            Err(reason) => {
                let id = c.request.take();
                let mut reason = reason;
                if let Some(key) = id.as_deref() {
                    let state = if reason == CLOSED {
                        JobState::Cancelled
                    } else {
                        JobState::error(reason)
                    };
                    if let Err(error) = self.jobs.finish(key, state, None) {
                        reason = error;
                    }
                }
                if valid
                    && c.ticket.as_ref().is_some_and(|p| p.target.is_batch())
                    && c.ticket_ready()
                    && let Some(id) = &id
                    && let Some(pending) = c.ticket.take()
                {
                    let reply_value = self
                        .finish_queue_read(web, id, pending.target, Some(Err(reason)))
                        .transpose();
                    if let Some(answer) = reply_value {
                        reply(web, id, answer)?
                    }
                    return Ok(());
                }
                if (c.counting.take().is_some()
                    || c.capture.take().is_some()
                    || c.ticket.take().is_some()
                    || c.abort_outgoing())
                    && valid
                    && c.ticket_ready()
                    && let Some(id) = &id
                {
                    reply(web, id, Err(reason))?;
                    return Ok(());
                }
                self.relais_live.connection = None;
                self.forget_grid(web)?;
                if let Some(id) = id {
                    reply(web, &id, self.startup.settle(&id, Err(reason)))?;
                }
                if valid {
                    event(web, "relais.agent.changed", json!({"available":false}))?;
                }
            }
        }
        Ok(())
    }
    pub(super) fn live_operation(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        let site = self.live_site()?;
        if web.local_source().is_none() || self.relais_live.busy() {
            return Err(LOST);
        }
        let epoch = policy::generation();
        let publish = op == "collect.run";
        let browsing = op == "collect.connect";
        if op == "relais.agent.connect" || publish || browsing {
            let displayed = publish && displayed_request(a);
            let message = if browsing {
                format!(
                    "Ouvrir {} dans une fenêtre privée ? Réglez la recherche dans Tickets puis cliquez sur « Confirmer cet onglet ». La session privée précédente sera fermée. Aucune extraction automatique, aucune écriture dans GLPI.",
                    site.home()
                )
            } else if displayed {
                format!(
                    "Ouvrir {} ? Réglez la recherche dans Tickets puis cliquez sur « Charger cette recherche ». Un export CSV direct de GLPI sera contrôlé s’il est disponible. La session privée précédente sera fermée. Aucune écriture dans GLPI.",
                    site.home()
                )
            } else if publish {
                format!(
                    "Actualiser tout l’historique de {} ? Ouvrez Tickets après connexion. Les tickets accessibles de tous les statuts et leurs conversations seront lus et la grille sera remplacée après vérification. La session privée précédente sera fermée. Aucune écriture dans GLPI.",
                    site.home()
                )
            } else {
                format!(
                    "Ouvrir {} dans une fenêtre privée ? Après la connexion, ouvrez Tickets. Relais lira les titres et les conversations accessibles pour cette session, sans envoyer de modification. Fermez la fenêtre pour arrêter.",
                    site.home()
                )
            };
            if !web.confirming(id, || win.confirm(&message)) {
                return Err(CLOSED);
            }
            if self.live_site()?.home() != site.home()
                || policy::generation() != epoch
                || web.local_source().is_none()
            {
                return Err(LOST);
            }
            if publish {
                self.jobs
                    .begin(id, site.home(), self.profile, &self.settings.value)?;
            }
            let result = (|| -> Local<Value> {
                self.forget_grid(web)?;
                self.relais_live.choices.clear();
                self.relais_live.connection = None;
                let mut c = Connection::new(win, site, self.revision, id, false)?;
                c.browsing = browsing;
                if displayed || browsing {
                    c.request_displayed()?
                } else if publish {
                    c.request_grid()?;
                }
                if !c.reader.valid() || policy::generation() != epoch {
                    return Err(LOST);
                }
                self.relais_live.connection = Some(c);
                Ok(Value::Null)
            })();
            if let Err(reason) = &result {
                self.jobs.finish(id, JobState::error(reason), None)?;
            }
            return result;
        }
        let c = self
            .relais_live
            .connection
            .as_mut()
            .ok_or(ERR_NO_LIVE_SESSION)?;
        if c.revision != self.revision
            || c.viewing
            || c.browser.site.home() != site.home()
            || !c.reader.ready(&c.browser)
        {
            return Err(LOST);
        }
        c.idle = Instant::now();
        match op {
            "library.relais.action.prepare" => {
                let q = a["question"]
                    .as_str()
                    .ok_or(ERR_ASK_EMPTY)?
                    .trim()
                    .to_lowercase();
                if q.is_empty() || q.len() > 16000 {
                    return Err(ERR_ASK_EMPTY);
                }
                if [
                    "ajoute ",
                    "crée ",
                    "ferme ",
                    "supprime ",
                    "modifie ",
                    "affecte ",
                ]
                .iter()
                .any(|s| q.starts_with(s))
                {
                    return Err(
                        "La connexion Relais est en lecture seule. Utilisez les commandes de ticket pour les modifications.",
                    );
                }
                Ok(json!({"state":"search"}))
            }
            "relais.agent.ask" => {
                if !self
                    .profile
                    .active()
                    .matches_audience(a["audience"].as_str())
                {
                    return Err(PROFILE);
                }
                let result = c.reader.ask(&c.browser, a)?;
                c.last_query = Some(id.into());
                Ok(result)
            }
            "relais.agent.open" => {
                let (conversation, key, dim) = validate_agent_open(a)?;
                if !dim.is_empty() {
                    return Err(ERR_SOURCE_MISSING);
                }
                let value = c.open(
                    id,
                    conversation,
                    key,
                    a["passage"].as_str().unwrap_or("").trim(),
                )?;
                self.forget_grid(web)?;
                if let Some(c) = self.relais_live.connection.as_mut() {
                    c.revision = self.revision;
                }
                Ok(value)
            }
            "relais.agent.recover" => {
                if let Some(value) = c.reader.recovery(&c.browser, a)? {
                    return Ok(value);
                }
                c.request = Some(id.into());
                c.recovery = true;
                self.forget_grid(web)?;
                if let Some(c) = self.relais_live.connection.as_mut() {
                    c.revision = self.revision;
                }
                Ok(Value::Null)
            }
            "relais.observed.forget" => {
                if a["confirmed"] != true {
                    return Err(ERR_NEED_LIVE);
                }
                let count = c.reader.count();
                if !web.confirming(id,||win.confirm(&format!("Effacer les {count} fiches de ce relevé en mémoire et fermer la connexion privée ? Les archives du poste et le serveur GLPI restent inchangés."))){return Err(CLOSED)}
                if !c.reader.ready(&c.browser) || epoch != policy::generation() {
                    return Err(LOST);
                }
                self.relais_live.connection = None;
                self.forget_grid(web)?;
                Ok(json!({"count":count}))
            }
            _ => Err(UNAVAILABLE),
        }
    }
}

#[test]
fn only_explicit_history_can_expand_the_displayed_search() {
    for a in [
        json!({}),
        json!({"displayedSearch":true}),
        json!({"fullHistory":"true"}),
        json!({"fullHistory":true,"displayedSearch":true}),
        json!({"fullHistory":true,"explicitExport":true}),
        json!({"fullHistory":true,"displayedSearch":null}),
    ] {
        assert!(!history_request(&a));
    }
    assert!(displayed_request(&json!({"displayedSearch":true})));
    for args in [
        json!({"displayedSearch":true,"fullHistory":true}),
        json!({"displayedSearch":true,"explicitExport":true}),
        json!({"displayedSearch":"true"}),
        json!({}),
    ] {
        assert!(!displayed_request(&args));
    }
    assert!(history_request(&json!({"fullHistory":true})));
    assert!(history_request(
        &json!({"fullHistory":true,"displayedSearch":false})
    ));
}
// Only the fixture controller can run this check. Exercise the real STA,
// two complete scans, navigation and cleanup with all HTTP intercepted.
pub(in crate::ui) fn check_live(file: &mut std::fs::File) -> Result<()> {
    fn wait(win: &Window, c: &mut Connection) -> Result<Value> {
        let start = Instant::now();
        while start.elapsed() < Duration::from_secs(70) {
            match win.next() {
                QUIT | END_LOOP => return Err(CLOSED.into()),
                TICK => {
                    if c.displayed
                        && c.browser
                            .page()
                            .is_some_and(|(_, p)| p == crate::site::Page::List)
                        && c.browser
                            .read_objects("document.readyState==='complete'".into())
                            == Some(json!(true))
                    {
                        unsafe {
                            SendMessageW(
                                GetDlgItem(c.frame.0, COLLECT_DISPLAYED as i32),
                                BM_CLICK,
                                0,
                                0,
                            );
                        }
                    }
                    if let Some(value) = c.advance()? {
                        c.request.take();
                        return Ok(value);
                    }
                }
                _ => (),
            }
        }
        Err(format!("Délai · {}", c.reader.progress()).into())
    }
    let win = Window::new(true, true)?;
    {
        let mut browse = Connection::new(
            &win,
            Site::parse(fixture::HOME).ok_or(FAILED)?,
            1,
            "browse",
            true,
        )?;
        browse.browsing = true;
        browse.request_displayed()?;
        wait(&win, &mut browse)?;
        choices::check_on_fixture(&mut browse)?;
        writeln!(
            file,
            "LIVE browser · pages, inspection, selection, single page, visibility, stale revision, 0 POST"
        )?;
    }
    {
        let mut current = Connection::new(
            &win,
            Site::parse(fixture::HOME).ok_or(FAILED)?,
            1,
            "displayed",
            true,
        )?;
        current.request_displayed()?;
        wait(&win, &mut current)?;
        let mut data = records_cache::State::default();
        let mut revision = 1;
        if current.publish(&mut data, &mut revision, &Default::default())? != 2
            || revision != 2
            || !current.grid_ready()
            || current.reader.ready(&current.browser)
        {
            return Err(LOST.into());
        }
        let session = data.describe(home::session(revision));
        let role = policy::profile().active();
        let args = json!({"revision":revision});
        let read = data.diagnostic(false, &args, revision, role, false, |_, _| Err(FAILED))?;
        let mut saved = Value::Null;
        let result = data.diagnostic(false, &args, revision, role, true, |name, bytes| {
            if name != read["fileName"] {
                return Err(FAILED);
            }
            saved = serde_json::from_slice(bytes).map_err(|_| FAILED)?;
            Ok(Some("checked".into()))
        })?;
        if session["quality"]["divergenceTotalCount"] != 2
            || session["quality"]["representationVerified"] != false
            || session["provenance"]["runId"] != read["document"]["runId"]
            || !read["available"].as_bool().unwrap_or(false)
            || saved != read["document"]
            || saved["entries"][0]["phase"] != "initial"
            || saved["entries"][1]["phase"] != "final"
            || result["path"] != "checked"
            || session.to_string().contains("Messagerie suspendue")
            || !data.forget_history()
            || data
                .diagnostic(false, &args, revision, role, false, |_, _| Err(FAILED))
                .is_ok()
        {
            return Err("Diagnostic de la liste affichée incohérent".into());
        }
        writeln!(
            file,
            "LIVE displayed · direct CSV, 2 tickets, initial and final divergence, run-bound JSON, session cleared"
        )?;
    }
    let mut c = Connection::new(
        &win,
        Site::parse(fixture::HOME).ok_or(FAILED)?,
        1,
        "fixture",
        true,
    )?;
    c.request_grid()?;
    let start = wait(&win, &mut c)?;
    if start["count"] != 2 || start["connected"] != true || !c.reader.ready(&c.browser) {
        return Err("Relevé incomplet".into());
    }
    writeln!(file, "LIVE connected · 2 tickets")?;
    let mut grid = records_cache::State::default();
    let mut rev = 0;
    if c.publish(&mut grid, &mut rev, &Default::default()).is_ok() || grid.live() {
        return Err(LOST.into());
    }
    rev = 1;
    if c.publish(&mut grid, &mut rev, &Default::default())? != 2 || rev != 2 || !grid.live() {
        return Err(LOST.into());
    }
    let active = c.browser.current();
    totals::check_on_fixture(&mut c, |c| {
        wait(&win, c).map_err(|e| {
            let _ = writeln!(file, "LIVE total · {e}");
            "Lecture privée du total interrompue."
        })
    })?;
    writeln!(
        file,
        "LIVE total · first all-status page, 2 tickets, active list unchanged, 0 POST"
    )?;
    capture::check_on_fixture(&mut c, |c| {
        wait(&win, c).map_err(|e| {
            let _ = writeln!(file, "LIVE library · {e}");
            "Lecture de bibliothèque interrompue."
        })
    })?;
    writeln!(
        file,
        "LIVE library · all-status indexes before and after #75, #42 excluded, journal reopened, 0 POST"
    )?;
    records_cache::personal::ReadTarget::check_on_fixture(rev, |target| {
        c.begin_ticket("ticket-75", target)?;
        let detail = wait(&win, &mut c).map_err(|_| LOST)?;
        let pending = c.ticket.take().ok_or(LOST)?;
        if !c.ticket_ready() || c.browser.current() != active || fixture::posts() != 0 {
            return Err(LOST);
        }
        Ok((pending.target, detail))
    })?;
    writeln!(
        file,
        "LIVE personal · #75 follow-up, private copy reopened, wrong ticket rejected, grid unchanged, 0 POST"
    )?;
    writeln!(
        file,
        "LIVE personal tab · verified panel merged, last action and conversation retained"
    )?;
    writeln!(
        file,
        "LIVE personal queue · #42 and #75 read once, encrypted progress reopened, grid unchanged, 0 POST"
    )?;
    let document = |id: u64| crate::read::Reference {
        ticket: 42,
        target: format!(
            "{}front/document.send.php?docid={id}&tickets_id=42",
            fixture::HOME
        ),
        document: true,
        label: "Capture".into(),
        identity: id.to_string(),
        filename: "Capture.pdf".into(),
    };
    let destination = std::env::temp_dir().join(format!("glpi-verified-{}.pdf", team::guid()?));
    if destination.try_exists()? {
        return Err(FAILED.into());
    }
    c.begin_outgoing(
        &win,
        "document",
        42,
        Destination::Save(document(8), destination.clone()),
    )?;
    let answer = wait(&win, &mut c)?;
    let bytes = std::fs::read(&destination)?;
    std::fs::remove_file(&destination)?;
    if answer["saved"] != true
        || bytes != b"%PDF-1.6\nfixture\n%%EOF"
        || c.browser.current() != active
    {
        return Err(LOST.into());
    }
    writeln!(
        file,
        "LIVE personal document · verified PDF from ticket 42, original grid preserved"
    )?;
    c.begin_outgoing(
        &win,
        "unseen",
        42,
        Destination::Save(document(99), destination.clone()),
    )?;
    if wait(&win, &mut c).is_ok() || destination.try_exists()? || !c.abort_outgoing() {
        return Err(LOST.into());
    }
    c.request = None;
    let relation = crate::read::Reference {
        ticket: 42,
        document: false,
        identity: "21".into(),
        label: "Poste A".into(),
        filename: String::new(),
        target: format!("{}front/computer.form.php?id=21", fixture::HOME),
    };
    c.begin_outgoing(&win, "linked-object", 42, Destination::Link(relation))?;
    if wait(&win, &mut c)?["external"] != true
        || !c.ticket_ready()
        || c.browser.current() != active
        || fixture::posts() != 0
    {
        return Err(LOST.into());
    }
    c.outgoing = None;
    writeln!(
        file,
        "LIVE personal relation · equipment 21 verified on ticket 42 and opened privately, 0 POST"
    )?;
    c.begin_outgoing(&win, "show-75", 75, Destination::Show)?;
    if wait(&win, &mut c)?["shown"] != true
        || !c.ticket_ready()
        || c.browser.current() != active
        || fixture::posts() != 0
    {
        return Err(LOST.into());
    }
    c.outgoing = None;
    writeln!(
        file,
        "LIVE personal browser · unseen attachment rejected, ticket 75 displayed, 0 POST"
    )?;
    let s = grid.describe(home::session(rev));
    let cell = grid.grid(
        "records.cell",
        &json!({"revision":rev,"row":1,"column":1}),
        &s,
        rev,
    )?;
    if s["fileSource"] != false
        || s["cachedSource"] != false
        || s["quality"]["finalTotalVerified"] != true
        || s["provenance"]["method"] != "ticket-history-index"
        || s["expectedTotal"] != 2
        || s["columns"] != 6
        || cell["raw"] != "Installation du poste"
        || grid
            .grid("records.cell", &json!({"revision":1}), &s, rev)
            .is_ok()
        || c.publish(&mut grid, &mut rev, &Default::default()).is_ok()
        || !grid.forget_history()
        || grid.live()
        || grid.describe(home::session(3))["loaded"] != false
    {
        return Err("Historique en lecture seule incorrect".into());
    }
    writeln!(
        file,
        "LIVE original grid · 2 verified tickets, 6 columns, stale and replay refused, session cleared"
    )?;
    let question = json!({"question":"poste","requestId":"fixture-1"});
    let answer = c.reader.ask(&c.browser, &question)?;
    let conv = answer["conversationId"].as_str().ok_or(FAILED)?;
    if conv.is_empty()
        || answer["sources"][0]["ticketId"] != "75"
        || answer["sources"][0]["key"] != "S1"
        || answer["count"] != 1
        || answer.to_string().contains("NE_PAS_LIRE")
        || c.open("invalid", "invalid", "S1", "").is_ok()
        || c.open("invalid", conv, "S2", "").is_ok()
    {
        return Err("Citation incorrecte".into());
    }
    writeln!(
        file,
        "LIVE search · S1 #75, unknown source & conversation refused"
    )?;
    let preview = json!({"dropPreview":true,"requestId":"fixture-1"});
    if c.reader.recovery(&c.browser, &preview)? != Some(json!({"count":0})) {
        return Err("Reprise sans interruption".into());
    }
    c.reader.interrupt();
    if c.open("invalid", conv, "S1", "").is_ok()
        || c.reader
            .recovery(&c.browser, &json!({"requestId":"other","confirmed":true}))?
            != Some(json!({"count":0}))
        || c.reader.recovery(&c.browser, &preview)? != Some(json!({"count":1}))
        || c.reader
            .recovery(&c.browser, &json!({"requestId":"fixture-1","discard":true}))?
            != Some(json!({"count":0}))
        || c.reader.recovery(&c.browser, &preview)? != Some(json!({"count":0}))
    {
        return Err("Abandon incorrect".into());
    }
    let fresh = c.reader.ask(
        &c.browser,
        &json!({"question":"bobine;2026-12-20;2026-12-20","requestId":"fixture-2"}),
    )?;
    c.reader.interrupt();
    let confirm = json!({"requestId":"fixture-2","confirmed":true});
    if c.reader.recovery(&c.browser, &confirm)?.is_some() {
        return Err("Relecture absente".into());
    }
    c.recovery = true;
    c.request = Some("recover".into());
    let reread = wait(&win, &mut c)?;
    if reread["count"] != 1
        || reread["sources"][0]["text"] != fresh["sources"][0]["text"]
        || !reread.to_string().contains("Bobine")
        || c.reader.recovery(&c.browser, &confirm)? != Some(json!({"count":0}))
    {
        return Err("Relecture incorrecte".into());
    }
    writeln!(
        file,
        "LIVE recovery · interrupted, discarded, rescanned, replay refused"
    )?;
    if c.reader
        .ask(&c.browser, &json!({"question":"bobine;2026-12-21"}))
        .is_ok()
    {
        return Err("Filtre de date".into());
    }
    let last = c.reader.ask(
        &c.browser,
        &json!({"question":"bobine","requestId":"fixture-3"}),
    )?;
    let conv = last["conversationId"].as_str().ok_or(FAILED)?;
    if c.open("invalid", conv, "S1", "inconnu").is_ok() {
        return Err("Passage inconnu".into());
    }
    c.open("open", conv, "S1", "Bobine")?;
    let opened = wait(&win, &mut c)?;
    writeln!(
        file,
        "LIVE result · {opened} · ticket={} · active={} · selected={}",
        matches!(c.browser.page(), Some((_, Page::Ticket(75)))),
        c.reader.ready(&c.browser),
        c.browser
            .read_objects("String(window.getSelection())".into())
            == Some(json!("Bobine"))
    )?;
    if opened["opened"] != true
        || opened["matched"] != true
        || !matches!(c.browser.page(), Some((_, Page::Ticket(75))))
        || c.browser
            .read_objects("String(window.getSelection())".into())
            != Some(json!("Bobine"))
        || fixture::posts() != 0
        || c.reader.ready(&c.browser)
    {
        return Err("Navigation incorrecte".into());
    }
    writeln!(
        file,
        "LIVE open · #75, quote selected, stale session refused, 0 POST"
    )?;
    let child = c.browser.ticket_view(Parent(c.frame.0))?;
    if !child.is_fixture_view() {
        return Err(LOST.into());
    }
    child.go(&child.site.ticket(42))?;
    let deadline = Instant::now() + Duration::from_secs(30);
    loop {
        match win.next() {
            QUIT | END_LOOP => return Err(CLOSED.into()),
            TICK => {
                let _ = child.take();
                if child.binding().is_some()
                    && child.evaluate("document.readyState==='complete'".into())
                        == Some(json!(true))
                {
                    break;
                }
            }
            _ => (),
        }
        if Instant::now() >= deadline {
            return Err(LOST.into());
        }
    }
    records_cache::personal::check_confirmations(&child)?;
    writeln!(
        file,
        "LIVE personal confirmations · 6 verified, 1 unknown, 7 intercepted POSTs, durable intent and replay blocked"
    )?;
    Ok(())
}
