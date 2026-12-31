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
const CHANGED: &str = "Les lieux ou le parcours ont changé. Rouvrez la carte pour afficher les positions actualisées.";
#[derive(Clone, Copy, Default)]
struct Versions {
    reference: Option<u64>,
    tour: Option<u64>,
}
impl Versions {
    fn changed(self, pair: (u64, u64)) -> bool {
        self.reference.is_some_and(|v| v != pair.0) || self.tour.is_some_and(|v| v != pair.1)
    }
}
struct Preview {
    token: String,
    created: Instant,
    versions: Versions,
    stale: bool,
}
#[derive(Default)]
pub(super) struct Tiles {
    scope: Option<(u64, i64, Role, bool)>,
    pending: VecDeque<Preview>,
    active_versions: Versions,
    active: Option<String>,
}
impl Tiles {
    fn preview(&mut self, token: String, now: Instant) {
        self.register(token, now, Versions::default())
    }
    fn register(&mut self, token: String, now: Instant, versions: Versions) {
        self.pending
            .retain(|v| now.saturating_duration_since(v.created) <= AGE);
        if self.pending.len() >= 50 {
            self.pending.pop_front();
        }
        self.pending.push_back(Preview {
            token,
            created: now,
            versions,
            stale: false,
        })
    }
    fn refresh(&mut self, versions: (u64, u64)) {
        for item in &mut self.pending {
            item.stale |= item.versions.changed(versions);
        }
        if self.active_versions.changed(versions) {
            self.active = None
        }
    }
    fn current(&self, token: &str, now: Instant) -> team::Result<Versions> {
        let v = self
            .pending
            .iter()
            .find(|v| v.token == token && now.saturating_duration_since(v.created) <= AGE)
            .ok_or(EXPIRED)?;
        if v.stale {
            return Err(CHANGED);
        }
        Ok(v.versions)
    }
    fn change(&mut self, token: &str, on: bool, now: Instant) -> team::Result<Value> {
        if !on {
            if self.active.as_deref() == Some(token) {
                self.active = None
            }
            return Ok(json!({"enabled":false}));
        }
        self.active_versions = self.current(token, now)?;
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
    pub(crate) fn verify_preview(&self, token: &str) -> team::Result<()> {
        self.tiles
            .borrow()
            .current(token, Instant::now())
            .map(|_| ())
    }
    pub(crate) fn register_preview(
        &self,
        token: String,
        reference: Option<u64>,
        tour: Option<u64>,
    ) {
        self.tiles
            .borrow_mut()
            .register(token, Instant::now(), Versions { reference, tour })
    }
    pub(crate) fn sync_map_versions(&self, pair: (u64, u64)) {
        self.tiles.borrow_mut().refresh(pair)
    }
    pub(crate) fn tiles(&self, token: &str, on: bool) -> team::Result<Value> {
        self.tiles.borrow_mut().change(token, on, Instant::now())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn mapdesk_640_expired_consent_and_revocation_without_contacting_a_provider() {
        let f: Value =
            serde_json::from_str(include_str!("../../../../parity/mapdesk-session.json")).unwrap();
        let mut grants = Tiles::default();
        let mut count = 0;
        for c in f["calls"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|v| v["name"] == "tiles" && v["role"] != "user")
        {
            let a = &c["input"];
            let result = grants.change(
                a["token"].as_str().unwrap(),
                a["enabled"].as_bool().unwrap(),
                Instant::now(),
            );
            if c["error"] == "" {
                assert_eq!(result.unwrap(), c["result"])
            } else {
                assert_eq!(result.unwrap_err(), c["error"].as_str().unwrap())
            }
            assert!(grants.active.is_none());
            count += 1;
        }
        assert_eq!(count, 2);
    }
    #[test]
    fn mapdesk_640_replays_tile_grants_eviction_and_close_without_network() {
        let data: Value =
            serde_json::from_str(include_str!("../../../../parity/tiledesk-session.json")).unwrap();
        let mut grants = Tiles::default();
        let now = Instant::now();
        let mut created = 0;
        let mut errors = 0;
        for (i, c) in data["calls"].as_array().unwrap().iter().enumerate() {
            while created < c["created"].as_u64().unwrap() {
                created += 1;
                grants.preview(created.to_string(), now);
            }
            let key = c["which"].as_u64().unwrap().to_string();
            let result = grants.change(&key, c["enabled"].as_bool().unwrap(), now);
            if let Err(message) = result {
                assert_eq!(c["error"], message, "#{i}");
                assert!(c["result"].is_null());
                errors += 1;
            } else {
                assert_eq!(c["error"], "", "#{i}");
                assert_eq!(result.unwrap(), c["result"], "#{i}");
            }
            assert_eq!(c["allowed"], grants.active.is_some(), "#{i}");
        }
        assert_eq!((created, errors), (52, 4));
        assert!(grants.active.is_none());
    }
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
    fn mapdesk_640_draft_changes_revoke_only_their_own_map() {
        let mut t = Tiles::default();
        let now = Instant::now();
        t.register(
            "visits".into(),
            now,
            Versions {
                reference: None,
                tour: Some(8),
            },
        );
        t.register(
            "sites".into(),
            now,
            Versions {
                reference: Some(4),
                tour: None,
            },
        );
        t.refresh((4, 8));
        t.change("visits", true, now).unwrap();
        t.refresh((4, 9));
        assert!(t.active.is_none());
        t.refresh((4, 8));
        assert_eq!(t.change("visits", true, now).unwrap_err(), CHANGED);
        t.change("sites", true, now).unwrap();
        t.refresh((4, 10));
        assert_eq!(t.active.as_deref(), Some("sites"));
        t.refresh((5, 10));
        assert!(t.active.is_none());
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
