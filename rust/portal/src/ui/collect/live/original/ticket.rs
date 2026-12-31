//! Read a private ticket without navigating away from the verified grid.
//! All navigation and DOM decoding use the same guards as live collection.
use super::*;
use crate::read::{TicketPanel, View};
use std::collections::BTreeSet;

const BAD: &str = "La lecture reçue correspond à un autre ticket.";
const PARTIAL: &str =
    "Certaines rubriques sont incomplètes. Relisez la fiche avant de vous y fier.";
const EMPTY: &str = "Aucune rubrique lisible sur cette fiche GLPI.";

pub(in crate::ui) struct TicketRead {
    browser: Browser,
    run: Box<Session>,
    epoch: i64,
    id: u64,
    tab: Value,
    body: Body,
}

impl Reader {
    pub(in crate::ui) fn ticket_read(
        &self,
        browser: Browser,
        id: u64,
        tab: Value,
    ) -> Result<TicketRead> {
        if id == 0 || !self.valid() || !self.started || !self.session.confirmed() {
            return Err(LOST);
        }
        let mut run = Box::new(Session::new());
        run.scope = self.session.scope.clone();
        run.phase = Action::Loading;
        run.deadline = Instant::now() + Duration::from_secs(40);
        let address = browser.site.ticket(id);
        browser.go(&address).map_err(|_| LOST)?;
        Ok(TicketRead {
            browser,
            run,
            epoch: self.epoch,
            id,
            tab,
            body: Body::default(),
        })
    }
}
impl TicketRead {
    pub(in crate::ui) fn current_view(&self, reader: &Reader) -> Result<&Browser> {
        if !reader.valid()
            || reader.epoch != self.epoch
            || reader.session.scope != self.run.scope
            || self.run.scope.is_none()
        {
            return Err(LOST);
        }
        Ok(&self.browser)
    }
    pub(in crate::ui) fn checked_view(&self, reader: &Reader) -> Result<&Browser> {
        let url = self.browser.site.ticket(self.id);
        if !reader.valid()
            || reader.epoch != self.epoch
            || reader.session.scope != self.run.scope
            || self.run.scope.is_none()
            || !self.browser.at(&url)
            || self.browser.read_objects(SCOPE.into()) != Some(json!(self.run.scope))
            || !reader.valid()
            || !self.browser.at(&url)
        {
            return Err(LOST);
        }
        Ok(&self.browser)
    }
    pub(in crate::ui) fn advance(&mut self, reader: &Reader) -> Result<Option<Value>> {
        let b = &self.browser;
        let s = &mut self.run;
        if !reader.valid() || reader.epoch != self.epoch || reader.session.scope != s.scope {
            return Err(LOST);
        }
        let address = b.site.ticket(self.id);
        let Some((phase, scan)) = s.scan_in_view(b, &address, Some(&self.tab))? else {
            return Ok(None);
        };
        s.due = Instant::now() + Duration::from_millis(380);
        match scan {
            Scan::Busy => s.phase = Action::Read(phase),
            Scan::Opened if phase == "landing" && !self.tab.is_null() => {
                s.due = Instant::now() + Duration::from_millis(550);
                s.phase = Action::Read("wait");
            }
            Scan::Opened if phase == "open" => s.phase = Action::Read("wait"),
            Scan::Opened => return Err(LOST),
            Scan::Page {
                view,
                scope,
                treatment,
                limited,
                detail,
                ..
            } => {
                if view.table.is_some()
                    || s.scope.as_ref() != Some(&scope)
                    || !b.at(&address)
                    || b.read_objects(SCOPE.into()) != Some(json!(scope))
                    || !reader.valid()
                    || !b.at(&address)
                {
                    return Err(LOST);
                }
                self.body.add(
                    b,
                    self.id,
                    *view,
                    *detail.ok_or(BAD)?,
                    limited,
                    phase == "wait",
                )?;
                if phase == "landing" && treatment {
                    s.phase = Action::Read("open");
                    return Ok(None);
                }
                if !self.tab.is_null()
                    && !self.body.tabs.iter().any(|t| {
                        t["key"] == self.tab["key"]
                            && t["name"] == self.tab["name"]
                            && t["isActive"] == true
                    })
                {
                    return Err(BAD);
                }
                let body = std::mem::take(&mut self.body).finish(self.id, &address)?;
                return Ok(Some(body));
            }
        }
        Ok(None)
    }
}

#[derive(Default)]
struct Body {
    title: String,
    sections: Vec<Value>,
    items: Vec<Value>,
    tabs: Vec<Value>,
    limited: bool,
}
fn text<'a>(v: &'a Value, k: &str) -> &'a str {
    v[k].as_str().unwrap_or_default()
}
impl Body {
    fn add(
        &mut self,
        b: &Browser,
        id: u64,
        view: View,
        panel: TicketPanel,
        limited: bool,
        second: bool,
    ) -> Result<()> {
        if panel.tabs.len() > 60
            || view.sections.len() != panel.selectors.len()
            || panel.items.len() > 6000
        {
            return Err(BAD);
        }
        self.limited |= limited;
        let title = view
            .title
            .strip_prefix(&format!("Ticket #{id}   "))
            .unwrap_or_default()
            .trim();
        if !title.is_empty() {
            self.title = title.to_owned();
        }
        let mut keys = BTreeSet::new();
        let mut active = Value::Null;
        for mut t in panel.tabs {
            let key = text(&t, "key").to_owned();
            if key.is_empty()
                || key.len() > 2048
                || !keys.insert(key.clone())
                || text(&t, "selector").is_empty()
                || text(&t, "selector").len() > 4096
                || !matches!(text(&t, "category"), "overview" | "treatment" | "other")
            {
                return Err(BAD);
            }
            let shown = t["isActive"] == true;
            if shown {
                if !active.is_null() {
                    return Err(BAD);
                }
                active = t.clone();
            }
            if let Some(old) = self.tabs.iter_mut().find(|r| r["key"] == key) {
                t["loaded"] = json!((shown && !view.sections.is_empty()) || old["loaded"] == true);
                *old = t;
            } else {
                t["loaded"] = json!(shown && !view.sections.is_empty());
                self.tabs.push(t);
            }
        }
        let tab = text(&active, "key");
        let selector = text(&active, "selector");
        let name = text(&active, "name");
        let now = team::stamp();
        let mut fresh = BTreeSet::new();
        for (s, path) in view.sections.into_iter().zip(panel.selectors) {
            if path.is_empty() || path.len() > 4096 || !fresh.insert(path.clone()) {
                return Err(BAD);
            }
            if second
                && self
                    .sections
                    .iter()
                    .any(|r| r["selector"] == path && r["kind"] == s.kind)
            {
                fresh.remove(&path);
                continue;
            }
            self.sections
                .push(json!({"name":s.name,"kind":s.kind,"selector":path,
                "tabKey":tab,"tabSelector":selector,"tabName":name,
                "data":{"headers":s.headers,"rows":s.rows,"extractedAt":now,"complete":!limited}}));
        }
        for mut item in panel.items {
            if !fresh.contains(text(&item, "sourceSection")) {
                continue;
            }
            match text(&item, "kind") {
                "document" | "relation" => {
                    if crate::read::observation(&b.site, id, &item).is_none() {
                        continue;
                    }
                }
                "followup" | "task" | "solution" | "validation" | "waiting" => {
                    item["url"] = json!("");
                }
                _ => continue,
            }
            item["sourceTabKey"] = json!(tab);
            item["sourceTabSelector"] = json!(selector);
            item["observedAt"] = json!(now);
            self.items.push(item);
        }
        if self.items.len() > 6000 || self.sections.len() > 100 || self.tabs.len() > 100 {
            return Err(BAD);
        }
        Ok(())
    }
    fn finish(self, id: u64, address: &str) -> Result<Value> {
        if self.sections.is_empty() {
            return Err(EMPTY);
        }
        let warnings = if self.limited { vec![PARTIAL] } else { vec![] };
        let title = if self.title.is_empty() {
            format!("Ticket {id}")
        } else {
            self.title
        };
        Ok(
            json!({"ticket":{"id":id.to_string(),"url":address},"title":title,"readAt":team::stamp(),
            "observedItems":self.items,"sections":self.sections,"warnings":warnings,"tabs":self.tabs}),
        )
    }
}
