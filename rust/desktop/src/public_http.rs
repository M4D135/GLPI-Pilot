//! The public search ABI has a fixed list of endpoints. The separate Rust-only
//! tour client reuses its cookie-free, redirect-free WinHTTP transport.
const MAX_QUERY: usize = 2700; // 300 UTF-16 units, at most 3 UTF-8 bytes per unit, escaped.

fn endpoint(provider: u32, query: &[u8]) -> Option<(&'static str, String)> {
    if query.is_empty() || query.len() > MAX_QUERY {
        return None;
    }
    let mut rest = query;
    while let Some((&c, tail)) = rest.split_first() {
        rest = match c {
            b'%' => {
                let hex = std::str::from_utf8(tail.get(..2)?).ok()?;
                if !hex.bytes().all(|n| n.is_ascii_hexdigit())
                    || u8::from_str_radix(hex, 16).ok()?.is_ascii_control()
                {
                    return None;
                }
                &tail[2..]
            }
            b'-' | b'.' | b'_' | b'~' | b'a'..=b'z' | b'A'..=b'Z' | b'0'..=b'9' => tail,
            _ => return None,
        };
    }
    let q = std::str::from_utf8(query).ok()?;
    match provider {
        1 => Some((
            "learn.microsoft.com",
            format!("/api/search?search={q}&locale=fr-fr"),
        )),
        2 => Some((
            "fr.wikipedia.org",
            format!(
                "/w/api.php?action=query&list=search&format=json&srnamespace=0&srlimit=4&srprop=snippet&srsearch={q}"
            ),
        )),
        _ => None,
    }
}

#[cfg(windows)]
pub use native::{fetch_public, fetch_terrain};
#[cfg(windows)]
mod native {
    use super::*;
    use std::{
        ffi::c_void,
        ptr::{null, null_mut},
        time::{Duration, Instant},
    };
    use windows_sys::Win32::Networking::WinHttp::*;
    const LIMIT: usize = 512 * 1024;
    struct Handle(*mut c_void);
    impl Drop for Handle {
        fn drop(&mut self) {
            // SAFETY: each successful open is owned by one Handle.
            unsafe {
                WinHttpCloseHandle(self.0);
            }
        }
    }
    impl Handle {
        fn new(raw: *mut c_void) -> Option<Self> {
            if raw.is_null() { None } else { Some(Self(raw)) }
        }
        fn set(&self, key: u32, value: u32) -> Option<()> {
            // SAFETY: these options copy one DWORD during this synchronous call.
            (unsafe { WinHttpSetOption(self.0, key, (&raw const value).cast(), 4) } != 0)
                .then_some(())
        }
    }
    fn wide(s: &str) -> Vec<u16> {
        s.encode_utf16().chain([0]).collect()
    }

    // Child handles must be dropped before their parents.
    struct Request {
        request: Handle,
        _connection: Handle,
        _session: Handle,
    }
    impl Request {
        fn prepare(provider: u32, query: &[u8]) -> Option<Self> {
            let (host, path) = endpoint(provider, query)?;
            Self::connect(
                host,
                443,
                true,
                &path,
                "GLPI-Pilot/1.0 (https://github.com/M4D135/GLPI-Pilot)",
            )
        }
        fn connect(host: &str, port: u16, secure: bool, path: &str, agent: &str) -> Option<Self> {
            let agent = wide(agent);
            let flags = if secure { WINHTTP_FLAG_SECURE } else { 0 };
            // SAFETY: null-terminated inputs live through the synchronous calls.
            // Session and connection are retained for the entire request.
            unsafe {
                let session = Handle::new(WinHttpOpen(
                    agent.as_ptr(),
                    WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
                    null(),
                    null(),
                    0,
                ))?;
                if WinHttpSetTimeouts(session.0, 5000, 5000, 5000, 5000) == 0 {
                    return None;
                }
                let connection =
                    Handle::new(WinHttpConnect(session.0, wide(host).as_ptr(), port, 0))?;
                let request = Handle::new(WinHttpOpenRequest(
                    connection.0,
                    wide("GET").as_ptr(),
                    wide(path).as_ptr(),
                    null(),
                    null(),
                    null(),
                    flags | WINHTTP_FLAG_ESCAPE_DISABLE_QUERY,
                ))?;
                request.set(
                    WINHTTP_OPTION_DISABLE_FEATURE,
                    WINHTTP_DISABLE_AUTHENTICATION
                        | WINHTTP_DISABLE_REDIRECTS
                        | WINHTTP_DISABLE_COOKIES,
                )?;
                request.set(WINHTTP_OPTION_MAX_RESPONSE_HEADER_SIZE, 32768)?;
                Some(Self {
                    request,
                    _connection: connection,
                    _session: session,
                })
            }
        }

        fn read(self, output: &mut [u8], start: Instant) -> Option<usize> {
            self.receive(output, start, LIMIT, 10)
        }
        fn receive(
            self,
            output: &mut [u8],
            start: Instant,
            limit: usize,
            seconds: u64,
        ) -> Option<usize> {
            let h = self.request.0;
            let headers = wide("Accept: application/json\r\n");
            let mut status = 0u32;
            let mut bytes = 4;
            let mut mime = [0u16; 128];
            // SAFETY: synchronous request, all buffer sizes are in bytes and
            // match the writable storage supplied to WinHTTP.
            unsafe {
                if WinHttpSendRequest(
                    h,
                    headers.as_ptr(),
                    (headers.len() - 1) as u32,
                    null(),
                    0,
                    0,
                    0,
                ) == 0
                    || WinHttpReceiveResponse(h, null_mut()) == 0
                    || WinHttpQueryHeaders(
                        h,
                        WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
                        null(),
                        (&raw mut status).cast(),
                        &mut bytes,
                        null_mut(),
                    ) == 0
                    || status != 200
                {
                    return None;
                }
                bytes = size_of_val(&mime) as u32;
                if WinHttpQueryHeaders(
                    h,
                    WINHTTP_QUERY_CONTENT_TYPE,
                    null(),
                    mime.as_mut_ptr().cast(),
                    &mut bytes,
                    null_mut(),
                ) == 0
                {
                    return None;
                }
            }
            let content_type = String::from_utf16(mime.get(..bytes as usize / 2)?).ok()?;
            if !content_type
                .split(';')
                .next()?
                .trim()
                .eq_ignore_ascii_case("application/json")
            {
                return None;
            }
            let mut total = 0;
            while total <= limit && start.elapsed() < Duration::from_secs(seconds) {
                let chunk = output.get_mut(total..)?;
                let cap = chunk.len().min(16384);
                if cap == 0 {
                    return None;
                }
                let mut n = 0;
                // SAFETY: the slice has at least cap bytes until the call completes.
                if unsafe { WinHttpReadData(h, chunk.as_mut_ptr().cast(), cap as u32, &mut n) } == 0
                {
                    return None;
                }
                if n == 0 {
                    return Some(total);
                }
                total += n as usize;
            }
            None
        }
    }

    /// Called only by the native tour planner after per-operation consent.
    /// No browser context, credentials, cookies, redirect, body or caller headers.
    pub fn fetch_terrain(host: &str, port: u16, secure: bool, path: &str) -> Option<Vec<u8>> {
        if host.is_empty() || host.len()>255 || port==0 ||
            !host.bytes().all(|c|c.is_ascii_alphanumeric()||b".-:[]".contains(&c)) ||
            !path.starts_with('/') || path.starts_with("//") || path.len()>16_384 ||
            !path.bytes().all(|c| c.is_ascii_graphic() && !b"\\#@".contains(&c)) ||
            !(path.ends_with("?overview=false&steps=false&alternatives=false") && path.contains("/route/v1/")
                || path.contains("?latitude=") && path.ends_with("&daily=weather_code,temperature_2m_min,temperature_2m_max,precipitation_probability_max")) {
            return None;
        }
        const MAX: usize = 2 * 1024 * 1024;
        let start = Instant::now();
        let mut bytes = vec![0; MAX + 1];
        let count = Request::connect(host, port, secure, path, "GLPI-Pilot-Terrain/1.0")?
            .receive(&mut bytes, start, MAX, 30)?;
        bytes.truncate(count);
        Some(bytes)
    }
    /// Typed entry point for the standalone client. No free-form endpoint.
    pub fn fetch_public(
        provider: u32,
        question: &glpi_pilot::copies::public::Question,
    ) -> Option<Vec<u8>> {
        let start = Instant::now();
        let mut bytes = vec![0; LIMIT + 1];
        let count = Request::prepare(provider, question.encoded())?.read(&mut bytes, start)?;
        bytes.truncate(count);
        Some(bytes)
    }

    /// One call sends at most one GET. The extra byte detects oversize bodies.
    /// # Safety
    /// Caller supplies disjoint, live input and writable output buffers of the
    /// stated sizes, exclusively for this call. Zero denotes any failure.
    #[unsafe(no_mangle)]
    pub unsafe extern "C" fn pilot_public_get_v1(
        provider: u32,
        input: *const u8,
        len: usize,
        output: *mut u8,
        cap: usize,
    ) -> usize {
        if input.is_null() || output.is_null() || len == 0 || len > MAX_QUERY || cap != LIMIT + 1 {
            return 0;
        }
        std::panic::catch_unwind(|| {
            let start = Instant::now();
            // SAFETY: non-null bounded buffers per caller contract above.
            let (query, out) = unsafe {
                (
                    std::slice::from_raw_parts(input, len),
                    std::slice::from_raw_parts_mut(output, cap),
                )
            };
            Request::prepare(provider, query)?.read(out, start)
        })
        .ok()
        .flatten()
        .unwrap_or(0)
    }

    #[test]
    fn winhttp_configures_both_providers_without_sending() {
        for provider in [1, 2] {
            assert!(Request::prepare(provider, b"Windows%2011").is_some());
        }
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_a_single_encoded_parameter_reaches_the_fixed_endpoints() {
        for invalid in [
            "",
            "a&host=b",
            "a=b",
            "a?b",
            "a#b",
            "/",
            "https://example.invalid",
            "q%0D%0A",
            "%7f",
            "%00",
            "bad%",
            "%+1",
            "%zz",
        ] {
            assert!(endpoint(1, invalid.as_bytes()).is_none());
        }
        assert!(endpoint(3, b"Windows").is_none());
        assert!(endpoint(1, &[b'x'; MAX_QUERY + 1]).is_none());
        assert_eq!(
            endpoint(1, b"a%20b").unwrap(),
            (
                "learn.microsoft.com",
                "/api/search?search=a%20b&locale=fr-fr".into()
            )
        );
        let (host, path) = endpoint(2, b"r%C3%A9seau").unwrap();
        assert_eq!(host, "fr.wikipedia.org");
        assert!(path.ends_with("&srsearch=r%C3%A9seau"));
    }
}
