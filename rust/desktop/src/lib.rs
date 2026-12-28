//! The JSON dispatcher is pure. The two network transports are one-shot calls.
//! Authenticated requests use the browser’s own network context.
#![deny(unsafe_op_in_unsafe_fn)]
mod authenticated;
#[cfg(any(test, windows))]
mod public_http;
use glpi_pilot::{
    bridge, browser,
    collection::pagination::{NativeTicketPageLimitEvidence, may_compare},
    connector::{self, Criterion, SearchMode},
    day, decoding, observations,
    permissions::{self, Profile, Role},
    reading, session, ticket, web,
};
#[cfg(windows)]
pub use public_http::{fetch_public, fetch_terrain};
use serde::Deserialize;
use serde_json::{Value, json};
use std::collections::BTreeMap;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
enum PageCheck {
    Same,
    Scope,
    Refusal,
    Growth,
}

#[derive(Deserialize)]
#[serde(
    tag = "kind",
    rename_all = "camelCase",
    rename_all_fields = "camelCase",
    deny_unknown_fields
)]
enum Call<'a> {
    Profile {
        ceiling: &'a str,
        initial: &'a str,
        can_configure: bool,
        preferred: Option<String>,
    },
    CanSelect {
        ceiling: &'a str,
        target: String,
        configure: bool,
        can_configure: bool,
        locked: bool,
        simulation: bool,
    },
    UserOperation {
        name: String,
    },
    Publish {
        role: &'a str,
        event: String,
    },
    Number {
        text: String,
    },
    Route {
        question: String,
        held: String,
        summary: bool,
    },
    Locate {
        number: String,
        cells: Vec<Option<String>>,
        simulated: Vec<Option<String>>,
        hint: i32,
    },
    Index {
        cells: Vec<Option<String>>,
    },
    Search {
        query: String,
        rows: Vec<Vec<Option<String>>>,
    },
    Day {
        scope: u8,
        now: i64,
        rows: Vec<day::DayFacts>,
    },
    Briefing {
        comparable: bool,
        now: i64,
        rows: Vec<day::BriefFacts>,
    },
    BrowserBinding {
        facts: browser::Binding,
    },
    BrowserStatus {
        facts: browser::Observation,
    },
    DocumentTransfer {
        state: browser::Event,
        seconds: i32,
        remaining: u8,
        current: bool,
    },
    GlpiSignIn {
        facts: session::SignIn,
    },
    GlpiPlan {
        request: session::Request,
        seconds: i32,
    },
    GlpiServer {
        status: u16,
    },
    GlpiDownload {
        status: u16,
        remaining: u8,
        location: bool,
        html: bool,
        length: Option<i64>,
    },
    GlpiRoute {
        facts: session::Route,
    },
    GlpiWrite {
        facts: session::Write,
    },
    GlpiReceipt {
        id: String,
    },
    GlpiList {
        facts: reading::Page,
    },
    GlpiWindow {
        facts: reading::Window,
    },
    GlpiLink {
        link: observations::Link,
    },
    GlpiDeadline {
        task: observations::Task,
    },
    GlpiAttachmentExtension {
        suffix: String,
    },
    GlpiFields {
        fields: Vec<Vec<decoding::Control>>,
    },
    GlpiTimeline {
        frames: Vec<decoding::Frame>,
    },
    GlpiDescription {
        timeline: bool,
        width: usize,
        withheld: bool,
    },
    GlpiSection {
        facts: reading::Section,
    },
    GlpiObjections {
        events: Vec<reading::Event>,
    },
    GlpiExcerpts {
        events: Vec<reading::Rank>,
    },
    GlpiPanel {
        facts: reading::Panel,
    },
    GlpiSearch {
        mode: SearchMode,
        start: u32,
        criteria: Vec<Criterion>,
    },
    GlpiReadId {
        text: String,
    },
    GlpiReady {
        ready: bool,
        document_ready: bool,
        pending: bool,
        response_observed: bool,
    },
    GlpiPage {
        mode: PageCheck,
        before: NativeTicketPageLimitEvidence,
        after: NativeTicketPageLimitEvidence,
        inventory_total: Option<i32>,
        requested_limit: i32,
    },
    SourceProfile {
        ids: Vec<String>,
        id: String,
        create: bool,
    },
    Bridge {
        source: String,
        operations: Vec<String>,
        message: String,
    },
}

fn assigned(ceiling: &str, initial: &str, can_configure: bool, preferred: Option<&str>) -> Profile {
    let assignment = Role::parse(ceiling)
        .zip(Role::parse(initial))
        .map(|(ceiling, initial)| (ceiling, initial, can_configure));
    Profile::from_assignment(assignment, preferred)
}

fn dispatch(input: &[u8]) -> Option<Value> {
    let call: Call = serde_json::from_slice(input).ok()?;
    Some(match call {
        Call::Profile {
            ceiling,
            initial,
            can_configure,
            preferred,
        } => json!(assigned(
            ceiling,
            initial,
            can_configure,
            preferred.as_deref()
        )),
        Call::CanSelect {
            ceiling,
            target,
            configure,
            can_configure,
            locked,
            simulation,
        } => {
            // These flags originate in the Windows host, never in the web request.
            let session = permissions::Session {
                profile: assigned(ceiling, ceiling, can_configure, None),
                source: permissions::Source::Unknown,
                portal: None,
                locked,
                test_mode: simulation,
                historical: false,
                unsaved_site_changes: false,
            };
            let op = if configure {
                "profile.configure"
            } else {
                "profile.select"
            };
            json!(session.check_profile_change(&[op], op, &target).is_ok())
        }
        Call::UserOperation { name } => json!(permissions::user_operation(&name)),
        Call::Publish { role, event } => json!(Role::parse(role)?.can_publish(&event)),
        Call::Number { text } => json!(ticket::parse(&text).unwrap_or_default()),
        Call::Route {
            question,
            held,
            summary,
        } => json!(if summary {
            ticket::ticket_to_tell(&question, &held).unwrap_or_default()
        } else {
            ticket::assistant_reads(&question, &held).1
        }),
        Call::Locate {
            number,
            cells,
            simulated,
            hint,
        } => {
            if number.is_empty() || cells.len() != simulated.len() {
                return None;
            }
            let holds = |i: usize| {
                cells[i].as_ref().is_some_and(|s| ticket::same(s, &number))
                    || simulated[i].as_deref() == Some(&number)
            };
            let found = usize::try_from(hint)
                .ok()
                .filter(|&i| i < cells.len() && holds(i))
                .or_else(|| (0..cells.len()).find(|&i| holds(i)));
            json!(found.map_or(-1, |i| i as i64))
        }
        Call::Search { query, rows } => {
            let search = ticket::Search::new(&query);
            json!(
                rows.iter()
                    .enumerate()
                    .filter(|(_, row)| search.matches(row.iter().filter_map(Option::as_deref)))
                    .map(|(i, _)| i)
                    .collect::<Vec<_>>()
            )
        }
        Call::Day { scope, now, rows } => {
            if rows.len() > 512 || scope > 6 {
                return None;
            }
            json!(
                rows.iter()
                    .map(|row| row.decide(scope, now))
                    .collect::<Option<Vec<_>>>()?
            )
        }
        Call::Briefing {
            comparable,
            now,
            rows,
        } => {
            if rows.len() > 512 {
                return None;
            }
            json!(
                rows.iter()
                    .map(|row| row.changes(comparable, now))
                    .collect::<Vec<_>>()
            )
        }
        Call::BrowserBinding { facts } => json!(facts.operation()),
        Call::BrowserStatus { facts } => json!(facts.status()),
        Call::DocumentTransfer {
            state,
            seconds,
            remaining,
            current,
        } => json!(state.advance(seconds, remaining, current)),
        Call::GlpiSignIn { facts } => json!(facts.next()),
        Call::GlpiPlan { request, seconds } => json!(request.plan(seconds)),
        Call::GlpiServer { status } => json!(session::server(status)),
        Call::GlpiDownload {
            status,
            remaining,
            location,
            html,
            length,
        } => json!(session::download(status, remaining, location, html, length)),
        Call::GlpiRoute { facts } => json!(facts.decide()),
        Call::GlpiWrite { facts } => json!(facts.authorize()),
        Call::GlpiReceipt { id } => json!(session::receipt(&id)),
        Call::GlpiList { facts } => json!(facts.check()),
        Call::GlpiWindow { facts } => json!(facts.select()),
        Call::GlpiLink { link } => json!(link.allowed()),
        Call::GlpiDeadline { task } => json!(task.assess()),
        Call::GlpiAttachmentExtension { suffix } => json!(observations::extension(&suffix)),
        Call::GlpiFields { fields } => json!(
            fields
                .iter()
                .map(|row| decoding::field(row))
                .collect::<Option<Vec<_>>>()?
        ),
        Call::GlpiTimeline { frames } => json!(
            frames
                .iter()
                .map(decoding::Frame::decode)
                .collect::<Vec<_>>()
        ),
        Call::GlpiDescription {
            timeline,
            width,
            withheld,
        } => json!(decoding::description(timeline, width, withheld)),
        Call::GlpiSection { facts } => json!(facts.read()),
        Call::GlpiObjections { events } => json!(reading::objections(&events)?),
        Call::GlpiExcerpts { events } => json!(reading::excerpts(&events)),
        Call::GlpiPanel { facts } => json!(facts.read()),
        Call::GlpiSearch {
            mode,
            start,
            criteria,
        } => json!(connector::search_pairs(mode, start, &criteria)),
        Call::GlpiReadId { text } => match connector::read_id(&text) {
            Ok(id) => json!(id.to_string()),
            Err(connector::IdError::Groups) => json!("groups"),
            Err(connector::IdError::Digits) => json!("digits"),
        },
        Call::GlpiReady {
            ready,
            document_ready,
            pending,
            response_observed,
        } => json!(may_compare(
            ready,
            document_ready,
            pending,
            response_observed
        )),
        Call::GlpiPage {
            mode,
            before,
            after,
            inventory_total,
            requested_limit,
        } => match mode {
            PageCheck::Same => json!(before.same_observation(&after)),
            PageCheck::Scope => json!(before.scope_refusal(&after).unwrap_or_default()),
            PageCheck::Refusal => json!(before.refusal(&after).unwrap_or_default()),
            PageCheck::Growth => {
                json!(before.verified_growth(&after, inventory_total, requested_limit))
            }
        },
        Call::SourceProfile { ids, id, create } => {
            // Only identities cross the ABI. A stale selection must never
            // silently create a source, nor change an ambiguous one.
            let mut matching = ids.iter().enumerate().filter(|(_, s)| **s == id);
            let index = match (matching.next(), matching.next()) {
                (Some((i, _)), None) => i as i32,
                (None, None) if create && ids.len() < 100 => ids.len() as i32,
                (None, None) if create => -2,
                _ => -1,
            };
            json!(index)
        }
        Call::Index { cells } => {
            let mut rows = BTreeMap::new();
            for (i, cell) in cells.iter().enumerate() {
                if let Some(id) = cell.as_deref().and_then(ticket::parse) {
                    rows.entry(id).or_insert(i);
                }
            }
            json!(rows)
        }
        Call::Bridge {
            source,
            operations,
            message,
        } => {
            let registered: Vec<_> = operations.iter().map(String::as_str).collect();
            match bridge::parse_request(&source, &message, &registered) {
                Ok(_) => json!({"accepted":true}),
                Err(e) => json!({"accepted":false,"reply":e.reply()}),
            }
        }
    })
}

/// Returns bytes required, or zero on rejection. No allocator crosses the ABI.
/// Repeating with a larger buffer is safe: dispatch has no side effects.
///
/// # Safety
/// Caller owns valid, disjoint slices of the supplied lengths during the call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn pilot_desktop_v1(
    input: *const u8,
    len: usize,
    output: *mut u8,
    cap: usize,
) -> usize {
    if input.is_null() || output.is_null() || len > 64 * 1024 * 1024 {
        return 0;
    }
    std::panic::catch_unwind(|| {
        // SAFETY: slices are pinned by the host for the duration of this call.
        let bytes = unsafe { std::slice::from_raw_parts(input, len) };
        let Some(result) = dispatch(bytes).and_then(|v| serde_json::to_vec(&v).ok()) else {
            return 0;
        };
        if result.len() <= cap {
            // SAFETY: at most cap bytes, source is a separate Rust allocation.
            unsafe {
                std::ptr::copy_nonoverlapping(result.as_ptr(), output, result.len());
            }
        }
        result.len()
    })
    .unwrap_or(0)
}

/// Borrow immutable embedded bytes for this DLL's lifetime. No disk fallback.
///
/// # Safety
/// Input is a valid UTF-8 byte buffer of length len; output points to a writable pointer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn pilot_asset_v1(
    input: *const u8,
    len: usize,
    output: *mut *const u8,
) -> usize {
    if input.is_null() || output.is_null() || len > 1024 {
        return 0;
    }
    // SAFETY: see ABI contract above. Only static asset addresses are exported.
    let bytes = unsafe { std::slice::from_raw_parts(input, len) };
    let Some(asset) = std::str::from_utf8(bytes).ok().and_then(web::asset) else {
        return 0;
    };
    unsafe {
        *output = asset.as_ptr();
    }
    asset.len()
}

#[cfg(test)]
mod tests {
    use super::*;
    fn call(j: Value) -> Value {
        dispatch(&serde_json::to_vec(&j).unwrap()).unwrap()
    }
    #[test]
    fn decoding_is_structural_and_rejects_unexpected_content() {
        let frame = json!({"marks":["solution"],"locked":false,"refused":true,
            "visibility":"public","privateFlag":"true"});
        let mut command = json!({"kind":"glpiTimeline","frames":[frame]});
        assert_eq!(
            call(command.clone()),
            json!([{"kind":"Solution","refusal":"Solution refusée","privacy":"","audience":"Privée"}])
        );
        command["frames"][0]["body"] = json!("public");
        assert!(dispatch(&serde_json::to_vec(&command).unwrap()).is_none());
        assert_eq!(
            call(json!({"kind":"glpiFields","fields":[["text","checked"]]})),
            json!([[null, "Oui"]])
        );
        assert_eq!(
            call(json!({"kind":"glpiDescription","timeline":true,"width":6,"withheld":true})),
            "skip"
        );
    }

    #[test]
    fn roles_are_bounded_by_windows() {
        let p = call(
            json!({"kind":"profile","ceiling":"tech","initial":"tech","preferred":"admin","canConfigure":false}),
        );
        assert_eq!(
            p,
            json!({"active":"tech","assigned":"tech","choices":["tech","user"],"canConfigure":false})
        );
        for (target, configure, locked, simulation, ok) in [
            ("admin", false, false, false, false),
            ("admin", true, false, false, false),
            ("user", false, false, false, true),
            ("tech", false, true, false, false),
            ("user", false, false, true, false),
        ] {
            assert_eq!(
                call(
                    json!({"kind":"canSelect","ceiling":"tech","target":target,"configure":configure,"canConfigure":false,"locked":locked,"simulation":simulation})
                ),
                ok
            );
        }
        assert_eq!(
            call(json!({"kind":"publish","role":"user","event":"library.changed"})),
            false
        );
        assert_eq!(
            call(json!({"kind":"userOperation","name":"workplace.ticket.open"})),
            false
        );
    }
    #[test]
    fn numbers_survive_reordering_and_duplicate_simulations() {
        let cells = json!(["ticket 0042", null, "17", "42"]);
        assert_eq!(
            call(json!({"kind":"index","cells":cells})),
            json!({"42":0,"17":2})
        );
        for (id, hint, expected) in [
            ("42", 3, 3),
            ("42", 2, 0),
            ("17", 99, 2),
            ("89", 1, 1),
            ("90", -1, -1),
        ] {
            assert_eq!(
                call(
                    json!({"kind":"locate","number":id,"cells":cells,"simulated":[null,"89",null,null],"hint":hint})
                ),
                expected
            );
        }
        assert_eq!(
            call(
                json!({"kind":"route","question":"Résume le ticket 42","held":"17","summary":true})
            ),
            "42"
        );
    }
    #[test]
    fn only_registered_messages_from_local_origin() {
        let ok = r#"{"id":"a","op":"session.get","args":{}}"#;
        for (source, message, accepted) in [
            ("https://glpi-pilot.local/index.html", ok, true),
            ("https://other.invalid", ok, false),
            (
                "https://glpi-pilot.local",
                r#"{"id":"a","op":"other","args":{}}"#,
                false,
            ),
            (
                "https://glpi-pilot.local",
                r#"{"id":"a","op":"session.get","args":{"x":1,"x":2}}"#,
                false,
            ),
        ] {
            assert_eq!(
                call(
                    json!({"kind":"bridge","source":source,"operations":["session.get"],"message":message})
                )["accepted"],
                accepted
            );
        }
    }
    #[test]
    fn abi_never_truncates_or_partially_writes() {
        let mut out = [87; 32];
        let input = br##"{"kind":"number","text":"#123"}"##;
        // SAFETY: buffers are disjoint and live for all three calls.
        unsafe {
            assert_eq!(
                pilot_desktop_v1(input.as_ptr(), input.len(), out.as_mut_ptr(), 1),
                5
            );
            assert_eq!(out, [87; 32]);
            assert_eq!(
                pilot_desktop_v1(input.as_ptr(), input.len(), out.as_mut_ptr(), 32),
                5
            );
            assert_eq!(&out[..5], br#""123""#);
            assert_eq!(pilot_desktop_v1(input.as_ptr(), 3, out.as_mut_ptr(), 32), 0);
        }
    }
    #[test]
    fn all_web_resources_reachable_without_disk() {
        for name in web::resources().chain(["../../index.html", "index.html?bad", "/index.html"]) {
            let mut ptr = std::ptr::null();
            // SAFETY: input and pointer live through the call.
            let n = unsafe { pilot_asset_v1(name.as_ptr(), name.len(), &mut ptr) };
            assert_eq!(n, web::asset(name).map_or(0, |b| b.len()));
            assert_eq!(n == 0, ptr.is_null());
        }
    }
}
