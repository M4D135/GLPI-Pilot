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
pub(super) fn restrict(child: &Browser) -> Result<()> {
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
    Ok(())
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
