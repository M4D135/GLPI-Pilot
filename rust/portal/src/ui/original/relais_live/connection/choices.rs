//! Bind the original collection controls to the dedicated, private WebView.
//! Browser calls can pump the STA. Commit a choice only after rechecking it.
use super::*;
use crate::read::choices::{Choices, Observation, inspect_script};

impl Connection {
    fn observe_choices(&self) -> Local<Observation> {
        if self.request.is_some() || !self.ticket_ready() {
            return Err(LOST);
        }
        let generation = self.active.ok_or(LOST)?;
        let b = &self.browser;
        let v = b.read_objects(inspect_script(&b.site)).ok_or(LOST)?;
        let mut observed = Err(LOST);
        if !b.matches_grid(|url| {
            observed = Observation::new(&b.site, &self.instance, generation, url, v);
            true
        }) || !self.ticket_ready()
        {
            return Err(LOST);
        }
        observed
    }
    fn expose(&self, show: bool) -> Local<()> {
        self.browser.set_displayed(show).map_err(|_| LOST)?;
        // Hiding the frame would close the connection on the next layout.
        unsafe {
            ShowWindow(
                self.frame.0,
                if show { SW_RESTORE } else { SW_SHOWMINNOACTIVE },
            );
            if show {
                SetForegroundWindow(self.frame.0);
            }
        }
        Ok(())
    }
    fn apply_choice(&mut self, state: &mut Choices, op: &str, a: &Value) -> Local<Value> {
        if matches!(op, "collect.hide" | "collect.show") {
            if self.request.is_some() || !self.ticket_ready() {
                return Err(LOST);
            }
            let show = op == "collect.show";
            self.expose(show)?;
            self.idle = Instant::now();
            return Choices::visibility(show, true);
        }
        let observation = self.observe_choices()?;
        let result = state.apply(true, op, a, Some(&observation))?;
        let generation = self.active.ok_or(LOST)?;
        match op {
            "collect.pages" => self.browser.inspect_table(None),
            "collect.inspect" => self.browser.inspect_table(Some(generation)),
            "collect.table" => {
                if a["highlight"] != false {
                    self.expose(true)?;
                    if self
                        .browser
                        .read_objects(state.selected_script(&self.browser.site, true)?)
                        != Some(json!(true))
                    {
                        return Err(LOST);
                    }
                }
                if !self.browser.select_table(generation) {
                    return Err(LOST);
                }
            }
            "collect.manual" if !self.browser.chosen(generation) => return Err(LOST),
            "collect.manual" => (),
            _ => return Err(LOST),
        }
        if !self.ticket_ready() {
            return Err(LOST);
        }
        self.idle = Instant::now();
        Ok(result)
    }
}

impl Host {
    pub(in crate::ui::original) fn browser_request(
        &mut self,
        win: &Window,
        web: &Original,
        id: &str,
        op: &str,
        a: &Value,
    ) -> Local<Value> {
        if self.profile.active() == Role::User {
            return Choices::default().apply(false, op, a, None);
        }
        if self.demo.is_some()
            || self.records_cache.testing()
            || self.pending.is_some()
            || self.assistant.busy()
            || self.journal.active()
            || self.relais_live.busy()
            || web.local_source().is_none()
        {
            return Err(PROFILE);
        }
        if op == "collect.connect" {
            return self.live_operation(win, web, id, op, a);
        }
        self.browser_choices(web, op, a)
    }
    pub(super) fn browser_choices(&mut self, web: &Original, op: &str, a: &Value) -> Local<Value> {
        let epoch = policy::generation();
        let mut state = self.relais_live.choices.clone();
        if self.relais_live.connection.is_none() {
            state.clear();
            let result = state.apply(true, op, a, None)?;
            self.relais_live.choices = state;
            return Ok(result);
        }
        let site = self.live_site()?;
        let c = self.relais_live.connection.as_mut().ok_or(LOST)?;
        if web.local_source().is_none()
            || c.revision != self.revision
            || c.browser.site.home() != site.home()
        {
            return Err(LOST);
        }
        let answer = c.apply_choice(&mut state, op, a)?;
        let mut publication = None;
        if op == "collect.manual" {
            if !c.displayed {
                return Err("Confirmez l’onglet depuis la connexion de collecte.");
            }
            let following = match a.get("followingPages") {
                Some(v) => v.as_bool().ok_or(LOST)?,
                None => true,
            };
            let script = state.selected_script(&site, false)?;
            let mapping = demo::correspondance::State::restored(&self.settings.value["dashboard"])?;
            let mut next = records_cache::State::default();
            let mode = if !following {
                displayed::Extent::Page
            } else if state.unique() {
                displayed::Extent::All
            } else {
                displayed::Extent::VisibleComplete
            };
            c.publish_list(&mut next, &mapping, &script, mode)?;
            next.apply_mapping(mapping);
            publication = Some(next);
        }
        if !c.ticket_ready()
            || self.live_site()?.home() != site.home()
            || policy::generation() != epoch
            || web.local_source().is_none()
        {
            return Err(LOST);
        }
        if let Some(next) = publication {
            let revision = self.revision.checked_add(1).ok_or(LOST)?;
            let c = self.relais_live.connection.as_mut().ok_or(LOST)?;
            c.revision = revision;
            c.browsing = false;
            c.last_total = None;
            c.inspection = None;
            self.revision = revision;
            self.records_cache = next;
            self.relais_live.choices = state;
            self.feedback = None;
            self.proposed = None;
            self.memory_review = None;
            self.remember_grid(web)?;
            let mut session = self.current();
            if self.archive_after_collection(web, &session).is_err() {
                self.records_cache.cache_error =
                    "Archivage impossible. Le relevé reste disponible.".into();
                session = self.current();
            }
            event(web, "session.changed", session.clone()).map_err(|_| LOST)?;
            return Ok(session);
        }
        self.relais_live.choices = state;
        Ok(answer)
    }
}

// Only run under --check-live with every request intercepted by fixture.rs.
pub(super) fn check_on_fixture(c: &mut Connection) -> Local<()> {
    if !c.browsing
        || c.browser.site.home() != fixture::HOME
        || c.publishing
        || c.reader.ready(&c.browser)
    {
        return Err(LOST);
    }
    let mut state = Choices::default();
    let pages = c.apply_choice(&mut state, "collect.pages", &json!({}))?;
    let first = &pages["pages"][0];
    if first["url"] != format!("{}front/ticket.php", fixture::HOME)
        || pages.to_string().contains("criteria")
    {
        return Err(LOST);
    }
    let inspected = c.apply_choice(
        &mut state,
        "collect.inspect",
        &json!({"page":0,"revision":first["revision"]}),
    )?;
    let input = json!({"revision":inspected[0]["revision"],"index":0});
    if inspected[0]["rowCount"] != 2 || inspected.to_string().contains("Messagerie") {
        return Err(LOST);
    }
    let selected = c.apply_choice(&mut state, "collect.table", &input)?;
    let manual = json!({"revision":selected["revision"],"followingPages":false});
    if selected["selected"] != true || c.apply_choice(&mut state, "collect.manual", &input).is_ok()
    {
        return Err(LOST);
    }
    c.apply_choice(&mut state, "collect.manual", &manual)?;
    let mut output = records_cache::State::default();
    let script = state.selected_script(&c.browser.site, false)?;
    if c.publish_list(
        &mut output,
        &Default::default(),
        &script,
        displayed::Extent::Page,
    )? != 2
    {
        return Err(LOST);
    }
    let session = output.describe(home::session(2));
    if session["quality"]["allPagesRequested"] != false
        || session["provenance"]["method"] != "displayed-page"
    {
        return Err(LOST);
    }
    c.apply_choice(&mut state, "collect.hide", &json!({}))?;
    if c.browser.displayed() {
        return Err(LOST);
    }
    c.apply_choice(&mut state, "collect.show", &json!({}))?;
    c.apply_choice(&mut state, "collect.pages", &json!({}))?;
    if !c.browser.displayed()
        || c.apply_choice(&mut state, "collect.table", &input).is_ok()
        || c.browser.chosen(c.active.ok_or(LOST)?)
        || fixture::posts() != 0
    {
        return Err(LOST);
    }
    Ok(())
}
