//! Dedicated local renderer. Never attach a message receiver to the GLPI session.
use super::*;
use glpi_pilot::{bridge, web as bundle};
use std::cell::Cell;
use windows::{Win32::UI::Shell::SHCreateMemStream, core::w};
const PAGE: &str = "https://glpi-pilot.local/index.html";

#[cfg(test)]
mod atelier;
mod comfort;
pub(crate) mod popup;
mod tiles;
type Modal = std::rc::Rc<std::cell::RefCell<Option<String>>>;
pub(crate) struct Original {
    pub(crate) popups: popup::Requests,
    sequence: Cell<u64>,
    pending_audit: RefCell<std::collections::BTreeMap<String, glpi_pilot::console::Trace>>,
    modal: Modal,
    tiles: Rc<RefCell<tiles::Tiles>>,
    controller: ICoreWebView2Controller,
    web: ICoreWebView2,
    pub(crate) engine: String,
    _folder: Folder,
    inbox: mpsc::Receiver<String>,
}
impl Drop for Original {
    fn drop(&mut self) {
        unsafe {
            let _ = self.controller.Close();
        }
    }
}

// Settings rebuilds the panel after the journal page has gone away. The
// embedded 6.4 module has no public setter. Restore its private "ready" state
// only in the native renderer, using the existing authenticated bridge.
const BENCH: &str = "js/pages/relais-bench.js";
const LOCAL_ONLY: &str = "    if(questions?.localOnly){source.value='cache';source.disabled=true;texts.checked=false;texts.disabled=true;}\n";
const RESUME: &str = r#"  void call('relais.journal.status',{bench:true}).then(view=>{
    if(!signal.aborted && !questions && !running && view?.benchSet) {
      ready(view.benchSet);
    }
  }).catch(()=>{});
"#;
fn resource(uri: &str, method: &str) -> Option<(&'static [u8], &'static str)> {
    let key = uri.strip_prefix("https://glpi-pilot.local/")?;
    if method != "GET" {
        return None;
    }
    let mut body = comfort::adapt(key, bundle::asset(key)?);
    if key == BENCH {
        static MODULE: std::sync::OnceLock<Vec<u8>> = std::sync::OnceLock::new();
        let script = std::str::from_utf8(body).ok()?;
        body = MODULE.get_or_init(|| {
            let Some(pos) = script.rfind("  return panel;") else {
                return body.to_vec();
            };
            let mut adapted = script.to_owned();
            adapted.insert_str(pos, RESUME);
            if let Some(draw) = adapted.rfind("    shortProcess.disabled = !!running;") {
                adapted.insert_str(draw, LOCAL_ONLY);
            }
            adapted.into_bytes()
        });
    }
    let mime = match key.rsplit_once('.')?.1 {
        "html" => "text/html; charset=utf-8",
        "js" => "text/javascript; charset=utf-8",
        "css" => "text/css; charset=utf-8",
        "png" => "image/png",
        "svg" => "image/svg+xml",
        "woff2" => "font/woff2",
        "json" => "application/json",
        "wasm" => "application/wasm",
        _ => "application/octet-stream",
    };
    Some((body, mime))
}
// Secondary documents may load bundled presentation assets only.
fn resources(
    web: &ICoreWebView2,
    env: ICoreWebView2Environment,
    permissions: Rc<RefCell<tiles::Tiles>>,
    styles_only: bool,
) -> windows::core::Result<()> {
    let mut token = 0;
    unsafe {
        web.cast::<ICoreWebView2_22>()?
            .AddWebResourceRequestedFilterWithRequestSourceKinds(
                w!("*"),
                COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL,
                COREWEBVIEW2_WEB_RESOURCE_REQUEST_SOURCE_KINDS_ALL,
            )?;
        web.add_WebResourceRequested(&WebResourceRequestedEventHandler::create(Box::new(move|_,args|{
                if let Some(a)=args{
                    // Fail closed on every lookup failure, including malformed requests.
                    let permit=(||->windows::core::Result<bool>{
                        let req=a.Request()?;
                        let mut url=PWSTR::null();req.Uri(&mut url)?;
                        let address=CoTaskMemPWSTR::from(url).to_string();
                        if styles_only || !address.starts_with("https://tile.openstreetmap.org/"){return Ok(false)}
                        let mut method=PWSTR::null();req.Method(&mut method)?;
                        let verb=CoTaskMemPWSTR::from(method).to_string();
                        let mut kind=COREWEBVIEW2_WEB_RESOURCE_CONTEXT_ALL;
                        a.ResourceContext(&mut kind)?;
                        Ok(permissions.try_borrow().is_ok_and(|t|t.allowed(&address,&verb,kind==COREWEBVIEW2_WEB_RESOURCE_CONTEXT_IMAGE)))
                    })().unwrap_or(false);
                    if permit{return Ok(())}
                    let deny=env.CreateWebResourceResponse(None,403,w!("Denied"),w!("Cache-Control: no-store"))?;
                    a.SetResponse(&deny)?;
                    let req=a.Request()?;
                    let mut raw=PWSTR::null();
                    req.Uri(&mut raw)?;
                    let uri=CoTaskMemPWSTR::from(raw).to_string();
                    let mut raw=PWSTR::null();
                    req.Method(&mut raw)?;
                    if (!styles_only || matches!(uri.rsplit_once('.').map(|s|s.1),Some("css"|"woff2"|"png"|"svg"))) && let Some((bytes,mime))=resource(&uri,&CoTaskMemPWSTR::from(raw).to_string()){
                        let body=SHCreateMemStream(Some(bytes));
                        let headers=HSTRING::from(format!("Content-Type: {mime}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff"));
                        let response=env.CreateWebResourceResponse(body.as_ref(),200,w!("OK"),&headers)?;
                        a.SetResponse(&response)?;
                    }
                }
                Ok(())
            })),&mut token)?;
    }
    Ok(())
}
impl Original {
    #[cfg(test)]
    pub(crate) fn bench_module() -> &'static str {
        std::str::from_utf8(
            resource(&format!("https://glpi-pilot.local/{BENCH}"), "GET")
                .unwrap()
                .0,
        )
        .unwrap()
    }
    pub(crate) fn new(parent: HWND, ops: &'static [&'static str]) -> Result<Self> {
        let (folder, env, controller, web) = private_view(parent)?;
        let mut version = PWSTR::null();
        unsafe {
            env.BrowserVersionString(&mut version)?;
        }
        let engine = CoTaskMemPWSTR::from(version).to_string();
        restrict(&web)?;
        let (tx, inbox) = mpsc::sync_channel(bridge::MAX_PENDING * 2);
        let modal = Modal::default();
        let popups = popup::Requests::bind(&web, modal.clone())?;
        let tiles = Rc::new(RefCell::new(tiles::Tiles::default()));
        let permissions = tiles.clone();
        let mut token = 0;
        unsafe {
            let settings = web.Settings()?;
            settings.SetIsZoomControlEnabled(false)?;
            settings.SetIsStatusBarEnabled(false)?;
            settings.SetIsWebMessageEnabled(true)?;
            settings
                .cast::<ICoreWebView2Settings3>()?
                .SetAreBrowserAcceleratorKeysEnabled(false)?;
            resources(&web, env, permissions, false)?;
            let prompt = modal.clone();
            let nav = modal.clone();
            let entered = Cell::new(false);
            web.add_NavigationStarting(
                &NavigationStartingEventHandler::create(Box::new(move |_, args| {
                    if let Some(a) = args {
                        a.SetCancel(true)?;
                        let mut raw = PWSTR::null();
                        nav.borrow_mut().take();
                        a.Uri(&mut raw)?;
                        if CoTaskMemPWSTR::from(raw).to_string() == PAGE && !entered.replace(true) {
                            a.SetCancel(false)?
                        }
                    }
                    Ok(())
                })),
                &mut token,
            )?;
            web.add_FrameNavigationStarting(
                &NavigationStartingEventHandler::create(Box::new(|_, args| {
                    if let Some(a) = args {
                        a.SetCancel(true)?
                    }
                    Ok(())
                })),
                &mut token,
            )?;
            web.add_WebMessageReceived(&WebMessageReceivedEventHandler::create(Box::new(move|sender,args|{
                if let (Some(s),Some(a))=(sender,args){
                    let mut raw=PWSTR::null();a.Source(&mut raw)?;
                    if CoTaskMemPWSTR::from(raw).to_string()!=PAGE||source(&s)?!=PAGE{return Ok(())}
                    let mut raw=PWSTR::null();a.WebMessageAsJson(&mut raw)?;
                    let data=CoTaskMemPWSTR::from(raw).to_string();
                    // A Windows prompt runs a nested message loop. Invalidate consent
// immediately, even when the ordinary business queue is full.
let revoked=prompt.borrow().is_some() && matches!(bridge::parse_request(PAGE,&data,ops),Ok(bridge::Request::Cancel{id}) if prompt.borrow().as_ref()==Some(&id));if revoked{prompt.borrow_mut().take();return Ok(())}
if data.len()<=bridge::MAX_MESSAGE_CHARACTERS*3
                        && let Err(mpsc::TrySendError::Full(msg))=tx.try_send(data)
                        && let Ok(bridge::Request::Call{id,..})=bridge::parse_request(PAGE,&msg,ops){
                        s.PostWebMessageAsJson(&HSTRING::from(serde_json::json!({"id":id,"ok":false,"error":{"message":"Trop de demandes."}}).to_string()))?
                    }
                }
                Ok(())
            })),&mut token)?;
            controller.SetIsVisible(true)?;
            web.Navigate(&HSTRING::from(PAGE))?;
        }
        Ok(Self {
            popups,
            sequence: Cell::new(0),
            pending_audit: Default::default(),
            controller,
            web,
            engine,
            _folder: folder,
            inbox,
            modal,
            tiles,
        })
    }
    pub(crate) fn local_source(&self) -> Option<&'static str> {
        (source(&self.web).ok()? == PAGE).then_some(PAGE)
    }
    pub(crate) fn confirming(&self, id: &str, confirm: impl FnOnce() -> bool) -> bool {
        if self.modal.borrow().is_some() {
            return false;
        }
        self.popups.suspend();
        self.modal.replace(Some(id.into()));
        let confirmed = confirm();
        self.modal.take().as_deref() == Some(id) && confirmed
    }
    pub(crate) fn test_bounds(&self) -> Result<RECT> {
        let mut bounds = RECT::default();
        unsafe { self.controller.Bounds(&mut bounds)? }
        Ok(bounds)
    }
    pub(crate) fn test_scale(&self, scale: Option<f64>) -> Result<()> {
        let control = self.controller.cast::<ICoreWebView2Controller3>()?;
        unsafe {
            control.SetShouldDetectMonitorScaleChanges(scale.is_none())?;
            if let Some(scale) = scale {
                control.SetRasterizationScale(scale)?;
            }
        }
        Ok(())
    }
    pub(crate) fn resize(&self, rect: RECT) -> Result<()> {
        unsafe { self.controller.SetBounds(rect)? }
        Ok(())
    }
    pub(crate) fn receive(&self) -> Option<String> {
        self.inbox.try_recv().ok()
    }
    pub(crate) fn audit(&self, trace: glpi_pilot::console::Trace) {
        if let Ok(msg) = bridge::event("operation.log", serde_json::json!({"message":trace.line()}))
        {
            let _ = self.send(&msg);
        }
    }
    pub(crate) fn begin_audit(&self, id: &str, revision: u64, name: &'static str) {
        use glpi_pilot::console::{Origin, Trace};
        let n = self.sequence.get().saturating_add(1);
        self.sequence.set(n);
        let trace = Trace::new(revision, n, name, Origin::Gui);
        let mut pending = self.pending_audit.borrow_mut();
        if pending.len() >= bridge::MAX_PENDING {
            return;
        }
        pending.insert(id.into(), trace);
        drop(pending);
        self.audit(trace);
    }
    pub(crate) fn end_audit(&self, id: &str, status: glpi_pilot::console::Status) {
        let trace = self.pending_audit.borrow_mut().remove(id);
        if let Some(trace) = trace {
            self.audit(trace.finish(status))
        }
    }
    pub(crate) fn send(&self, msg: &str) -> Result<()> {
        if source(&self.web)? != PAGE {
            return Err("Document local indisponible.".into());
        }
        unsafe { self.web.PostWebMessageAsJson(&HSTRING::from(msg))? }
        Ok(())
    }
    pub(crate) fn parse(
        msg: &str,
        ops: &[&str],
    ) -> std::result::Result<bridge::Request, bridge::Rejection> {
        bridge::parse_request(PAGE, msg, ops)
    }
    // Test harness only. Expressions are constants, never messages from a document.
    fn inspect(
        &self,
        method: &'static str,
        params: serde_json::Value,
    ) -> Option<serde_json::Value> {
        if source(&self.web).ok()? != PAGE {
            return None;
        }
        Self::inspect_view(&self.web, method, params)
    }
    fn inspect_view(
        web: &ICoreWebView2,
        method: &'static str,
        params: serde_json::Value,
    ) -> Option<serde_json::Value> {
        let (tx, rx) = mpsc::channel();
        let web = web.clone();
        let params = HSTRING::from(params.to_string());
        CallDevToolsProtocolMethodCompletedHandler::wait_for_async_operation(
            Box::new(move |handler| unsafe {
                web.CallDevToolsProtocolMethod(&HSTRING::from(method), &params, &handler)
                    .map_err(Into::into)
            }),
            Box::new(move |result, raw| {
                result?;
                if raw.len() < 16 * 1024 * 1024 {
                    let _ = tx.send(raw);
                }
                Ok(())
            }),
        )
        .ok()?;
        serde_json::from_str(&rx.try_recv().ok()?).ok()
    }
    // A fixed input from the isolated Windows fixture. No evaluation API
    // is registered with either document or with a remote client.
    pub(crate) fn probe_tab_gesture(&self) -> Result<()> {
        if self.local_source().is_none()
            || std::env::args_os()
                .nth(1)
                .is_none_or(|s| s != "--check-tabs")
        {
            return Err("Geste indisponible.".into());
        }
        // window.open waits for its NewWindowRequested deferral. Return to the
        // normal message pump before waiting for the new document.
        unsafe {
            self.web.CallDevToolsProtocolMethod(
                w!("Runtime.evaluate"),
                w!(r#"{"expression":"window.tabFixture.open()","returnByValue":true,"userGesture":true}"#),
                &CallDevToolsProtocolMethodCompletedHandler::create(Box::new(|_,_|Ok(())))
            )?;
        }
        Ok(())
    }
    pub(crate) fn probe(&self, expr: &'static str) -> Option<serde_json::Value> {
        self.inspect(
            "Runtime.evaluate",
            serde_json::json!({"expression":expr,"returnByValue":true}),
        )?
        .pointer("/result/value")
        .cloned()
    }
    pub(crate) fn capture(&self, path: &str) -> Result<()> {
        if self.local_source().is_none() {
            return Err("Capture indisponible.".into());
        }
        Self::capture_view(&self.web, path)
    }
    fn capture_view(web: &ICoreWebView2, path: &str) -> Result<()> {
        use base64::Engine;
        let result = Self::inspect_view(
            web,
            "Page.captureScreenshot",
            serde_json::json!({"format":"png","fromSurface":true}),
        )
        .ok_or("Capture indisponible.")?;
        let data = base64::engine::general_purpose::STANDARD
            .decode(result["data"].as_str().ok_or("Capture absente.")?)?;
        if !data.starts_with(b"\x89PNG\r\n\x1a\n") {
            return Err("Capture invalide.".into());
        }
        std::io::Write::write_all(&mut std::fs::File::create_new(path)?, &data)?;
        Ok(())
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_bundle_only() {
        for name in bundle::resources() {
            let uri = format!("https://glpi-pilot.local/{name}");
            let actual = resource(&uri, "GET").unwrap().0;
            let original = bundle::asset(name).unwrap();
            if name == BENCH {
                let script = std::str::from_utf8(actual).unwrap();
                assert_eq!(script.matches(RESUME).count(), 1);
                assert_eq!(script.matches(LOCAL_ONLY).count(), 1);
                assert_eq!(
                    script
                        .replace(RESUME, "")
                        .replace(LOCAL_ONLY, "")
                        .as_bytes(),
                    original
                );
            } else {
                comfort::check_original(name, original, actual);
            }
            assert!(resource(&uri, "POST").is_none());
        }
        for uri in [
            "https://glpi-pilot.local.example.org/index.html",
            "https://glpi-pilot.local/../index.html",
            "file:///index.html",
            "https://glpi-pilot.local/%2e%2e/index.html",
        ] {
            assert!(resource(uri, "GET").is_none());
        }
    }
}
