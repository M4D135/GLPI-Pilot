//! Control the browser transport without copying cookies, credentials, form
//! contents or raw URLs. Every decision is pure: the FFI may size a reply twice.
use serde::{Deserialize, Serialize};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct SignIn {
    password: bool,
    challenge: bool,
    login: bool,
    authenticated: bool,
    search: bool,
    table: bool,
    native: bool,
    explicit_ready: bool,
    native_mode: bool,
    fallback: bool,
    same_path: bool,
    same_origin: bool,
    needs_tickets: bool,
    includes_search: bool,
    reentered: bool,
    stable_ms: u64,
    since_retry_ms: u64,
    retries: u32,
    refreshes: u32,
}

impl SignIn {
    pub fn next(&self) -> &'static str {
        // A visible password or MFA form always takes precedence over stale data.
        if self.challenge || self.password {
            return if self.stable_ms >= 600 {
                "human"
            } else {
                "wait"
            };
        }
        if self.login {
            let delay = if self.refreshes == 0 { 8000 } else { 20000 };
            return if self.same_origin
                && self.refreshes < 2
                && self.stable_ms >= delay
                && self.since_retry_ms >= 8000
            {
                "refresh"
            } else {
                "wait"
            };
        }
        if !self.same_origin {
            return "wait";
        }
        let ready = self.search
            || self.explicit_ready
            || self.table
                && (!self.native_mode || self.native || self.authenticated || self.fallback);
        if self.same_path && !self.needs_tickets {
            if !ready || self.stable_ms < 700 {
                return "wait";
            }
            if !self.reentered && !self.includes_search {
                return "restore";
            }
            return "ready";
        }
        if (self.authenticated || self.search || self.explicit_ready)
            && self.stable_ms >= 1000
            && self.since_retry_ms >= 1000
            && self.retries < 3
        {
            return "recover";
        }
        "wait"
    }
}

pub fn server(status: u16) -> &'static str {
    match status {
        502..=504 => "gateway",
        500.. => "server",
        401 => "login",
        403 => "denied",
        404 => "missing",
        400.. => "refused",
        _ => "answered",
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub enum Request {
    Search,
    Form,
    Document,
    Action,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub struct Transport {
    pub(crate) timeout_ms: i32,
    pub(crate) max_redirects: u8,
}

impl Request {
    pub fn plan(self, seconds: i32) -> Transport {
        let (min, max, redirects) = match self {
            Self::Search => (5, 120, 0),
            Self::Form | Self::Action => (5, 600, 0),
            // GETs use the browser's session. Inspect every hop before issuing
            // the next request, even when the response has a Location header.
            Self::Document => (10, 3600, 3),
        };
        Transport {
            timeout_ms: seconds.clamp(min, max) * 1000,
            max_redirects: redirects,
        }
    }
}

pub const MAX_DOCUMENT: i64 = 50 * 1024 * 1024;

pub fn download(
    status: u16,
    remaining: u8,
    location: bool,
    html: bool,
    length: Option<i64>,
) -> &'static str {
    match status {
        300..=399 if remaining > 0 && location => "redirect",
        300..=399 => "stop",
        200..=299 if html => "html",
        200..=299 if length.is_some_and(|size| size > MAX_DOCUMENT) => "oversize",
        200..=299 => "body",
        _ => "refused",
    }
}

// Input to the browser's request interceptor. A matching POST still requires
// consuming the single permit atomically in the owner of the actual page.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Route {
    method: String,
    navigation: bool,
    same_frame: bool,
    exact_target: bool,
    ajax: bool,
    endpoint: String,
    create: bool,
    armed: bool,
}

impl Route {
    pub fn decide(&self) -> &'static str {
        match self.method.as_str() {
            "GET" | "HEAD" | "OPTIONS" => "read",
            "POST"
                if self.armed
                    && self.same_frame
                    && self.exact_target
                    && (self.navigation || (!self.create && self.ajax)) =>
            {
                "submit"
            }
            "POST"
                if !self.navigation
                    && self.ajax
                    && matches!(
                        self.endpoint.as_str(),
                        "common.tabs.php"
                            | "dropdownValue.php"
                            | "getDropdownValue.php"
                            | "getDropdownUsers.php"
                            | "getDropdownTickets.php"
                    ) =>
            {
                "read"
            }
            _ => "deny",
        }
    }
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Write {
    confirmed: bool,
    current: bool,
    page: bool,
    destination: bool,
    value: bool,
    unchanged: bool,
    cancelled: bool,
}

impl Write {
    pub fn authorize(&self) -> bool {
        self.confirmed
            && self.current
            && self.page
            && self.destination
            && self.value
            && self.unchanged
            && !self.cancelled
    }
}

pub fn receipt(id: &str) -> bool {
    (1..=19).contains(&id.len()) && !id.starts_with('0') && id.bytes().all(|b| b.is_ascii_digit())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn portal() -> SignIn {
        SignIn {
            password: false,
            challenge: false,
            login: false,
            authenticated: true,
            search: true,
            table: true,
            native: true,
            explicit_ready: false,
            native_mode: true,
            fallback: true,
            same_path: true,
            same_origin: true,
            needs_tickets: false,
            includes_search: true,
            reentered: false,
            stable_ms: 700,
            since_retry_ms: 30000,
            retries: 0,
            refreshes: 0,
        }
    }

    #[test]
    fn human_validation_overrides_visible_data() {
        let mut p = portal();
        p.password = true;
        p.stable_ms = 599;
        assert_eq!(p.next(), "wait");
        p.stable_ms = 600;
        assert_eq!(p.next(), "human");
        p.password = false;
        p.login = true;
        p.challenge = true;
        p.stable_ms = 30000;
        assert_eq!(p.next(), "human");
        p.challenge = false;
        p.same_origin = false;
        assert_eq!(p.next(), "wait");
        p.login = false;
        assert_eq!(p.next(), "wait");
    }

    #[test]
    fn bounded_sso_and_one_filter_restoration() {
        let mut p = portal();
        p.stable_ms = 699;
        assert_eq!(p.next(), "wait");
        p.stable_ms = 700;
        p.includes_search = false;
        assert_eq!(p.next(), "restore");
        p.reentered = true;
        assert_eq!(p.next(), "ready");
        p.needs_tickets = true;
        p.stable_ms = 1000;
        assert_eq!(p.next(), "recover");
        p.retries = 3;
        assert_eq!(p.next(), "wait");
        p.login = true;
        for (refreshes, ms, step) in [
            (0, 7999, "wait"),
            (0, 8000, "refresh"),
            (1, 19999, "wait"),
            (1, 20000, "refresh"),
            (2, 45000, "wait"),
        ] {
            p.refreshes = refreshes;
            p.stable_ms = ms;
            assert_eq!(p.next(), step);
        }
    }

    #[test]
    fn download_never_treats_html_or_a_redirect_as_a_document() {
        assert_eq!(Request::Document.plan(i32::MAX).timeout_ms, 3600000);
        assert_eq!(Request::Document.plan(-5).max_redirects, 3);
        assert_eq!(Request::Search.plan(-5).timeout_ms, 5000);
        assert_eq!(download(302, 0, true, false, None), "stop");
        assert_eq!(download(301, 2, false, false, None), "stop");
        assert_eq!(download(308, 1, true, true, None), "redirect");
        assert_eq!(download(403, 2, true, false, None), "refused");
        assert_eq!(download(200, 2, false, true, None), "html");
        assert_eq!(download(200, 2, false, false, Some(MAX_DOCUMENT)), "body");
        assert_eq!(
            download(200, 2, false, false, Some(MAX_DOCUMENT + 1)),
            "oversize"
        );
    }

    #[test]
    fn authorization_requires_every_check() {
        for mask in 0u8..128 {
            let yes = |bit: u8| mask & (1u8 << bit) != 0;
            let evidence = Write {
                confirmed: yes(0),
                current: yes(1),
                page: yes(2),
                destination: yes(3),
                value: yes(4),
                unchanged: yes(5),
                cancelled: yes(6),
            };
            assert_eq!(evidence.authorize(), mask == 63);
        }
    }

    #[test]
    fn form_permission_cannot_be_used_for_another_frame_or_endpoint() {
        let mut r = Route {
            method: "POST".into(),
            navigation: true,
            same_frame: true,
            exact_target: true,
            ajax: false,
            endpoint: String::new(),
            create: true,
            armed: true,
        };
        assert_eq!(r.decide(), "submit");
        r.same_frame = false;
        assert_eq!(r.decide(), "deny");
        r.same_frame = true;
        r.exact_target = false;
        assert_eq!(r.decide(), "deny");
        r.exact_target = true;
        r.navigation = false;
        r.ajax = true;
        assert_eq!(r.decide(), "deny");
        r.create = false;
        assert_eq!(r.decide(), "submit");
        r.armed = false;
        assert_eq!(r.decide(), "deny");
        r.endpoint = "common.tabs.php".into();
        assert_eq!(r.decide(), "read");
        r.method = "DELETE".into();
        assert_eq!(r.decide(), "deny");
    }

    #[test]
    fn receipt_is_a_single_positive_decimal_id() {
        for id in [
            "0",
            "003",
            "-1",
            "12&x",
            "１２",
            "1#x",
            "12345678901234567890",
            "",
        ] {
            assert!(!receipt(id));
        }
        assert!(receipt("1234567890123456789"));
    }
}
