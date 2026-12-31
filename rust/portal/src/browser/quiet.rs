//! Resources embedded in a ticket must never contact a third party. This
//! applies only to the extra read controller, never to the login window.
use super::*;
use windows::core::w;

fn allowed(origin: &str, address: &str, verb: &str) -> bool {
    if !matches!(verb, "GET" | "HEAD")
        || address.contains('\\')
        || address.chars().any(char::is_control)
    {
        return false;
    }
    url::Url::parse(address).is_ok_and(|url| {
        url.scheme() == "https"
            && url.username().is_empty()
            && url.password().is_none()
            && url.origin().ascii_serialization() == origin
    })
}
// An inert child is always read-only. Only a native one-shot confirmation
// can arm its own controller, for a single POST to the exact inspected URL.
struct Permit {
    destination: String,
    marker: String,
    generation: i64,
    role: Role,
    expires: std::time::SystemTime,
    deadline: std::time::Instant,
}
#[derive(Default)]
pub(super) struct Gate {
    active: std::cell::Cell<bool>,
    busy: std::cell::Cell<bool>,
    once: RefCell<Option<Permit>>,
}
impl Gate {
    fn consume(
        &self,
        address: &str,
        verb: &str,
        marker: &str,
        generation: i64,
        role: Role,
    ) -> bool {
        if verb != "POST" || marker.is_empty() || role == Role::User {
            return false;
        }
        let mut slot = self.once.borrow_mut();
        if slot.as_ref().is_some_and(|p| {
            p.destination == address
                && p.marker == marker
                && p.generation == generation
                && p.role == role
                && std::time::SystemTime::now() < p.expires
                && std::time::Instant::now() < p.deadline
        }) {
            slot.take();
            return true;
        }
        false
    }
}
// Only the native interceptor knows whether a mutation was allowed. Neither a
// script exception nor a late negative response can establish "not sent".
fn outcome(consumed: bool, reply: Option<&str>) -> &'static str {
    if consumed {
        return if reply == Some("verified") {
            "verified"
        } else {
            "unknown"
        };
    }
    match reply {
        Some("history") => "history",
        Some("actors") => "actors",
        Some("scope") => "scope",
        Some("visibility") => "visibility",
        Some("unreadable") => "unreadable",
        Some("target") => "target",
        _ => "changed",
    }
}
impl Browser {
    pub(crate) fn confirmed_action(
        &self,
        binding: &glpi_pilot::ticket::actions::Binding,
        destination: &str,
        expires: std::time::SystemTime,
        deadline: std::time::Instant,
        build: impl FnOnce(&str) -> String,
    ) -> &'static str {
        if !self.post.active.get()
            || self.post.busy.get()
            || self.post.once.borrow().is_some()
            || self.binding().as_ref() != Some(binding)
            || binding.role == Role::User
            || !allowed(&self.site.origin(), destination, "GET")
            || crate::policy::blocked()
            || std::time::SystemTime::now() >= expires
            || std::time::Instant::now() >= deadline
        {
            return "changed";
        }
        let Ok(marker) = crate::team::guid() else {
            return "changed";
        };
        let expression = build(&marker);
        struct Reset<'a>(&'a Gate);
        impl Drop for Reset<'_> {
            fn drop(&mut self) {
                self.0.once.borrow_mut().take();
                self.0.busy.set(false);
            }
        }
        self.post.busy.set(true);
        let _reset = Reset(&self.post);
        self.post.once.replace(Some(Permit {
            destination: destination.into(),
            marker,
            generation: crate::policy::generation(),
            role: binding.role,
            expires,
            deadline,
        }));
        let reply = self.evaluate(expression);
        let consumed = self.post.once.borrow().is_none();
        outcome(consumed, reply.as_ref().and_then(serde_json::Value::as_str))
    }
}
pub(super) fn restrict(child: &Browser) -> Result<()> {
    let gate = child.post.clone();
    let env = child.env.clone();
    let origin = child.site.origin();
    let web = &child.web;
    let mut token = 0;
    // The filter belongs to the child WebView's STA and dies with it.
    unsafe {
        web.cast::<ICoreWebView2_22>()?
            .AddWebResourceRequestedFilterWithRequestSourceKinds(
                w!("*"),
                COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL,
                COREWEBVIEW2_WEB_RESOURCE_REQUEST_SOURCE_KINDS_ALL,
            )?;
        web.add_WebResourceRequested(
            &WebResourceRequestedEventHandler::create(Box::new(move |_, args| {
                if let Some(a) = args {
                    let permit = (|| -> windows::core::Result<bool> {
                        let req = a.Request()?;
                        let mut raw = PWSTR::null();
                        req.Uri(&mut raw)?;
                        let uri = CoTaskMemPWSTR::from(raw).to_string();
                        let mut method = PWSTR::null();
                        req.Method(&mut method)?;
                        let verb = CoTaskMemPWSTR::from(method).to_string();
                        if verb == "POST"
                            && !crate::policy::blocked()
                            && gate.once.borrow().is_some()
                        {
                            let headers = req.Headers()?;
                            let name = w!("X-Pilot-Once");
                            let mut tag = PWSTR::null();
                            headers.GetHeader(name, &mut tag)?;
                            let marker = CoTaskMemPWSTR::from(tag).to_string();
                            headers.RemoveHeader(name)?;
                            return Ok(gate.consume(
                                &uri,
                                &verb,
                                &marker,
                                crate::policy::generation(),
                                crate::policy::profile().active(),
                            ));
                        }
                        Ok(allowed(&origin, &uri, &verb))
                    })()
                    .unwrap_or(false);
                    if !permit {
                        let deny = env.CreateWebResourceResponse(
                            None,
                            403,
                            w!("Denied"),
                            w!("Cache-Control: no-store"),
                        )?;
                        a.SetResponse(&deny)?;
                    }
                }
                Ok(())
            })),
            &mut token,
        )?;
    }
    child.post.active.set(true);
    Ok(())
}

#[test]
fn confirmation_is_bound_to_a_single_child_destination_and_generation() {
    let gate = Gate::default();
    let dest = "https://glpi.invalid/front/ticket.form.php";
    assert!(!gate.consume(dest, "POST", "one", 2, Role::Tech));
    let permit = || Permit {
        destination: dest.into(),
        marker: "one".into(),
        generation: 2,
        role: Role::Tech,
        expires: std::time::SystemTime::now() + std::time::Duration::from_secs(60),
        deadline: std::time::Instant::now() + std::time::Duration::from_secs(60),
    };
    gate.once.replace(Some(Permit {
        expires: std::time::UNIX_EPOCH,
        ..permit()
    }));
    assert!(!gate.consume(dest, "POST", "one", 2, Role::Tech));
    gate.once.replace(Some(Permit {
        deadline: std::time::Instant::now(),
        ..permit()
    }));
    assert!(!gate.consume(dest, "POST", "one", 2, Role::Tech));
    gate.once.replace(Some(permit()));
    for role in [Role::Admin, Role::User] {
        assert!(!gate.consume(dest, "POST", "one", 2, role));
    }
    for (url, verb, marker, epoch) in [
        (dest, "GET", "one", 2),
        (dest, "POST", "one", 3),
        (dest, "POST", "other", 2),
        ("https://glpi.invalid/front/other.php", "POST", "one", 2),
        (
            "https://else.invalid/front/ticket.form.php",
            "POST",
            "one",
            2,
        ),
    ] {
        assert!(!gate.consume(url, verb, marker, epoch, Role::Tech))
    }
    assert!(gate.consume(dest, "POST", "one", 2, Role::Tech));
    assert!(!gate.consume(dest, "POST", "one", 2, Role::Tech));
}

#[test]
fn receipt_recovery_never_relabels_a_possible_write_as_cancelled() {
    for reply in [
        None,
        Some("history"),
        Some("changed"),
        Some("unknown"),
        Some("unrecognized"),
    ] {
        assert_eq!(outcome(true, reply), "unknown");
    }
    assert_eq!(outcome(true, Some("verified")), "verified");
    assert_eq!(outcome(false, Some("verified")), "changed");
    assert_eq!(outcome(false, Some("actors")), "actors");
}
#[test]
fn ticket_resources_are_private_and_read_only() {
    let origin = "https://glpi.invalid";
    assert!(allowed(
        origin,
        "https://glpi.invalid:443/front/ticket.form.php?id=75",
        "GET"
    ));
    assert!(allowed(origin, "https://glpi.invalid/css/site.css", "HEAD"));
    for address in [
        "https://glpi.invalid.attacker.invalid/a",
        "https://glpi.invalid@else.invalid/a",
        "https://other.invalid@glpi.invalid/a",
        "http://glpi.invalid/a",
        "https://glpi.invalid:8443/a",
        "https://glpi.invalid\\@else.invalid/a",
        "file:///ticket",
        "data:text/plain,x",
        "",
    ] {
        assert!(!allowed(origin, address, "GET"));
    }
    for method in ["POST", "PUT", "DELETE", "PATCH", ""] {
        assert!(!allowed(
            origin,
            "https://glpi.invalid/front/ticket.form.php",
            method
        ));
    }
}
