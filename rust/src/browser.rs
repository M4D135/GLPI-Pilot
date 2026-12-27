//! Pure continuations for the authenticated browser. Each event describes
//! completed I/O. Only the host knows the actual session, links and file bytes.
use crate::session::{self, Request};
use serde::{Deserialize, Serialize};

#[derive(Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Binding {
    open: bool,
    channel: bool,
    installation: bool,
}

impl Binding {
    pub fn operation(&self) -> &'static str {
        match (self.open, self.channel, self.installation) {
            (false, _, _) => "open",
            (true, true, true) => "reuse",
            _ => "replace",
        }
    }
}

#[derive(Deserialize, Default)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct Observation {
    has_origin: bool,
    trusted: bool,
    credential_form: bool,
    login: bool,
    marker: bool,
    data: bool,
    expired: bool,
}

impl Observation {
    pub fn status(&self) -> &'static str {
        if !self.has_origin {
            "opening"
        } else if !self.trusted {
            "redirect"
        } else if self.credential_form {
            "human"
        } else if self.login {
            if self.expired { "timeout" } else { "waiting" }
        } else if self.marker {
            "marker"
        } else if self.data {
            "available"
        } else if self.expired {
            "timeout"
        } else {
            "waiting"
        }
    }
}

#[derive(Deserialize)]
#[serde(tag = "event", rename_all = "camelCase", deny_unknown_fields)]
pub enum Event {
    Start,
    Response {
        status: u16,
        location: bool,
        html: bool,
        length: Option<i64>,
    },
    Body {
        length: i64,
    },
}

#[derive(Debug, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Command {
    next: &'static str,
    remaining: u8,
    timeout_ms: i32,
}

impl Event {
    pub fn advance(&self, seconds: i32, budget: u8, current: bool) -> Command {
        let plan = Request::Document.plan(seconds);
        let mut remaining = budget;
        let next = if !current || remaining > plan.max_redirects {
            "stale"
        } else {
            match *self {
                Self::Start => {
                    remaining = plan.max_redirects;
                    "get"
                }
                Self::Response {
                    status,
                    location,
                    html,
                    length,
                } => {
                    let step = session::download(status, remaining, location, html, length);
                    if step == "redirect" {
                        remaining -= 1;
                    }
                    step
                }
                Self::Body { length } if (0..=session::MAX_DOCUMENT).contains(&length) => "save",
                Self::Body { .. } => "oversize",
            }
        };
        Command {
            next,
            remaining,
            timeout_ms: plan.timeout_ms,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_a_matching_live_installation_can_reuse_a_profile() {
        for mask in 0..8 {
            let b = Binding {
                open: mask & 1 != 0,
                channel: mask & 2 != 0,
                installation: mask & 4 != 0,
            };
            assert_eq!(
                b.operation(),
                if mask & 1 == 0 {
                    "open"
                } else if mask == 7 {
                    "reuse"
                } else {
                    "replace"
                }
            );
        }
    }
    #[test]
    fn session_never_confuses_a_login_form_with_a_result_table() {
        let mut o = Observation {
            data: true,
            marker: true,
            ..Default::default()
        };
        assert_eq!(o.status(), "opening");
        o.has_origin = true;
        assert_eq!(o.status(), "redirect");
        o.trusted = true;
        o.credential_form = true;
        assert_eq!(o.status(), "human");
        o.credential_form = false;
        o.login = true;
        assert_eq!(o.status(), "waiting");
        o.expired = true;
        assert_eq!(o.status(), "timeout");
        o.login = false;
        assert_eq!(o.status(), "marker");
        o.marker = false;
        assert_eq!(o.status(), "available");
    }
    #[test]
    fn redirect_budget_belongs_to_one_transfer() {
        let mut c = Event::Start.advance(0, 0, true);
        assert_eq!(
            c,
            Command {
                next: "get",
                remaining: 3,
                timeout_ms: 10000
            }
        );
        let hop = Event::Response {
            status: 307,
            location: true,
            html: false,
            length: None,
        };
        for n in (0..3).rev() {
            c = hop.advance(1, c.remaining, true);
            assert_eq!((c.next, c.remaining), ("redirect", n));
        }
        assert_eq!(hop.advance(1, c.remaining, true).next, "stop");
        assert_eq!(hop.advance(1, 4, true).next, "stale");
    }
    #[test]
    fn invalidation_blocks_the_next_get_and_final_publication() {
        let body = Event::Body {
            length: session::MAX_DOCUMENT,
        };
        for event in [
            Event::Start,
            Event::Response {
                status: 302,
                location: true,
                html: false,
                length: None,
            },
            body,
        ] {
            assert_eq!(event.advance(10, 1, false).next, "stale");
        }
        assert_eq!(Event::Body { length: 1 }.advance(1, 0, true).next, "save");
        assert_eq!(
            Event::Body {
                length: session::MAX_DOCUMENT + 1
            }
            .advance(1, 0, true)
            .next,
            "oversize"
        );
    }
}
