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
fn request(
    url: &Url,
    host: &str,
    agent: &str,
    offset: Option<u64>,
    guard: impl Fn() -> Local<()>,
) -> Local<(u32, Body)> {
    let domain = wide(host);
    let port = url
        .port_or_known_default()
        .filter(|v| *v != 0)
        .ok_or(INVALID)?;
    let secure = if url.scheme() == "https" {
        WINHTTP_FLAG_SECURE
    } else {
        0
    };
    let path = wide(&url[url::Position::BeforePath..]);
    // SAFETY: all inputs are NUL-terminated UTF-16. No asynchronous handles.
    // Keep the parents alive until the response is consumed or abandoned.
    unsafe {
        let session = Handle::new(WinHttpOpen(
            wide(agent).as_ptr(),
            WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
            null(),
            null(),
            0,
        ))?;
        check(WinHttpSetTimeouts(session.0, 5000, 10000, 10000, 15000))?;
        let conn = Handle::new(WinHttpConnect(session.0, domain.as_ptr(), port, 0))?;
        let req = Handle::new(WinHttpOpenRequest(
            conn.0,
            wide("GET").as_ptr(),
            path.as_ptr(),
            null(),
            null(),
            null(),
            secure | WINHTTP_FLAG_ESCAPE_DISABLE_QUERY,
        ))?;
        req.set(
            WINHTTP_OPTION_DISABLE_FEATURE,
            WINHTTP_DISABLE_AUTHENTICATION | WINHTTP_DISABLE_REDIRECTS | WINHTTP_DISABLE_COOKIES,
        )?;
        req.set(WINHTTP_OPTION_MAX_RESPONSE_HEADER_SIZE, 32768)?;
        guard()?;
        let headers = offset.map(|start| {
            if start == 0 {
                wide("Accept-Encoding: identity\r\n")
            } else {
                wide(&format!(
                    "Accept-Encoding: identity\r\nRange: bytes={start}-\r\n"
                ))
            }
        });
        let (p, n) = headers
            .as_ref()
            .map_or((null(), 0), |s| (s.as_ptr(), (s.len() - 1) as u32));
        check(WinHttpSendRequest(req.0, p, n, null(), 0, 0, 0))?;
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
        Ok((
            status,
            Body {
                request: req,
                _connection: conn,
                _session: session,
            },
        ))
    }
}
pub(super) fn open(raw: &str, progress: &Progress) -> Local<impl Read + use<>> {
    open_from(raw, progress, None).map(|(body, _)| body)
}

pub(super) fn component(offset: u64, progress: &Progress) -> Local<(impl Read + use<>, bool)> {
    use glpi_pilot::models::opencode::BYTES;
    if offset >= BYTES as u64 {
        return Err(INVALID);
    }
    open_from(&component_url(),progress,Some(offset)).map_err(|e|if e==NETWORK {
        "Le dépôt du composant est injoignable. Vérifiez la connexion, puis relancez le téléchargement : il reprendra où il s’est arrêté."
    }else{e})
}

fn field(req: &Handle, key: u32) -> Local<Option<String>> {
    let mut buffer = [0u16; 128];
    let mut size = std::mem::size_of_val(&buffer) as u32;
    // SAFETY: the live request is queried synchronously into a fixed UTF-16
    // buffer. Header names are built-in numeric constants.
    let ok = unsafe {
        WinHttpQueryHeaders(
            req.0,
            key,
            null(),
            buffer.as_mut_ptr().cast(),
            &mut size,
            null_mut(),
        )
    };
    if ok == 0 {
        // SAFETY: no intervening system call after the failed query.
        if unsafe { windows_sys::Win32::Foundation::GetLastError() }
            == ERROR_WINHTTP_HEADER_NOT_FOUND
        {
            return Ok(None);
        }
        return Err(NETWORK);
    }
    let raw = buffer.get(..size as usize / 2).ok_or(NETWORK)?;
    String::from_utf16(raw).map(Some).map_err(|_| NETWORK)
}

// The release is served in a single segment. Only the exact remaining
// range can be appended. A full HTTP 200 response restarts from zero.
fn segment(
    status: u32,
    offset: u64,
    content_range: Option<&str>,
    length: Option<&str>,
) -> Local<bool> {
    let total = glpi_pilot::models::opencode::BYTES as u64;
    let resume = match status {
        206 if offset < total
            && content_range == Some(format!("bytes {offset}-{}/{total}", total - 1).as_str()) =>
        {
            true
        }
        206 => return Err("La plage reçue ne correspond pas à celle demandée."),
        200 if content_range.is_none() => false,
        _ => return Err("Réponse de téléchargement inattendue."),
    };
    let expected = if resume { total - offset } else { total };
    if length.is_some_and(|s| s.parse::<u64>() != Ok(expected)) {
        return Err("La taille annoncée diffère de celle publiée pour ce modèle.");
    }
    Ok(resume)
}

fn open_from(raw: &str, progress: &Progress, offset: Option<u64>) -> Local<(Body, bool)> {
    let github = raw == component_url() || super::cuda::allowed(raw);
    let mut url = Url::parse(raw).map_err(|_| INVALID)?;
    for hop in 0..6 {
        progress.check()?;
        let domain = host(&url, hop == 0, github)?;
        let (status, body) = request(&url, domain, "GLPI-Pilot/6.4", offset, || progress.check())?;
        if let Some(start) = offset
            && matches!(status, 200 | 206)
        {
            let append = segment(
                status,
                start,
                field(&body.request, WINHTTP_QUERY_CONTENT_RANGE)?.as_deref(),
                field(&body.request, WINHTTP_QUERY_CONTENT_LENGTH)?.as_deref(),
            )?;
            return Ok((body, append));
        }
        if status == 200 {
            return Ok((body, false));
        }
        let req = &body.request;
        let mut bytes;
        // SAFETY: only the location header of this open handle is copied.
        unsafe {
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
fn harnessdesk_validates_range_before_overwriting_or_appending_a_partial() {
    let n = glpi_pilot::models::opencode::BYTES;
    let field = format!("bytes 42-{}/{n}", n - 1);
    let remaining = (n - 42).to_string();
    assert_eq!(segment(206, 42, Some(&field), Some(&remaining)), Ok(true));
    assert_eq!(segment(200, 42, None, Some(&n.to_string())), Ok(false));
    assert!(segment(200, 42, None, Some(&remaining)).is_err());
    assert!(segment(206, 41, Some(&field), None).is_err());
    assert!(segment(206, 42, None, None).is_err());
    assert!(segment(206, 42, Some(&field), Some("42")).is_err());
    assert!(segment(206, 42, Some("bytes 42-45/*"), Some("4")).is_err());
    assert!(segment(200, 42, Some(&field), None).is_err());
    assert!(segment(416, 42, None, None).is_err());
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

/// A tour provider is nominated separately by the operator. It never uses the
/// catalogue's redirect loop or any settings from the browser profile.
pub(in crate::ui::original) fn terrain(
    url: &Url,
    maximum: usize,
    check_live: impl Fn() -> Local<()>,
) -> Local<Vec<u8>> {
    if !matches!(url.scheme(), "http" | "https")
        || !url.username().is_empty()
        || url.password().is_some()
        || url.fragment().is_some()
        || maximum == 0
        || maximum > 2 * 1024 * 1024
    {
        return Err(INVALID);
    }
    let started = std::time::Instant::now();
    let budget = || {
        check_live()?;
        if started.elapsed() >= std::time::Duration::from_secs(30) {
            return Err(NETWORK);
        }
        Ok(())
    };
    budget()?;
    let domain = url.host_str().ok_or(INVALID)?;
    let (status, mut body) = request(url, domain, "GLPI-Pilot-Terrain/1.0", None, budget)?;
    if (300..400).contains(&status) {
        return Err(
            "Le fournisseur redirige vers une autre adresse ; vérifiez son adresse sans transmettre automatiquement les coordonnées.",
        );
    }
    if !(200..300).contains(&status) {
        return Err("Le fournisseur terrain a refusé la demande.");
    }
    let (mut length, mut size) = (0u32, 4);
    // SAFETY: this synchronous header lookup can fill one u32 only.
    if unsafe {
        WinHttpQueryHeaders(
            body.request.0,
            WINHTTP_QUERY_CONTENT_LENGTH | WINHTTP_QUERY_FLAG_NUMBER,
            null(),
            (&raw mut length).cast(),
            &mut size,
            null_mut(),
        )
    } != 0
        && length as usize > maximum
    {
        return Err("La réponse du fournisseur terrain est trop volumineuse.");
    }
    limited(&mut body, maximum, budget)
}
fn limited(
    input: &mut impl Read,
    maximum: usize,
    check_live: impl Fn() -> Local<()>,
) -> Local<Vec<u8>> {
    let mut buffer = [0; 16384];
    let mut data = Vec::new();
    loop {
        check_live()?;
        let n = input.read(&mut buffer).map_err(|_| NETWORK)?;
        if n == 0 {
            break;
        }
        if n > maximum - data.len() {
            return Err("La réponse terrain dépasse 2 Mio.");
        }
        data.extend_from_slice(&buffer[..n]);
    }
    check_live()?;
    Ok(data)
}
#[test]
fn tour_reads_stop_on_revocation_and_limit_without_a_connection() {
    let mut data = &[0u8; 16385][..];
    assert!(limited(&mut data, 16384, || Ok(())).is_err());
    let mut data = &b"ok"[..];
    assert_eq!(
        limited(&mut data, 2, || Err("contexte modifié")),
        Err("contexte modifié")
    );
    assert_eq!(data, b"ok");
    assert_eq!(limited(&mut data, 2, || Ok(())).unwrap(), b"ok");
}
