//! Display live tickets and fetch only links rediscovered in a second,
//! same-session, read-only WebView. The list keeps its controller and scope.
use super::*;
use crate::{
    browser::Notice, read::Reference, transfer::Transfer,
    ui::collect::live::original::ticket::TicketRead,
};
use std::path::PathBuf;

pub(in crate::ui::original) enum Destination {
    Show,
    Link(Reference),
    Save(Reference, PathBuf),
}

enum Stage {
    Read(Destination),
    CheckLink(String),
    Navigate(String),
    Saving(Box<Transfer>, String),
    Shown(String),
    Done,
}

pub(super) struct View {
    stage: Stage,
    reading: TicketRead,
    frame: Frame,
    id: u64,
    grid: Option<u64>,
    revision: u64,
    started: Instant,
}

impl View {
    pub(super) fn pending(&self) -> bool {
        !matches!(self.stage, Stage::Shown(_) | Stage::Done)
    }
    fn fit(&self, b: &Browser) -> Local<()> {
        let mut r = RECT::default();
        if unsafe { GetClientRect(self.frame.0, &mut r) } == 0 {
            return Err(LOST);
        }
        b.bounds(Bounds {
            left: 0,
            top: 0,
            right: r.right,
            bottom: r.bottom,
        })
        .map_err(|_| FAILED)
    }
    fn show(&self, b: &Browser) -> Local<()> {
        self.fit(b)?;
        b.set_displayed(true).map_err(|_| FAILED)?;
        self.frame.title("GLPI · Consultation en lecture seule");
        unsafe {
            ShowWindow(self.frame.0, SW_SHOWNORMAL);
        }
        Ok(())
    }
    fn advance(&mut self, reader: &Reader) -> Local<Option<Value>> {
        if self.pending() && self.started.elapsed() > Duration::from_secs(165) {
            return Err(LOST);
        }
        if matches!(self.stage, Stage::Read(_)) {
            if self.reading.advance(reader)?.is_none() {
                return Ok(None);
            }
            let b = self.reading.checked_view(reader)?;
            let Stage::Read(destination) = std::mem::replace(&mut self.stage, Stage::Done) else {
                return Err(LOST);
            };
            self.stage = match destination {
                Destination::Show => {
                    self.show(b)?;
                    self.stage = Stage::Shown(b.site.ticket(self.id));
                    return Ok(Some(json!({"shown":true})));
                }
                Destination::Link(item) => {
                    b.related(&item).map_err(|_| FAILED)?;
                    Stage::CheckLink(item.target)
                }
                Destination::Save(item, path) => {
                    let name = path
                        .file_name()
                        .and_then(|v| v.to_str())
                        .ok_or(FAILED)?
                        .to_owned();
                    let transfer = b.save(&item, path).map_err(|_| FAILED)?;
                    Stage::Saving(Box::new(transfer), name)
                }
            };
            return Ok(None);
        }
        let b = self.reading.current_view(reader)?;
        match &mut self.stage {
            Stage::Read(_) | Stage::Done => return Err(LOST),
            Stage::CheckLink(url) => match b.take() {
                None => (),
                Some(Notice::Related(current)) if *url == current => {
                    self.reading.checked_view(reader)?;
                    b.go(&current).map_err(|_| FAILED)?;
                    self.stage = Stage::Navigate(current);
                }
                _ => return Err(LOST),
            },
            Stage::Navigate(url) => {
                if b.current().is_some() {
                    if !b.at(url) {
                        return Err(LOST);
                    }
                    let address = url.clone();
                    self.show(b)?;
                    self.stage = Stage::Shown(address);
                    return Ok(Some(json!({"external":true})));
                }
            }
            Stage::Saving(t, name) => {
                if t.poll(b.current())? {
                    let result = json!({"saved":true,"name":name});
                    self.stage = Stage::Done;
                    return Ok(Some(result));
                }
            }
            Stage::Shown(url) => {
                if !b.at(url) || unsafe { IsWindowVisible(self.frame.0) } == 0 {
                    self.stage = Stage::Done
                } else {
                    self.fit(b)?
                }
            }
        }
        Ok(None)
    }
}

impl Connection {
    pub(super) fn begin_outgoing(
        &mut self,
        win: &Window,
        id: &str,
        number: u64,
        destination: Destination,
    ) -> Local<()> {
        if self.request.is_some() || number == 0 || !self.ticket_ready() {
            return Err(LOST);
        }
        if let Destination::Save(item, _) | Destination::Link(item) = &destination
            && item.ticket != number
        {
            return Err(LOST);
        }
        self.outgoing = None;
        self.inspection = None;
        let frame = Frame::create(win.hwnd, false)?;
        let child = self
            .browser
            .ticket_view(Parent(frame.0))
            .map_err(|_| FAILED)?;
        let reading = self.reader.ticket_read(child, number, Value::Null)?;
        if !self.ticket_ready() {
            return Err(LOST);
        }
        self.outgoing = Some(View {
            stage: Stage::Read(destination),
            reading,
            frame,
            id: number,
            grid: self.active,
            revision: self.revision,
            started: Instant::now(),
        });
        self.request = Some(id.to_owned());
        self.idle = Instant::now();
        Ok(())
    }
    pub(super) fn advance_outgoing(&mut self) -> Local<Option<Value>> {
        let Some(mut view) = self.outgoing.take() else {
            return Ok(None);
        };
        let pending = view.pending();
        if self.revision != view.revision || self.active != view.grid || !self.ticket_ready() {
            self.outgoing = Some(view);
            if pending {
                return Err(LOST);
            }
            self.outgoing = None;
            return Ok(None);
        }
        let result = view.advance(&self.reader);
        if result.is_err() && !pending {
            return Ok(None);
        }
        if !matches!(view.stage, Stage::Done) || result.is_err() {
            self.outgoing = Some(view);
        }
        result
    }
    pub(super) fn abort_outgoing(&mut self) -> bool {
        if self
            .outgoing
            .as_ref()
            .is_some_and(|v| v.pending() || matches!(v.stage, Stage::Done))
        {
            self.outgoing = None;
            return true;
        }
        false
    }
}

impl State {
    pub(in crate::ui::original) fn open_private(
        &mut self,
        win: &Window,
        id: &str,
        revision: u64,
        ticket: &Value,
        destination: Destination,
    ) -> Local<()> {
        let c = self
            .connection
            .as_mut()
            .filter(|c| c.revision == revision)
            .ok_or("Connectez-vous à GLPI et chargez la liste des tickets avant cette lecture.")?;
        let number = ticket["id"]
            .as_str()
            .and_then(|v| v.parse::<u64>().ok())
            .ok_or(LOST)?;
        if ticket["url"] != c.browser.site.ticket(number) {
            return Err(LOST);
        }
        c.begin_outgoing(win, id, number, destination)
    }
}
