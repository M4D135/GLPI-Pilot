//! Public catalogue downloads never share cookies, headers or credentials with GLPI.
use super::{Local, Progress};
use std::{
    ffi::c_void,
    io::{self, Read},
    ptr::{null, null_mut},
};
use url::Url;
use windows_sys::Win32::Networking::WinHttp::*;
const NETWORK: &str = "Téléchargement interrompu. Vérifiez la connexion.";
const INVALID: &str = "Adresse de téléchargement refusée.";
struct Handle(*mut c_void);
impl Handle {
    fn new(h: *mut c_void) -> Local<Self> {
        if h.is_null() {
            Err(NETWORK)
        } else {
            Ok(Self(h))
        }
    }
    fn set(&self, key: u32, v: u32) -> Local<()> {
        // SAFETY: this synchronous call copies one DWORD.
        check(unsafe { WinHttpSetOption(self.0, key, (&raw const v).cast(), 4) })
    }
}
fn check(n: i32) -> Local<()> {
    if n == 0 { Err(NETWORK) } else { Ok(()) }
}
impl Drop for Handle {
    fn drop(&mut self) {
        // SAFETY: one owner per non-null handle.
        unsafe {
            WinHttpCloseHandle(self.0);
        }
    }
}
fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain([0]).collect()
}
struct Body {
    request: Handle,
    _connection: Handle,
    _session: Handle,
}
impl Read for Body {
    fn read(&mut self, buf: &mut [u8]) -> io::Result<usize> {
        let mut n = 0;
        let cap = buf.len().min(256 * 1024) as u32;
        // SAFETY: at least cap bytes remain writable until WinHTTP returns.
        check(unsafe { WinHttpReadData(self.request.0, buf.as_mut_ptr().cast(), cap, &mut n) })
            .map_err(io::Error::other)?;
        Ok(n as usize)
    }
}
fn host(url: &Url, first: bool, github: bool) -> Local<&str> {
    let h = url.host_str().ok_or(INVALID)?;
    let allowed = if github {
        h == "github.com"
            || (!first
                && matches!(
                    h,
                    "release-assets.githubusercontent.com" | "objects.githubusercontent.com"
                ))
    } else {
        h == "huggingface.co"
            || (!first && (h.ends_with(".hf.co") || h.ends_with(".huggingface.co")))
    };
    if url.scheme() != "https"
        || url.port().is_some()
        || !url.username().is_empty()
        || url.password().is_some()
        || url.fragment().is_some()
        || !allowed
    {
        return Err(INVALID);
    }
    Ok(h)
}
pub(super) fn open(raw: &str, progress: &Progress) -> Local<impl Read + use<>> {
    let github = raw == component_url() || super::cuda::allowed(raw);
    let mut url = Url::parse(raw).map_err(|_| INVALID)?;
    for hop in 0..6 {
        progress.check()?;
        let domain = wide(host(&url, hop == 0, github)?);
        let path = wide(&url[url::Position::BeforePath..]);
        // SAFETY: all inputs are NUL-terminated UTF-16. No asynchronous handles.
        // Keep the parents alive until the response is consumed or abandoned.
        unsafe {
            let session = Handle::new(WinHttpOpen(
                wide("GLPI-Pilot/6.4").as_ptr(),
                WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
                null(),
                null(),
                0,
            ))?;
            check(WinHttpSetTimeouts(session.0, 5000, 10000, 10000, 15000))?;
            let conn = Handle::new(WinHttpConnect(session.0, domain.as_ptr(), 443, 0))?;
            let req = Handle::new(WinHttpOpenRequest(
                conn.0,
                wide("GET").as_ptr(),
                path.as_ptr(),
                null(),
                null(),
                null(),
                WINHTTP_FLAG_SECURE | WINHTTP_FLAG_ESCAPE_DISABLE_QUERY,
            ))?;
            req.set(
                WINHTTP_OPTION_DISABLE_FEATURE,
                WINHTTP_DISABLE_AUTHENTICATION
                    | WINHTTP_DISABLE_REDIRECTS
                    | WINHTTP_DISABLE_COOKIES,
            )?;
            req.set(WINHTTP_OPTION_MAX_RESPONSE_HEADER_SIZE, 32768)?;
            check(WinHttpSendRequest(req.0, null(), 0, null(), 0, 0, 0))?;
            check(WinHttpReceiveResponse(req.0, null_mut()))?;
            let mut status = 0u32;
            let mut bytes = 4;
            check(WinHttpQueryHeaders(
                req.0,
                WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                null(),
                (&raw mut status).cast(),
                &mut bytes,
                null_mut(),
            ))?;
            if status == 200 {
                return Ok(Body {
                    request: req,
                    _connection: conn,
                    _session: session,
                });
            }
            if !matches!(status, 301 | 302 | 303 | 307 | 308) {
                return Err(NETWORK);
            }
            let mut value = vec![0u16; 16384];
            bytes = 32768;
            check(WinHttpQueryHeaders(
                req.0,
                WINHTTP_QUERY_LOCATION,
                null(),
                value.as_mut_ptr().cast(),
                &mut bytes,
                null_mut(),
            ))?;
            let dest = String::from_utf16(&value[..bytes as usize / 2]).map_err(|_| INVALID)?;
            url = url.join(&dest).map_err(|_| INVALID)?;
        }
    }
    Err(INVALID)
}
pub(super) fn component_url() -> String {
    format!(
        "https://github.com/anomalyco/opencode/releases/download/v{}/opencode-windows-x64-baseline.zip",
        glpi_pilot::models::opencode::VERSION
    )
}
#[test]
fn pinned_release_is_separate_from_model_sources() {
    let start = Url::parse(&component_url()).unwrap();
    let cdn = Url::parse("https://release-assets.githubusercontent.com/archive").unwrap();
    assert!(host(&start, true, true).is_ok());
    assert!(host(&start, true, false).is_err());
    assert!(host(&cdn, true, true).is_err());
    assert!(host(&cdn, false, true).is_ok());
    assert!(host(&cdn, false, false).is_err());
    assert!(
        host(
            &Url::parse("https://github.com.invalid/").unwrap(),
            false,
            true
        )
        .is_err()
    );
}
#[test]
fn no_credentials_downgrade_or_arbitrary_redirect() {
    for raw in [
        "https://localhost/x",
        "https://huggingface.co.invalid/x",
        "https://a.hf.co:9443/x",
        "http://huggingface.co/x",
        "https://user@huggingface.co/x",
        "https://127.0.0.1/x",
    ] {
        assert!(host(&Url::parse(raw).unwrap(), false, false).is_err())
    }
    let url = Url::parse("https://cas-bridge.xethub.hf.co/file").unwrap();
    assert!(host(&url, true, false).is_err());
    assert!(host(&url, false, false).is_ok());
}
