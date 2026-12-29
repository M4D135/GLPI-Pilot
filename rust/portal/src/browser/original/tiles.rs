//! Grants belong to one local WebView. Only a native confirmation can change
//! a preview into permission to request anonymous OSM PNG tiles.
use super::{Original, Role};
use crate::{policy, team};
use serde_json::{Value, json};
use std::{
    collections::VecDeque,
    time::{Duration, Instant},
};
const TEMPLATE: &str = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
const EXPIRED: &str = "La carte a expiré. Fermez-la puis rouvrez-la pour charger les rues.";
const AGE: Duration = Duration::from_secs(1800);
fn number(s: &str) -> Option<u32> {
    let n = s.parse::<u32>().ok()?;
    (n.to_string() == s).then_some(n)
}
fn tile(url: &str) -> bool {
    let Some(path) = url
        .strip_prefix("https://tile.openstreetmap.org/")
        .and_then(|s| s.strip_suffix(".png"))
    else {
        return false;
    };
    if url.len() > 150 {
        return false;
    }
    let mut pieces = path.split('/').map(number);
    matches!((pieces.next(),pieces.next(),pieces.next(),pieces.next()),
        (Some(Some(z)),Some(Some(x)),Some(Some(y)),None) if z<=19 && x<(1<<z)&& y<(1<<z))
}
#[derive(Default)]
pub(super) struct Tiles {
    scope: Option<(u64, i64, Role, bool)>,
    pending: VecDeque<(String, Instant)>,
    active: Option<String>,
}
impl Tiles {
    fn preview(&mut self, token: String, now: Instant) {
        self.pending.retain(|(_, t)| now.duration_since(*t) <= AGE);
        if self.pending.len() >= 50 {
            self.pending.pop_front();
        }
        self.pending.push_back((token, now))
    }
    fn change(&mut self, token: &str, on: bool, now: Instant) -> team::Result<Value> {
        if !on {
            if self.active.as_deref() == Some(token) {
                self.active = None
            }
            return Ok(json!({"enabled":false}));
        }
        if !self
            .pending
            .iter()
            .any(|(s, t)| s == token && now.duration_since(*t) <= AGE)
        {
            return Err(EXPIRED);
        }
        self.active = Some(token.into());
        Ok(json!({"enabled":true,"tileUrl":TEMPLATE,"maxZoom":19}))
    }
    pub(super) fn allowed(&self, url: &str, method: &str, image: bool) -> bool {
        if !image || method != "GET" || self.active.is_none() || !tile(url) || policy::blocked() {
            return false;
        }
        self.scope.is_some_and(|(_, epoch, role, _)| {
            role != Role::User
                && epoch == policy::generation()
                && role == policy::profile().active()
        })
    }
    fn sync(&mut self, scope: (u64, i64, Role, bool)) {
        if self.scope != Some(scope) {
            *self = Self {
                scope: Some(scope),
                ..Self::default()
            }
        }
    }
}
impl Original {
    pub(crate) fn sync_tiles(&self, revision: u64, role: Role, demo: bool) {
        self.tiles
            .borrow_mut()
            .sync((revision, policy::generation(), role, demo))
    }
    pub(crate) fn preview_token(&self) -> team::Result<String> {
        let id = team::guid()?;
        self.tiles.borrow_mut().preview(id.clone(), Instant::now());
        Ok(id)
    }
    pub(crate) fn tiles(&self, token: &str, on: bool) -> team::Result<Value> {
        self.tiles.borrow_mut().change(token, on, Instant::now())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_pinned_public_image_urls() {
        let v: Value = serde_json::from_str(include_str!("../../../../parity/tiles.json")).unwrap();
        for row in v["urls"].as_array().unwrap() {
            assert_eq!(
                json!(tile(row["url"].as_str().unwrap())),
                row["allowed"],
                "{row}"
            )
        }
        assert_eq!(v["tileUrl"], TEMPLATE);
        let mut t = Tiles::default();
        let now = Instant::now();
        t.preview("a".into(), now);
        assert_eq!(t.change("a", true, now).unwrap()["maxZoom"], v["maxZoom"]);
        let url = "https://tile.openstreetmap.org/0/0/0.png";
        assert!(!t.allowed(url, "POST", true));
        assert!(!t.allowed(url, "GET", false));
        assert!(!t.allowed(url, "GET", true));
    }
    #[test]
    fn rolling_previews_grant_until_matching_close_or_change() {
        let mut t = Tiles::default();
        t.sync((1, 2, Role::Tech, true));
        let now = Instant::now();
        for i in 0..51 {
            t.preview(i.to_string(), now)
        }
        assert!(t.change("0", true, now).is_err());
        let expiry = now + AGE;
        t.change("1", true, expiry).unwrap();
        assert!(
            t.change("2", true, expiry + Duration::from_millis(1))
                .is_err()
        );
        t.change("2", false, expiry).unwrap();
        assert_eq!(t.active.as_deref(), Some("1"));
        t.change("1", false, expiry).unwrap();
        assert!(t.active.is_none());
        t.change("3", true, expiry).unwrap();
        t.sync((2, 2, Role::Tech, true));
        assert!(t.active.is_none() && t.change("3", true, expiry).is_err());
        t.preview("4".into(), now);
        t.change("4", true, now).unwrap();
        t.sync((2, 2, Role::Tech, false));
        assert!(t.active.is_none());
    }
}
