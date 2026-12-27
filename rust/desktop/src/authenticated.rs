//! Synchronous, one-shot authenticated GET driver. The host adapts the app's
//! existing Chromium session and owns the destination stream. No URL, cookie,
//! browser handle or raw response headers are part of the ABI.
use glpi_pilot::session::{self, Request};
use serde::Deserialize;

const BLOCK: usize = 64 * 1024;
const KNOWLEDGE_LIMIT: usize = 2 * 1024 * 1024;

#[derive(Clone, Copy, PartialEq, Eq)]
enum Kind {
    Document,
    Knowledge,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Head {
    status: u16,
    html: bool,
    location: bool,
    encoded: bool,
    length: Option<u64>,
}

#[repr(i32)]
#[derive(Debug, PartialEq, Eq)]
enum Failure {
    Transport = -1,
    Limit = -2,
    Invalid = -3,
    Authentication = -4,
    Redirect = -5,
    Denied = -6,
    Truncated = -7,
}

// GET fetches only through the paused response headers. A second GET is
// permitted only for a validated document redirect. The host must recheck
// the exact URL, installation, session generation and cancellation each time.
const GET: i32 = 1;
const READ: i32 = 2;
const WRITE: i32 = 3;

fn transfer(kind: Kind, mut call: impl FnMut(i32, &mut [u8]) -> i32) -> Result<usize, Failure> {
    let (limit, mut hops) = match kind {
        Kind::Document => (
            session::MAX_DOCUMENT as usize,
            Request::Document.plan(0).max_redirects,
        ),
        Kind::Knowledge => (KNOWLEDGE_LIMIT, 0),
    };
    let mut buffer = vec![0; BLOCK];
    let expected = loop {
        let n = call(GET, &mut buffer[..256]);
        if n < 0 {
            return Err(Failure::Transport);
        }
        let head: Head = serde_json::from_slice(
            buffer
                .get(..n as usize)
                .filter(|b| b.len() <= 256)
                .ok_or(Failure::Invalid)?,
        )
        .map_err(|_| Failure::Invalid)?;
        if head.status == 401 {
            return Err(Failure::Authentication);
        }
        if (300..400).contains(&head.status) {
            if hops == 0 || !head.location || !matches!(head.status, 301 | 302 | 303 | 307 | 308) {
                return Err(Failure::Redirect);
            }
            hops -= 1;
            continue;
        }
        if head.status != 200 {
            return Err(Failure::Denied);
        }
        if kind == Kind::Document && head.html {
            return Err(Failure::Authentication);
        }
        if kind == Kind::Knowledge && !head.html {
            return Err(Failure::Invalid);
        }
        if head.length.is_some_and(|n| n > limit as u64) {
            return Err(Failure::Limit);
        }
        break head.length.filter(|_| !head.encoded).map(|n| n as usize);
    };
    let mut written = 0;
    loop {
        // Read one extra byte at the boundary, never queue an unbounded body.
        let want = (limit - written + 1).min(BLOCK);
        let got = call(READ, &mut buffer[..want]);
        let n = usize::try_from(got).map_err(|_| Failure::Transport)?;
        if n > want || written + n > limit {
            return Err(Failure::Limit);
        }
        if n == 0 {
            return if expected.is_some_and(|len| written != len) {
                Err(Failure::Truncated)
            } else {
                Ok(written)
            };
        }
        if expected.is_some_and(|len| written + n > len) {
            return Err(Failure::Truncated);
        }
        if call(WRITE, &mut buffer[..n]) != got {
            return Err(Failure::Transport);
        }
        written += n;
    }
}

type Callback = unsafe extern "C" fn(i32, *mut u8, i32) -> i32;

/// # Safety
/// The callback must stay valid for this synchronous invocation only. It may
/// fill at most capacity bytes for GET/READ, and consume only the given bytes
/// for WRITE. It must not retain pointers or throw across the ABI.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn pilot_authenticated_v1(kind: u32, callback: Option<Callback>) -> i32 {
    let Some(callback) = callback else {
        return Failure::Invalid as i32;
    };
    let kind = match kind {
        1 => Kind::Document,
        2 => Kind::Knowledge,
        _ => return Failure::Invalid as i32,
    };
    std::panic::catch_unwind(|| {
        transfer(kind, |op, bytes| {
            // SAFETY: the live exclusive slice is at most BLOCK bytes and
            // the host callback runs synchronously under the ABI contract.
            unsafe { callback(op, bytes.as_mut_ptr(), bytes.len() as i32) }
        })
        .map_or_else(|e| e as i32, |n| n as i32)
    })
    .unwrap_or(Failure::Transport as i32)
}

#[cfg(test)]
mod tests {
    use super::*;
    fn run(
        kind: Kind,
        heads: &[&str],
        mut available: usize,
    ) -> (Result<usize, Failure>, usize, usize, usize) {
        let (mut gets, mut reads, mut saved) = (0, 0, 0);
        let result = transfer(kind, |op, buf| match op {
            GET => {
                let h = heads[gets].as_bytes();
                gets += 1;
                buf[..h.len()].copy_from_slice(h);
                h.len() as i32
            }
            READ => {
                reads += 1;
                let n = buf.len().min(available);
                available -= n;
                n as i32
            }
            WRITE => {
                saved += buf.len();
                buf.len() as i32
            }
            _ => panic!(),
        });
        (result, gets, reads, saved)
    }
    const DOC: &str = r#"{"status":200,"html":false,"location":false,"encoded":false}"#;
    const HTML: &str = r#"{"status":200,"html":true,"location":false,"encoded":false}"#;
    const HOP: &str = r#"{"status":302,"html":false,"location":true,"encoded":false}"#;

    #[test]
    fn exact_boundary_and_one_byte_too_many() {
        for (kind, head, cap) in [
            (Kind::Document, DOC, session::MAX_DOCUMENT as usize),
            (Kind::Knowledge, HTML, KNOWLEDGE_LIMIT),
        ] {
            assert_eq!(run(kind, &[head], cap), (Ok(cap), 1, cap / BLOCK + 1, cap));
            assert_eq!(
                run(kind, &[head], cap + 1),
                (Err(Failure::Limit), 1, cap / BLOCK + 1, cap)
            );
        }
    }

    #[test]
    fn redirects_never_replay_knowledge_queries() {
        assert_eq!(
            run(Kind::Knowledge, &[HOP], 1),
            (Err(Failure::Redirect), 1, 0, 0)
        );
        assert_eq!(
            run(Kind::Document, &[HOP, HOP, HOP, DOC], 4),
            (Ok(4), 4, 2, 4)
        );
        assert_eq!(
            run(Kind::Document, &[HOP; 4], 1),
            (Err(Failure::Redirect), 4, 0, 0)
        );
    }

    #[test]
    fn rejected_headers_are_never_read() {
        for (head, error) in [
            (HTML, Failure::Authentication),
            (
                r#"{"status":401,"html":false,"location":false,"encoded":false}"#,
                Failure::Authentication,
            ),
            (
                r#"{"status":206,"html":false,"location":false,"encoded":false}"#,
                Failure::Denied,
            ),
            (
                r#"{"status":200,"html":false,"location":false,"encoded":false,"length":52428801}"#,
                Failure::Limit,
            ),
            (
                r#"{"status":200,"html":false,"location":false,"encoded":false,"headers":[]}"#,
                Failure::Invalid,
            ),
        ] {
            assert_eq!(run(Kind::Document, &[head], 1), (Err(error), 1, 0, 0));
        }
        assert_eq!(
            run(Kind::Knowledge, &[DOC], 1),
            (Err(Failure::Invalid), 1, 0, 0)
        );
    }

    #[test]
    fn compares_wire_length_only_for_identity_encoding() {
        let raw = r#"{"status":200,"html":false,"location":false,"encoded":false,"length":2}"#;
        assert_eq!(run(Kind::Document, &[raw], 1).0, Err(Failure::Truncated));
        assert_eq!(
            run(Kind::Document, &[raw], 3),
            (Err(Failure::Truncated), 1, 1, 0)
        );
        assert_eq!(
            run(
                Kind::Document,
                &[&raw.replace("encoded\":false", "encoded\":true")],
                3
            )
            .0,
            Ok(3)
        );
    }

    #[test]
    fn driver_errors_stop_the_pump_immediately() {
        for failed in [GET, READ, WRITE] {
            let mut last = 0;
            let result = transfer(Kind::Document, |op, b| {
                last = op;
                if op == failed {
                    return -1;
                }
                if op == GET {
                    b[..DOC.len()].copy_from_slice(DOC.as_bytes());
                    return DOC.len() as i32;
                }
                1
            });
            assert_eq!((result, last), (Err(Failure::Transport), failed));
        }
    }
}
