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
#[derive(Default)]
pub(super) struct Gate {
    active: std::cell::Cell<bool>,
    once: RefCell<Option<(String, String, i64)>>,
}
impl Gate {
    fn consume(&self, address: &str, verb: &str, marker: &str, generation: i64) -> bool {
        if verb != "POST" || marker.is_empty() {
            return false;
        }
        let mut slot = self.once.borrow_mut();
        if slot.as_ref().is_some_and(|(url, tag, epoch)| {
            url == address && tag == marker && *epoch == generation
        }) {
            slot.take();
            return true;
        }
        false
    }
}
impl Browser {
    pub(crate) fn confirmed_action(
        &self,
        binding: &glpi_pilot::ticket::actions::Binding,
        destination: &str,
        build: impl FnOnce(&str) -> String,
    ) -> Option<serde_json::Value> {
        if !self.post.active.get()
            || self.post.once.borrow().is_some()
            || self.binding().as_ref() != Some(binding)
            || !allowed(&self.site.origin(), destination, "GET")
            || crate::policy::blocked()
        {
            return None;
        }
        let marker = crate::team::guid().ok()?;
        let expression = build(&marker);
        struct Reset<'a>(&'a Gate);
        impl Drop for Reset<'_> {
            fn drop(&mut self) {
                self.0.once.borrow_mut().take();
            }
        }
        let _reset = Reset(&self.post);
        self.post.once.replace(Some((
            destination.into(),
            marker,
            crate::policy::generation(),
        )));
        let reply = self.evaluate(expression);
        if self.post.once.borrow().is_some() {
            return Some(serde_json::json!("changed"));
        }
        reply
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
    assert!(!gate.consume(dest, "POST", "one", 2));
    gate.once.replace(Some((dest.into(), "one".into(), 2)));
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
        assert!(!gate.consume(url, verb, marker, epoch))
    }
    assert!(gate.consume(dest, "POST", "one", 2));
    assert!(!gate.consume(dest, "POST", "one", 2));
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
