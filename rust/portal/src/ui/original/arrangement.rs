//! The process owns the layout. Scripts receive only a list of section keys.
use super::*;
use screens::layout::{Book, Layout, Position};
use std::collections::BTreeMap;

#[derive(Default)]
pub(super) struct Resume {
    read: bool,
    pending: BTreeMap<String, Position>,
    context: Option<(u64, String)>,
    issued: Option<(String, Position, Instant)>,
}
impl Resume {
    pub(super) fn busy(&self) -> bool {
        self.context.is_some()
    }
    pub(super) fn clear(&mut self) {
        self.pending.clear();
        self.issued = None;
        self.context = None;
    }
    pub(super) fn position(&mut self, id: &str) -> Option<Position> {
        self.issued
            .take()
            .filter(|(key, _, t)| key == id && t.elapsed() < Duration::from_secs(8))
            .map(|(_, pos, _)| pos)
    }
}
impl Host {
    fn layout_key(&self) -> Local<String> {
        if self.change
            || self.journal.active()
            || self.profile.active() == Role::User
            || self.profile != policy::profile()
            || policy::blocked()
            || (self.check && !check::tabs_enabled())
            || (!self.check && (self.demo.is_some() || self.records_cache.testing()))
        {
            return Err(PROFILE);
        }
        Ok(format!(
            "{:?}-{}",
            self.profile.active(),
            detached::context(&self.settings.value)
        ))
    }
    pub(super) fn remember(&self, owner: HWND, slot: Option<usize>) -> Local<()> {
        let key = self.layout_key()?;
        let (active, _) = self.tabs.interactive(self.revision).ok_or(PROFILE)?;
        if self.resume.context.is_some()
            || self.floating.iter().any(|(id, f)| {
                !self.tabs.retains_window(self.revision, id)
                    || !f.valid(self.revision, &self.settings.value)
            })
        {
            return Err(PROFILE);
        }
        let frames = self
            .floating
            .iter()
            .filter_map(|(&id, f)| Some((id, f.handle()?)));
        let layout = Layout::capture(owner, active, frames)?;
        Book::save(self.check, &key, self.profile.active(), layout, slot)
    }
    pub(super) fn begin_restore(&mut self, win: &Window, slot: Option<usize>) -> Local<Value> {
        let key = self.layout_key()?;
        self.resume.clear();
        let Some(plan) = Book::load(self.check, &key, slot)? else {
            return Ok(Value::Null);
        };
        plan.present(win.hwnd)?;
        let tabs: Vec<_> = plan.tabs.keys().cloned().collect();
        self.resume.pending = plan.tabs;
        self.resume.context = Some((self.revision, key));
        Ok(json!({"active":plan.active,"tabs":tabs}))
    }
    pub(super) fn window_request(
        &mut self,
        win: &Window,
        web: &Original,
        request: &Value,
    ) -> Local<Value> {
        match request["op"].as_str() {
            Some("saveWindows") => {
                self.remember(win.hwnd, None)?;
                Ok(json!({"saved":true}))
            }
            Some("restoreWindows") => self.begin_restore(win, None),
            Some("endRestore") => {
                self.resume.clear();
                web.popups.end_restore();
                Ok(Value::Null)
            }
            Some("reopen") => {
                let (id, _) = self.tabs.interactive(self.revision).ok_or(PROFILE)?;
                if request["tab"] != id
                    || self.floating.contains_key(id)
                    || self.resume.context.as_ref() != Some(&(self.revision, self.layout_key()?))
                {
                    return Err(PROFILE);
                }
                let pos = self.resume.pending.remove(id).ok_or(PROFILE)?;
                self.resume.issued = Some((id.to_owned(), pos, Instant::now()));
                web.popups
                    .restore_once(format!("GLPI_{id}_{}", self.revision));
                Ok(json!({"tab":id}))
            }
            _ => Err(PROFILE),
        }
    }
    pub(super) fn window_plan(
        &mut self,
        win: &Window,
        request: &Value,
        reply: &mut Value,
    ) -> Local<()> {
        match request["op"].as_str() {
            Some("visit") if !self.resume.read => {
                self.resume.read = true;
                if let Ok(plan) = self.begin_restore(win, None) {
                    reply["windows"] = plan;
                }
            }
            Some("store" | "load") if self.layout_key().is_ok() => {
                let slot = request["slot"]
                    .as_u64()
                    .filter(|i| (1..=3).contains(i))
                    .ok_or(PROFILE)? as usize
                    - 1;
                if request["op"] == "store" {
                    self.remember(win.hwnd, Some(slot))?
                } else {
                    reply["windows"] = self.begin_restore(win, Some(slot))?
                }
            }
            Some("defaults" | "reset") => self.resume.clear(),
            _ => (),
        }
        Ok(())
    }
}
